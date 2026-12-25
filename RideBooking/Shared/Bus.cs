using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Shared;

public static class Bus
{
    public const string Exchange = "rides";
    public const string MatchQueue = "ride.match";
    public const string NotificationQueue = "ride.notifications";

    public static IConnection Connect()
    {
        var factory = new ConnectionFactory
        {
            HostName = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost",
            UserName = Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "rides",
            Password = Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD") ?? "rides-demo",
            DispatchConsumersAsync = true,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(30)
        };
        return factory.CreateConnection();
    }

    public static void Setup(IModel channel)
    {
        channel.ExchangeDeclare(Exchange, ExchangeType.Direct, durable: true);
        channel.QueueDeclare(MatchQueue, durable: true, exclusive: false, autoDelete: false);
        channel.QueueBind(MatchQueue, Exchange, "trip.match");
        channel.QueueDeclare(NotificationQueue, durable: true, exclusive: false, autoDelete: false);
        channel.QueueBind(NotificationQueue, Exchange, "trip.status");
    }

    public static void Listen(IModel channel, string queue, Func<string, Task> handler, ILogger logger)
    {
        channel.BasicQos(0, 1, global: false);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, delivery) =>
        {
            try
            {
                var message = Encoding.UTF8.GetString(delivery.Body.ToArray());
                await handler(message);
                channel.BasicAck(delivery.DeliveryTag, multiple: false);
            }
            catch (System.Text.Json.JsonException exception)
            {
                logger.LogError(exception, "Tin nhắn không hợp lệ trong {Queue}; loại bỏ tin nhắn.", queue);
                channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: false);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Xử lý tin nhắn trong {Queue} thất bại; sẽ thử lại.", queue);
                await Task.Delay(TimeSpan.FromSeconds(1));
                channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
            }
        };
        channel.BasicConsume(queue, autoAck: false, consumer);
    }
}

public sealed class OutboxPublisher(ILogger<OutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var connection = Bus.Connect();
                using var channel = connection.CreateModel();
                Bus.Setup(channel);
                channel.ConfirmSelect();
                logger.LogInformation("Outbox publisher đã kết nối RabbitMQ.");

                while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
                {
                    foreach (var message in Store.PendingMessages())
                    {
                        var properties = channel.CreateBasicProperties();
                        properties.Persistent = true;
                        channel.BasicPublish(Bus.Exchange, message.RoutingKey, properties,
                            Encoding.UTF8.GetBytes(message.Payload));
                        channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
                        Store.MarkMessageSent(message.Id);
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "RabbitMQ chưa sẵn sàng; sẽ thử kết nối lại.");
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }
}
