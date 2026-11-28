using System.Text;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Shared;
public static class Bus {
    public static IConnection Connect() => new ConnectionFactory { HostName=Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost", UserName=Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "guest", Password=Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD") ?? "guest", DispatchConsumersAsync=true, AutomaticRecoveryEnabled=true }.CreateConnection();
    public static void Setup(IModel channel) { channel.ExchangeDeclare("rides",ExchangeType.Direct,durable:true); channel.QueueDeclare("ride.match",true,false,false); channel.QueueBind("ride.match","rides","trip.match"); channel.QueueDeclare("ride.notifications",true,false,false); channel.QueueBind("ride.notifications","rides","trip.status"); }
    public static void Listen(IModel channel,string queue,Func<string,Task> handler,ILogger logger) { channel.BasicQos(0,1,false); var consumer=new AsyncEventingBasicConsumer(channel); consumer.Received += async (_,args) => { try { await handler(Encoding.UTF8.GetString(args.Body.ToArray())); channel.BasicAck(args.DeliveryTag,false); } catch(Exception e) { logger.LogError(e,"Message failed; retrying"); await Task.Delay(1000); channel.BasicNack(args.DeliveryTag,false,true); } }; channel.BasicConsume(queue,false,consumer); }
}
public sealed class OutboxPublisher(ILogger<OutboxPublisher> logger) : BackgroundService {
 protected override async Task ExecuteAsync(CancellationToken stoppingToken) { while(!stoppingToken.IsCancellationRequested) { try { using var connection=Bus.Connect(); using var channel=connection.CreateModel(); Bus.Setup(channel); channel.ConfirmSelect(); while(!stoppingToken.IsCancellationRequested && connection.IsOpen) { foreach(var item in Store.Pending()) { var properties=channel.CreateBasicProperties(); properties.Persistent=true; channel.BasicPublish("rides",item.Key,properties,Encoding.UTF8.GetBytes(item.Payload)); channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5)); Store.MarkSent(item.Id); } await Task.Delay(500,stoppingToken); } } catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; } catch(Exception e) { logger.LogWarning("RabbitMQ unavailable: {Message}",e.Message); await Task.Delay(3000,stoppingToken); } } }
}
