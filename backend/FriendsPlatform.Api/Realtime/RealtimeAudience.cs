using System.Collections.Concurrent;
using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Realtime;

public sealed class RealtimeAudience(
    IHubContext<RealtimeHub> hub, IServiceScopeFactory scopes, IdentityCookies cookies, ILogger<RealtimeAudience> log)
{
    private readonly ConcurrentDictionary<string, Socket> sockets = new();

    internal bool Register(HubCallerContext context)
    {
        var user = context.User;
        if (!Guid.TryParse(user?.FindFirstValue(ClaimTypes.NameIdentifier), out var credential)
            || !Guid.TryParse(user?.FindFirstValue("session_id"), out var session)
            || user?.FindFirstValue("mode") is not ("main" or "demo" or "admin" or "super"))
            return false;

        var http = context.GetHttpContext();
        var token = http is null ? null : cookies.Read(http, "device");
        var device = token is { Length: 43 } ? IdentitySecrets.HashToken(token) : null;
        return sockets.TryAdd(context.ConnectionId, new Socket(context.ConnectionId, credential, session, device, context.Abort));
    }

    internal void Unregister(string connectionId) => sockets.TryRemove(connectionId, out _);

    internal bool IsInvestigating(string connectionId, Guid ownerId) =>
        sockets.TryGetValue(connectionId, out var socket) && socket.InvestigatingOwnerId == ownerId;

    internal void WatchInvestigation(string connectionId, Guid? ownerId)
    {
        if (sockets.TryGetValue(connectionId, out var socket))
            sockets.TryUpdate(connectionId, socket with { InvestigatingOwnerId = ownerId }, socket);
    }

    internal Task RevokeAsync(string connectionId) => sockets.TryGetValue(connectionId, out var socket)
        ? CloseAsync(socket) : Task.CompletedTask;

    internal async Task<bool> CanReadChatAsync(string connectionId, FcmSessionAccess access, CancellationToken ct)
    {
        if (!sockets.TryGetValue(connectionId, out var socket))
            return false;
        var grants = await access.ActiveRealtimeSessionsAsync([socket.SessionId], ct);
        return grants.Length == 1 && grants[0].CredentialId == socket.CredentialId && CanReadChat(socket, grants[0]);
    }

    public async Task SendAsync(IEnumerable<Guid> credentials, string eventName, object payload, CancellationToken ct,
        Guid? conversationId = null)
    {
        var selected = credentials.ToHashSet();
        var candidates = sockets.Values.Where(socket => selected.Contains(socket.CredentialId)).ToArray();
        if (candidates.Length == 0)
            return;

        await using var scope = scopes.CreateAsyncScope();
        var authorized = await ValidateAsync(scope.ServiceProvider, candidates, ct);
        if (conversationId is Guid conversation)
        {
            var db = scope.ServiceProvider.GetRequiredService<SocialDbContext>();
            var remaining = from member in db.ActiveMembers(conversation).AsNoTracking()
                            join room in db.Conversations.AsNoTracking() on member.ConversationId equals room.Id
                            where selected.Contains(member.UserId)
                                && (room.Kind != "direct" || !db.Blocks.Any(block =>
                                    (block.OwnerId == room.DirectLeftId && block.BlockedId == room.DirectRightId)
                                    || (block.OwnerId == room.DirectRightId && block.BlockedId == room.DirectLeftId)))
                            select member.UserId;
            selected = (await remaining.ToArrayAsync(ct)).ToHashSet();
        }

        await DeliverAsync(candidates, authorized, selected, eventName, payload, ct, conversationId is not null);
    }

    public async Task SendRoomAsync(Guid roomId, string eventName, object payload, CancellationToken ct)
    {
        if (sockets.IsEmpty)
            return;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamesDbContext>();
        var players = (await db.Participants.AsNoTracking()
            .Where(row => row.RoomId == roomId && row.CredentialId != null && !row.Forfeited)
            .Select(row => row.CredentialId!.Value).ToArrayAsync(ct)).ToHashSet();
        var candidates = sockets.Values.Where(socket => players.Contains(socket.CredentialId)).ToArray();
        if (candidates.Length == 0)
            return;

        var authorized = await ValidateAsync(scope.ServiceProvider, candidates, ct);
        await DeliverAsync(candidates, authorized, players, eventName, payload, ct, false);
    }

    public async Task SendActivityAsync(Guid ownerId, CancellationToken ct)
    {
        var candidates = sockets.Values.Where(socket => socket.InvestigatingOwnerId == ownerId).ToArray();
        if (candidates.Length == 0)
            return;

        await using var scope = scopes.CreateAsyncScope();
        var grants = await ValidateAsync(scope.ServiceProvider, candidates, ct);
        var credentialIds = grants.Values.Where(grant => grant.Mode == "super").Select(grant => grant.CredentialId).Distinct().ToArray();
        if (credentialIds.Length == 0)
            return;

        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var permitted = (await (from grant in identity.RoleGrants.AsNoTracking()
                               join permission in identity.RolePermissions.AsNoTracking() on grant.RoleName equals permission.RoleName
                               where permission.PermissionName == "security.audit" && credentialIds.Contains(grant.AccountId)
                               select grant.AccountId).Distinct().ToArrayAsync(ct)).ToHashSet();

        var recipients = candidates.Where(socket => MatchesAccount(socket, grants) && grants[socket.SessionId].Mode == "super"
            && permitted.Contains(socket.CredentialId) && IsInvestigating(socket.ConnectionId, ownerId))
            .Select(socket => socket.ConnectionId).ToArray();
        if (recipients.Length > 0)
            await hub.Clients.Clients(recipients).SendAsync("ActivityChanged", new { UserId = ownerId, Version = 1 }, ct);
    }

    // Called after committed session-changing actions. No periodic database polling is needed.
    public async Task RevalidateAsync(CancellationToken ct = default)
    {
        var candidates = sockets.Values.ToArray();
        if (candidates.Length == 0)
            return;

        await using var scope = scopes.CreateAsyncScope();
        await ValidateAsync(scope.ServiceProvider, candidates, ct);
    }

    private async Task<Dictionary<Guid, FcmRealtimeSession>> ValidateAsync(
        IServiceProvider provider, Socket[] candidates, CancellationToken ct)
    {
        var access = provider.GetRequiredService<FcmSessionAccess>();
        var sessionIds = candidates.Select(socket => socket.SessionId).Distinct().ToArray();
        var grants = await access.ActiveRealtimeSessionsAsync(sessionIds, ct);
        var indexed = grants.ToDictionary(grant => grant.Id);
        await Task.WhenAll(candidates.Where(socket => !MatchesAccount(socket, indexed)).Select(CloseAsync));
        return indexed;
    }

    private Task DeliverAsync(Socket[] candidates, IReadOnlyDictionary<Guid, FcmRealtimeSession> authorized,
        HashSet<Guid> selected, string eventName, object payload, CancellationToken ct, bool requiresChatAccess)
    {
        var ids = candidates.Where(socket =>
            sockets.ContainsKey(socket.ConnectionId)
            && selected.Contains(socket.CredentialId)
            && MatchesAccount(socket, authorized)
            && (!requiresChatAccess || CanReadChat(socket, authorized[socket.SessionId])))
            .Select(socket => socket.ConnectionId).ToArray();

        return ids.Length == 0 ? Task.CompletedTask : hub.Clients.Clients(ids).SendAsync(eventName, payload, ct);
    }

    private static bool MatchesAccount(Socket socket, IReadOnlyDictionary<Guid, FcmRealtimeSession> authorized) =>
        authorized.TryGetValue(socket.SessionId, out var grant) && grant.CredentialId == socket.CredentialId && grant.Mode != "limited";

    private static bool CanReadChat(Socket socket, FcmRealtimeSession grant) =>
        grant.Mode == "main" && (!grant.RequireTrustedHistory
            || (grant.DeviceTokenHash is not null && grant.DeviceTokenHash == socket.DeviceTokenHash));

    private async Task CloseAsync(Socket socket)
    {
        if (!sockets.TryRemove(socket.ConnectionId, out _))
            return;

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            await hub.Clients.Client(socket.ConnectionId).SendAsync("SessionRevoked",
                new { Version = 1, socket.SessionId }, cancellation.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            log.LogDebug("A closing realtime connection could not receive its revocation message.");
        }
        finally
        {
            socket.Abort();
        }
    }

    private sealed record Socket(string ConnectionId, Guid CredentialId, Guid SessionId, string? DeviceTokenHash, Action Abort, Guid? InvestigatingOwnerId = null);
}

internal static class RealtimeRegistration
{
    internal static IServiceCollection AddFcmRealtime(this IServiceCollection services) =>
        services.AddSingleton<RealtimeAudience>().AddSingleton<PresenceTracker>()
            .AddSingleton<PresenceHistory>().AddHostedService(sp => sp.GetRequiredService<PresenceHistory>())
            .AddScoped<PresencePeers>().AddHostedService<PresenceExpiry>();

    internal static RouteHandlerBuilder RevalidateRealtimeSessions(this RouteHandlerBuilder route) =>
        route.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            if (result is IStatusCodeHttpResult { StatusCode: >= 400 })
                return result;

            var publisher = context.HttpContext.RequestServices.GetRequiredService<RealtimeAudience>();
            var log = context.HttpContext.RequestServices.GetRequiredService<ILogger<RealtimeAudience>>();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await publisher.RevalidateAsync(timeout.Token);
            }
            catch (Exception error)
            {
                // The identity mutation reached the database. Future sends still fail closed.
                log.LogWarning("Realtime session closure was deferred ({ErrorType}).", error.GetType().Name);
            }
            return result;
        });
}
