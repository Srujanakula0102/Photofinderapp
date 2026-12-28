using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PhotosFinder.Api.Data;

namespace PhotosFinder.Api.Hubs;

public sealed class EventHub(PhotosFinderDbContext db) : Hub
{
    public static string GroupName(Guid eventId) => $"event:{eventId:N}";

    public override async Task OnConnectedAsync()
    {
        var token = Context.GetHttpContext()?.Request.Query["eventToken"].ToString();
        if (string.IsNullOrWhiteSpace(token))
        {
            Context.Abort();
            return;
        }

        var eventId = await db.Events.AsNoTracking()
            .Where(item => item.PublicToken == token && item.IsActive)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(Context.ConnectionAborted);
        if (eventId is null)
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(eventId.Value), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
