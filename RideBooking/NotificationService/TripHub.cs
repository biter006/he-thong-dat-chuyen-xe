using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using Shared;

namespace NotificationService;

[Authorize]
public sealed class TripHub : Hub
{
    internal const string OperationsGroup = "operations";

    public async Task JoinUser(long userId)
    {
        if (userId <= 0 || Context.User?.IsInRole("Passenger") != true ||
            Context.User.FindFirstValue(RideSecurity.PassengerIdClaim) != userId.ToString())
            throw new HubException("Không có quyền nhận thông báo của hành khách này.");
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(userId));
    }

    public async Task JoinOperations()
    {
        if (Context.User?.IsInRole("Admin") != true && Context.User?.IsInRole("Dispatcher") != true)
            throw new HubException("Không có quyền nhận thông báo điều phối.");
        await Groups.AddToGroupAsync(Context.ConnectionId, OperationsGroup);
    }

    internal static string GroupName(long userId) => $"trip-user-{userId}";
}
