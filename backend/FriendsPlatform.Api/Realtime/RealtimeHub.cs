using System.Collections.Concurrent;
using System.Security.Claims;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Realtime;

public sealed class RealtimeHub(
    SocialDbContext db, GamesDbContext games, FcmSessionAccess sessions, PresenceTracker presence) : Hub
{
    public async Task JoinRoom(Guid roomId)
    {
        if (!await GamesAccess.CanSubscribeAsync(games, Context.User!, roomId, Context.ConnectionAborted))
            throw new HubException("Room unavailable.");
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room:{roomId}", Context.ConnectionAborted);
    }

    public Task LeaveRoom(Guid roomId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, $"room:{roomId}", Context.ConnectionAborted);

    public async Task SetTyping(Guid conversationId, bool isTyping)
    {
        var caller = Context.User!;
        var ct = Context.ConnectionAborted;
        if (caller.FindFirstValue("mode") != "main" ||
            !Guid.TryParse(caller.FindFirstValue("session_id"), out var session) ||
            !await sessions.CanReadConversationsAsync(session, ct))
            throw new HubException("Conversation unavailable.");
        if (Context.Items.TryGetValue("typing-sent", out var last) && last is long stamp
            && Environment.TickCount64 - stamp < 400)
            return;

        var user = caller.Identity();
        var members = await db.ActiveMembers(conversationId).Select(m => m.UserId).ToArrayAsync(ct);
        if (!members.Contains(user))
            throw new HubException("Conversation unavailable.");
        var room = await db.Conversations.FindAsync([conversationId], ct);
        var other = members.FirstOrDefault(id => id != user);
        if (room?.Kind == "direct" && other != Guid.Empty && await db.Blocked(user, other, ct))
            return;

        Context.Items["typing-sent"] = Environment.TickCount64;
        await Clients.Users(members.Where(id => id != user).Select(id => id.ToString("D")))
            .SendAsync("TypingChanged", new { Version = 1, ConversationId = conversationId, UserId = user, IsTyping = isTyping }, ct);
    }

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.FindFirstValue("mode") == "main")
        {
            var user = Context.User.Identity();
            if (presence.Enter(user, Context.ConnectionId))
                await SendPresence(user, true, Context.ConnectionAborted);
        }
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.User?.FindFirstValue("mode") == "main")
        {
            var user = Context.User.Identity();
            if (presence.Exit(user, Context.ConnectionId))
                await SendPresence(user, false, CancellationToken.None);
        }
        await base.OnDisconnectedAsync(exception);
    }

    private async Task SendPresence(Guid user, bool online, CancellationToken ct)
    {
        var recipients = await db.Friendships.AsNoTracking().Where(f => f.LeftId == user || f.RightId == user)
            .Select(f => f.LeftId == user ? f.RightId : f.LeftId).Take(100).ToArrayAsync(ct);
        await Clients.Users(recipients.Select(id => id.ToString("D")))
            .SendAsync("PresenceChanged", new { Version = 1, UserId = user, IsOnline = online }, ct);
    }
}

public sealed class PresenceTracker
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, HashSet<string>> connections = [];

    public bool Enter(Guid user, string connection)
    {
        lock (gate)
        {
            if (!connections.TryGetValue(user, out var active))
            {
                connections[user] = [connection];
                return true;
            }
            active.Add(connection);
            return false;
        }
    }

    public bool Exit(Guid user, string connection)
    {
        lock (gate)
        {
            if (!connections.TryGetValue(user, out var active) || !active.Remove(connection) || active.Count != 0)
                return false;
            connections.Remove(user);
            return true;
        }
    }
}

internal sealed class RealtimeSessionFilter(FcmSessionAccess sessions) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var caller = invocation.Context;
        if (!Guid.TryParse(caller.User?.FindFirstValue("session_id"), out var session)
            || !await sessions.IsActiveAsync(session, caller.ConnectionAborted))
        {
            caller.Abort();
            throw new HubException("Session expired.");
        }

        return await next(invocation);
    }
}
