using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Infrastructure.Games;

public sealed record CreateGameRoom(string GameId, bool Solo = false, int TurnSeconds = 45, int LobbyMinutes = 15, int GraceSeconds = 90);
public sealed record SubmitGameMove(Guid MoveId, long Version, string Action, int? Index = null, string? Text = null);
public sealed record GamePlayerView(int Slot, string Nickname, bool Ready, bool Forfeited, bool Bot);
public sealed record GameRoomView(Guid Id, string Code, string GameId, long Version, string Status, bool Solo,
    GamePlayerView[] Players, int MySlot, int HostSlot, int? TurnSlot, DateTimeOffset? Deadline,
    int TurnSeconds, int GraceSeconds, GameView? State, int[] WinnerSlots, string? ResultReason,
    DateTimeOffset UpdatedAt, DateTimeOffset ServerTime, Guid? RematchRoomId);
public sealed record GameInviteView(Guid Id, Guid RoomId, string GameId, string FromNickname, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
public sealed record GameResumeView(string Ticket, DateTimeOffset ExpiresAt);
public sealed record GameTotals(int Played, int Wins, int Losses, int Draws);
public sealed record GameStatsView(int Played, int Wins, int Losses, int Draws, IReadOnlyDictionary<string, GameTotals> ByGame);
public sealed record AdminGameOverview(int OpenRooms, int CreatedIn24Hours, int CompletedIn24Hours, IReadOnlyDictionary<string, int> OpenByGame);
public sealed record AdminGameRoom(Guid Id, string GameId, string Status, long Version, int PlayerCount, DateTimeOffset UpdatedAt, DateTimeOffset? Deadline);
public sealed record GameMaintenanceResult(int RoomsUpdated, int ExpiredTickets, int ClosedInvitations);

public sealed class GameRequestException(int statusCode, string message, Exception? innerException = null) : Exception(message, innerException)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class GameRoomService(GamesDbContext db, TimeProvider timeProvider, WalletPayments? payments = null)
{
    private const string Lobby = "lobby";
    private const string Playing = "playing";
    private const string Complete = "complete";
    private const string Expired = "expired";
    private const string RoomAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Random MatchRandom = new SecureGameRandom();

    private DateTimeOffset Now => timeProvider.GetUtcNow();

    private IQueryable<GameRoom> FullRooms => db.Rooms
        .Include(room => room.Participants)
        .Include(room => room.Snapshot)
        .Include(room => room.Result);

    public async Task<GameRoomView> CreateAsync(GameIdentity user, CreateGameRoom request, CancellationToken ct)
    {
        var game = GameCatalog.Find(request.GameId) ?? throw Invalid("Choose an available game.");
        if (request.Solo && !game.SupportsSolo) throw Invalid("This game needs another player.");
        if (!request.Solo && game.MaxPlayers == 1) throw Invalid("This game is for solo play.");
        if (request.TurnSeconds is < 15 or > 180 || request.LobbyMinutes is < 2 or > 60 || request.GraceSeconds is < 30 or > 300)
            throw Invalid("Select a 15–180 second turn timer, 2–60 minute lobby and 30–300 second reconnection grace period.");

        var now = Now;
        await RequireCreationCapacityAsync(user.OwnerId, now, ct);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var room = NewRoom(game.Id, request, user, now);
            db.Rooms.Add(room);

            try
            {
                await db.SaveChangesAsync(ct);
                return View(room, 0);
            }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_game_rooms_Code" })
            {
                db.ChangeTracker.Clear();
            }
        }
        throw new GameRequestException(503, "A room code could not be assigned. Try again.");
    }

    public async Task<GameRoomView[]> ListAsync(GameIdentity user, DateTimeOffset? before, Guid? beforeId, CancellationToken ct)
    {
        var now = Now;
        var query = FullRooms.AsNoTracking().Where(room =>
            !(room.Status == Lobby && room.Deadline <= now)
            && room.Participants.Any(player => player.CredentialId == user.CredentialId));
        if (before is not null)
        {
            var id = beforeId ?? Guid.Empty;
            query = query.Where(room => room.UpdatedAt < before || (room.UpdatedAt == before && room.Id.CompareTo(id) < 0));
        }
        var rooms = await query.OrderByDescending(room => room.UpdatedAt).ThenByDescending(room => room.Id).Take(30).ToArrayAsync(ct);
        return rooms.Select(room => View(room, Player(room, user).Slot)).ToArray();
    }

    public async Task<GameRoomView> GetAsync(GameIdentity user, Guid roomId, CancellationToken ct)
    {
        var room = await FindAsync(roomId, ct);
        var player = Player(room, user);
        if (AdvanceDeadline(room)) await SaveAsync(ct);
        return View(room, player.Slot);
    }

    public async Task<GameRoomView> JoinAsync(GameIdentity user, string? code, CancellationToken ct)
    {
        var normalized = code?.Trim().ToUpperInvariant() ?? "";
        if (normalized.Length != 7 || normalized.Any(value => !RoomAlphabet.Contains(value))) throw Missing();
        var room = await FullRooms.SingleOrDefaultAsync(candidate => candidate.Code == normalized, ct) ?? throw Missing();
        return await JoinRoomAsync(user, room, null, ct);
    }

    private async Task<GameRoomView> JoinRoomAsync(GameIdentity user, GameRoom room, GameInvitation? invite, CancellationToken ct)
    {
        var player = room.Participants.SingleOrDefault(candidate => candidate.OwnerId == user.OwnerId);
        if (player is not null)
        {
            if (player.CredentialId != user.CredentialId) throw Conflict("Use a resume ticket to switch credentials in this room.");
            if (player.Forfeited) throw Conflict("You have already forfeited this room.");
            if (invite is not null)
            {
                invite.Status = "accepted";
                await SaveAsync(ct);
            }
            if (AdvanceDeadline(room)) await SaveAsync(ct);
            return View(room, player.Slot);
        }
        await RequireLobbyAsync(room, ct);
        if (room.Solo) throw Conflict("This room is reserved for solo play.");
        var definition = GameCatalog.Find(room.GameId)!;
        if (room.Participants.Count >= definition.MaxPlayers) throw Conflict("This room is full.");

        int slot = Enumerable.Range(0, definition.MaxPlayers).First(candidate => room.Participants.All(row => row.Slot != candidate));
        player = NewPlayer(room.Id, user, slot);
        room.Participants.Add(player);
        db.Participants.Add(player);
        if (invite is not null) invite.Status = "accepted";
        Touch(room);
        await SaveAsync(ct);
        return View(room, slot);
    }

    public async Task<GameRoomView> ReadyAsync(GameIdentity user, Guid id, bool ready, CancellationToken ct)
    {
        var room = await FindAsync(id, ct);
        var player = Player(room, user);
        await RequireLobbyAsync(room, ct);
        if (player.Ready == ready) return View(room, player.Slot);
        player.Ready = ready;
        Touch(room);
        await SaveAsync(ct);
        return View(room, player.Slot);
    }

    public async Task<GameRoomView> StartAsync(GameIdentity user, Guid id, CancellationToken ct, Guid? quoteVersion = null)
    {
        var room = await FindAsync(id, ct);
        var player = Player(room, user);
        if (room.HostSlot != player.Slot) throw Forbidden("Only the room host can start a game.");
        if (room.Status == Playing) return View(room, player.Slot);
        await RequireLobbyAsync(room, ct);
        var active = ActiveSlots(room);
        if ((!room.Solo && active.Length < GameCatalog.Find(room.GameId)!.MinPlayers)
            || room.Participants.Any(candidate => !candidate.Ready))
            throw Conflict("The minimum number of players must join and everyone must be ready.");

        await using var transaction = payments is null ? null : await db.Database.BeginTransactionAsync(ct);
        if (payments is not null)
        {
            var owners = room.Participants.Where(p => !p.Bot && !p.Forfeited).Select(p => p.OwnerId).ToArray();
            if (owners.Any(owner => owner is null))
                throw Conflict("Every player needs an active account to start.");
            var players = owners.Select(owner => owner!.Value).ToArray();
            try { await payments.ChargeGameAsync(db, room.Id, players, quoteVersion, ct); }
            catch (WalletProblem failure) { throw new GameRequestException(failure.Status, failure.Message, failure); }
        }
        room.Status = Playing;
        var now = Now;
        var state = GameRules.Create(room.GameId, active.Max() + 1, active, MatchRandom, now, room.TurnSeconds);
        room.Deadline = room.GameId == GameCatalog.Sudoku ? null
            : state.Typing?.EndsAt ?? state.Reaction?.EndsAt ?? now.AddSeconds(room.TurnSeconds);
        Touch(room);
        AdvanceBots(room, state, active);
        SetSnapshot(room, state);
        await SaveAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return View(room, player.Slot, state);
    }

    public async Task AwaitReactionSignalAsync(GameIdentity user, Guid id, CancellationToken ct)
    {
        var room = await FindAsync(id, ct);
        var player = Player(room, user);
        var round = ReadState(room)?.Reaction;
        if (round is null || room.Status != Playing || player.Forfeited || round.Results[player.Slot] is not null)
            throw Conflict("This reaction round is unavailable.");
        var wait = round.SignalAt - Now;
        if (wait > TimeSpan.FromSeconds(6))
            throw Conflict("The signal is not available yet.");
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, timeProvider, ct);
            db.ChangeTracker.Clear();
            room = await FindAsync(id, ct);
            player = Player(room, user);
            round = ReadState(room)?.Reaction;
        }
        var issued = Now;
        if (round is null || room.Status != Playing || player.Forfeited || round.Results[player.Slot] is not null
            || issued < round.SignalAt || issued >= round.EndsAt)
            throw Conflict("This reaction round is unavailable.");

        // The first signal release is stable across transport retries and cross-mode room resumption.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO games.reaction_signals ("RoomId", "Slot", "IssuedAt")
            VALUES ({room.Id}, {player.Slot}, {issued})
            ON CONFLICT ("RoomId", "Slot") DO NOTHING
            """, ct);
    }

    public Task<GameRoomView> MoveAsync(GameIdentity user, Guid id, SubmitGameMove request, CancellationToken ct)
    {
        int textLimit = request.Action switch { "typing-done" => GameRules.MaxTypingLength, "draw-ink" => 220, _ => 32 };
        if (request.MoveId == Guid.Empty || request.Version < 1 || request.Action is null
            || request.Action.Length > 12 || request.Text?.Length > textLimit ||
            (request.Text is not null && request.Action is not ("guess" or "board-move" or "claim-draw" or "typing-done" or "draw-ink" or "draw-guess")))
            throw Invalid("Supply a move ID, room version and valid move.");
        return ApplyMoveAsync(user, id, request, Now, 0, ct);
    }

    private async Task<GameRoomView> ApplyMoveAsync(GameIdentity user, Guid id, SubmitGameMove request,
        DateTimeOffset receivedAt, int attempt, CancellationToken ct)
    {
        var room = await FindAsync(id, ct);
        var player = Player(room, user);
        if (await IsRetryAsync(id, user, request, ct))
        {
            db.ChangeTracker.Clear();
            return await GetAsync(user, id, ct);
        }
        bool parallel = GameRules.IsParallel(room.GameId);
        if (AdvanceDeadline(room, parallel ? receivedAt : null)) await SaveAsync(ct);
        if (room.Status != Playing || player.Forfeited) throw Conflict("This player can no longer make moves.");
        if (!parallel && room.Version != request.Version || request.Version > room.Version)
            throw Conflict("The room changed. Refresh the board and try again.");
        var state = ReadState(room)!;
        var drawingRound = state.Drawing?.Number;
        var active = ActiveSlots(room);
        DateTimeOffset? signalIssuedAt = state.Reaction is null ? null :
            await db.ReactionSignals.AsNoTracking().Where(signal => signal.RoomId == id && signal.Slot == player.Slot)
                .Select(signal => (DateTimeOffset?)signal.IssuedAt).SingleOrDefaultAsync(ct);
        string? error = GameRules.Apply(room.GameId, state, player.Slot, new(request.Action, request.Index, request.Text),
            active, MatchRandom, receivedAt, signalIssuedAt);
        if (error is not null) throw Invalid(error);

        db.Moves.Add(new()
        {
            Id = Guid.NewGuid(), RoomId = id, OperationId = request.MoveId, ActorCredentialId = user.CredentialId,
            Slot = player.Slot, Version = room.Version + 1, Action = request.Action, Index = request.Index,
            Text = MoveText(request), CreatedAt = receivedAt
        });
        bool wasInGrace = player.LastMissedAt is not null;
        player.MissedTurns = 0;
        player.LastMissedAt = null;
        AdvanceBots(room, state, active);
        Touch(room);
        if (state.Complete)
        {
            CompleteRoom(room, state, "finished");
        }
        else if (state.Drawing is not null ? drawingRound != state.Drawing.Number : !parallel && room.GameId != GameCatalog.Sudoku &&
            (state.TurnSlot != player.Slot || wasInGrace ||
             (room.GameId != GameCatalog.Checkers &&
              (room.GameId != GameCatalog.Ludo || request.Action != "roll" || state.TurnAction != "move"))))
        {
            room.Deadline = Now.AddSeconds(room.TurnSeconds);
        }
        SetSnapshot(room, state);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException errorSaving) when (errorSaving is DbUpdateConcurrencyException ||
            errorSaving.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            if (await IsRetryAsync(id, user, request, ct)) return await GetAsync(user, id, ct);
            if (parallel && attempt < 12 && errorSaving is DbUpdateConcurrencyException)
                return await ApplyMoveAsync(user, id, request, receivedAt, attempt + 1, ct);
            throw Conflict("The room changed. Refresh the board and try again.");
        }
        return View(room, player.Slot, state);
    }

    public async Task<GameRoomView> LeaveAsync(GameIdentity user, Guid id, CancellationToken ct)
    {
        var room = await FindAsync(id, ct);
        var player = Player(room, user);
        if (AdvanceDeadline(room)) await SaveAsync(ct);
        if (room.Status is Complete or Expired || player.Forfeited) return View(room, player.Slot);
        if (room.Status == Lobby)
        {
            room.Participants.Remove(player);
            db.Participants.Remove(player);
            var remaining = room.Participants.Where(candidate => !candidate.Bot).OrderBy(candidate => candidate.Slot).ToArray();
            if (remaining.Length == 0) ExpireRoom(room);
            else if (player.Slot == room.HostSlot) room.HostSlot = remaining[0].Slot;
            Touch(room);
            await SaveAsync(ct);
            return View(room, player.Slot);
        }

        var state = ReadState(room)!;
        player.Forfeited = true;
        ResolveForfeit(room, state, player, "forfeit");
        Touch(room);
        SetSnapshot(room, state);
        await SaveAsync(ct);
        return View(room, player.Slot, state);
    }

    public async Task<(GameRoomView Room, long SourceVersion)> RematchAsync(GameIdentity user, Guid id, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var source = await FindAsync(id, ct);
                _ = Player(source, user);
                if (AdvanceDeadline(source)) await SaveAsync(ct);
                if (source.Status != Complete) throw Conflict("Finish the game before requesting a rematch.");
                if (source.Result?.Reason == "moderated") throw Conflict("This room was ended by a moderator.");

                if (source.RematchRoomId is Guid rematchId)
                {
                    var existing = await FindAsync(rematchId, ct);
                    if (AdvanceDeadline(existing)) await SaveAsync(ct);
                    if (existing.Status != Expired)
                    {
                        if (existing.Status != Lobby && existing.Participants.All(player => player.OwnerId != user.OwnerId))
                            throw Conflict("The rematch has already started. Create a new room to play another game.");
                        return (await JoinRoomAsync(user, existing, null, ct), source.Version);
                    }
                }

                var now = Now;
                await RequireCreationCapacityAsync(user.OwnerId, now, ct);
                var request = new CreateGameRoom(source.GameId, source.Solo, source.TurnSeconds, source.LobbyMinutes, source.GraceSeconds);
                var next = NewRoom(source.GameId, request, user, now);
                source.RematchRoomId = next.Id;
                Touch(source);
                db.Rooms.Add(next);
                await SaveAsync(ct);
                return (View(next, 0), source.Version);
            }
            catch (GameRequestException error) when (error.InnerException is DbUpdateException)
            {
                db.ChangeTracker.Clear();
            }
        }
        throw Conflict("The rematch changed. Try opening it again.");
    }

    public async Task<GameResumeView> CreateResumeTicketAsync(GameIdentity user, Guid id, CancellationToken ct)
    {
        var room = await FindAsync(id, ct);
        var player = Player(room, user);
        if (AdvanceDeadline(room)) await SaveAsync(ct);
        if (room.Status is not (Lobby or Playing) || player.Forfeited) throw Conflict("This room can no longer be resumed.");

        var now = Now;
        var active = await db.ResumeTickets.CountAsync(row => row.ParticipantId == player.Id && row.ExpiresAt > now && row.ConsumedAt == null, ct);
        if (active >= 3) throw new GameRequestException(429, "Wait for an existing resume ticket to expire.");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expiry = now.AddMinutes(5);
        db.ResumeTickets.Add(new()
        {
            Id = Guid.NewGuid(), RoomId = id, ParticipantId = player.Id, OwnerId = user.OwnerId,
            IssuerCredentialId = user.CredentialId, Digest = Digest(token), ExpiresAt = expiry
        });
        Touch(room);
        await SaveAsync(ct);
        return new(token, expiry);
    }

    public async Task<GameRoomView> ResumeAsync(GameIdentity user, string? token, CancellationToken ct)
    {
        if (token?.Length != 64) throw Missing("This resume ticket is invalid or expired.");
        var digest = Digest(token);
        var now = Now;
        var ticket = await db.ResumeTickets.SingleOrDefaultAsync(row => row.Digest == digest && row.ConsumedAt == null
            && row.ExpiresAt > now && row.OwnerId == user.OwnerId && row.IssuerCredentialId != user.CredentialId, ct)
            ?? throw Missing("This resume ticket is invalid or expired.");
        var room = await FindAsync(ticket.RoomId, ct);
        if (AdvanceDeadline(room)) await SaveAsync(ct);
        var player = room.Participants.SingleOrDefault(row => row.Id == ticket.ParticipantId && row.OwnerId == user.OwnerId
            && row.CredentialId == ticket.IssuerCredentialId);
        if (room.Status is not (Lobby or Playing) || player is null || player.Forfeited)
            throw Conflict("This room can no longer be resumed.");

        ticket.ConsumedAt = now;
        player.CredentialId = user.CredentialId;
        player.Nickname = user.Nickname;
        Touch(room);
        await SaveAsync(ct);
        return View(room, player.Slot);
    }

    public async Task<GameInviteView[]> InvitationsAsync(GameIdentity user, CancellationToken ct)
    {
        var now = Now;
        return await db.Invitations.AsNoTracking()
            .Where(invite => invite.ToCredentialId == user.CredentialId && invite.Status == "pending" && invite.ExpiresAt > now
                && invite.Room.Status == Lobby && invite.Room.Deadline > now)
            .OrderByDescending(invite => invite.CreatedAt).Take(40)
            .Select(invite => new GameInviteView(invite.Id, invite.RoomId, invite.Room.GameId, invite.FromNickname, invite.CreatedAt, invite.ExpiresAt))
            .ToArrayAsync(ct);
    }

    public async Task<GameInviteView> InviteAsync(GameIdentity user, Guid roomId, Guid recipient, CancellationToken ct)
    {
        var room = await FindAsync(roomId, ct);
        _ = Player(room, user);
        await RequireLobbyAsync(room, ct);
        if (room.Solo || room.Participants.Count >= GameCatalog.Find(room.GameId)!.MaxPlayers)
            throw Conflict("This lobby has no open player slots.");
        if (room.Participants.Any(row => row.CredentialId == recipient)) throw Invalid("This player is already in the room.");
        var now = Now;
        var invite = await db.Invitations.SingleOrDefaultAsync(row => row.RoomId == roomId && row.ToCredentialId == recipient
            && row.Status == "pending" && row.ExpiresAt > now, ct);
        if (invite is not null) return InviteView(invite, room.GameId);
        if (await db.Invitations.CountAsync(row => row.FromCredentialId == user.CredentialId && row.CreatedAt > now.AddHours(-1), ct) >= 25)
            throw new GameRequestException(429, "Try sending more invitations later.");

        invite = new()
        {
            Id = Guid.NewGuid(), RoomId = roomId, FromCredentialId = user.CredentialId, ToCredentialId = recipient,
            FromNickname = user.Nickname, CreatedAt = now, ExpiresAt = room.Deadline!.Value
        };
        db.Invitations.Add(invite);
        Touch(room);
        await SaveAsync(ct);
        return InviteView(invite, room.GameId);
    }

    public async Task<GameRoomView?> ResolveInvitationAsync(GameIdentity user, Guid id, bool accept, CancellationToken ct)
    {
        var now = Now;
        var invite = await db.Invitations.SingleOrDefaultAsync(row => row.Id == id && row.ToCredentialId == user.CredentialId
            && (row.Status == "pending" || (accept && row.Status == "accepted")) && row.ExpiresAt > now, ct) ?? throw Missing();
        if (accept)
        {
            return await JoinRoomAsync(user, await FindAsync(invite.RoomId, ct), invite, ct);
        }
        invite.Status = "declined";
        await SaveAsync(ct);
        return null;
    }

    public async Task<GameStatsView> StatsAsync(GameIdentity user, CancellationToken ct)
    {
        var finished = db.Results.AsNoTracking().Where(row => row.Reason != "moderated").Join(db.Participants.AsNoTracking().Where(row => row.CredentialId == user.CredentialId),
            result => result.RoomId, player => player.RoomId, (result, player) => new { Result = result, Player = player })
            .Join(db.Rooms.AsNoTracking(), match => match.Result.RoomId, room => room.Id, (match, room) => new
            {
                room.GameId,
                Won = !match.Player.Forfeited && match.Result.WinnerSlots.Length == 1 && match.Result.WinnerSlots.Contains(match.Player.Slot),
                Draw = !match.Player.Forfeited && (match.Result.WinnerSlots.Length == 0
                    || (match.Result.WinnerSlots.Length > 1 && match.Result.WinnerSlots.Contains(match.Player.Slot)))
            });

        var rows = await finished.GroupBy(row => row.GameId).Select(group => new
        {
            GameId = group.Key, Played = group.Count(), Wins = group.Count(row => row.Won), Draws = group.Count(row => row.Draw)
        }).ToArrayAsync(ct);
        var stats = rows.ToDictionary(row => row.GameId, row => new GameTotals(row.Played, row.Wins, row.Played - row.Wins - row.Draws, row.Draws));
        return new(stats.Values.Sum(row => row.Played), stats.Values.Sum(row => row.Wins), stats.Values.Sum(row => row.Losses),
            stats.Values.Sum(row => row.Draws), stats);
    }

    public async Task<AdminGameOverview> OverviewAsync(CancellationToken ct)
    {
        var now = Now;
        var day = now.AddDays(-1);
        var open = await db.Rooms.AsNoTracking().Where(room => room.Deadline > now && (room.Status == Lobby || room.Status == Playing))
            .GroupBy(room => room.GameId).Select(group => new { GameId = group.Key, Count = group.Count() }).ToArrayAsync(ct);
        int created = await db.Rooms.CountAsync(room => room.CreatedAt >= day, ct);
        int completed = await db.Results.CountAsync(row => row.CompletedAt >= day && row.Reason != "moderated", ct);
        return new(open.Sum(row => row.Count), created, completed, open.ToDictionary(row => row.GameId, row => row.Count));
    }

    public Task<AdminGameRoom[]> AdminRoomsAsync(DateTimeOffset? before, Guid? beforeId, CancellationToken ct) =>
        ListAdminRoomsAsync(db.Rooms.AsNoTracking(), before, beforeId, ct);

    public Task<AdminGameRoom[]> OwnerRoomsAsync(Guid ownerId, DateTimeOffset? before, Guid? beforeId, CancellationToken ct) =>
        ListAdminRoomsAsync(db.Rooms.AsNoTracking().Where(room => room.Participants.Any(player => player.OwnerId == ownerId)), before, beforeId, ct);

    private static Task<AdminGameRoom[]> ListAdminRoomsAsync(
        IQueryable<GameRoom> query, DateTimeOffset? before, Guid? beforeId, CancellationToken ct)
    {
        if (before is not null)
        {
            var id = beforeId ?? Guid.Empty;
            query = query.Where(room => room.UpdatedAt < before || (room.UpdatedAt == before && room.Id.CompareTo(id) < 0));
        }
        return query.OrderByDescending(room => room.UpdatedAt).ThenByDescending(room => room.Id).Take(30)
            .Select(room => new AdminGameRoom(room.Id, room.GameId, room.Status, room.Version,
                room.Participants.Count(player => player.CredentialId != null), room.UpdatedAt, room.Deadline)).ToArrayAsync(ct);
    }

    public async Task<GameRoomView> ModerateRoomAsync(Guid id, Guid adminCredential, Guid adminSession, CancellationToken ct)
    {
        var room = await FindAsync(id, ct);
        if (room.Status is Complete or Expired) return View(room, -1);
        var state = ReadState(room);
        if (state is null) ExpireRoom(room);
        else
        {
            GameRules.Finish(state, []);
            CompleteRoom(room, state, "moderated");
        }
        Touch(room);
        if (state is not null) SetSnapshot(room, state);
        db.ModerationActions.Add(new()
        {
            Id = Guid.NewGuid(), RoomId = room.Id, AdminCredentialId = adminCredential, AdminSessionId = adminSession,
            Action = "end-room", CreatedAt = Now
        });
        await SaveAsync(ct);
        return View(room, -1, state);
    }

    public Task<string[]> ActiveCredentialsAsync(Guid roomId, CancellationToken ct) => db.Participants.AsNoTracking()
        .Where(row => row.RoomId == roomId && row.CredentialId != null && !row.Forfeited)
        .Select(row => row.CredentialId!.Value.ToString()).ToArrayAsync(ct);

    public async Task<GameMaintenanceResult> MaintainAsync(CancellationToken ct)
    {
        var now = Now;
        var ids = await db.Rooms.AsNoTracking().Where(row => row.Deadline <= now && (row.Status == Playing || row.Status == Lobby))
            .OrderBy(row => row.Deadline).Take(24).Select(row => row.Id).ToArrayAsync(ct);
        int changed = 0;
        foreach (Guid id in ids)
        {
            var room = await FindAsync(id, ct);
            if (AdvanceDeadline(room))
            {
                try
                {
                    changed += await db.SaveChangesAsync(ct) > 0 ? 1 : 0;
                }
                catch (DbUpdateConcurrencyException)
                {
                    // Another instance advanced the room.
                }
            }
            db.ChangeTracker.Clear();
        }

        var ticketIds = await db.ResumeTickets.Where(row => row.ExpiresAt <= now.AddHours(-1))
            .OrderBy(row => row.ExpiresAt).Take(250).Select(row => row.Id).ToArrayAsync(ct);
        int deletedTickets = await db.ResumeTickets.Where(row => ticketIds.Contains(row.Id)).ExecuteDeleteAsync(ct);
        var inviteIds = await db.Invitations.Where(row => row.ExpiresAt <= now.AddDays(-7))
            .OrderBy(row => row.ExpiresAt).Take(250).Select(row => row.Id).ToArrayAsync(ct);
        int deletedInvites = await db.Invitations.Where(row => inviteIds.Contains(row.Id)).ExecuteDeleteAsync(ct);
        return new(changed, deletedTickets, deletedInvites);
    }

    private Task<bool> IsRetryAsync(Guid roomId, GameIdentity user, SubmitGameMove request, CancellationToken ct) =>
        RetryAsync(roomId, user.CredentialId, request, ct);

    private async Task<bool> RetryAsync(Guid roomId, Guid credential, SubmitGameMove request, CancellationToken ct)
    {
        var previous = await db.Moves.AsNoTracking().SingleOrDefaultAsync(row => row.RoomId == roomId && row.OperationId == request.MoveId, ct);
        if (previous is null) return false;
        if (previous.ActorCredentialId != credential || previous.Action != request.Action || previous.Index != request.Index || previous.Text != MoveText(request))
            throw Conflict("This move ID has already been used.");
        return true;
    }

    private async Task RequireCreationCapacityAsync(Guid ownerId, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Rooms.CountAsync(room => (room.Status == Lobby || room.Status == Playing)
            && room.UpdatedAt > now.AddHours(-2)
            && room.Participants.Any(player => player.OwnerId == ownerId && !player.Forfeited), ct) >= 10)
            throw new GameRequestException(429, "Leave an active room before creating another.");
    }

    private static GameRoom NewRoom(string gameId, CreateGameRoom request, GameIdentity user, DateTimeOffset now)
    {
        Span<char> code = stackalloc char[7];
        RandomNumberGenerator.GetItems(RoomAlphabet.AsSpan(), code);
        var room = new GameRoom
        {
            Id = Guid.NewGuid(), Code = new string(code), GameId = gameId, Version = 1, Solo = request.Solo,
            TurnSeconds = request.TurnSeconds, GraceSeconds = request.GraceSeconds, LobbyMinutes = request.LobbyMinutes,
            CreatedAt = now, UpdatedAt = now, Deadline = now.AddMinutes(request.LobbyMinutes)
        };
        room.Participants.Add(NewPlayer(room.Id, user, 0));
        if (request.Solo && !GameRules.IsParallel(gameId) &&
            gameId is not (GameCatalog.WordPuzzle or GameCatalog.MemoryMatch or GameCatalog.FriendsQuiz or GameCatalog.Sudoku or GameCatalog.DrawAndGuess))
            room.Participants.Add(new GameParticipant
            {
                Id = Guid.NewGuid(), RoomId = room.Id, Slot = 1, Nickname = "Computer", Ready = true
            });
        return room;
    }

    private static GameParticipant NewPlayer(Guid roomId, GameIdentity user, int slot) => new()
    {
        Id = Guid.NewGuid(), RoomId = roomId, Slot = slot, OwnerId = user.OwnerId, CredentialId = user.CredentialId,
        Nickname = user.Nickname
    };

    private async Task<GameRoom> FindAsync(Guid id, CancellationToken ct) =>
        await FullRooms.SingleOrDefaultAsync(room => room.Id == id, ct) ?? throw Missing();

    private static GameParticipant Player(GameRoom room, GameIdentity user) =>
        room.Participants.SingleOrDefault(row => row.CredentialId == user.CredentialId && row.OwnerId == user.OwnerId) ?? throw Missing();

    private async Task RequireLobbyAsync(GameRoom room, CancellationToken ct)
    {
        if (AdvanceDeadline(room)) await SaveAsync(ct);
        if (room.Status != Lobby) throw Conflict("This room is no longer an open lobby.");
    }

    private bool AdvanceDeadline(GameRoom room, DateTimeOffset? observedAt = null)
    {
        var now = observedAt ?? Now;
        if (room.Deadline is not DateTimeOffset deadline || deadline > now) return false;
        if (room.Status == Lobby)
        {
            ExpireRoom(room);
            Touch(room);
            return true;
        }
        if (room.Status != Playing) return false;

        var state = ReadState(room)!;
        if (GameRules.IsParallel(room.GameId))
        {
            GameRules.FinishParallel(room.GameId, state, ActiveSlots(room));
            CompleteRoom(room, state, "finished");
            Touch(room);
            SetSnapshot(room, state);
            return true;
        }
        var player = room.Participants.Single(candidate => candidate.Slot == state.TurnSlot);
        if (room.GameId is GameCatalog.Chess or GameCatalog.Checkers)
        {
            // These board games cannot pass a turn. A disconnected player retains the
            // board and move until the grace deadline, including a forced capture chain.
            var graceDeadline = (player.LastMissedAt ?? deadline).AddSeconds(room.GraceSeconds);
            player.LastMissedAt ??= deadline;
            if (graceDeadline <= now)
            {
                player.Forfeited = true;
                ResolveForfeit(room, state, player, "timeout");
            }
            else
                room.Deadline = graceDeadline;
            Touch(room);
            SetSnapshot(room, state);
            return true;
        }
        player.MissedTurns++;
        player.LastMissedAt ??= deadline;
        if (deadline.AddSeconds(room.GraceSeconds + room.TurnSeconds * room.Participants.Count) < now
            || (player.MissedTurns >= 2 && player.LastMissedAt.Value.AddSeconds(room.GraceSeconds) <= now))
        {
            player.Forfeited = true;
            ResolveForfeit(room, state, player, "timeout");
        }
        else
        {
            int[] active = ActiveSlots(room);
            GameRules.SkipTurn(room.GameId, state, active);
            AdvanceBots(room, state, active);
            if (state.Complete) CompleteRoom(room, state, "finished");
            else room.Deadline = now.AddSeconds(room.TurnSeconds);
        }
        Touch(room);
        SetSnapshot(room, state);
        return true;
    }

    private void ResolveForfeit(GameRoom room, GameState state, GameParticipant departed, string reason)
    {
        var active = ActiveSlots(room);
        if (state.WildCards is { } cards)
        {
            cards.Discard.AddRange(cards.Hands[departed.Slot]);
            cards.Hands[departed.Slot].Clear();
        }
        if (GameRules.IsParallel(room.GameId))
        {
            if (GameRules.IsParallelRoundDone(room.GameId, state, active))
            {
                GameRules.FinishParallel(room.GameId, state, active);
                CompleteRoom(room, state, reason);
            }
            return;
        }
        if (active.Length <= 1 || room.Participants.All(player => player.Bot || player.Forfeited))
        {
            GameRules.Finish(state, active);
            CompleteRoom(room, state, reason);
        }
        else if (state.TurnSlot == departed.Slot)
        {
            GameRules.SkipTurn(room.GameId, state, active);
            AdvanceBots(room, state, active);
            if (state.Complete) CompleteRoom(room, state, reason);
            else room.Deadline = Now.AddSeconds(room.TurnSeconds);
        }
    }

    private void AdvanceBots(GameRoom room, GameState state, IReadOnlyList<int> active)
    {
        int safetyLimit = 128;
        while (!state.Complete && room.Participants.Single(player => player.Slot == state.TurnSlot).Bot)
        {
            var move = GameRules.BotMove(room.GameId, state, state.TurnSlot, MatchRandom);
            db.Moves.Add(new()
            {
                Id = Guid.NewGuid(), RoomId = room.Id, OperationId = Guid.NewGuid(), Slot = state.TurnSlot,
                Version = room.Version + 1, Action = move.Action, Index = move.Index, Text = move.Text, CreatedAt = Now
            });
            if (GameRules.Apply(room.GameId, state, state.TurnSlot, move, active, MatchRandom) is { } error)
                throw new InvalidOperationException($"Computer played an invalid action. {error}");
            if (--safetyLimit == 0) throw new InvalidOperationException("A computer turn exceeded its action limit.");
        }
    }

    // Rules receive Random so tests can supply deterministic dice and shuffles.
    private sealed class SecureGameRandom : Random
    {
        public override int Next() => Next(int.MaxValue);
        public override int Next(int maxValue) => Next(0, maxValue);
        public override int Next(int minValue, int maxValue) =>
            minValue == maxValue ? minValue : RandomNumberGenerator.GetInt32(minValue, maxValue);
    }

    private void CompleteRoom(GameRoom room, GameState state, string reason)
    {
        room.Status = Complete;
        room.Deadline = null;
        room.Result = new()
        {
            Id = Guid.NewGuid(), RoomId = room.Id, WinnerSlots = state.WinnerSlots, Scores = state.Scores,
            CompletedAt = Now, Reason = reason
        };
        db.Results.Add(room.Result);
    }

    private static void ExpireRoom(GameRoom room)
    {
        room.Status = Expired;
        room.Deadline = null;
    }

    private void SetSnapshot(GameRoom room, GameState state)
    {
        if (room.Snapshot is null)
        {
            room.Snapshot = new() { Id = Guid.NewGuid(), RoomId = room.Id };
            db.Snapshots.Add(room.Snapshot);
        }
        room.Snapshot.Version = room.Version;
        room.Snapshot.State = JsonSerializer.Serialize(state, Json);
    }

    private static GameState? ReadState(GameRoom room) =>
        room.Snapshot is null ? null : JsonSerializer.Deserialize<GameState>(room.Snapshot.State, Json);

    private void Touch(GameRoom room)
    {
        room.Version++;
        room.UpdatedAt = Now;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException ||
            error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new GameRequestException(409, "The room changed. Refresh and try again.", error);
        }
    }

    private static int[] ActiveSlots(GameRoom room) => room.Participants.Where(player => !player.Forfeited).Select(player => player.Slot)
        .Order().ToArray();

    private GameRoomView View(GameRoom room, int mySlot, GameState? state = null)
    {
        state ??= ReadState(room);
        return new(room.Id, room.Code, room.GameId, room.Version, room.Status, room.Solo,
            room.Participants.OrderBy(row => row.Slot).Select(row => new GamePlayerView(row.Slot, row.Nickname, row.Ready, row.Forfeited, row.Bot)).ToArray(),
            mySlot, room.HostSlot, room.Status == Playing && !GameRules.IsParallel(room.GameId) ? state?.TurnSlot : null,
            room.Deadline, room.TurnSeconds, room.GraceSeconds, state is null ? null : GameRules.View(room.GameId, state, Now, mySlot), state?.WinnerSlots ?? [],
            room.Result?.Reason, room.UpdatedAt, Now, room.RematchRoomId);
    }

    private static GameInviteView InviteView(GameInvitation row, string gameId) =>
        new(row.Id, row.RoomId, gameId, row.FromNickname, row.CreatedAt, row.ExpiresAt);

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string? MoveText(SubmitGameMove move) =>
        move.Action is "typing-done" or "draw-guess" or "draw-ink" && move.Text is not null ? Digest(move.Text)[..32] : move.Text;
    private static GameRequestException Conflict(string message) => new(409, message);
    private static GameRequestException Invalid(string message) => new(400, message);
    private static GameRequestException Forbidden(string message) => new(403, message);
    private static GameRequestException Missing(string message = "This room or invitation is unavailable.") => new(404, message);
}
