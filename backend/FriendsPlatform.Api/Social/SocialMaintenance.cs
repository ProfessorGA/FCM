using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class SocialMaintenance
{
    internal static async Task Run(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<SocialDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SocialModule.LockWritesAsync(db, ct);
        var now = SocialModule.Now;
        await ChatMediaEndpoints.Cleanup(db, now, ct);
        var expired = await db.Messages.Where(m => m.ExpiresAt <= now && m.DeletedAt == null)
            .OrderBy(m => m.ExpiresAt).Select(m => m.Id).Take(1000).ToArrayAsync(ct);
        await db.MessageEdits.Where(e => expired.Contains(e.MessageId)).ExecuteDeleteAsync(ct);
        await db.Reactions.Where(r => expired.Contains(r.MessageId)).ExecuteDeleteAsync(ct);
        await db.Messages.Where(m => expired.Contains(m.Id))
            .ExecuteUpdateAsync(update => update.SetProperty(m => m.Body, Array.Empty<byte>())
                .SetProperty(m => m.DeletedAt, m => m.ExpiresAt), ct);
        var cutoff = now.AddDays(-30);
        var old = await db.Activity.Where(a => a.CreatedAt < cutoff)
            .OrderBy(a => a.CreatedAt).Take(1000).ToArrayAsync(ct);
        foreach (var month in old.GroupBy(a => new { Month = new DateOnly(a.CreatedAt.Year, a.CreatedAt.Month, 1), a.Kind }))
        {
            var aggregate = await db.Aggregates.FindAsync([month.Key.Month, month.Key.Kind], ct);
            if (aggregate == null)
            {
                aggregate = new ActivityAggregate { Month = month.Key.Month, Kind = month.Key.Kind };
                db.Aggregates.Add(aggregate);
            }
            aggregate.EventCount += month.LongCount();
        }
        db.Activity.RemoveRange(old);
        var expiredGuests = db.Guests.Where(g => g.ExpiresAt < now).OrderBy(g => g.ExpiresAt).Take(1000);
        await expiredGuests.ExecuteDeleteAsync(ct);
        var staleEvents = db.DeliveryEvents.Where(e => e.CreatedAt < cutoff).OrderBy(e => e.Sequence).Take(1000);
        await staleEvents.ExecuteDeleteAsync(ct);
        var staleNotifications = db.Notifications.Where(e => e.ReadAt < cutoff).OrderBy(n => n.CreatedAt).Take(1000);
        await staleNotifications.ExecuteDeleteAsync(ct);
        var staleInvites = db.GroupInvitations.Where(i => i.ExpiresAt < now).OrderBy(i => i.ExpiresAt).Take(1000);
        await staleInvites.ExecuteDeleteAsync(ct);
        var stalePush = db.PushQueue.Where(p => p.CreatedAt < now.AddDays(-1)).OrderBy(p => p.CreatedAt).Take(1000);
        await stalePush.ExecuteDeleteAsync(ct);
        db.MaintenanceRuns.Add(new MaintenanceRun { CreatedAt = now, RemovedActivity = old.Length, ClearedMessages = expired.Length });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var identity = services.GetRequiredService<IdentityDbContext>();
        await identity.Sessions
            .Where(s => s.SignInLocationCiphertext != null && s.CreatedAt <= now - SignInLocation.Retention)
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.SignInLocationCiphertext, (string?)null), ct);
        await identity.RefreshTokens.Where(t => t.ExpiresAt <= now.AddDays(-7)).ExecuteDeleteAsync(ct);
        await services.GetRequiredService<SocialDelivery>().DispatchAsync(ct);
        Console.WriteLine($"Social maintenance cleared {expired.Length} expired bodies and aggregated {old.Length} activities.");
    }
}
