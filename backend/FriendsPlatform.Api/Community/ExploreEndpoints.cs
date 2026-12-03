using System.Security.Claims;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal static class ExploreEndpoints
{
    private const int PageSize = 20;
    private static readonly string[] PostKinds = ["moment", "joke", "fact", "mini-blog", "memory"];
    private static readonly string[] ReactionKinds = ["like", "love", "laugh"];

    internal static void Map(RouteGroupBuilder endpoints)
    {
        endpoints.MapGet("/posts", Feed);
        var write = endpoints.MapGroup("").RequireRateLimiting("social-write");
        write.MapPost("/posts", Create);
        write.MapDelete("/posts/{id:guid}", Delete);
        write.MapPatch("/posts/{id:guid}/audience", ChangeAudience);
        write.MapPut("/posts/{id:guid}/reaction", React);
        write.MapPut("/posts/{id:guid}/save", Save);
        write.MapPost("/posts/{id:guid}/report", Report);
        endpoints.MapGet("/posts/{id:guid}/comments", Comments);
        write.MapPost("/posts/{id:guid}/comments", AddComment);
        write.MapDelete("/posts/{id:guid}/comments/{commentId:guid}", DeleteComment);
    }

    private static IQueryable<CommunityPost> VisiblePosts(CommunityDbContext db, Guid viewer)
    {
        var friends = CommunityModule.Friends(db, viewer).Select(person => person.Id);
        return db.Posts.Where(post => post.AuthorId == viewer ||
            post.Audience == "friends" && friends.Contains(post.AuthorId));
    }

    private static async Task<IResult> Feed(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        bool? saved, string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid Explore cursor.");
        var viewer = actor.Identity();
        var posts = VisiblePosts(db, viewer).AsNoTracking();
        if (saved == true)
            posts = posts.Where(post => db.Saves.Any(savedPost => savedPost.PostId == post.Id && savedPost.UserId == viewer));
        if (!string.IsNullOrEmpty(before))
            posts = posts.Where(post => post.CreatedAt < timestamp || post.CreatedAt == timestamp && post.Id.CompareTo(id) < 0);
        var people = CommunityModule.UnblockedPeople(db, viewer);
        var rows = await (from post in posts
            join author in people on post.AuthorId equals author.Id
            orderby post.CreatedAt descending, post.Id descending
            select new
            {
                Post = post, Author = new PersonDto(author.Id, author.Username, author.DisplayName),
                Saved = db.Saves.Any(entry => entry.PostId == post.Id && entry.UserId == viewer),
                MyReaction = db.Reactions.Where(entry => entry.PostId == post.Id && entry.UserId == viewer)
                    .Select(entry => entry.Kind).FirstOrDefault(),
                ReactionCount = db.Reactions.Count(entry => entry.PostId == post.Id && people.Any(person => person.Id == entry.UserId)),
                CommentCount = db.Comments.Count(entry => entry.PostId == post.Id && people.Any(person => person.Id == entry.AuthorId))
            }).Take(PageSize + 1).ToArrayAsync(ct);
        var page = rows.Take(PageSize).ToArray();
        return Results.Ok(new
        {
            Items = page.Select(row => new
            {
                row.Post.Id, row.Author, row.Post.Kind, row.Post.Audience, row.Post.CreatedAt, row.Saved,
                row.MyReaction, row.ReactionCount, row.CommentCount, Own = row.Post.AuthorId == viewer,
                Body = protection.Decrypt(row.Post.Body, row.Post.Id)
            }),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(page[^1].Post.CreatedAt, page[^1].Post.Id) : null
        });
    }

    private static async Task<IResult> Create(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        PostInput input, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var body = input.Body?.Trim() ?? "";
        if (body.Length is < 1 or > 3_000 || input.Kind is not { } kind || !PostKinds.Contains(kind) ||
            input.Audience is not ("friends" or "private") || input.OperationId == Guid.Empty)
            return SocialModule.Invalid("Choose a post type, audience, and write 1–3,000 characters.");
        var existing = await db.Posts.SingleOrDefaultAsync(post => post.AuthorId == viewer && post.OperationId == input.OperationId, ct);
        if (existing is not null)
            return existing.Kind == kind && existing.InitialAudience == input.Audience && protection.Decrypt(existing.Body, existing.Id) == body
                ? Results.Ok(new { existing.Id }) : SocialModule.Conflict("This request ID was used for a different post.");

        var now = SocialModule.Now;
        var cutoff = now.AddDays(-1);
        if (await db.Posts.CountAsync(post => post.AuthorId == viewer && post.CreatedAt >= cutoff, ct) >= 20)
            return Results.Problem("You can publish twenty posts per day.", statusCode: 429);
        var entry = new CommunityPost
        {
            AuthorId = viewer, OperationId = input.OperationId, Kind = kind, Audience = input.Audience,
            InitialAudience = input.Audience, CreatedAt = now
        };
        entry.Body = protection.Encrypt(body, entry.Id);
        db.Posts.Add(entry);
        return Results.Created($"/api/v1/explore/posts/{entry.Id:D}/comments", new { entry.Id });
    }

    private static async Task<IResult> Delete(ClaimsPrincipal actor, CommunityDbContext db, Guid id, CancellationToken ct)
    {
        var rows = await db.Posts.Where(post => post.Id == id && post.AuthorId == actor.Identity()).ExecuteDeleteAsync(ct);
        return rows > 0 ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> ChangeAudience(ClaimsPrincipal actor, CommunityDbContext db, Guid id,
        AudienceInput input, CancellationToken ct)
    {
        if (input.Audience is not ("friends" or "private"))
            return SocialModule.Invalid("Choose Friends or Only me.");
        var post = await db.Posts.SingleOrDefaultAsync(post => post.Id == id && post.AuthorId == actor.Identity(), ct);
        if (post is null) return Results.NotFound();
        post.Audience = input.Audience;
        return Results.NoContent();
    }

    private static async Task<IResult> React(ClaimsPrincipal actor, CommunityDbContext db, Guid id, ReactionInput input,
        CancellationToken ct)
    {
        if (input.Kind is { } kind && !ReactionKinds.Contains(kind))
            return SocialModule.Invalid("Choose a supported reaction.");
        var viewer = actor.Identity();
        if (!await VisiblePosts(db, viewer).AnyAsync(post => post.Id == id, ct))
            return Results.NotFound();
        var reaction = await db.Reactions.FindAsync([id, viewer], ct);
        if (input.Kind is null)
        {
            if (reaction is not null) db.Reactions.Remove(reaction);
        }
        else if (reaction is null)
        {
            db.Reactions.Add(new CommunityReaction { PostId = id, UserId = viewer, Kind = input.Kind });
        }
        else reaction.Kind = input.Kind;
        return Results.NoContent();
    }

    private static async Task<IResult> Save(ClaimsPrincipal actor, CommunityDbContext db, Guid id, SaveInput input, CancellationToken ct)
    {
        var viewer = actor.Identity();
        if (input.Saved && !await VisiblePosts(db, viewer).AnyAsync(post => post.Id == id, ct))
            return Results.NotFound();
        var existing = await db.Saves.FindAsync([id, viewer], ct);
        if (input.Saved && existing is null) db.Saves.Add(new CommunitySave { PostId = id, UserId = viewer });
        if (!input.Saved && existing is not null) db.Saves.Remove(existing);
        return Results.NoContent();
    }

    private static async Task<IResult> Comments(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        Guid id, string? before, CancellationToken ct)
    {
        var viewer = actor.Identity();
        if (!SocialModule.ParseCursor(before, out var timestamp, out var cursorId))
            return SocialModule.Invalid("Invalid comment cursor.");
        if (!await VisiblePosts(db, viewer).AnyAsync(post => post.Id == id, ct))
            return Results.NotFound();
        var entries = db.Comments.AsNoTracking().Where(comment => comment.PostId == id);
        if (!string.IsNullOrEmpty(before))
            entries = entries.Where(comment => comment.CreatedAt < timestamp ||
                comment.CreatedAt == timestamp && comment.Id.CompareTo(cursorId) < 0);
        var rows = await (from comment in entries
            join person in CommunityModule.UnblockedPeople(db, viewer) on comment.AuthorId equals person.Id
            where VisiblePosts(db, viewer).Any(post => post.Id == comment.PostId)
            orderby comment.CreatedAt descending, comment.Id descending
            select new { Comment = comment, Author = new PersonDto(person.Id, person.Username, person.DisplayName) })
            .Take(PageSize + 1).ToArrayAsync(ct);
        var page = rows.Take(PageSize).ToArray();
        return Results.Ok(new
        {
            Items = page.Select(row => new
            {
                row.Comment.Id, row.Author, row.Comment.CreatedAt, Own = row.Comment.AuthorId == viewer,
                Body = protection.Decrypt(row.Comment.Body, row.Comment.Id)
            }),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(page[^1].Comment.CreatedAt, page[^1].Comment.Id) : null
        });
    }

    private static async Task<IResult> AddComment(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        Guid id, CommentInput input, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var body = input.Body?.Trim() ?? "";
        if (body.Length is < 1 or > 1_000 || input.OperationId == Guid.Empty)
            return SocialModule.Invalid("Write a comment of 1–1,000 characters.");
        if (!await VisiblePosts(db, viewer).AnyAsync(post => post.Id == id, ct))
            return Results.NotFound();
        var old = await db.Comments.SingleOrDefaultAsync(comment =>
            comment.PostId == id && comment.AuthorId == viewer && comment.OperationId == input.OperationId, ct);
        if (old is not null)
            return protection.Decrypt(old.Body, old.Id) == body ? Results.Ok(new { old.Id })
                : SocialModule.Conflict("This request ID was used for a different comment.");
        if (await db.Comments.CountAsync(comment => comment.PostId == id, ct) >= 300)
            return SocialModule.Conflict("This post has reached its comment limit.");
        var comment = new CommunityComment
        {
            PostId = id, AuthorId = viewer, OperationId = input.OperationId, CreatedAt = SocialModule.Now
        };
        comment.Body = protection.Encrypt(body, comment.Id);
        db.Comments.Add(comment);
        return Results.Created($"/api/v1/explore/posts/{id:D}/comments", new { comment.Id });
    }

    private static async Task<IResult> DeleteComment(ClaimsPrincipal actor, CommunityDbContext db, Guid id, Guid commentId,
        CancellationToken ct)
    {
        var viewer = actor.Identity();
        var ownsPost = await db.Posts.AnyAsync(post => post.Id == id && post.AuthorId == viewer, ct);
        var rows = await db.Comments.Where(comment => comment.Id == commentId && comment.PostId == id &&
            (comment.AuthorId == viewer || ownsPost)).ExecuteDeleteAsync(ct);
        return rows > 0 ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> Report(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection, Guid id,
        ReportInput input, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var reason = input.Reason?.Trim() ?? "";
        if (reason.Length is < 5 or > 800) return SocialModule.Invalid("Enter a report reason of 5–800 characters.");
        var post = await VisiblePosts(db, viewer).AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (post is null || post.AuthorId == viewer) return Results.NotFound();
        var report = new UserReport
        {
            ReporterId = viewer, SubjectId = post.AuthorId, Kind = "explore-post", CreatedAt = SocialModule.Now
        };
        report.Details = protection.Encrypt($"Explore post {id:D}\n{reason}", report.Id);
        await CommunityModule.CommitSocialRecords(db, social => social.Reports.Add(report), ct);
        return Results.Created($"/api/v1/admin/support", new { report.Id });
    }

    private sealed record PostInput(string? Body, string? Kind, string? Audience, Guid OperationId);
    private sealed record AudienceInput(string? Audience);
    private sealed record ReactionInput(string? Kind);
    private sealed record SaveInput(bool Saved);
    private sealed record CommentInput(string? Body, Guid OperationId);
    private sealed record ReportInput(string? Reason);
}
