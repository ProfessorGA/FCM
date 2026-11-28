using System.Security.Claims;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Realtime;

public sealed class RealtimeHub(
    SocialDbContext db, GamesDbContext games, FcmSessionAccess sessions, IdentityDbContext identity,
    PresenceTracker presence, RealtimeAudience realtime) : Hub
{
    public async Task JoinRoom(Guid roomId)
    {
        if (!await GamesAccess.CanSubscribeAsync(games, Context.User!, roomId, Context.ConnectionAborted))
            throw new HubException("Room unavailable.");
        await Groups.AddToGroupAsync(Context.ConnectionId, $"room:{roomId}", Context.ConnectionAborted);
    }

    public Task LeaveRoom(Guid roomId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, $"room:{roomId}", Context.ConnectionAborted);

    public async Task JoinConversation(Guid conversationId)
    {
        var ct = Context.ConnectionAborted;
        var user = Context.User!.Identity();
        if (!await realtime.CanReadChatAsync(Context.ConnectionId, sessions, ct)
            || !await db.ActiveMembers(conversationId).AnyAsync(member => member.UserId == user, ct))
            throw new HubException("Conversation unavailable.");
        await Groups.AddToGroupAsync(Context.ConnectionId, $"conversation:{conversationId}", ct);
    }

    public Task LeaveConversation(Guid conversationId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, $"conversation:{conversationId}", Context.ConnectionAborted);

    public async Task JoinInvestigation(Guid ownerId)
    {
        var caller = Context.User!;
        var ct = Context.ConnectionAborted;
        var credential = caller.Identity();
        if (caller.FindFirstValue("mode") != "super"
            || !Guid.TryParse(caller.FindFirstValue("session_id"), out var session)
            || !(await sessions.PermissionsAsync(credential, ct)).Contains("security.audit")
            || !await identity.Accounts.AsNoTracking().AnyAsync(account => account.Id == ownerId && account.Mode == "main", ct))
            throw new HubException("Investigation unavailable.");

        if (realtime.IsInvestigating(Context.ConnectionId, ownerId))
            return;
        sessions.Audit(ownerId, "investigation.live-subscribe", session, credential);
        await identity.SaveChangesAsync(ct);
        realtime.WatchInvestigation(Context.ConnectionId, ownerId);
    }

    public void LeaveInvestigation() => realtime.WatchInvestigation(Context.ConnectionId, null);

    public async Task SetTyping(Guid conversationId, bool isTyping)
    {
        var caller = Context.User!;
        var ct = Context.ConnectionAborted;
        if (!await realtime.CanReadChatAsync(Context.ConnectionId, sessions, ct))
            throw new HubException("Conversation unavailable.");
        if (Context.Items.TryGetValue("typing-sent", out var last) && last is long stamp
            && Environment.TickCount64 - stamp < 400)
            return;

        var user = caller.Identity();
        var members = await db.ActiveMembers(conversationId).Select(m => m.UserId).ToArrayAsync(ct);
        if (!members.Contains(user))
            throw new HubException("Conversation unavailable.");
        if (await db.Conversations.AsNoTracking().AnyAsync(room => room.Id == conversationId && room.ArchivedAt != null, ct))
            return;

        Context.Items["typing-sent"] = Environment.TickCount64;
        await realtime.SendAsync(members.Where(id => id != user), "TypingChanged",
            new { Version = 1, ConversationId = conversationId, UserId = user, IsTyping = isTyping }, ct,
            conversationId: conversationId);
    }

    public override async Task OnConnectedAsync()
    {
        if (!realtime.Register(Context))
        {
            Context.Abort();
            return;
        }
        if (Context.User?.FindFirstValue("mode") == "main")
        {
            var user = Context.User.Identity();
            if (presence.Enter(user, Context.ConnectionId))
                await SendPresence(user, true);
        }
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        realtime.Unregister(Context.ConnectionId);
        if (Context.User?.FindFirstValue("mode") == "main")
        {
            var user = Context.User.Identity();
            if (presence.Exit(user, Context.ConnectionId))
                await SendPresence(user, false);
        }
        await base.OnDisconnectedAsync(exception);
    }

    private async Task SendPresence(Guid user, bool online)
    {
        // Presence informs other connections, so it can finish when this connection closes.
        var recipients = await db.Friendships.AsNoTracking().Where(f => f.LeftId == user || f.RightId == user)
            .Select(f => f.LeftId == user ? f.RightId : f.LeftId).Take(100).ToArrayAsync();
        await realtime.SendAsync(recipients, "PresenceChanged",
            new { Version = 1, UserId = user, IsOnline = online }, CancellationToken.None);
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

internal sealed class RealtimeSessionFilter(FcmSessionAccess sessions, RealtimeAudience realtime) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var caller = invocation.Context;
        if (!Guid.TryParse(caller.User?.FindFirstValue("session_id"), out var session)
            || !await sessions.IsActiveAsync(session, caller.ConnectionAborted))
        {
            await realtime.RevokeAsync(caller.ConnectionId);
            caller.Abort();
            throw new HubException("Session expired.");
        }

        return await next(invocation);
    }
}
