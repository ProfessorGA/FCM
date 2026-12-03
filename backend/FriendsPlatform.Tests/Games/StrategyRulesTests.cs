using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class StrategyRulesTests
{
    private static readonly int[] Seats = [0, 1];
    private readonly Random random = new(11);

    [Fact]
    public void ChessUsesTheStandardOpeningAndRecognizesCheckmate()
    {
        var game = Create(GameCatalog.Chess);
        Assert.Equal(20, Board(GameCatalog.Chess, game).Moves.Length);
        Assert.NotNull(Move(GameCatalog.Chess, game, "e2", "e5"));
        Assert.Equal(1, game.Chess!.Squares[Square("e2")]);
        Chess(game, "f2", "f3");
        Chess(game, "e7", "e5");
        Chess(game, "g2", "g4");
        Chess(game, "d8", "h4");
        Assert.True(game.Complete);
        Assert.Equal([1], game.WinnerSlots);
        Assert.Equal("Checkmate", game.BoardResult);
    }

    [Fact]
    public void ChessCastsTheRookWithTheKingAndRejectsCastlingThroughCheck()
    {
        var game = Create(GameCatalog.Chess);
        SetChess(game, ("e1", 6), ("a1", 4), ("h1", 4), ("e8", -6), ("f8", -4));
        Assert.NotNull(Move(GameCatalog.Chess, game, "e1", "g1"));
        Chess(game, "e1", "c1");
        Assert.Equal(6, game.Chess!.Squares[Square("c1")]);
        Assert.Equal(4, game.Chess.Squares[Square("d1")]);
        Assert.Equal(0, game.Chess.Squares[Square("a1")]);
        Assert.Equal(0, game.Chess.CastlingRights & 3);
    }

    [Fact]
    public void ChessEnPassantCapturesOnlyOnTheNextTurnAndCannotExposeTheKing()
    {
        var game = Create(GameCatalog.Chess);
        Chess(game, "e2", "e4");
        Chess(game, "a7", "a6");
        Chess(game, "e4", "e5");
        Chess(game, "d7", "d5");
        Chess(game, "e5", "d6");
        Assert.Equal(0, game.Chess!.Squares[Square("d5")]);
        Assert.Equal(1, game.Chess.Squares[Square("d6")]);

        game = Create(GameCatalog.Chess);
        SetChess(game, ("e1", 6), ("e5", 1), ("d7", -1), ("e8", -4), ("h8", -6));
        game.TurnSlot = 1;
        Chess(game, "d7", "d5");
        Assert.NotNull(Move(GameCatalog.Chess, game, "e5", "d6"));
        Assert.Equal(1, game.Chess!.Squares[Square("e5")]);
        Chess(game, "e1", "f1");
        Chess(game, "h8", "g8");
        Assert.NotNull(Move(GameCatalog.Chess, game, "e5", "d6"));
    }

    [Fact]
    public void ChessRequiresAPromotionChoiceAndRecognizesStalemate()
    {
        var game = Create(GameCatalog.Chess);
        SetChess(game, ("e1", 6), ("e8", -6), ("a7", 1));
        Assert.Equal(4, Board(GameCatalog.Chess, game).Moves.Count(move => move.From == Square("a7")));
        Assert.NotNull(Move(GameCatalog.Chess, game, "a7", "a8"));
        Chess(game, "a7", "a8", "rook");
        Assert.Equal(4, game.Chess!.Squares[Square("a8")]);
        Assert.True(Board(GameCatalog.Chess, game).IsCheck);

        game = Create(GameCatalog.Chess);
        SetChess(game, ("c6", 6), ("c7", 5), ("a8", -6));
        Chess(game, "c7", "b6");
        Assert.True(game.Complete);
        Assert.Equal("Stalemate", game.BoardResult);
        Assert.Empty(game.WinnerSlots);
    }

    [Fact]
    public void ChessSupportsClaimedAndAutomaticDraws()
    {
        var game = Create(GameCatalog.Chess);
        Assert.NotNull(Apply(GameCatalog.Chess, game, new("claim-draw")));
        RepeatKnights(game);
        RepeatKnights(game);
        Assert.True(Board(GameCatalog.Chess, game).CanClaimDraw);
        Assert.Null(Apply(GameCatalog.Chess, game, new("claim-draw")));
        Assert.Equal("Threefold repetition claimed", game.BoardResult);

        game = Create(GameCatalog.Chess);
        for (int repeat = 0; repeat < 4; repeat++)
            RepeatKnights(game);
        Assert.Equal("Fivefold repetition", game.BoardResult);

        game = Create(GameCatalog.Chess);
        SetChess(game, ("e1", 6), ("e8", -6), ("a1", 4));
        game.Chess!.Halfmoves = 99;
        var intended = new BoardMove(Square("a1"), Square("a2"));
        Assert.Null(Apply(GameCatalog.Chess, game, new("claim-draw", intended.Index)));
        Assert.Equal("Fifty moves without a pawn move or capture", game.BoardResult);
        Assert.Equal(4, game.Chess.Squares[Square("a1")]);

        game = Create(GameCatalog.Chess);
        SetChess(game, ("e1", 6), ("e8", -6), ("a1", 4));
        game.Chess!.Halfmoves = 149;
        Chess(game, "a1", "a2");
        Assert.Equal("Seventy-five moves without a pawn move or capture", game.BoardResult);
    }

    [Fact]
    public void CheckersRequiresCapturesAndChainsOnlyTheSameChecker()
    {
        var game = Create(GameCatalog.Checkers);
        Assert.Equal(7, Board(GameCatalog.Checkers, game).Moves.Length);
        SetCheckers(game, ("b2", 1), ("h2", 1), ("c3", -1), ("e5", -1));
        Assert.NotNull(Move(GameCatalog.Checkers, game, "h2", "g3"));
        Assert.Null(Move(GameCatalog.Checkers, game, "b2", "d4"));
        Assert.Equal(0, game.TurnSlot);
        Assert.Equal(Square("d4"), Board(GameCatalog.Checkers, game).ForcedSquare);
        var forced = Assert.Single(Board(GameCatalog.Checkers, game).Moves);
        Assert.Equal(Square("f6"), forced.To);
        Assert.Null(Move(GameCatalog.Checkers, game, "d4", "f6"));
        Assert.True(game.Complete);
        Assert.Equal([0], game.WinnerSlots);
        Assert.Equal([2, 0], game.Scores);
    }

    [Fact]
    public void CheckersCrowningEndsTheCaptureChainAndKingsCanCaptureBackward()
    {
        var game = Create(GameCatalog.Checkers);
        SetCheckers(game, ("b6", 1), ("c7", -1), ("e7", -1), ("a3", -1));
        Assert.Null(Move(GameCatalog.Checkers, game, "b6", "d8"));
        Assert.Equal(2, game.Checkers!.Squares[Square("d8")]);
        Assert.Equal(1, game.TurnSlot);
        Assert.Null(Board(GameCatalog.Checkers, game).ForcedSquare);
        Assert.Null(Move(GameCatalog.Checkers, game, "a3", "b2"));
        Assert.Null(Move(GameCatalog.Checkers, game, "d8", "f6"));
        Assert.Equal(0, game.Checkers.Squares[Square("e7")]);
    }

    [Theory]
    [InlineData(GameCatalog.Chess)]
    [InlineData(GameCatalog.Checkers)]
    public void ComputerSelectionRemainsLegalAcrossAPlayableOpening(string slug)
    {
        var game = Create(slug);
        for (int turn = 0; turn < 40 && !game.Complete; turn++)
        {
            int actor = game.TurnSlot;
            Assert.Null(Apply(slug, game, GameRules.BotMove(slug, game, actor, random)));
        }
    }

    private GameState Create(string slug) => GameRules.Create(slug, 2, Seats, random);

    private string? Apply(string slug, GameState game, GameAction move) =>
        GameRules.Apply(slug, game, game.TurnSlot, move, Seats, random);

    private string? Move(string slug, GameState game, string from, string to, string? promotion = null) =>
        Apply(slug, game, new("board-move", new BoardMove(Square(from), Square(to)).Index, promotion));

    private void Chess(GameState game, string from, string to, string? promotion = null) =>
        Assert.Null(Move(GameCatalog.Chess, game, from, to, promotion));

    private void RepeatKnights(GameState game)
    {
        Chess(game, "g1", "f3");
        Chess(game, "g8", "f6");
        Chess(game, "f3", "g1");
        Chess(game, "f6", "g8");
    }

    private static StrategyBoard Board(string slug, GameState game) => GameRules.View(slug, game).Strategy!;

    private static int Square(string coordinate) => ('8' - coordinate[1]) * 8 + coordinate[0] - 'a';

    private static void SetChess(GameState game, params (string Coordinate, int Piece)[] pieces)
    {
        game.Chess = new ChessPosition();
        foreach (var (coordinate, piece) in pieces)
            game.Chess.Squares[Square(coordinate)] = piece;
    }

    private static void SetCheckers(GameState game, params (string Coordinate, int Piece)[] pieces)
    {
        game.Checkers = new CheckersPosition();
        foreach (var (coordinate, piece) in pieces)
            game.Checkers.Squares[Square(coordinate)] = piece;
    }
}
