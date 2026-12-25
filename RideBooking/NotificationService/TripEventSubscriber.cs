using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NotificationService;
using Shared;

public sealed class TripEventSubscriber(
    ILogger<TripEventSubscriber> logger,
    IHubContext<TripHub> hub) : BackgroundService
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
                Bus.Listen(channel, Bus.NotificationQueue, HandleMessage, logger);
                logger.LogInformation("Notification Service đang chờ cập nhật chuyến.");

                while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Notification Service chưa kết nối được; sẽ thử lại.");
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }

    private async Task HandleMessage(string payload)
    {
        var message = JsonSerializer.Deserialize<TripChangedMessage>(payload)
            ?? throw new JsonException("Tin nhắn trạng thái chuyến không hợp lệ.");
        if (message.TripId <= 0 || message.UserId <= 0)
            throw new JsonException("Tin nhắn trạng thái chuyến thiếu mã hợp lệ.");

        await Task.WhenAll(
            hub.Clients.Group(TripHub.GroupName(message.UserId)).SendAsync("TripChanged", message),
            hub.Clients.Group(TripHub.OperationsGroup).SendAsync("TripChanged", message));
        logger.LogInformation("Đã gửi cập nhật chuyến #{TripId} cho hành khách {UserId}.",
            message.TripId, message.UserId);
    }
}
