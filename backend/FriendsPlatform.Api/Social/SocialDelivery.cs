using System.Threading.Channels;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal sealed class SocialDelivery(
    IServiceScopeFactory scopes, IHubContext<RealtimeHub> hub, PushDelivery push, SocialProtection protection, ILogger<SocialDelivery> log) : BackgroundService
{
    private readonly Channel<bool> wakeups = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    internal void Wake() => wakeups.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Wake();
        await foreach (var _ in wakeups.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await DispatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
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
                    var stillAuthorized = item.ConversationId is not Guid conversation ||
                        await db.ActiveMembers(conversation).AnyAsync(m => m.UserId == item.UserId, ct);
                    if (stillAuthorized)
                    {
                        // Signal only an invalidation. Authenticated HTTP supplies bodies and checks current membership.
                        await hub.Clients.User(item.UserId.ToString("D")).SendAsync(item.Kind,
                            new { Version = 1, item.Sequence, item.ConversationId }, ct);
                    }
                    item.DeliveredAt = now;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    item.Attempts++;
                    item.NextAttemptAt = now.AddSeconds(Math.Min(600, Math.Pow(2, item.Attempts)));
                    log.LogWarning("Realtime invalidation {Sequence} was deferred ({ErrorType}).",
                        item.Sequence, ex.GetType().Name);
                }
            }
            await db.SaveChangesAsync(ct);
            await push.DispatchAsync(db, protection, ct);
            if (items.Length < batch)
                return;
        }
    }
}
