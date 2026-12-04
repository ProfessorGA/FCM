using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal sealed class PlannerReminders(IServiceScopeFactory scopes, ILogger<PlannerReminders> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await Deliver(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Planner reminders were deferred ({ErrorType}).", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static async Task Deliver(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<CommunityDbContext>();
        var now = SocialModule.Now;
        var due = db.Events.Where(plan => plan.ReminderAt <= now && plan.ReminderSentAt == null &&
            plan.StartsAt > now && plan.CancelledAt == null && CommunityModule.ApprovedPeople(db)
                .Any(person => person.Id == plan.OwnerId));
        if (!await due.AnyAsync(ct)) return;
        var gate = services.GetRequiredService<SocialWriteGate>();
        await gate.Semaphore.WaitAsync(ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(171396208, 3)", ct);
            var batch = await due.AsNoTracking().OrderBy(plan => plan.ReminderAt).ThenBy(plan => plan.Id).Take(20)
                .Select(plan => new { plan.Id, plan.OwnerId }).ToArrayAsync(ct);
            foreach (var plan in batch)
            {
                if (await due.Where(current => current.Id == plan.Id).ExecuteUpdateAsync(
                    update => update.SetProperty(current => current.ReminderSentAt, (DateTimeOffset?)now), ct) != 1)
                    continue;
                var attendees = await CommunityModule.Friends(db, plan.OwnerId)
                    .Where(person => db.Guests.Any(guest => guest.EventId == plan.Id && guest.UserId == person.Id &&
                        (guest.Status == "going" || guest.Status == "maybe")))
                    .Select(person => person.Id).ToArrayAsync(ct);
                await PlannerEndpoints.Notify(db, [plan.OwnerId, .. attendees], plan.Id, "planner-reminder", now, ct);
            }
            await transaction.CommitAsync(ct);
            if (batch.Length > 0) services.GetRequiredService<SocialDelivery>().Wake();
        }
        finally { gate.Semaphore.Release(); }
    }
}
