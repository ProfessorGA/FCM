using System.Security.Claims;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal static class RoadmapEndpoints
{
    private const int PageSize = 20;

    internal static void Map(RouteGroupBuilder members, RouteGroupBuilder admins)
    {
        members.MapGet("", List);
        members.MapPost("", Suggest).RequireRateLimiting("social-write");
        members.MapPut("/{id:guid}/vote", Vote).RequireRateLimiting("social-write");
        admins.MapGet("", (ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection, string? before,
            CancellationToken ct) => Read(actor.Identity(), db, protection, before, true, ct));
        admins.MapPost("", Create).RequireRateLimiting("social-write");
        admins.MapPatch("/{id:guid}", Decide).RequireRateLimiting("social-write");
    }

    private static Task<IResult> List(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        string? before, CancellationToken ct) => Read(actor.Identity(), db, protection, before, false, ct);

    private static async Task<IResult> Read(Guid viewer, CommunityDbContext db, SocialProtection protection,
        string? before, bool staff, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid roadmap cursor.");
        var query = db.Roadmap.AsNoTracking();
        if (!staff)
            query = query.Where(item => item.AuthorId == viewer ||
                item.Status == "planned" || item.Status == "in-progress" || item.Status == "released");
        if (!string.IsNullOrEmpty(before))
            query = query.Where(item => item.CreatedAt < timestamp || item.CreatedAt == timestamp && item.Id.CompareTo(id) < 0);
        var rows = await query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id).Take(PageSize + 1)
            .Select(item => new { Item = item, Votes = db.RoadmapVotes.Count(vote => vote.ItemId == item.Id),
                Voted = db.RoadmapVotes.Any(vote => vote.ItemId == item.Id && vote.UserId == viewer) }).ToArrayAsync(ct);
        var page = rows.Take(PageSize).ToArray();
        return Results.Ok(new
        {
            Items = page.Select(row => new { row.Item.Id, row.Item.Status, row.Item.CreatedAt, row.Item.ReleasedAt,
                Title = protection.Decrypt(row.Item.Title, row.Item.Id), Details = protection.Decrypt(row.Item.Details, row.Item.Id),
                row.Votes, row.Voted }),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(page[^1].Item.CreatedAt, page[^1].Item.Id) : null
        });
    }

    private static Task<IResult> Suggest(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        SuggestionInput input, CancellationToken ct) => Add(actor, db, protection, input, "submitted", null, ct);

    private static Task<IResult> Create(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        SuggestionInput input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim() ?? "";
        return reason.Length is < 12 or > 500
            ? Task.FromResult(SocialModule.Invalid("Write an audit reason of 12–500 characters."))
            : Add(actor, db, protection, input, "planned", reason, ct);
    }

    private static async Task<IResult> Add(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        SuggestionInput input, string status, string? reason, CancellationToken ct)
    {
        var title = input.Title?.Trim() ?? "";
        var details = input.Details?.Trim() ?? "";
        if (title.Length is < 3 or > 100 || details.Length is < 1 or > 1_500 || input.OperationId == Guid.Empty)
            return SocialModule.Invalid("Enter a title of 3–100 characters and details of up to 1,500 characters.");
        var author = actor.Identity();
        var existing = await db.Roadmap.SingleOrDefaultAsync(item => item.AuthorId == author && item.OperationId == input.OperationId, ct);
        if (existing is not null)
            return protection.Decrypt(existing.Title, existing.Id) == title && protection.Decrypt(existing.Details, existing.Id) == details
                ? Results.Ok(new { existing.Id }) : SocialModule.Conflict("This request ID was used for another suggestion.");
        var now = SocialModule.Now;
        var item = new RoadmapItem { AuthorId = author, OperationId = input.OperationId, Status = status, CreatedAt = now };
        item.Title = protection.Encrypt(title, item.Id);
        item.Details = protection.Encrypt(details, item.Id);
        db.Roadmap.Add(item);
        if (reason is not null)
            await Audit(db, protection, actor, item.Id, "created", reason, now, ct);
        return Results.Created($"/api/v1/roadmap", new { item.Id });
    }

    private static async Task<IResult> Vote(ClaimsPrincipal actor, CommunityDbContext db, Guid id, VoteInput input, CancellationToken ct)
    {
        if (input.Vote is not bool enabled)
            return SocialModule.Invalid("Choose whether to vote for this item.");
        if (!await db.Roadmap.AnyAsync(item => item.Id == id && (item.Status == "planned" || item.Status == "in-progress"), ct))
            return Results.NotFound();
        var user = actor.Identity();
        var vote = await db.RoadmapVotes.FindAsync([id, user], ct);
        if (enabled && vote is null) db.RoadmapVotes.Add(new() { ItemId = id, UserId = user });
        if (!enabled && vote is not null) db.RoadmapVotes.Remove(vote);
        return Results.NoContent();
    }

    private static async Task<IResult> Decide(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        Guid id, DecisionInput input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim() ?? "";
        if (reason.Length is < 12 or > 500 ||
            input.Status is not ("planned" or "in-progress" or "released" or "declined"))
            return SocialModule.Invalid("Choose a roadmap status and write an audit reason of 12–500 characters.");
        var item = await db.Roadmap.FindAsync([id], ct);
        if (item is null) return Results.NotFound();
        if (item.Status == input.Status) return Results.NoContent();
        var now = SocialModule.Now;
        item.Status = input.Status;
        item.ReleasedAt = input.Status == "released" ? now : null;
        await Audit(db, protection, actor, item.Id, item.Status, reason, now, ct);
        return Results.NoContent();
    }

    private static Task Audit(CommunityDbContext db, SocialProtection protection, ClaimsPrincipal actor, Guid id,
        string action, string reason, DateTimeOffset now, CancellationToken ct) =>
        CommunityModule.CommitSocialRecords(db, social => OperationsEndpoints.Record(social, protection, actor,
            "roadmap." + action, id, reason, now, ct), ct);

    private sealed record SuggestionInput(string? Title, string? Details, Guid OperationId, string? Reason);
    private sealed record VoteInput(bool? Vote);
    private sealed record DecisionInput(string? Status, string? Reason);
}
