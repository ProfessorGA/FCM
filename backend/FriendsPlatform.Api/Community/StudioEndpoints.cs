using System.Security.Claims;
using System.Text.Json;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal static class StudioEndpoints
{
    private const int MaximumStrokes = 250;

    internal static void Map(RouteGroupBuilder studio)
    {
        studio.MapGet("/boards", List);
        studio.MapGet("/boards/{id:guid}", Read);
        studio.MapGet("/invitees", Invitees);
        var write = studio.MapGroup("").RequireRateLimiting("social-write");
        write.MapPost("/boards", Create);
        write.MapPost("/boards/{id:guid}/join", Join);
        write.MapPost("/boards/{id:guid}/strokes", Draw).WithMetadata(new RequestSizeLimitAttribute(32_768));
        write.MapDelete("/boards/{id:guid}", Close);
    }

    private static IQueryable<StudioBoard> Visible(CommunityDbContext db, Guid actor)
    {
        var friends = CommunityModule.Friends(db, actor).Select(person => person.Id);
        return db.StudioBoards.Where(board => board.ClosedAt == null &&
            (board.OwnerId == actor && (board.GuestId == null || friends.Contains(board.GuestId.Value)) ||
             board.GuestId == actor && (board.OwnerId == null || friends.Contains(board.OwnerId.Value))));
    }

    private static Task<PersonDto[]> Invitees(ClaimsPrincipal principal, CommunityDbContext db, CancellationToken ct) =>
        CommunityModule.Friends(db, principal.Identity()).OrderBy(person => person.DisplayName).ThenBy(person => person.Id)
            .Take(100).Select(person => new PersonDto(person.Id, person.Username, person.DisplayName)).ToArrayAsync(ct);

    private static async Task<IResult> List(ClaimsPrincipal principal, CommunityDbContext db, SocialProtection protection, CancellationToken ct)
    {
        var actor = principal.Identity();
        var people = CommunityModule.UnblockedPeople(db, actor);
        var query = await Visible(db, actor).AsNoTracking().OrderByDescending(board => board.UpdatedAt).ThenBy(board => board.Id)
            .Take(20).Select(board => new
            {
                Board = board,
                Peer = people.Where(person => person.Id == (board.OwnerId == actor ? board.GuestId : board.OwnerId))
                    .Select(person => new PersonDto(person.Id, person.Username, person.DisplayName)).FirstOrDefault()
            }).ToArrayAsync(ct);
        return Results.Ok(query.Select(row => new
        {
            row.Board.Id, row.Board.CreatedAt, row.Board.UpdatedAt,
            Title = BoardTitle(row.Board, protection), row.Peer,
            Own = row.Board.OwnerId == actor || row.Board.OwnerId == null, Invited = Pending(row.Board, actor)
        }));
    }

    private static async Task<IResult> Create(ClaimsPrincipal principal, CommunityDbContext db, SocialProtection protection,
        NewBoard input, CancellationToken ct)
    {
        var actor = principal.Identity();
        var title = input.Title?.Trim() ?? "";
        if (title.Length is < 3 or > 80 || input.GuestId == Guid.Empty || input.OperationId == Guid.Empty)
            return SocialModule.Invalid("Choose a friend and enter a board name of 3–80 characters.");
        if (!await CommunityModule.Friends(db, actor).AnyAsync(person => person.Id == input.GuestId, ct)) return Results.NotFound();
        var existing = await db.StudioBoards.AsNoTracking().SingleOrDefaultAsync(board => board.OwnerId == actor &&
            board.OperationId == input.OperationId, ct);
        if (existing is not null)
            return existing.ClosedAt == null && existing.GuestId == input.GuestId && protection.Decrypt(existing.Title, existing.Id) == title
                ? Results.Ok(new { existing.Id }) : SocialModule.Conflict("This request ID was used for another board.");
        var now = SocialModule.Now;
        var cutoff = now.AddDays(-1);
        if (await db.StudioBoards.CountAsync(board => board.OwnerId == actor && (board.ClosedAt == null || board.CreatedAt >= cutoff), ct) >= 4 ||
            await db.StudioBoards.CountAsync(board => board.ClosedAt == null && board.GuestId == input.GuestId, ct) >= 8)
            return SocialModule.Conflict("The shared board limit was reached. Close an unused board before sending another invitation.");
        var entry = new StudioBoard
        {
            OwnerId = actor, GuestId = input.GuestId, OperationId = input.OperationId, CreatedAt = now, UpdatedAt = now
        };
        entry.Title = protection.Encrypt(title, entry.Id);
        db.StudioBoards.Add(entry);
        await CommunityModule.CommitSocialRecords(db, social =>
        {
            social.Notifications.Add(new InboxNotification
            {
                UserId = input.GuestId, Kind = "studio-invitation", ReferenceId = entry.Id, CreatedAt = now
            });
            social.Enqueue(input.GuestId, "NotificationCreated", now);
            social.Enqueue(input.GuestId, "StudioBoardChanged", now);
        }, ct);
        return Results.Created($"/api/v1/studio/boards/{entry.Id:D}", new { entry.Id });
    }

    private static async Task<IResult> Read(Guid id, int? after, ClaimsPrincipal principal, CommunityDbContext db,
        SocialProtection protection, CancellationToken ct)
    {
        if (after is < 0) return SocialModule.Invalid("Invalid stroke cursor.");
        var actor = principal.Identity();
        var boards = Visible(db, actor);
        var board = await boards.AsNoTracking().SingleOrDefaultAsync(entry => entry.Id == id, ct);
        if (board is null) return Results.NotFound();
        var pending = Pending(board, actor);
        var page = pending ? [] : await db.StudioStrokes.AsNoTracking().Where(stroke => stroke.BoardId == id && stroke.Sequence > (after ?? 0) &&
                boards.Any(entry => entry.Id == stroke.BoardId))
            .OrderBy(stroke => stroke.Sequence).Take(51).ToArrayAsync(ct);
        return Results.Ok(new
        {
            board.Id, Title = BoardTitle(board, protection), Invited = pending,
            ReadOnly = pending || board.Sequence >= MaximumStrokes,
            Own = board.OwnerId == actor || board.OwnerId == null,
            Next = page.Length > 50 ? page[49].Sequence : (int?)null,
            Strokes = page.Take(50).Select(stroke => new
            {
                stroke.Sequence, Ink = JsonSerializer.Deserialize<StrokeInk>(protection.Decrypt(stroke.Ink, stroke.Id))
            })
        });
    }

    private static async Task<IResult> Join(Guid id, ClaimsPrincipal principal, CommunityDbContext db, CancellationToken ct)
    {
        var actor = principal.Identity();
        var board = await Visible(db, actor).AsTracking().SingleOrDefaultAsync(entry => entry.Id == id && entry.GuestId == actor, ct);
        if (board is null) return Results.NotFound();
        if (board.AcceptedAt != null) return Results.NoContent();
        board.AcceptedAt = board.UpdatedAt = SocialModule.Now;
        await Broadcast(db, board, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Draw(Guid id, StrokeInput?[] input, ClaimsPrincipal principal, CommunityDbContext db,
        SocialProtection protection, CancellationToken ct)
    {
        if (input.Length is < 1 or > 8 || input.Any(stroke => stroke is null || stroke.OperationId == Guid.Empty || !Valid(stroke.Ink)) ||
            input.DistinctBy(stroke => stroke!.OperationId).Count() != input.Length)
            return SocialModule.Invalid("Send up to eight distinct strokes of 1–48 points.");
        var actor = principal.Identity();
        var board = await Visible(db, actor).AsTracking().SingleOrDefaultAsync(entry => entry.Id == id, ct);
        if (board is null) return Results.NotFound();
        if (Pending(board, actor)) return Results.Forbid();
        var operations = input.Select(stroke => stroke!.OperationId).ToArray();
        var existing = await db.StudioStrokes.AsNoTracking().Where(stroke => stroke.BoardId == id && stroke.AuthorId == actor &&
                operations.Contains(stroke.OperationId)).ToDictionaryAsync(stroke => stroke.OperationId, ct);
        if (board.Sequence + operations.Length - existing.Count > MaximumStrokes)
            return SocialModule.Conflict("This canvas is full. Download the drawing or start another board.");
        var now = SocialModule.Now;
        foreach (var stroke in input.Cast<StrokeInput>())
        {
            var ink = JsonSerializer.Serialize(stroke.Ink);
            if (existing.TryGetValue(stroke.OperationId, out var previous))
            {
                if (protection.Decrypt(previous.Ink, previous.Id) != ink)
                    return SocialModule.Conflict("This request ID was used for a different stroke.");
                continue;
            }
            var entry = new StudioStroke
            {
                BoardId = id, AuthorId = actor, OperationId = stroke.OperationId, Sequence = ++board.Sequence, CreatedAt = now
            };
            entry.Ink = protection.Encrypt(ink, entry.Id);
            db.StudioStrokes.Add(entry);
        }
        if (existing.Count < operations.Length)
        {
            board.UpdatedAt = now;
            await Broadcast(db, board, ct);
        }
        return Results.Ok(new { board.Sequence });
    }

    private static async Task<IResult> Close(Guid id, ClaimsPrincipal principal, CommunityDbContext db, CancellationToken ct)
    {
        var actor = principal.Identity();
        var board = await db.StudioBoards.SingleOrDefaultAsync(board => board.Id == id &&
            (board.OwnerId == actor || board.GuestId == actor), ct);
        if (board is null) return Results.NotFound();
        if (board.ClosedAt != null) return Results.NoContent();
        if (board.OwnerId == actor || board.OwnerId == null)
        {
            board.ClosedAt = board.UpdatedAt = SocialModule.Now;
            board.Title = [];
            await db.StudioStrokes.Where(stroke => stroke.BoardId == id).ExecuteDeleteAsync(ct);
            await Broadcast(db, board, ct);
        }
        else
        {
            await Broadcast(db, board, ct);
            board.GuestId = null;
            board.UpdatedAt = SocialModule.Now;
        }
        return Results.NoContent();
    }

    private static bool Pending(StudioBoard board, Guid viewer) => board.GuestId == viewer && board.OwnerId != null && board.AcceptedAt == null;

    private static string BoardTitle(StudioBoard board, SocialProtection protection) =>
        board.Title.Length == 0 ? "Shared drawing" : protection.Decrypt(board.Title, board.Id);

    private static bool Valid(StrokeInk? ink) => ink is { Width: >= 2 and <= 48, Color.Length: 7, Points.Length: >= 1 and <= 48 } &&
        ink.Color[0] == '#' && ink.Color.Skip(1).All(char.IsAsciiHexDigit) &&
        ink.Points.All(point => point is { X: >= 0 and <= 1000, Y: >= 0 and <= 1000 });

    private static Task Broadcast(CommunityDbContext db, StudioBoard board, CancellationToken ct) =>
        CommunityModule.CommitSocialRecords(db, social =>
        {
            var now = SocialModule.Now;
            if (board.OwnerId is Guid owner) social.Enqueue(owner, "StudioBoardChanged", now);
            if (board.GuestId is Guid guest) social.Enqueue(guest, "StudioBoardChanged", now);
        }, ct);

    private sealed record NewBoard(Guid GuestId, Guid OperationId, string? Title);
    private sealed record StrokeInput(Guid OperationId, StrokeInk? Ink);
    private sealed record StrokeInk(string Color, int Width, Point?[] Points);
    private sealed record Point(int X, int Y);
}
