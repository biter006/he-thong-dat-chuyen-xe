using Microsoft.AspNetCore.SignalR;

namespace NotificationService;

public sealed class TripHub : Hub
{
    private const string UserGroupKey = "trip-user-group";

    public async Task JoinUser(long userId)
    {
        if (userId <= 0) throw new HubException("Mã hành khách không hợp lệ.");

        if (Context.Items.TryGetValue(UserGroupKey, out var previous) && previous is long previousId)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(previousId));

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(userId));
        Context.Items[UserGroupKey] = userId;
    }

    internal static string GroupName(long userId) => $"trip-user-{userId}";
}
