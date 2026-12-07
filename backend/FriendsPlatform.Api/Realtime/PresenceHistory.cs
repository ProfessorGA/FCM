using System.Threading.Channels;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace FriendsPlatform.Api.Realtime;

public sealed class PresenceHistory(IServiceScopeFactory scopes, ILogger<PresenceHistory> log) : BackgroundService
{
    private readonly Channel<Observation> pending = Channel.CreateBounded<Observation>(
        new BoundedChannelOptions(2048) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    internal void Observe(Guid owner, DateTimeOffset from, DateTimeOffset until, bool active)
    {
        if (until > from && until - from <= TimeSpan.FromSeconds(70))
            pending.Writer.TryWrite(new(owner, from, until, active));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var current = new List<Observation>();
            while (current.Count < 512 && pending.Reader.TryRead(out var observation))
                current.Add(observation);
            if (current.Count == 0) continue;
            try
            {
                await Persist(current, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Presence observations could not be persisted ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    private async Task Persist(IReadOnlyList<Observation> list, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var gate = services.GetRequiredService<SocialWriteGate>();
        var identity = services.GetRequiredService<IdentityDbContext>();
        var db = services.GetRequiredService<SocialDbContext>();
        var allowPending = services.GetRequiredService<FcmAccountPolicy>().AllowPendingAccess;
        var owners = list.Select(item => item.Owner).Distinct().ToArray();
        await gate.Semaphore.WaitAsync(ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await SocialModule.LockWritesAsync(db, ct);
            var current = await identity.ConsentRecords.AsNoTracking().Where(consent => owners.Contains(consent.AccountId) &&
                    consent.Version == IdentityActions.ConsentVersion &&
                    identity.Accounts.Any(account => account.Id == consent.AccountId && account.Mode == "main" &&
                        (account.Status == "approved" || allowPending && account.Status == "pending")))
                .GroupBy(consent => consent.AccountId)
                .Select(group => group.OrderByDescending(consent => consent.RecordedAt).ThenByDescending(consent => consent.Id).First())
                .ToArrayAsync(ct);
            var allowed = current.Where(consent => consent.PresenceAnalyticsAccepted).ToDictionary(consent => consent.AccountId);
            var days = list.Where(item => allowed.ContainsKey(item.Owner))
                .SelectMany(item => Split(item, allowed[item.Owner].RecordedAt))
                .GroupBy(item => (item.Owner, item.Day))
                .OrderBy(group => group.Key.Owner).ThenBy(group => group.Key.Day);
            foreach (var day in days)
            {
                var connected = day.Select(item => item.Range).ToArray();
                var active = day.Where(item => item.Active).Select(item => item.Range).ToArray();
                await Upsert(db, day.Key.Owner, day.Key.Day, connected, active, ct);
            }
            await tx.CommitAsync(ct);
        }
        finally { gate.Semaphore.Release(); }
    }

    internal static Task Upsert(SocialDbContext db, Guid owner, DateOnly day, NpgsqlRange<DateTime>[] connected,
        NpgsqlRange<DateTime>[] active, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO social.presence_days ("UserId", "Day", "Connected", "Active")
            VALUES ({owner}, {day}, {Multirange(connected)}, {Multirange(active)})
            ON CONFLICT ("UserId", "Day") DO UPDATE
                SET "Connected" = presence_days."Connected" + EXCLUDED."Connected",
                    "Active" = presence_days."Active" + EXCLUDED."Active"
            """, ct);

    private static NpgsqlParameter Multirange(NpgsqlRange<DateTime>[] values) =>
        new() { Value = values, NpgsqlDbType = NpgsqlDbType.TimestampTzMultirange };

    private static IEnumerable<DayRange> Split(Observation item, DateTimeOffset consented)
    {
        var start = (item.From > consented ? item.From : consented).UtcDateTime;
        var end = item.Until.UtcDateTime;
        while (start < end)
        {
            var nextDay = start.Date.AddDays(1);
            var limit = end < nextDay ? end : nextDay;
            yield return new(item.Owner, DateOnly.FromDateTime(start), new(start, true, limit, false), item.Active);
            start = limit;
        }
    }

    private sealed record Observation(Guid Owner, DateTimeOffset From, DateTimeOffset Until, bool Active);
    private sealed record DayRange(Guid Owner, DateOnly Day, NpgsqlRange<DateTime> Range, bool Active);
}
