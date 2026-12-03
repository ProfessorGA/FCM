using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class SupportEndpoints
{
    private const int PageSize = 30;
    private const int MessageLimit = 200;
    private const string Open = "open";
    private const string Waiting = "waiting-for-user";
    private const string Resolved = "resolved";
    private static readonly string[] Categories = ["bug", "feature", "account", "technical", "report", "coins", "general"];
    private static readonly string[] Priorities = ["normal", "high", "urgent"];

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var owner = endpoints.MapGroup("/api/v1/support/tickets").WithTags("Support tickets")
            .RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "main", "limited"))
            .RequireRateLimiting("social-write")
            .AddEndpointFilter<SocialWrite>();
        owner.MapGet("", OwnTickets);
        owner.MapPost("", Create);
        owner.MapGet("/{id:guid}", OwnThread);
        owner.MapPost("/{id:guid}/messages", OwnerReply);
        owner.MapPost("/{id:guid}/mark-read", MarkRead);
        owner.MapPost("/{id:guid}/reopen", Reopen);
        owner.MapPost("/{id:guid}/feedback", Feedback);

        var admin = endpoints.MapGroup("/api/v1/admin/tickets").WithTags("Support administration")
            .RequireAuthorization(FcmIdentityPolicies.Admin);
        admin.MapGet("", Queue);
        admin.MapGet("/metrics", Metrics);

        var staff = endpoints.MapGroup("/api/v1/super-admin/tickets").WithTags("Elevated support")
            .RequireAuthorization(FcmIdentityPolicies.Super)
            .RequireRateLimiting("social-write")
            .AddEndpointFilter<SocialWrite>();
        staff.MapPost("/{id:guid}/read", StaffThread);
        staff.MapPost("/{id:guid}/messages", StaffReply);
        staff.MapPost("/{id:guid}/resolve", Resolve);
    }

    private static Task<IResult> OwnTickets(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        string? before, CancellationToken ct) => TicketPage(
        db.SupportTickets.AsNoTracking().Where(ticket => ticket.OwnerId == actor.Identity()),
        protection, before, true, ct);

    private static Task<IResult> Queue(SocialDbContext db, SocialProtection protection,
        string? before, string? status, string? category, string? priority, CancellationToken ct)
    {
        if (status is not (null or Open or Waiting or Resolved) ||
            category is not null && !Categories.Contains(category) ||
            priority is not null && !Priorities.Contains(priority))
            return Task.FromResult(SocialModule.Invalid("Choose valid support filters."));

        var query = db.SupportTickets.AsNoTracking();
        if (status is not null) query = query.Where(ticket => ticket.Status == status);
        if (category is not null) query = query.Where(ticket => ticket.Category == category);
        if (priority is not null) query = query.Where(ticket => ticket.Priority == priority);
        return TicketPage(query, protection, before, false, ct);
    }

    private static async Task<IResult> TicketPage(IQueryable<SupportTicket> query, SocialProtection protection,
        string? before, bool owned, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid support ticket cursor.");
        if (!string.IsNullOrEmpty(before))
            query = query.Where(ticket => ticket.UpdatedAt < timestamp ||
                ticket.UpdatedAt == timestamp && ticket.Id.CompareTo(id) < 0);

        var rows = await query.OrderByDescending(ticket => ticket.UpdatedAt).ThenByDescending(ticket => ticket.Id)
            .Take(PageSize + 1).ToArrayAsync(ct);
        var page = rows.Take(PageSize).ToArray();
        return Results.Ok(new
        {
            Items = page.Select(ticket => Summary(ticket, protection, owned)),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(page[^1].UpdatedAt, page[^1].Id) : null
        });
    }

    private static async Task<IResult> Metrics(SocialDbContext db, CancellationToken ct)
    {
        var since = SocialModule.Now.AddDays(-30);
        var recent = db.SupportTickets.AsNoTracking().Where(ticket => ticket.CreatedAt >= since);
        var counts = await recent.GroupBy(ticket => ticket.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() }).ToArrayAsync(ct);
        var meanResponseMinutes = await recent.Where(ticket => ticket.FirstResponseAt != null)
            .AverageAsync(ticket => (double?)(ticket.FirstResponseAt!.Value - ticket.CreatedAt).TotalMinutes, ct);
        var meanRating = await recent.Where(ticket => ticket.FeedbackRating != null)
            .AverageAsync(ticket => (double?)ticket.FeedbackRating, ct);
        return Results.Ok(new { Since = since, Counts = counts, MeanResponseMinutes = meanResponseMinutes, MeanRating = meanRating });
    }

    private static async Task<IResult> Create(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        TicketInput input, CancellationToken ct)
    {
        var subject = input.Subject?.Trim() ?? "";
        var body = input.Body?.Trim() ?? "";
        if (subject.Length is < 3 or > 100 || !ValidBody(body) ||
            input.Category is not { } category || !Categories.Contains(category) ||
            input.Priority is not { } priority || !Priorities.Contains(priority) || input.ClientOperationId == Guid.Empty)
            return SocialModule.Invalid("Choose a category and priority and enter a 3–100 character subject and a 1–4,000 character message.");

        var ownerId = actor.Identity();
        var existing = await db.SupportTickets.SingleOrDefaultAsync(ticket =>
            ticket.OwnerId == ownerId && ticket.ClientOperationId == input.ClientOperationId, ct);
        if (existing is not null)
        {
            var first = await db.SupportMessages.SingleAsync(message => message.TicketId == existing.Id &&
                message.AuthorId == ownerId && message.ClientOperationId == input.ClientOperationId, ct);
            return existing.Category == input.Category && existing.Priority == input.Priority &&
                protection.Decrypt(existing.Subject, existing.Id) == subject && protection.Decrypt(first.Body, first.Id) == body
                ? Results.Ok(Summary(existing, protection, true))
                : SocialModule.Conflict("This request ID was used for a different ticket.");
        }

        var now = SocialModule.Now;
        var cutoff = now.AddDays(-1);
        if (await db.SupportTickets.CountAsync(ticket => ticket.OwnerId == ownerId && ticket.CreatedAt >= cutoff, ct) >= 5)
            return Results.Problem("You can open five support tickets per day. You can still reply to an existing ticket.", statusCode: 429);
        var ticket = new SupportTicket
        {
            OwnerId = ownerId, ClientOperationId = input.ClientOperationId, Category = category,
            Priority = priority, CreatedAt = now, UpdatedAt = now
        };
        ticket.Subject = protection.Encrypt(subject, ticket.Id);
        db.SupportTickets.Add(ticket);
        AddMessage(db, protection, ticket, ownerId, input.ClientOperationId, body, false, now);
        return Results.Created($"/api/v1/support/tickets/{ticket.Id:D}", Summary(ticket, protection, true));
    }

    private static Task<IResult> OwnThread(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, string? before, CancellationToken ct) => Thread(actor, db, protection, id, before, false, ct);

    private static Task<IResult> StaffThread(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, ReadInput input, CancellationToken ct) => Thread(actor, db, protection, id, input.Before, true, ct);

    private static async Task<IResult> Thread(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, string? before, bool staff, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var messageId))
            return SocialModule.Invalid("Invalid support message cursor.");
        var ticket = await Find(db, actor, id, staff, ct);
        if (ticket is null) return Results.NotFound();

        var query = db.SupportMessages.AsNoTracking().Where(message => message.TicketId == id);
        if (!string.IsNullOrEmpty(before))
            query = query.Where(message => message.CreatedAt < timestamp ||
                message.CreatedAt == timestamp && message.Id.CompareTo(messageId) < 0);
        var rows = await query.OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id)
            .Take(PageSize + 1).ToArrayAsync(ct);
        var page = rows.Take(PageSize).ToArray();
        if (staff)
            await OperationsEndpoints.Record(db, protection, actor, "support.thread-read", id, "", SocialModule.Now, ct);
        return Results.Ok(new
        {
            Ticket = Summary(ticket, protection, true),
            OwnerId = staff ? ticket.OwnerId : (Guid?)null,
            Messages = page.Select(message => ViewMessage(message, protection)),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(page[^1].CreatedAt, page[^1].Id) : null,
            Feedback = ticket.FeedbackRating is int rating ? new
            {
                Rating = rating,
                Comment = ticket.FeedbackComment is { } comment ? protection.Decrypt(comment, ticket.Id) : null,
                CreatedAt = ticket.FeedbackAt
            } : null
        });
    }

    private static Task<IResult> OwnerReply(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, ReplyInput input, CancellationToken ct) => Reply(actor, db, protection, id, input, false, ct);

    private static Task<IResult> StaffReply(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, ReplyInput input, CancellationToken ct) => Reply(actor, db, protection, id, input, true, ct);

    private static async Task<IResult> Reply(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, ReplyInput input, bool staff, CancellationToken ct)
    {
        var body = input.Body?.Trim() ?? "";
        if (!ValidBody(body) || input.ClientOperationId == Guid.Empty)
            return SocialModule.Invalid("Write a message of 1–4,000 characters.");
        var ticket = await Find(db, actor, id, staff, ct);
        if (ticket is null) return Results.NotFound();

        var authorId = actor.Identity();
        var existing = await db.SupportMessages.SingleOrDefaultAsync(message => message.TicketId == id &&
            message.AuthorId == authorId && message.ClientOperationId == input.ClientOperationId, ct);
        if (existing is not null)
            return protection.Decrypt(existing.Body, existing.Id) == body
                ? Results.Ok(ViewMessage(existing, protection))
                : SocialModule.Conflict("This request ID was used for a different message.");
        if (ticket.Status == Resolved)
            return SocialModule.Conflict("Reopen the ticket before replying.");
        if (await db.SupportMessages.CountAsync(message => message.TicketId == id, ct) >= MessageLimit)
            return SocialModule.Conflict("This ticket has reached its message limit. Open a follow-up ticket.");

        var now = SocialModule.Now;
        var reply = AddMessage(db, protection, ticket, authorId, input.ClientOperationId, body, staff, now);
        Update(ticket, staff ? Waiting : Open, now);
        if (staff)
        {
            ticket.FirstResponseAt ??= now;
            await OperationsEndpoints.Record(db, protection, actor, "support.replied", id, "", now, ct);
            Notify(db, ticket, "support-reply", now);
        }

        return Results.Created($"/api/v1/support/tickets/{ticket.Id:D}", ViewMessage(reply, protection));
    }

    private static async Task<IResult> Resolve(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, ResolveInput input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim() ?? "";
        if (reason.Length is < 5 or > 400 || input.Version == Guid.Empty)
            return SocialModule.Invalid("Enter a resolution reason of 5–400 characters.");
        var ticket = await Find(db, actor, id, true, ct);
        if (ticket is null) return Results.NotFound();
        if (ticket.Status == Resolved) return Results.NoContent();
        if (ticket.Version != input.Version)
            return SocialModule.Conflict("This ticket changed. Refresh it before resolving.");
        var now = SocialModule.Now;
        Update(ticket, Resolved, now);
        ticket.ResolvedAt = now;
        await OperationsEndpoints.Record(db, protection, actor, "support.resolved", id, reason, now, ct);
        Notify(db, ticket, "support-resolved", now);
        return Results.NoContent();
    }

    private static async Task<IResult> Reopen(ClaimsPrincipal actor, SocialDbContext db, Guid id,
        VersionInput input, CancellationToken ct)
    {
        var ticket = await Find(db, actor, id, false, ct);
        if (ticket is null) return Results.NotFound();
        if (ticket.Status == Open) return Results.NoContent();
        if (ticket.Version != input.Version || ticket.Status != Resolved)
            return SocialModule.Conflict("Only a current resolved ticket can be reopened.");
        var now = SocialModule.Now;
        Update(ticket, Open, now);
        ticket.ResolvedAt = null;
        ticket.OwnerViewedAt = now;
        return Results.NoContent();
    }

    private static async Task<IResult> Feedback(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, FeedbackInput input, CancellationToken ct)
    {
        var comment = input.Comment?.Trim() ?? "";
        if (input.Rating is < 1 or > 5 || comment.Length > 1_000)
            return SocialModule.Invalid("Choose a rating from 1 to 5 and keep comments within 1,000 characters.");
        var ticket = await Find(db, actor, id, false, ct);
        if (ticket is null) return Results.NotFound();
        if (ticket.Version != input.Version || ticket.Status != Resolved)
            return SocialModule.Conflict("Refresh the current resolved ticket before leaving feedback.");
        var now = SocialModule.Now;
        ticket.FeedbackRating = input.Rating;
        ticket.FeedbackComment = comment.Length > 0 ? protection.Encrypt(comment, ticket.Id) : null;
        ticket.FeedbackAt = now;
        Update(ticket, Resolved, now);
        return Results.NoContent();
    }

    private static async Task<IResult> MarkRead(ClaimsPrincipal actor, SocialDbContext db, Guid id,
        VersionInput input, CancellationToken ct)
    {
        var ticket = await Find(db, actor, id, false, ct);
        if (ticket is null) return Results.NotFound();
        if (ticket.Version != input.Version)
            return SocialModule.Conflict("A newer ticket update is available.");
        if (ticket.StaffUpdatedAt > (ticket.OwnerViewedAt ?? DateTimeOffset.MinValue))
            ticket.OwnerViewedAt = ticket.StaffUpdatedAt;
        return Results.NoContent();
    }

    private static Task<SupportTicket?> Find(SocialDbContext db, ClaimsPrincipal actor, Guid id, bool staff, CancellationToken ct)
    {
        var accountId = actor.Identity();
        return db.SupportTickets.SingleOrDefaultAsync(ticket => ticket.Id == id && (staff || ticket.OwnerId == accountId), ct);
    }

    private static bool ValidBody(string body) => body.Length is > 0 and <= 4_000;

    private static SupportMessage AddMessage(SocialDbContext db, SocialProtection protection,
        SupportTicket ticket, Guid authorId, Guid operationId, string body, bool staff, DateTimeOffset now)
    {
        var message = new SupportMessage
        {
            TicketId = ticket.Id, AuthorId = authorId, ClientOperationId = operationId, FromStaff = staff, CreatedAt = now
        };
        message.Body = protection.Encrypt(body, message.Id);
        db.SupportMessages.Add(message);
        return message;
    }

    private static void Update(SupportTicket ticket, string status, DateTimeOffset now)
    {
        ticket.Status = status;
        ticket.UpdatedAt = now;
        ticket.Version = Guid.NewGuid();
    }

    private static void Notify(SocialDbContext db, SupportTicket ticket, string kind, DateTimeOffset now)
    {
        ticket.StaffUpdatedAt = now;
        db.Notifications.Add(new InboxNotification
        {
            UserId = ticket.OwnerId, Kind = kind, ReferenceId = ticket.Id, CreatedAt = now
        });
        db.PushQueue.Add(new PushJob
        {
            UserId = ticket.OwnerId, Category = "support", CreatedAt = now, NextAttemptAt = now
        });
        db.Enqueue(ticket.OwnerId, "NotificationCreated", now);
    }

    private static TicketView Summary(SupportTicket ticket, SocialProtection protection, bool includeText) => new(
        ticket.Id, includeText ? protection.Decrypt(ticket.Subject, ticket.Id) : null, ticket.Category, ticket.Priority,
        ticket.Status, ticket.CreatedAt, ticket.UpdatedAt, ticket.FirstResponseAt, ticket.ResolvedAt,
        includeText && ticket.StaffUpdatedAt > (ticket.OwnerViewedAt ?? DateTimeOffset.MinValue), ticket.Version);

    private static MessageView ViewMessage(SupportMessage message, SocialProtection protection) =>
        new(message.Id, message.FromStaff, protection.Decrypt(message.Body, message.Id), message.CreatedAt);

    private sealed record TicketView(Guid Id, string? Subject, string Category, string Priority, string Status,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? FirstResponseAt, DateTimeOffset? ResolvedAt,
        bool Unread, Guid Version);
    private sealed record MessageView(Guid Id, bool FromStaff, string Body, DateTimeOffset CreatedAt);
    private sealed record TicketInput(string? Subject, string? Category, string? Priority, string? Body, Guid ClientOperationId);
    private sealed record ReadInput(string? Before);
    private sealed record ReplyInput(string? Body, Guid ClientOperationId);
    private sealed record ResolveInput(string? Reason, Guid Version);
    private sealed record VersionInput(Guid Version);
    private sealed record FeedbackInput(int Rating, string? Comment, Guid Version);
}
