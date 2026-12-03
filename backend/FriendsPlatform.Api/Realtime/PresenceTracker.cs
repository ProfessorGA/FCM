using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Realtime;

public sealed class PresenceTracker(TimeProvider clock, PresenceHistory? history = null)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(70);
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Dictionary<string, Lease>> users = [];

    public string? Observe(Guid user, string connection, bool active, bool visible = true)
    {
        lock (gate)
        {
            if (!users.TryGetValue(user, out var leases))
                users[user] = leases = new();
            var now = clock.GetUtcNow();
            var before = Aggregate(leases);
            if (leases.TryGetValue(connection, out var last) && last.ExpiresAt >= now)
                history?.Observe(user, last.ExpiresAt - LeaseDuration, now, last.Active && active);
            leases[connection] = new(active, visible, now + LeaseDuration);
            var after = Aggregate(leases);
            return before != after ? after : null;
        }
    }

    public string? Disconnect(Guid user, string connection)
    {
        lock (gate)
        {
            if (!users.TryGetValue(user, out var leases))
                return null;
            var before = Aggregate(leases);
            var now = clock.GetUtcNow();
            if (leases.Remove(connection, out var last) && last.ExpiresAt >= now)
                history?.Observe(user, last.ExpiresAt - LeaseDuration, now, active: false);
            var after = Aggregate(leases);
            if (leases.Count == 0)
                users.Remove(user);
            return before != after ? after : null;
        }
    }

    public string Get(Guid user)
    {
        lock (gate)
            return users.TryGetValue(user, out var leases) ? Aggregate(leases) : "offline";
    }

    internal (int Active, int Idle, int Background) Counts()
    {
        lock (gate)
        {
            int active = 0, idle = 0, background = 0;
            var now = clock.GetUtcNow();
            foreach (var leases in users.Values)
            {
                var current = leases.Values.Where(lease => lease.ExpiresAt > now).ToArray();
                if (current.Length == 0) continue;
                if (current.Any(lease => lease.Active)) active++;
                else if (current.Any(lease => lease.Visible)) idle++;
                else background++;
            }
            return (active, idle, background);
        }
    }

    public (Guid User, string State)[] Expire()
    {
        var now = clock.GetUtcNow();
        lock (gate)
        {
            var changed = new List<(Guid, string)>();
            foreach (var (user, leases) in users)
            {
                var before = Aggregate(leases);
                foreach (var key in leases.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToArray())
                    leases.Remove(key);
                var after = Aggregate(leases);
                if (before != after)
                    changed.Add((user, after));
            }
            foreach (var user in users.Where(item => item.Value.Count == 0).Select(item => item.Key).ToArray())
                users.Remove(user);
            return changed.ToArray();
        }
    }

    private static string Aggregate(Dictionary<string, Lease> leases) =>
        leases.Count == 0 ? "offline" : leases.Values.Any(lease => lease.Active) ? "active" : "idle";

    private sealed record Lease(bool Active, bool Visible, DateTimeOffset ExpiresAt);
}

public sealed class PresencePeers(SocialDbContext social, IdentityDbContext identity, FcmAccountPolicy policy,
    PresenceTracker tracker, RealtimeAudience realtime)
{
    internal static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/presence", async (HttpContext context, PresencePeers peers, CancellationToken ct) =>
            Results.Ok(await peers.ReadAsync(context.User.Identity(), ct))).RequireAuthorization(FcmIdentityPolicies.Main);

    internal async Task<FcmPresenceView[]> ReadAsync(Guid user, CancellationToken ct)
    {
        var ids = await PeerIds(user, ct);
        var gate = policy.RequireApproval;
        var eligible = (await identity.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id) && a.Mode == "main" &&
                (a.Status == "approved" || !gate && a.Status == "pending"))
            .Select(a => a.Id).ToArrayAsync(ct)).ToHashSet();
        return ids.Select(id => new FcmPresenceView(1, id, eligible.Contains(id) ? tracker.Get(id) : "unavailable")).ToArray();
    }

    internal async Task PublishAsync(Guid user, CancellationToken ct)
    {
        var peers = await PeerIds(user, ct);
        if (peers.Length == 0) return;
        var eligible = await identity.Accounts.AsNoTracking().AnyAsync(a => a.Id == user && a.Mode == "main" &&
            (a.Status == "approved" || !policy.RequireApproval && a.Status == "pending"), ct);
        var state = eligible ? tracker.Get(user) : "unavailable";
        await realtime.SendAsync(peers, "PresenceChanged", new FcmPresenceView(1, user, state), ct);
    }

    private Task<Guid[]> PeerIds(Guid user, CancellationToken ct) =>
        social.Friendships.AsNoTracking().Where(f => (f.LeftId == user || f.RightId == user) &&
                !social.Blocks.Any(b => b.OwnerId == f.LeftId && b.BlockedId == f.RightId ||
                    b.OwnerId == f.RightId && b.BlockedId == f.LeftId))
            .Select(f => f.LeftId == user ? f.RightId : f.LeftId).OrderBy(id => id).Take(100).ToArrayAsync(ct);
}

internal sealed record FcmPresenceView(int Version, Guid UserId, string State)
{
    public bool IsOnline => State is "active" or "idle";
}

internal sealed class PresenceExpiry(IServiceScopeFactory scopeFactory, PresenceTracker tracker,
    ILogger<PresenceExpiry> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var (user, _) in tracker.Expire())
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<PresencePeers>().PublishAsync(user, stoppingToken);
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning("Could not publish a presence expiry ({ErrorType}).", error.GetType().Name);
                }
            }
        }
    }
}
