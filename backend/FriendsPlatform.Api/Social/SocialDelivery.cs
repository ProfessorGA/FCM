using System.Threading.Channels;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal sealed class SocialDelivery(
    IServiceScopeFactory scopes, RealtimeAudience realtime, PushDelivery push, SocialProtection protection, OperationalMetrics metrics, ILogger<SocialDelivery> log) : BackgroundService
{
    private readonly Channel<bool> wakeups = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    internal void Wake() => wakeups.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Wake();
        DateTimeOffset? due = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (due is null)
                    await wakeups.Reader.ReadAsync(stoppingToken);
                else
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    var delay = due.Value - SocialModule.Now;
                    wait.CancelAfter(delay <= TimeSpan.Zero ? TimeSpan.FromSeconds(2) : delay);
                    try { await wakeups.Reader.ReadAsync(wait.Token); }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
                }
                await DispatchAsync(stoppingToken);
                due = await NextAttemptAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                due = null;
                log.LogWarning("Social delivery was deferred ({ErrorType}).", ex.GetType().Name);
            }
        }
    }

    internal async Task DispatchAsync(CancellationToken ct)
    {
        const int batch = 100;
        for (var pass = 0; pass < 10; pass++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SocialDbContext>();
            var now = SocialModule.Now;
            var items = await db.DeliveryEvents.Where(e => e.DeliveredAt == null && e.NextAttemptAt <= now && e.Attempts < 8)
                .OrderBy(e => e.Sequence).Take(batch).ToArrayAsync(ct);
            foreach (var item in items)
            {
                try
                {
                    // Authenticated HTTP supplies bodies. The realtime audience checks the live session and membership.
                    object payload = item.Kind switch
                    {
                        "GameInvitationReceived" => new { Version = 1, Id = item.ReferenceId, item.Sequence },
                        "MessageCreated" => new { Version = 1, item.Sequence, item.ConversationId, MessageId = item.ReferenceId },
                        _ => new { Version = 1, item.Sequence, item.ConversationId }
                    };
                    await realtime.SendAsync([item.UserId], item.Kind, payload, ct,
                        conversationId: item.ConversationId);
                    item.DeliveredAt = now;
                    metrics.RecordDelivery("realtime-dispatch", item.CreatedAt, true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    metrics.RecordDelivery("realtime-dispatch", item.CreatedAt, false);
                    item.Attempts++;
                    item.NextAttemptAt = now.AddSeconds(Math.Min(600, Math.Pow(2, item.Attempts)));
                    log.LogWarning("Realtime invalidation {Sequence} was deferred ({ErrorType}).",
                        item.Sequence, ex.GetType().Name);
                }
            }
            await db.SaveChangesAsync(ct);
            await push.DispatchAsync(db, scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
                scope.ServiceProvider.GetRequiredService<CommunityDbContext>(), scope.ServiceProvider.GetRequiredService<GamesDbContext>(), protection, ct);
            if (items.Length < batch)
                return;
        }
    }

    private async Task<DateTimeOffset?> NextAttemptAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SocialDbContext>();
        var nextEvent = await db.DeliveryEvents.Where(e => e.DeliveredAt == null && e.Attempts < 8)
            .MinAsync(e => (DateTimeOffset?)e.NextAttemptAt, ct);
        if (push.PublicKey is null)
            return nextEvent;
        var minimum = SocialModule.Now.AddHours(-24);
        var nextPush = await db.PushQueue.Where(p => p.SentAt == null && p.Attempts < 6 && p.CreatedAt > minimum)
            .MinAsync(p => (DateTimeOffset?)p.NextAttemptAt, ct);
        return nextEvent == null || nextPush < nextEvent ? nextPush : nextEvent;
    }
}
