using System.Security.Claims;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal static class ExploreEndpoints
{
    private const int PageSize = 20;
    private static readonly string[] PostKinds = ["moment", "joke", "fact", "mini-blog", "memory", "poll", "story"];
    private static readonly string[] ReactionKinds = ["like", "love", "laugh"];

    internal static void Map(RouteGroupBuilder endpoints)
    {
        endpoints.MapGet("/posts", Feed);
        endpoints.MapGet("/spaces", ListSpaces);
        var write = endpoints.MapGroup("").RequireRateLimiting("social-write");
        write.MapPost("/posts", Create);
        write.MapPost("/spaces", CreateSpace);
        write.MapPost("/spaces/{id:guid}/archive", ArchiveSpace);
        write.MapDelete("/posts/{id:guid}", Delete);
        write.MapPatch("/posts/{id:guid}/audience", ChangeAudience);
        write.MapPut("/posts/{id:guid}/reaction", React);
        write.MapPut("/posts/{id:guid}/save", Save);
        write.MapPut("/posts/{id:guid}/vote", Vote);
        write.MapPost("/posts/{id:guid}/report", Report);
        endpoints.MapGet("/posts/{id:guid}/comments", Comments);
        write.MapPost("/posts/{id:guid}/comments", AddComment);
        write.MapDelete("/posts/{id:guid}/comments/{commentId:guid}", DeleteComment);
    }

    internal static IQueryable<CommunityPost> VisiblePosts(CommunityDbContext db, Guid viewer)
    {
        var friends = CommunityModule.Friends(db, viewer).Select(person => person.Id);
        var now = SocialModule.Now;
        var spaces = VisibleSpaces(db, viewer);
        return db.Posts.Where(post => (post.ExpiresAt == null || post.ExpiresAt > now) &&
            (post.AuthorId == viewer || post.Audience == "friends" && friends.Contains(post.AuthorId)) &&
            (post.SpaceId == null || spaces.Any(space => space.Id == post.SpaceId)));
    }

    internal static IQueryable<InterestSpace> VisibleSpaces(CommunityDbContext db, Guid viewer)
    {
        var friends = CommunityModule.Friends(db, viewer).Select(person => person.Id);
        return db.Spaces.Where(space => space.ArchivedAt == null &&
            (space.OwnerId == viewer || friends.Contains(space.OwnerId)));
    }

    private static async Task<IResult> ListSpaces(ClaimsPrincipal actor, CommunityDbContext db,
        SocialProtection protection, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var spaces = await (from space in VisibleSpaces(db, viewer).AsNoTracking()
            join person in CommunityModule.UnblockedPeople(db, viewer) on space.OwnerId equals person.Id
            orderby space.CreatedAt descending, space.Id descending
            select new { Space = space, Owner = new PersonDto(person.Id, person.Username, person.DisplayName) }).Take(100).ToArrayAsync(ct);
        return Results.Ok(spaces.Select(row => new
        {
            row.Space.Id, row.Owner, Own = row.Space.OwnerId == viewer,
            Title = protection.Decrypt(row.Space.Title, row.Space.Id),
            Description = protection.Decrypt(row.Space.Description, row.Space.Id)
        }));
    }

    private static async Task<IResult> CreateSpace(ClaimsPrincipal actor, CommunityDbContext db,
        SocialProtection protection, SpaceInput input, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var title = input.Title?.Trim() ?? "";
        var description = input.Description?.Trim() ?? "";
        if (title.Length is < 3 or > 80 || description.Length > 500 || input.OperationId == Guid.Empty)
            return SocialModule.Invalid("Enter a space name of 3–80 characters and a description of up to 500 characters.");
        var existing = await db.Spaces.SingleOrDefaultAsync(space => space.OwnerId == viewer && space.OperationId == input.OperationId, ct);
        if (existing is not null)
            return protection.Decrypt(existing.Title, existing.Id) == title && protection.Decrypt(existing.Description, existing.Id) == description
                ? Results.Ok(new { existing.Id }) : SocialModule.Conflict("This request ID was used for a different space.");
        var now = SocialModule.Now;
        if (await db.Spaces.CountAsync(space => space.OwnerId == viewer && (space.ArchivedAt == null || space.CreatedAt >= now.AddDays(-1)), ct) >= 15)
            return SocialModule.Conflict("You can have up to fifteen open or recently created spaces.");
        var room = new InterestSpace { OwnerId = viewer, OperationId = input.OperationId, CreatedAt = now };
        room.Title = protection.Encrypt(title, room.Id);
        room.Description = protection.Encrypt(description, room.Id);
        db.Spaces.Add(room);
        return Results.Created("/api/v1/explore/spaces", new { room.Id });
    }

    private static async Task<IResult> ArchiveSpace(ClaimsPrincipal actor, CommunityDbContext db, Guid id, CancellationToken ct)
    {
        var viewer = actor.Identity();
        var space = await db.Spaces.SingleOrDefaultAsync(row => row.Id == id && row.OwnerId == viewer, ct);
        if (space is null) return Results.NotFound();
        space.ArchivedAt ??= SocialModule.Now;
        return Results.NoContent();
    }

    private static async Task<IResult> Feed(ClaimsPrincipal actor, CommunityDbContext db, SocialProtection protection,
        bool? saved, Guid? space, string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid Explore cursor.");
        var viewer = actor.Identity();
        if (space is Guid key && !await VisibleSpaces(db, viewer).AnyAsync(record => record.Id == key, ct))
            return Results.NotFound();
        var posts = VisiblePosts(db, viewer).AsNoTracking();
        if (space is Guid || saved != true)
            posts = posts.Where(post => post.SpaceId == space);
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
        var polls = page.Where(row => row.Post.Kind == "poll").Select(row => row.Post.Id).ToArray();
        var choices = (await db.PollOptions.AsNoTracking().Where(option => polls.Contains(option.PostId))
            .OrderBy(option => option.Order)
            .Select(option => new
            {
                Option = option,
                Votes = db.PollVotes.Count(vote => vote.OptionId == option.Id && people.Any(person => person.Id == vote.UserId)),
                Selected = db.PollVotes.Any(vote => vote.OptionId == option.Id && vote.UserId == viewer)
            }).ToArrayAsync(ct)).ToLookup(choice => choice.Option.PostId);
        return Results.Ok(new
        {
            Items = page.Select(row => new
            {
                row.Post.Id, row.Author, row.Post.Kind, row.Post.Audience, row.Post.CreatedAt, row.Post.SpaceId, row.Saved,
                row.MyReaction, row.ReactionCount, row.CommentCount, Own = row.Post.AuthorId == viewer,
                Body = protection.Decrypt(row.Post.Body, row.Post.Id), row.Post.ExpiresAt, row.Post.PhotoExpiresAt,
                PollClosesAt = row.Post.Kind == "poll" ? row.Post.CreatedAt.AddDays(7) : (DateTimeOffset?)null,
                Poll = choices[row.Post.Id].Select(choice => new
                {
                    choice.Option.Id, Label = protection.Decrypt(choice.Option.Label, choice.Option.Id),
                    choice.Votes, choice.Selected
                })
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
        var options = input.Options?.Select(option => option?.Trim() ?? "").ToArray() ?? [];
        if (kind == "poll" && (options.Length is < 2 or > 5 || options.Any(option => option.Length is < 1 or > 100) ||
                               options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Length) ||
            kind != "poll" && options.Length > 0)
            return SocialModule.Invalid("Use two to five distinct choices of up to 100 characters for a poll.");
        if (input.SpaceId is Guid target && !await VisibleSpaces(db, viewer).AnyAsync(room => room.Id == target, ct))
            return Results.NotFound();
        var existing = await db.Posts.SingleOrDefaultAsync(post => post.AuthorId == viewer && post.OperationId == input.OperationId, ct);
        if (existing is not null)
        {
            var existingChoices = kind == "poll" ? await db.PollOptions.AsNoTracking().Where(option => option.PostId == existing.Id)
                .OrderBy(option => option.Order).ToArrayAsync(ct) : [];
            return existing.Kind == kind && existing.SpaceId == input.SpaceId && existing.InitialAudience == input.Audience &&
                protection.Decrypt(existing.Body, existing.Id) == body &&
                existingChoices.Select(option => protection.Decrypt(option.Label, option.Id)).SequenceEqual(options)
                ? Results.Ok(new { existing.Id }) : SocialModule.Conflict("This request ID was used for a different post.");
        }

        var now = SocialModule.Now;
        if (await db.PhotoUploads.AnyAsync(upload => upload.OwnerId == viewer && upload.OperationId == input.OperationId &&
                (upload.CompletedAt != null || upload.ExpiresAt > now), ct))
            return SocialModule.Conflict("This request ID was used for a photo upload.");
        var cutoff = now.AddDays(-1);
        if (!await CanPublish(db, viewer, cutoff, ct))
            return Results.Problem("You can publish twenty posts per day.", statusCode: 429);
        var entry = new CommunityPost
        {
            AuthorId = viewer, OperationId = input.OperationId, Kind = kind, Audience = input.Audience,
            InitialAudience = input.Audience, CreatedAt = now, SpaceId = input.SpaceId,
            ExpiresAt = kind == "story" ? now.AddHours(24) : null
        };
        entry.Body = protection.Encrypt(body, entry.Id);
        db.Posts.Add(entry);
        for (int order = 0; order < options.Length; order++)
        {
            var option = new ExplorePollOption { PostId = entry.Id, Order = order };
            option.Label = protection.Encrypt(options[order], option.Id);
            db.PollOptions.Add(option);
        }
        return Results.Created($"/api/v1/explore/posts/{entry.Id:D}/comments", new { entry.Id });
    }

    internal static async Task<bool> CanPublish(CommunityDbContext db, Guid owner, DateTimeOffset cutoff, CancellationToken ct)
    {
        var ordinaryPosts = await db.Posts.CountAsync(post => post.AuthorId == owner && post.Kind != "photo" && post.CreatedAt >= cutoff, ct);
        var publishedPhotos = await db.PhotoUploads.CountAsync(upload => upload.OwnerId == owner && upload.CompletedAt >= cutoff, ct);
        return ordinaryPosts + publishedPhotos < 20;
    }

    private static async Task<IResult> Vote(ClaimsPrincipal actor, CommunityDbContext db, Guid id, VoteInput input, CancellationToken ct)
    {
        var user = actor.Identity();
        var cutoff = SocialModule.Now.AddDays(-7);
        if (!await VisiblePosts(db, user).AnyAsync(post => post.Id == id && post.Kind == "poll" && post.CreatedAt > cutoff, ct))
            return Results.NotFound();
        if (input.OptionId is Guid idChoice && !await db.PollOptions.AnyAsync(option => option.PostId == id && option.Id == idChoice, ct))
            return SocialModule.Invalid("Choose an option from this poll.");
        var existing = await db.PollVotes.FindAsync([id, user], ct);
        if (input.OptionId is Guid choice)
        {
            if (existing is null) db.PollVotes.Add(new ExplorePollVote { PostId = id, UserId = user, OptionId = choice });
            else existing.OptionId = choice;
        }
        else if (existing is not null) db.PollVotes.Remove(existing);
        return Results.NoContent();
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

    private sealed record PostInput(string? Body, string? Kind, string? Audience, Guid OperationId, string?[]? Options = null, Guid? SpaceId = null);
    private sealed record SpaceInput(string? Title, string? Description, Guid OperationId);
    private sealed record AudienceInput(string? Audience);
    private sealed record ReactionInput(string? Kind);
    private sealed record SaveInput(bool Saved);
    private sealed record VoteInput(Guid? OptionId);
    private sealed record CommentInput(string? Body, Guid OperationId);
    private sealed record ReportInput(string? Reason);
}
