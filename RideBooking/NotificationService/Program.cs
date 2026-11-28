using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Shared;

var builder=WebApplication.CreateBuilder(args);
builder.Services.AddSignalR(); builder.Services.AddRideBookingAuth(); builder.Services.AddCors(o=>o.AddDefaultPolicy(p=>p.WithOrigins("http://localhost:5000","http://127.0.0.1:5000").AllowAnyHeader().AllowAnyMethod().AllowCredentials())); builder.Services.AddHostedService<NotificationWorker>();
var app=builder.Build(); app.UseCors(); app.UseAuthentication(); app.UseAuthorization(); app.MapHub<TripHub>("/hubs/trips"); app.MapGet("/health",()=>Results.Ok(new {status="ok"})); app.Run();
public sealed class TripHub : Hub
{
    public Task JoinUser(long userId)
    {
        if (userId <= 0) throw new HubException("Mã hành khách không hợp lệ");
        return Groups.AddToGroupAsync(Context.ConnectionId, $"user-{userId}");
    }

    public Task JoinOperations()
    {
        var user = Context.User;
        if (user?.Identity?.IsAuthenticated != true || !(user.IsInRole("Admin") || user.IsInRole("Dispatcher") || user.IsInRole("Accountant")))
            throw new HubException("Cần đăng nhập tài khoản nhân viên.");
        return Groups.AddToGroupAsync(Context.ConnectionId, "operations");
    }
}
public sealed class NotificationWorker(IHubContext<TripHub> hub,ILogger<NotificationWorker> logger) : BackgroundService {
 protected override async Task ExecuteAsync(CancellationToken stop) { while(!stop.IsCancellationRequested) { try { using var connection=Bus.Connect(); using var channel=connection.CreateModel(); Bus.Setup(channel); Bus.Listen(channel,"ride.notifications",async message=> { var e=JsonSerializer.Deserialize<TripEvent>(message) ?? throw new InvalidDataException("Invalid event"); await hub.Clients.Group($"user-{e.UserId}").SendAsync("TripChanged",e,stop); await hub.Clients.Group("operations").SendAsync("TripChanged",e,stop); },logger); logger.LogInformation("Notification Service đang chờ sự kiện"); while(!stop.IsCancellationRequested && connection.IsOpen && channel.IsOpen) await Task.Delay(1000,stop); } catch(OperationCanceledException) when(stop.IsCancellationRequested) { break; } catch(Exception e) { logger.LogWarning("Notification kết nối lại: {Message}",e.Message); await Task.Delay(3000,stop); } } }
}
