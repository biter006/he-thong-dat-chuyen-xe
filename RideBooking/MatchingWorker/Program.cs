using System.Text.Json;
using Shared;

var builder=Host.CreateApplicationBuilder(args); builder.Services.AddHostedService<Matcher>(); await builder.Build().RunAsync();
sealed class Matcher(ILogger<Matcher> logger) : BackgroundService {
 protected override async Task ExecuteAsync(CancellationToken stop) { while(!stop.IsCancellationRequested) { try { Store.Init(); using var connection=Bus.Connect(); using var channel=connection.CreateModel(); Bus.Setup(channel); Bus.Listen(channel,"ride.match",message=> { using var json=JsonDocument.Parse(message); Store.Match(json.RootElement.GetProperty("tripId").GetInt64()); return Task.CompletedTask; },logger); logger.LogInformation("Worker đang chờ chuyến xe"); while(!stop.IsCancellationRequested && connection.IsOpen && channel.IsOpen) await Task.Delay(1000,stop); } catch(OperationCanceledException) when(stop.IsCancellationRequested) { break; } catch(Exception e) { logger.LogWarning("Worker kết nối lại: {Message}",e.Message); await Task.Delay(3000,stop); } } }
}
