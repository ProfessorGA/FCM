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
    PresenceTracker presence, PresencePeers peers, RealtimeAudience realtime) : Hub
{
    public async Task ReportPresence(bool visible, bool recentlyActive)
    {
        if (Context.User?.FindFirstValue("mode") != "main")
            return;
        var timestamp = Environment.TickCount64;
        if (Context.Items.TryGetValue("presence-stamp", out var previous) && previous is long last && timestamp - last < 1000)
            return;
        Context.Items["presence-stamp"] = timestamp;
        var user = Context.User.Identity();
        if (presence.Observe(user, Context.ConnectionId, visible && recentlyActive, visible) != null)
            await peers.PublishAsync(user, Context.ConnectionAborted);
    }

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
            if (presence.Observe(user, Context.ConnectionId, false, visible: false) != null)
                await peers.PublishAsync(user, Context.ConnectionAborted);
        }
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        realtime.Unregister(Context.ConnectionId);
        if (Context.User?.FindFirstValue("mode") == "main")
        {
            var user = Context.User.Identity();
            if (presence.Disconnect(user, Context.ConnectionId) != null)
                await peers.PublishAsync(user, CancellationToken.None);
        }
        await base.OnDisconnectedAsync(exception);
    }

}

internal sealed class RealtimeSessionFilter(FcmSessionAccess sessions, RealtimeAudience realtime) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var caller = invocation.Context;
        if (!Guid.TryParse(caller.User?.FindFirstValue("session_id"), out var session)
            || !(await sessions.ActiveRealtimeSessionsAsync([session], caller.ConnectionAborted))
                .Any(grant => grant.Mode == caller.User?.FindFirstValue("mode")))
        {
            await realtime.RevokeAsync(caller.ConnectionId);
            caller.Abort();
            throw new HubException("Session expired.");
        }

        return await next(invocation);
    }
}
