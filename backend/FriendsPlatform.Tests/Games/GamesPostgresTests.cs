using FriendsPlatform.Domain.Games;
using FriendsPlatform.Infrastructure.Games;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Tests.Games;

public sealed class GamesPostgresTests
{
    [GamesDatabaseFact]
    public async Task ReactionSignalIsAuthorizedAndItsFirstDeliveryStampSurvivesRetries()
    {
        await WithDatabaseAsync(async options =>
        {
            var first = MakePlayer("First");
            var second = MakePlayer("Second");
            var clock = new MutableClock(DateTimeOffset.UtcNow);
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, clock);
            var lobby = await rooms.CreateAsync(first, new(GameCatalog.ReactionChallenge), default);
            await rooms.JoinAsync(second, lobby.Code, default);
            await rooms.ReadyAsync(first, lobby.Id, true, default);
            await rooms.ReadyAsync(second, lobby.Id, true, default);
            var game = await rooms.StartAsync(first, lobby.Id, default);
            await Assert.ThrowsAsync<GameRequestException>(() => rooms.AwaitReactionSignalAsync(MakePlayer("Visitor"), game.Id, default));
            game = await rooms.MoveAsync(first, game.Id, new(Guid.NewGuid(), game.Version, "react"), default);
            Assert.True(game.State!.Reaction!.Results.Single().FalseStart);

            clock.AdvanceSeconds(7);
            await rooms.AwaitReactionSignalAsync(second, game.Id, default);
            var stamp = (await db.ReactionSignals.AsNoTracking().SingleAsync()).IssuedAt;
            clock.AdvanceSeconds(1);
            await rooms.AwaitReactionSignalAsync(second, game.Id, default);
            Assert.Equal(stamp, (await db.ReactionSignals.AsNoTracking().SingleAsync()).IssuedAt);
            await using var reopened = new GamesDbContext(options);
            var finish = await new GameRoomService(reopened, clock).MoveAsync(second, game.Id,
                new(Guid.NewGuid(), game.Version, "react"), default);
            Assert.Equal("complete", finish.Status);
            Assert.Equal([1], finish.WinnerSlots);
            Assert.NotNull(finish.State!.Reaction!.Results.Single(result => result.Slot == 1).ElapsedMs);
        });
    }

    [GamesDatabaseFact]
    public async Task TypingRoomCommitsIndependentSubmissionsAndKeepsRawAttemptsOutsideTheMoveHistory()
    {
        await WithDatabaseAsync(async options =>
        {
            var first = MakePlayer("First");
            var second = MakePlayer("Second");
            var clock = new MutableClock(DateTimeOffset.UtcNow);
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, clock);
            var lobby = await rooms.CreateAsync(first, new(GameCatalog.TypingChallenge), default);
            await rooms.JoinAsync(second, lobby.Code, default);
            await rooms.ReadyAsync(first, lobby.Id, true, default);
            await rooms.ReadyAsync(second, lobby.Id, true, default);
            var game = await rooms.StartAsync(first, lobby.Id, default);
            Assert.Null(game.State!.Typing!.Prompt);
            clock.AdvanceSeconds(10);
            string passage = (await rooms.GetAsync(first, lobby.Id, default)).State!.Typing!.Prompt!;
            var firstMove = new SubmitGameMove(Guid.NewGuid(), game.Version, "typing-done", Text: passage);
            var secondMove = new SubmitGameMove(Guid.NewGuid(), game.Version, "typing-done", Text: passage[..^1]);
            async Task<GameRoomView> Submit(GameIdentity player, SubmitGameMove move)
            {
                await using var connection = new GamesDbContext(options);
                return await new GameRoomService(connection, clock).MoveAsync(player, game.Id, move, default);
            }
            await Task.WhenAll(Submit(first, firstMove), Submit(second, secondMove));
            var retried = await Submit(first, firstMove);
            Assert.Equal("complete", retried.Status);
            Assert.Equal([0], retried.WinnerSlots);
            Assert.Equal(2, retried.State!.Typing!.Results.Length);
            Assert.All(await db.Moves.Where(row => row.RoomId == game.Id).ToArrayAsync(), row => Assert.Equal(32, row.Text!.Length));
        });
    }

    [GamesDatabaseFact]
    public async Task SudokuPersistsNotesAndProgressWithoutATurnDeadline()
    {
        await WithDatabaseAsync(async options =>
        {
            var owner = MakePlayer("Solver");
            var clock = new MutableClock(DateTimeOffset.UtcNow);
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, clock);
            await Assert.ThrowsAsync<GameRequestException>(() => rooms.CreateAsync(owner, new(GameCatalog.Sudoku), default));
            var puzzle = await rooms.CreateAsync(owner, new(GameCatalog.Sudoku, Solo: true), default);
            await rooms.ReadyAsync(owner, puzzle.Id, true, default);
            puzzle = await rooms.StartAsync(owner, puzzle.Id, default);
            Assert.Single(puzzle.Players);
            Assert.Null(puzzle.Deadline);
            puzzle = await rooms.MoveAsync(owner, puzzle.Id, new(Guid.NewGuid(), puzzle.Version, "set-level", 1), default);
            int cell = Array.IndexOf(puzzle.State!.Sudoku!.Givens, 0);
            puzzle = await rooms.MoveAsync(owner, puzzle.Id, new(Guid.NewGuid(), puzzle.Version, "note", cell * 10 + 2), default);
            Assert.Null(puzzle.Deadline);
            clock.AdvanceSeconds(240);
            await using var reopened = new GamesDbContext(options);
            puzzle = await new GameRoomService(reopened, clock).GetAsync(owner, puzzle.Id, default);
            Assert.Equal("playing", puzzle.Status);
            Assert.Equal(4, puzzle.State!.Sudoku!.Notes[cell]);
        });
    }

    [GamesDatabaseFact]
    public async Task StrategyRoomsPersistBoardStateAndChessKeepsItsTurnDuringGrace()
    {
        await WithDatabaseAsync(async options =>
        {
            var white = MakePlayer("White");
            var black = MakePlayer("Black");
            var clock = new MutableClock(DateTimeOffset.UtcNow);
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, clock);
            var chess = await rooms.CreateAsync(white, new(GameCatalog.Chess, TurnSeconds: 15, GraceSeconds: 30), default);
            await rooms.JoinAsync(black, chess.Code, default);
            await rooms.ReadyAsync(white, chess.Id, true, default);
            await rooms.ReadyAsync(black, chess.Id, true, default);
            chess = await rooms.StartAsync(white, chess.Id, default);
            Assert.Equal(20, chess.State!.Strategy!.Moves.Length);
            var move = chess.State.Strategy.Moves.Single(m => m.From == 52 && m.To == 36);
            var request = new SubmitGameMove(Guid.NewGuid(), chess.Version, "board-move", move.Index);
            chess = await rooms.MoveAsync(white, chess.Id, request, default);
            Assert.Equal(1, chess.TurnSlot);

            await using var reopened = new GamesDbContext(options);
            var recovered = new GameRoomService(reopened, clock);
            var persisted = await recovered.MoveAsync(white, chess.Id, request, default);
            Assert.Equal(chess.Version, persisted.Version);
            Assert.Equal(1, persisted.State!.Strategy!.Squares[36]);
            Assert.Single(await reopened.Moves.Where(row => row.RoomId == chess.Id).ToArrayAsync());
            clock.AdvanceSeconds(16);
            var grace = await recovered.GetAsync(black, chess.Id, default);
            Assert.Equal("playing", grace.Status);
            Assert.Equal(1, grace.TurnSlot);
            Assert.Equal(persisted.Deadline!.Value.AddSeconds(30), grace.Deadline);
            clock.AdvanceSeconds(30);
            var expired = await recovered.GetAsync(white, chess.Id, default);
            Assert.Equal("timeout", expired.ResultReason);
            Assert.Equal([0], expired.WinnerSlots);

            var checkers = await recovered.CreateAsync(white, new(GameCatalog.Checkers, Solo: true), default);
            await recovered.ReadyAsync(white, checkers.Id, true, default);
            checkers = await recovered.StartAsync(white, checkers.Id, default);
            Assert.Single(checkers.Players, player => player.Bot);
            var opening = checkers.State!.Strategy!.Moves[0];
            checkers = await recovered.MoveAsync(white, checkers.Id,
                new(Guid.NewGuid(), checkers.Version, "board-move", opening.Index), default);
            Assert.Equal(0, checkers.TurnSlot);
            Assert.Equal(2, await reopened.Moves.CountAsync(row => row.RoomId == checkers.Id));
        });
    }

    [GamesDatabaseFact]
    public async Task DiceSprintPersistsAnEightPlayerMatchAndRejectsANinthJoin()
    {
        await WithDatabaseAsync(async options =>
        {
            var players = Enumerable.Range(1, 8).Select(index => MakePlayer($"Player {index}")).ToArray();
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, TimeProvider.System);
            var lobby = await rooms.CreateAsync(players[0], new(GameCatalog.DiceSprint), default);
            foreach (var player in players.Skip(1))
                await rooms.JoinAsync(player, lobby.Code, default);
            var full = await Assert.ThrowsAsync<GameRequestException>(() => rooms.JoinAsync(MakePlayer("Ninth"), lobby.Code, default));
            Assert.Equal(409, full.StatusCode);
            foreach (var player in players)
                await rooms.ReadyAsync(player, lobby.Id, true, default);

            var game = await rooms.StartAsync(players[0], lobby.Id, default);
            Assert.Equal(8, game.Players.Length);
            for (int turn = 0; turn < 24; turn++)
            {
                int slot = Assert.IsType<int>(game.TurnSlot);
                game = await rooms.MoveAsync(players[slot], game.Id, new(Guid.NewGuid(), game.Version, "roll", 1), default);
            }
            Assert.Equal("complete", game.Status);
            Assert.NotEmpty(game.WinnerSlots);
            Assert.Equal(24, await db.Moves.CountAsync());

            await using var reopened = new GamesDbContext(options);
            var result = await new GameRoomService(reopened, TimeProvider.System).GetAsync(players[7], game.Id, default);
            Assert.Equal(8, result.State!.Scores.Length);
            Assert.Equal(7, result.State.LastRoll!.Slot);
        });
    }

    [GamesDatabaseFact]
    public async Task BothPlayersCanJoinAndStartTheSameRematchAfterConcurrentRequests()
    {
        await WithDatabaseAsync(async options =>
        {
            var (first, second, original) = await MakePlayingRoomAsync(options);
            await using (var finishing = new GamesDbContext(options))
            {
                var rooms = new GameRoomService(finishing, TimeProvider.System);
                Assert.Equal("complete", (await rooms.LeaveAsync(second, original.Id, default)).Status);
            }

            async Task<GameRoomView> Rematch(GameIdentity player)
            {
                await using var context = new GamesDbContext(options);
                return (await new GameRoomService(context, TimeProvider.System).RematchAsync(player, original.Id, default)).Room;
            }

            var joined = await Task.WhenAll(Rematch(first), Rematch(second));
            Assert.Equal(joined[0].Id, joined[1].Id);
            Assert.NotEqual(original.Id, joined[0].Id);
            Assert.Equal(404, (await Assert.ThrowsAsync<GameRequestException>(() => Rematch(MakePlayer("Stranger")))).StatusCode);

            await using var reopened = new GamesDbContext(options);
            var service = new GameRoomService(reopened, TimeProvider.System);
            var id = joined[0].Id;
            await service.ReadyAsync(first, id, true, default);
            await service.ReadyAsync(second, id, true, default);
            var host = joined[0].HostSlot == joined[0].MySlot ? first : second;
            Assert.Equal("playing", (await service.StartAsync(host, id, default)).Status);
            Assert.Equal(id, (await Rematch(second)).Id);
            Assert.Equal(2, await reopened.Rooms.CountAsync());
        });
    }

    [GamesDatabaseFact]
    public async Task ConcurrentMovesCommitOnceAndTheSameOperationCanBeRetriedAfterReconnect()
    {
        await WithDatabaseAsync(async options =>
        {
            var (first, _, room) = await MakePlayingRoomAsync(options);
            var firstMove = new SubmitGameMove(Guid.NewGuid(), room.Version, "place", 0);
            var secondMove = new SubmitGameMove(Guid.NewGuid(), room.Version, "place", 1);
            var raced = await Task.WhenAll(TryMoveAsync(options, first, room.Id, firstMove),
                TryMoveAsync(options, first, room.Id, secondMove));
            Assert.Single(raced, result => result.Outcome == 200);
            Assert.Single(raced, result => result.Outcome == 409);

            await using var reopened = new GamesDbContext(options);
            var rooms = new GameRoomService(reopened, TimeProvider.System);
            var committed = raced.Single(result => result.Outcome == 200).Move;
            var after = await rooms.MoveAsync(first, room.Id, committed, default);
            Assert.Equal(room.Version + 1, after.Version);
            Assert.Equal(0, after.State!.Board![committed.Index!.Value]);
            Assert.Equal(1, await reopened.Moves.CountAsync());
        });
    }

    [GamesDatabaseFact]
    public async Task CrossModeResumePreservesTheSlotAndRejectsWrongOwnerReplayAndOldGameAccess()
    {
        await WithDatabaseAsync(async options =>
        {
            var (main, _, room) = await MakePlayingRoomAsync(options);
            var demo = new GameIdentity(Guid.NewGuid(), main.OwnerId, "demo", "Guest Player");
            var stranger = MakePlayer("Stranger");
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, TimeProvider.System);
            Assert.Equal(404, (await Assert.ThrowsAsync<GameRequestException>(() => rooms.GetAsync(demo, room.Id, default))).StatusCode);
            var ticket = await rooms.CreateResumeTicketAsync(main, room.Id, default);
            Assert.Equal(404, (await Assert.ThrowsAsync<GameRequestException>(() => rooms.ResumeAsync(stranger, ticket.Ticket, default))).StatusCode);
            var resumed = await rooms.ResumeAsync(demo, ticket.Ticket, default);
            Assert.Equal(room.MySlot, resumed.MySlot);
            Assert.Equal("Guest Player", resumed.Players[resumed.MySlot].Nickname);
            Assert.Equal(404, (await Assert.ThrowsAsync<GameRequestException>(() => rooms.GetAsync(main, room.Id, default))).StatusCode);
            Assert.Equal(404, (await Assert.ThrowsAsync<GameRequestException>(() => rooms.ResumeAsync(demo, ticket.Ticket, default))).StatusCode);
            Assert.Empty(await rooms.ListAsync(main, null, null, default));
            Assert.Single(await rooms.ListAsync(demo, resumed.UpdatedAt.AddSeconds(1), resumed.Id, default));
            Assert.Empty(await rooms.ListAsync(demo, resumed.UpdatedAt, resumed.Id, default));
        });
    }

    [GamesDatabaseFact]
    public async Task ReadyMovesCompleteAResultAndModerationActionsAreAppendOnly()
    {
        await WithDatabaseAsync(async options =>
        {
            var (first, second, room) = await MakePlayingRoomAsync(options);
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, TimeProvider.System);
            var current = room;
            foreach (var (index, player) in new[] { (0, first), (3, second), (1, first), (4, second), (2, first) })
                current = await rooms.MoveAsync(player, room.Id, new(Guid.NewGuid(), current.Version, "place", index), default);
            Assert.Equal("complete", current.Status);
            Assert.Equal(1, (await rooms.StatsAsync(first, default)).Wins);
            Assert.Equal(1, (await rooms.StatsAsync(second, default)).Losses);

            var other = await rooms.CreateAsync(first, new(GameCatalog.TicTacToe), default);
            var ended = await rooms.ModerateRoomAsync(other.Id, Guid.NewGuid(), Guid.NewGuid(), default);
            Assert.Equal("expired", ended.Status);
            Assert.Equal(1, await db.ModerationActions.CountAsync());
            await Assert.ThrowsAsync<PostgresException>(() => db.ModerationActions.ExecuteDeleteAsync());
        });
    }

    [GamesDatabaseFact]
    public async Task InvitationsAreCredentialScopedAndAnInactivePlayerForfeitsAfterGrace()
    {
        await WithDatabaseAsync(async options =>
        {
            var first = MakePlayer("Host");
            var second = MakePlayer("Friend");
            var demo = new GameIdentity(Guid.NewGuid(), second.OwnerId, "demo", "Demo");
            var clock = new MutableClock(DateTimeOffset.UtcNow);
            await using var db = new GamesDbContext(options);
            var rooms = new GameRoomService(db, clock);
            var lobby = await rooms.CreateAsync(first, new(GameCatalog.TicTacToe, TurnSeconds: 15, LobbyMinutes: 2, GraceSeconds: 30), default);
            var invite = await rooms.InviteAsync(first, lobby.Id, second.CredentialId, default);
            Assert.Single(await rooms.InvitationsAsync(second, default));
            Assert.Empty(await rooms.InvitationsAsync(demo, default));
            await Assert.ThrowsAsync<GameRequestException>(() => rooms.ResolveInvitationAsync(demo, invite.Id, true, default));
            Assert.NotNull(await rooms.ResolveInvitationAsync(second, invite.Id, true, default));
            Assert.Empty(await rooms.InvitationsAsync(second, default));

            await rooms.ReadyAsync(first, lobby.Id, true, default);
            await rooms.ReadyAsync(second, lobby.Id, true, default);
            var started = await rooms.StartAsync(first, lobby.Id, default);
            Assert.Equal(0, started.TurnSlot);
            clock.AdvanceSeconds(16);
            var passedTurn = await rooms.GetAsync(second, lobby.Id, default);
            Assert.Equal(1, passedTurn.TurnSlot);
            var moved = await rooms.MoveAsync(second, lobby.Id, new(Guid.NewGuid(), passedTurn.Version, "place", 4), default);
            Assert.Equal(0, moved.TurnSlot);
            clock.AdvanceSeconds(31);
            var timedOut = await rooms.GetAsync(second, lobby.Id, default);
            Assert.Equal("complete", timedOut.Status);
            Assert.Equal("timeout", timedOut.ResultReason);
            Assert.Equal(new[] { 1 }, timedOut.WinnerSlots);

            var expiring = await rooms.CreateAsync(first, new(GameCatalog.ConnectFour, LobbyMinutes: 2), default);
            clock.AdvanceSeconds(121);
            Assert.Equal(1, (await rooms.MaintainAsync(default)).RoomsUpdated);
            Assert.Equal(0, (await rooms.MaintainAsync(default)).RoomsUpdated);
            Assert.Equal("expired", (await rooms.GetAsync(first, expiring.Id, default)).Status);
        });
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void AdvanceSeconds(int seconds) => now = now.AddSeconds(seconds);
    }

    private static async Task<(GameIdentity First, GameIdentity Second, GameRoomView Room)> MakePlayingRoomAsync(DbContextOptions<GamesDbContext> options)
    {
        await using var db = new GamesDbContext(options);
        var first = MakePlayer("First");
        var second = MakePlayer("Second");
        var rooms = new GameRoomService(db, TimeProvider.System);
        var room = await rooms.CreateAsync(first, new(GameCatalog.TicTacToe), default);
        await rooms.JoinAsync(second, room.Code, default);
        await rooms.ReadyAsync(first, room.Id, true, default);
        await rooms.ReadyAsync(second, room.Id, true, default);
        return (first, second, await rooms.StartAsync(first, room.Id, default));
    }

    private static async Task<(int Outcome, SubmitGameMove Move)> TryMoveAsync(DbContextOptions<GamesDbContext> options,
        GameIdentity player, Guid room, SubmitGameMove move)
    {
        await using var db = new GamesDbContext(options);
        var rooms = new GameRoomService(db, TimeProvider.System);
        try
        {
            await rooms.MoveAsync(player, room, move, default);
            return (200, move);
        }
        catch (GameRequestException exception)
        {
            return (exception.StatusCode, move);
        }
    }

    private static GameIdentity MakePlayer(string name)
    {
        var id = Guid.NewGuid();
        return new(id, id, "main", name);
    }

    private static async Task WithDatabaseAsync(Func<DbContextOptions<GamesDbContext>, Task> run)
    {
        var set = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(GamesDatabaseFact.Variable));
        set.Database = $"fcm_games_test_{Guid.NewGuid():N}";
        set.Pooling = false;
        var builder = new DbContextOptionsBuilder<GamesDbContext>();
        GamesDbContext.Configure(builder, set.ConnectionString);
        var options = builder.Options;
        await using var database = new GamesDbContext(options);
        try
        {
            await database.Database.MigrateAsync();
            await run(options);
        }
        finally
        {
            await database.Database.EnsureDeletedAsync();
        }
    }
}

public sealed class GamesDatabaseFact : FactAttribute
{
    public const string Variable = "FCM_TEST_POSTGRES";

    public GamesDatabaseFact()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to a PostgreSQL server whose test role can create databases.";
    }
}
