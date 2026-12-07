using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Domain.Games;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FriendsPlatform.Api.Games;

public static class GameRoutes
{
    public static void MapFcmGames(this IEndpointRouteBuilder app)
    {
        var games = Configure(app.MapGroup("/api/v1/games").WithTags("Games"));
        games.MapGet("/", () => Results.Ok(GameCatalog.All));
        games.MapGet("/stats", async (HttpContext context, GameRoomService rooms, CancellationToken ct) =>
            Results.Ok(await rooms.StatsAsync(Player(context.User), ct)));

        var routes = Configure(app.MapGroup("/api/v1/rooms").WithTags("Game rooms"));
        routes.MapGet("/", async (DateTimeOffset? before, Guid? beforeId, HttpContext context, GameRoomService rooms, CancellationToken ct) =>
            Results.Ok(await rooms.ListAsync(Player(context.User), before, beforeId, ct)));
        routes.MapPost("/", async (CreateGameRoom request, HttpContext context, GameRoomService rooms, CancellationToken ct) =>
        {
            var room = await rooms.CreateAsync(Player(context.User), request, ct);
            return Results.Created($"/api/v1/rooms/{room.Id}", room);
        });
        routes.MapPost("/join", async (JoinGameRoom request, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
            await signals.PublishAsync(await rooms.JoinAsync(Player(context.User), request.Code, ct), ct)).RequireRateLimiting("social-write");
        routes.MapPost("/resume", async (ResumeGameRoom request, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
            await signals.PublishAsync(await rooms.ResumeAsync(Player(context.User), request.Ticket, ct), ct));
        routes.MapGet("/invitations", async (HttpContext context, GameRoomService rooms, CancellationToken ct) =>
            Results.Ok(await rooms.InvitationsAsync(Player(context.User), ct)));
        routes.MapPost("/invitations/{id:guid}/accept", async (Guid id, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
            await signals.PublishAsync((await rooms.ResolveInvitationAsync(Player(context.User), id, true, ct))!, ct));
        routes.MapPost("/invitations/{id:guid}/decline", async (Guid id, HttpContext context, GameRoomService rooms, CancellationToken ct) =>
        {
            await rooms.ResolveInvitationAsync(Player(context.User), id, false, ct);
            return Results.NoContent();
        });

        routes.MapGet("/{id:guid}", async (Guid id, HttpContext context, GameRoomService rooms, CancellationToken ct) =>
            Results.Ok(await rooms.GetAsync(Player(context.User), id, ct)));
        routes.MapPost("/{id:guid}/reaction-signal", async (Guid id, HttpContext context, GameRoomService rooms, CancellationToken ct) =>
        {
            await rooms.AwaitReactionSignalAsync(Player(context.User), id, ct);
            return Results.NoContent();
        }).RequireRateLimiting("social-write");
        routes.MapPost("/{id:guid}/ready", async (Guid id, ReadyForGame request, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
            await signals.PublishAsync(await rooms.ReadyAsync(Player(context.User), id, request.Ready, ct), ct));
        routes.MapPost("/{id:guid}/start", async (Guid id, Guid? quoteVersion, HttpContext context, GameRoomService rooms,
            GameSignals signals, SocialDelivery delivery, CancellationToken ct) =>
        {
            var room = await rooms.StartAsync(Player(context.User), id, ct, quoteVersion);
            delivery.Wake();
            return await signals.PublishAsync(room, ct);
        });
        routes.MapPost("/{id:guid}/moves", async (Guid id, SubmitGameMove request, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
            await signals.PublishAsync(await rooms.MoveAsync(Player(context.User), id, request, ct), ct));
        routes.MapPost("/{id:guid}/leave", async (Guid id, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
            await signals.PublishAsync(await rooms.LeaveAsync(Player(context.User), id, ct), ct));
        routes.MapPost("/{id:guid}/rematch", async (Guid id, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
        {
            var (room, sourceVersion) = await rooms.RematchAsync(Player(context.User), id, ct);
            await signals.NotifyAsync(id, sourceVersion, ct);
            await signals.NotifyAsync(room.Id, room.Version, ct);
            return Results.Created($"/api/v1/rooms/{room.Id}", room);
        });
        routes.MapPost("/{id:guid}/resume-ticket", async (Guid id, HttpContext context, GameRoomService rooms, CancellationToken ct) =>
            Results.Ok(await rooms.CreateResumeTicketAsync(Player(context.User), id, ct)));
        routes.MapPost("/{id:guid}/invitations", async (Guid id, InviteToGameRoom request, HttpContext context, GameRoomService rooms,
            IdentityDbContext accounts, SocialDbContext social, GamesDbContext gamesDb, CancellationToken ct) =>
        {
            var player = Player(context.User);
            var username = request.Username?.Trim().ToUpperInvariant();
            if (username is null || username.Length is < 2 or > 80) throw InviteUnavailable();
            var recipient = await accounts.Accounts.AsNoTracking().SingleOrDefaultAsync(account =>
                account.NormalizedUsername == username && account.OwnerId != player.OwnerId
                && (account.Mode == "main" && account.Discoverable
                    && (account.Status == "pending" || account.Status == "approved")
                    || account.Mode == "demo" && account.Status == "approved"), ct) ?? throw InviteUnavailable();
            if (await social.Blocks.AnyAsync(row => row.OwnerId == player.OwnerId && row.BlockedId == recipient.OwnerId
                || row.OwnerId == recipient.OwnerId && row.BlockedId == player.OwnerId, ct)) throw InviteUnavailable();
            var transaction = social.Database.CurrentTransaction ?? throw new InvalidOperationException("Invitation transaction missing.");
            gamesDb.Database.SetDbConnection(social.Database.GetDbConnection());
            await gamesDb.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
            var invite = await rooms.InviteAsync(player, id, recipient.Id, ct);
            await GameInvitationNotices.RecordAsync(social, recipient, invite, ct);
            return Results.Ok(invite);
        }).AddEndpointFilter<SocialWrite>().RequireRateLimiting("social-write");

        var admin = app.MapGroup("/api/v1/admin/games").WithTags("Game oversight").RequireAuthorization(FcmIdentityPolicies.Admin);
        admin.MapGet("/overview", async (GameRoomService rooms, CancellationToken ct) => Results.Ok(await rooms.OverviewAsync(ct)));

        var super = HandleErrors(app.MapGroup("/api/v1/super-admin/games").WithTags("Game moderation")
            .RequireAuthorization(FcmIdentityPolicies.Super));
        super.MapGet("/rooms", async (DateTimeOffset? before, Guid? beforeId, GameRoomService rooms, CancellationToken ct) =>
            Results.Ok(await rooms.AdminRoomsAsync(before, beforeId, ct)));
        super.MapPost("/rooms/{id:guid}/end", async (Guid id, HttpContext context, GameRoomService rooms, GameSignals signals, CancellationToken ct) =>
        {
            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminCredential)
                || !Guid.TryParse(context.User.FindFirstValue("session_id"), out var adminSession)) return Results.Forbid();
            var room = await rooms.ModerateRoomAsync(id, adminCredential, adminSession, ct);
            await signals.PublishAsync(room, ct);
            return Results.NoContent();
        });
    }

    private static RouteGroupBuilder Configure(RouteGroupBuilder group) =>
        HandleErrors(group.RequireAuthorization(FcmIdentityPolicies.Player));

    private static RouteGroupBuilder HandleErrors(RouteGroupBuilder group) =>
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (GameRequestException error)
            {
                return Results.Problem(statusCode: error.StatusCode, detail: error.Message);
            }
        });

    private static GameIdentity Player(ClaimsPrincipal principal) =>
        GamesAccess.Player(principal) ?? throw new GameRequestException(403, "Only players can access game rooms.");

    private static GameRequestException InviteUnavailable() => new(404, "This player cannot receive an invitation.");

    private sealed record JoinGameRoom(string Code);
    private sealed record ResumeGameRoom(string Ticket);
    private sealed record ReadyForGame(bool Ready);
    private sealed record InviteToGameRoom(string Username);
}

public sealed class GameSignals(RealtimeAudience realtime, ILogger<GameSignals> logger)
{
    public async Task<IResult> PublishAsync(GameRoomView room, CancellationToken ct)
    {
        await NotifyAsync(room.Id, room.Version, ct);
        return Results.Ok(room);
    }

    internal async Task NotifyAsync(Guid roomId, long version, CancellationToken ct)
    {
        try
        {
            await realtime.SendRoomAsync(roomId, "GameStateChanged", new { SchemaVersion = 1, RoomId = roomId, Version = version }, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Realtime update of a committed room version failed.");
        }
    }

}
