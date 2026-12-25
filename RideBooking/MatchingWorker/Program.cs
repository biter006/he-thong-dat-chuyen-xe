using System.Text.Json;
using Shared;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Matcher>();
await builder.Build().RunAsync();

sealed class Matcher(ILogger<Matcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Store.Init();
                using var connection = Bus.Connect();
                using var channel = connection.CreateModel();
                Bus.Setup(channel);
                Bus.Listen(channel, Bus.MatchQueue, HandleMessage, logger);
                logger.LogInformation("Matching Worker đang chờ yêu cầu chuyến.");

                while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Worker chưa kết nối được; sẽ thử lại.");
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }

    private Task HandleMessage(string message)
    {
        using var document = JsonDocument.Parse(message);
        if (!document.RootElement.TryGetProperty("tripId", out var tripIdValue)
            || !tripIdValue.TryGetInt64(out var tripId))
            throw new JsonException("Tin nhắn không có tripId hợp lệ.");

        var result = Store.TryMatch(tripId);
        if (result.AssignedTrip is { } trip)
            logger.LogInformation("Đã ghép chuyến #{TripId} cho tài xế {DriverName}, xe {VehiclePlate}.",
                trip.Id, trip.DriverName, trip.VehiclePlate);
        else if (result.TripWasWaiting)
            logger.LogWarning("Chuyến #{TripId} vẫn chờ vì hiện chưa có tài xế rảnh kèm xe.", tripId);
        else
            logger.LogInformation("Bỏ qua tin nhắn lặp cho chuyến #{TripId}.", tripId);

        return Task.CompletedTask;
    }
}
