using System.Security.Claims;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal static class PlannerEndpoints
{
    private const int PageSize = 20;
    private static readonly string[] Categories = ["lunch", "trip", "movie", "birthday", "gaming", "other"];

    internal static void Map(RouteGroupBuilder endpoints)
    {
        endpoints.MapGet("/events", List);
        endpoints.MapGet("/events/{id:guid}", Details);
        endpoints.MapGet("/invitees", Invitees);
        var write = endpoints.MapGroup("").RequireRateLimiting("social-write");
        write.MapPost("/events", Create);
        write.MapPut("/events/{id:guid}/rsvp", Respond);
        write.MapPost("/events/{id:guid}/cancel", Cancel);
        write.MapPut("/events/{id:guid}/date-vote", VoteForDate);
        write.MapPost("/events/{id:guid}/choose-date", ChooseDate);
    }

    private static IQueryable<PlannerEvent> Visible(CommunityDbContext db, Guid viewer)
    {
        var friends = CommunityModule.Friends(db, viewer).Select(person => person.Id);
        return db.Events.Where(plan => plan.OwnerId == viewer || friends.Contains(plan.OwnerId) &&
            db.Guests.Any(guest => guest.EventId == plan.Id && guest.UserId == viewer));
    }

    internal static Task<bool> CanReceivePush(CommunityDbContext db, Guid viewer, Guid id, bool reminder,
        DateTimeOffset now, CancellationToken ct) => Visible(db, viewer)
        .AnyAsync(plan => plan.Id == id && plan.CancelledAt == null && plan.StartsAt > now &&
            (!reminder || plan.OwnerId == viewer || db.Guests.Any(guest => guest.EventId == id && guest.UserId == viewer &&
                (guest.Status == "going" || guest.Status == "maybe"))), ct);

    private static Task<PersonDto[]> People(CommunityDbContext db, Guid viewer, CancellationToken ct) =>
        CommunityModule.Friends(db, viewer).OrderBy(person => person.DisplayName).ThenBy(person => person.Id)
            .Take(100).Select(person => new PersonDto(person.Id, person.Username, person.DisplayName)).ToArrayAsync(ct);

    private static async Task<IResult> Invitees(ClaimsPrincipal actor, CommunityDbContext db, CancellationToken ct) =>
        Results.Ok(await People(db, actor.Identity(), ct));

    private static async Task<IResult> List(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        string? before, bool? past, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var now = SocialModule.Now;
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid planner cursor.");
        var entries = Visible(db, viewer).AsNoTracking();
        entries = past == true ? entries.Where(plan => plan.StartsAt < now || plan.CancelledAt != null)
            : entries.Where(plan => plan.StartsAt >= now && plan.CancelledAt == null);
        if (!string.IsNullOrEmpty(before))
            entries = past == true
                ? entries.Where(plan => plan.StartsAt < timestamp || plan.StartsAt == timestamp && plan.Id.CompareTo(id) < 0)
                : entries.Where(plan => plan.StartsAt > timestamp || plan.StartsAt == timestamp && plan.Id.CompareTo(id) > 0);
        var order = past == true ? entries.OrderByDescending(plan => plan.StartsAt).ThenByDescending(plan => plan.Id)
            : entries.OrderBy(plan => plan.StartsAt).ThenBy(plan => plan.Id);
        var rows = await Views(db, order.Take(PageSize + 1), viewer).ToArrayAsync(ct);
        var page = (past == true
            ? rows.OrderByDescending(row => row.Plan.StartsAt).ThenByDescending(row => row.Plan.Id)
            : rows.OrderBy(row => row.Plan.StartsAt).ThenBy(row => row.Plan.Id)).Take(PageSize).ToArray();
        return Results.Ok(new
        {
            Items = page.Select(row => View(row, protection, viewer)),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(page[^1].Plan.StartsAt, page[^1].Plan.Id) : null
        });
    }

    private static async Task<IResult> Details(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        Guid id, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var row = await Views(db, Visible(db, viewer).AsNoTracking().Where(plan => plan.Id == id), viewer).SingleOrDefaultAsync(ct);
        if (row is null) return Results.NotFound();
        var attendees = Array.Empty<AttendeeView>();
        if (row.Plan.OwnerId == viewer)
        {
            attendees = await (from guest in db.Guests.AsNoTracking()
                join person in CommunityModule.Friends(db, viewer) on guest.UserId equals person.Id
                where guest.EventId == id
                orderby person.DisplayName, person.Id
                select new AttendeeView(new PersonDto(person.Id, person.Username, person.DisplayName),
                    guest.Status, guest.RespondedAt)).ToArrayAsync(ct);
        }
        var now = SocialModule.Now;
        var eligible = CommunityModule.Friends(db, row.Plan.OwnerId).Where(person =>
            CommunityModule.UnblockedPeople(db, viewer).Any(visible => visible.Id == person.Id));
        var votes = row.Plan.ProposedDates.Length == 0 ? [] :
            await db.PlannerDateVotes.AsNoTracking().Where(vote => vote.EventId == id &&
                eligible.Any(person => person.Id == vote.UserId))
                .GroupBy(vote => vote.Date)
                .Select(group => new DateTally(group.Key, group.Count(), group.Any(vote => vote.UserId == viewer)))
                .ToArrayAsync(ct);
        var dateOptions = row.Plan.ProposedDates.Select(date => new
        {
            Date = date, IsFuture = date > now,
            Votes = votes.FirstOrDefault(tally => tally.Date == date)?.Votes ?? 0,
            Selected = votes.Any(tally => tally.Date == date && tally.Selected)
        });
        return Results.Ok(new { Event = View(row, protection, viewer), Attendees = attendees, DateOptions = dateOptions });
    }

    private static async Task<IResult> Create(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        EventInput input, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var title = input.Title?.Trim() ?? "";
        var details = input.Details?.Trim() ?? "";
        if (title.Length is < 3 or > 100 || details.Length > 2_000 ||
            input.Category is not { } category || !Categories.Contains(category) || input.OperationId == Guid.Empty)
            return SocialModule.Invalid("Enter a title of 3–100 characters, a category, and details of up to 2,000 characters.");
        if (input.Guests is { Length: > 20 })
            return SocialModule.Invalid("Invite up to twenty friends to a plan.");
        if (input.ReminderMinutes is not (null or 15 or 30 or 60 or 1440))
            return SocialModule.Invalid("Choose a supported reminder time.");
        var guests = (input.Guests ?? []).Distinct().ToArray();
        if (guests.Contains(viewer)) return SocialModule.Invalid("You already own the event.");

        var startsAt = DateTimeOffset.FromUnixTimeMilliseconds(input.StartsAt.ToUnixTimeMilliseconds());
        if (input.OtherDates is { Length: > 4 }) return SocialModule.Invalid("Use up to five dates for a date poll.");
        var proposed = input.OtherDates is { Length: > 0 } ? input.OtherDates.Append(startsAt)
            .Select(date => DateTimeOffset.FromUnixTimeMilliseconds(date.ToUnixTimeMilliseconds())).Order().ToArray() : [];
        if (proposed.Distinct().Count() != proposed.Length)
            return SocialModule.Invalid("Choose distinct dates for the poll.");
        var existing = await db.Events.SingleOrDefaultAsync(plan => plan.OwnerId == viewer && plan.OperationId == input.OperationId, ct);
        if (existing is not null)
        {
            var invited = (await db.Guests.Where(guest => guest.EventId == existing.Id)
                .Select(guest => guest.UserId).ToArrayAsync(ct)).ToHashSet();
            return (existing.InitialStartsAt ?? existing.StartsAt) == startsAt && existing.ProposedDates.SequenceEqual(proposed) &&
                existing.Category == category && existing.ReminderMinutes == input.ReminderMinutes &&
                protection.Decrypt(existing.Title, existing.Id) == title && protection.Decrypt(existing.Details, existing.Id) == details &&
                invited.SetEquals(guests)
                ? Results.Ok(new { existing.Id })
                : SocialModule.Conflict("This request ID was used for a different plan.");
        }

        var now = SocialModule.Now;
        if (startsAt <= now || startsAt > now.AddYears(1) || proposed.Any(date => date <= now || date > now.AddYears(1)))
            return SocialModule.Invalid("Choose a future start time within the next year.");
        if (await CommunityModule.Friends(db, viewer).CountAsync(person => guests.Contains(person.Id), ct) != guests.Length)
            return Results.Problem("Some invitees are unavailable. Refresh your friends and try again.", statusCode: 409);
        if (await db.Events.CountAsync(plan => plan.OwnerId == viewer && plan.CreatedAt >= now.AddDays(-1), ct) >= 10)
            return Results.Problem("You can create ten plans per day.", statusCode: 429);
        var plan = new PlannerEvent
        {
            OwnerId = viewer, OperationId = input.OperationId, StartsAt = proposed.Length == 0 ? startsAt : proposed[^1],
            InitialStartsAt = proposed.Length == 0 ? null : startsAt, ProposedDates = proposed, CreatedAt = now, Category = category,
            ReminderMinutes = input.ReminderMinutes
        };
        if (proposed.Length == 0) plan.ReminderAt = ReminderAt(plan, now);
        plan.Title = protection.Encrypt(title, plan.Id);
        plan.Details = protection.Encrypt(details, plan.Id);
        db.Events.Add(plan);
        db.Guests.AddRange(guests.Select(userId => new PlannerGuest { EventId = plan.Id, UserId = userId }));
        if (guests.Length > 0)
            await Notify(db, guests, plan.Id, "planner-invitation", now, ct);
        return Results.Created($"/api/v1/planner/events/{plan.Id:D}", new { plan.Id });
    }

    private static async Task<IResult> Respond(ClaimsPrincipal actor, CommunityDbContext db, Guid id, RsvpInput input,
        CancellationToken ct)
    {
        if (input.Status is not ("going" or "maybe" or "declined"))
            return SocialModule.Invalid("Choose Going, Maybe, or Decline.");
        var viewer = actor.Identity();
        var plan = await Visible(db, viewer).AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == id && entry.OwnerId != viewer, ct);
        if (plan is null) return Results.NotFound();
        var guest = await db.Guests.FindAsync([id, viewer], ct);
        if (guest is null) return Results.NotFound();
        if (guest.Status == input.Status) return Results.NoContent();
        var now = SocialModule.Now;
        if (plan.CancelledAt is not null || plan.StartsAt <= now)
            return SocialModule.Conflict("Responses are closed for this plan.");
        if (plan.ProposedDates.Length > 0 && plan.DateDecidedAt is null)
            return SocialModule.Conflict("The organizer must confirm a date before RSVP.");
        guest.Status = input.Status;
        guest.RespondedAt = now;
        await Notify(db, [plan.OwnerId], id, "planner-rsvp", now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> VoteForDate(ClaimsPrincipal actor, CommunityDbContext db, Guid id, DateInput input,
        CancellationToken ct)
    {
        var viewer = actor.Identity();
        var plan = await Visible(db, viewer).AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == id && entry.OwnerId != viewer, ct);
        if (plan is null) return Results.NotFound();
        var now = SocialModule.Now;
        if (plan.CancelledAt != null || plan.DateDecidedAt != null || !plan.ProposedDates.Any(date => date > now))
            return SocialModule.Conflict("This date poll has closed.");
        if (input.Date is { } selection && (selection <= now || !plan.ProposedDates.Contains(selection)))
            return SocialModule.Invalid("Choose one of the future dates.");
        var vote = await db.PlannerDateVotes.FindAsync([id, viewer], ct);
        if (input.Date is DateTimeOffset date)
        {
            if (vote is null) db.PlannerDateVotes.Add(new PlannerDateVote { EventId = id, UserId = viewer, Date = date.ToUniversalTime() });
            else vote.Date = date.ToUniversalTime();
        }
        else if (vote is not null) db.PlannerDateVotes.Remove(vote);
        return Results.NoContent();
    }

    private static async Task<IResult> ChooseDate(ClaimsPrincipal actor, CommunityDbContext db, Guid id, DateInput input,
        CancellationToken ct)
    {
        var owner = actor.Identity();
        var plan = await db.Events.SingleOrDefaultAsync(entry => entry.Id == id && entry.OwnerId == owner, ct);
        if (plan is null || plan.ProposedDates.Length == 0) return Results.NotFound();
        if (plan.DateDecidedAt != null && plan.StartsAt == input.Date && plan.CancelledAt == null) return Results.NoContent();
        if (plan.DateDecidedAt != null || plan.CancelledAt != null) return SocialModule.Conflict("This date poll has closed.");
        var now = SocialModule.Now;
        if (input.Date is not DateTimeOffset date || date <= now || !plan.ProposedDates.Contains(date))
            return SocialModule.Invalid("Choose one of the future dates.");
        plan.StartsAt = date.ToUniversalTime();
        plan.DateDecidedAt = now;
        plan.ReminderAt = ReminderAt(plan, now);
        var recipients = await CommunityModule.Friends(db, owner)
            .Where(person => db.Guests.Any(guest => guest.EventId == id && guest.UserId == person.Id))
            .Select(person => person.Id).ToArrayAsync(ct);
        if (recipients.Length > 0) await Notify(db, recipients, id, "planner-date-confirmed", now, ct);
        return Results.NoContent();
    }

    private static DateTimeOffset? ReminderAt(PlannerEvent plan, DateTimeOffset now)
    {
        if (plan.ReminderMinutes is not int lead) return null;
        var reminder = plan.StartsAt.AddMinutes(-lead);
        return reminder < now ? now : reminder;
    }

    private static async Task<IResult> Cancel(ClaimsPrincipal actor, CommunityDbContext db, Guid id, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var plan = await db.Events.SingleOrDefaultAsync(entry => entry.Id == id && entry.OwnerId == viewer, ct);
        if (plan is null) return Results.NotFound();
        if (plan.CancelledAt is not null) return Results.NoContent();
        var now = SocialModule.Now;
        if (plan.StartsAt <= now) return SocialModule.Conflict("This plan already started.");
        plan.CancelledAt = now;
        var recipients = await CommunityModule.Friends(db, viewer)
            .Where(person => db.Guests.Any(guest => guest.EventId == id && guest.UserId == person.Id))
            .Select(person => person.Id).ToArrayAsync(ct);
        if (recipients.Length > 0)
            await Notify(db, recipients, id, "planner-cancelled", now, ct);
        return Results.NoContent();
    }

    private static IQueryable<EventRow> Views(CommunityDbContext db, IQueryable<PlannerEvent> entries, Guid viewer)
    {
        var people = CommunityModule.UnblockedPeople(db, viewer);
        return from plan in entries
            join person in people on plan.OwnerId equals person.Id
            select new EventRow(plan, new PersonDto(person.Id, person.Username, person.DisplayName),
                db.Guests.Where(guest => guest.EventId == plan.Id && guest.UserId == viewer)
                    .Select(guest => guest.Status).FirstOrDefault());
    }

    private static object View(EventRow row, SocialProtection protection, Guid viewer) => new
    {
        row.Plan.Id, row.Owner, row.Plan.Category, row.Plan.StartsAt, row.Plan.CancelledAt, row.Rsvp, row.Plan.ReminderMinutes,
        AwaitingDate = row.Plan.ProposedDates.Length > 0 && row.Plan.DateDecidedAt is null,
        Own = row.Plan.OwnerId == viewer, Title = protection.Decrypt(row.Plan.Title, row.Plan.Id),
        Details = protection.Decrypt(row.Plan.Details, row.Plan.Id)
    };

    internal static Task Notify(CommunityDbContext db, Guid[] recipients, Guid id, string kind,
        DateTimeOffset now, CancellationToken ct) => CommunityModule.CommitSocialRecords(db, async social =>
        {
            var unique = recipients.Distinct().ToArray();
            foreach (var recipient in unique)
            {
                social.Notifications.Add(new InboxNotification
                {
                    UserId = recipient, Kind = kind, ReferenceId = id, CreatedAt = now
                });
                social.Enqueue(recipient, "NotificationCreated", now);
            }
            if (kind is "planner-invitation" or "planner-date-confirmed" or "planner-reminder")
            {
                var optedIn = await social.PushPreferences.Where(preference => preference.Planner && unique.Contains(preference.UserId))
                    .Select(preference => preference.UserId).ToArrayAsync(ct);
                foreach (var recipient in optedIn)
                    social.PushQueue.Add(new PushJob
                    {
                        UserId = recipient, Category = kind == "planner-reminder" ? "plan-remind" : "planner",
                        PlannerEventId = id, CreatedAt = now, NextAttemptAt = now
                    });
            }
        }, ct);

    private sealed record EventInput(string? Title, string? Details, string? Category, DateTimeOffset StartsAt, Guid[]? Guests,
        Guid OperationId, DateTimeOffset[]? OtherDates = null, int? ReminderMinutes = null);
    private sealed record RsvpInput(string? Status);
    private sealed record DateInput(DateTimeOffset? Date);
    private sealed record DateTally(DateTimeOffset Date, int Votes, bool Selected);
    private sealed record EventRow(PlannerEvent Plan, PersonDto Owner, string? Rsvp);
    private sealed record AttendeeView(PersonDto Person, string Status, DateTimeOffset? RespondedAt);
}
