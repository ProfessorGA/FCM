using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class GameRulesTests
{
    private static readonly int[] Both = [0, 1];

    [Fact]
    public void TicTacToeRejectsInvalidMovesAndRecognizesTheWinningLine()
    {
        var game = GameRules.Create(GameCatalog.TicTacToe, 2, Both, new Random(1));
        Assert.NotNull(GameRules.Apply(GameCatalog.TicTacToe, game, 1, new("place", 0), Both, new Random(1)));
        Assert.All(game.Board, cell => Assert.Null(cell));
        Play(GameCatalog.TicTacToe, game, ("place", 0), ("place", 3), ("place", 1), ("place", 4), ("place", 2));
        Assert.True(game.Complete);
        Assert.Equal(new[] { 0 }, game.WinnerSlots);
        Assert.Equal(new[] { 1, 0 }, game.Scores);
    }

    [Fact]
    public void ConnectFourPiecesFallAndFourInOneColumnWins()
    {
        var game = GameRules.Create(GameCatalog.ConnectFour, 2, Both, new Random(1));
        Play(GameCatalog.ConnectFour, game, ("place", 3), ("place", 2), ("place", 3), ("place", 2),
            ("place", 3), ("place", 2), ("place", 3));
        Assert.Equal(new[] { 0 }, game.WinnerSlots);
        Assert.Equal(0, game.Board[5 * 7 + 3]);
        Assert.Equal(0, game.Board[2 * 7 + 3]);
        Assert.Null(game.Board[1 * 7 + 3]);
    }

    [Fact]
    public void MemoryKeepsTheDeckPrivateAndScoresAVisiblePair()
    {
        var game = GameRules.Create(GameCatalog.MemoryMatch, 2, Both, new Random(1));
        Assert.All(GameRules.View(GameCatalog.MemoryMatch, game).Cards!, card => Assert.Null(card));
        int[] matching = Enumerable.Range(0, game.Deck.Length).Where(position => game.Deck[position] == game.Deck[0]).ToArray();
        Play(GameCatalog.MemoryMatch, game, ("flip", matching[0]), ("flip", matching[1]));
        var view = GameRules.View(GameCatalog.MemoryMatch, game);
        Assert.Equal(matching, view.Matched);
        Assert.Equal(new[] { 1, 0 }, view.Scores);
        Assert.Equal(0, game.TurnSlot);
        Assert.Equal(2, view.Cards!.Count(card => card is not null));
    }

    [Fact]
    public void QuizExposesOnlyOneQuestionAndScoresItOnTheServer()
    {
        var game = GameRules.Create(GameCatalog.FriendsQuiz, 2, Both, new Random(1));
        game.Questions = [0, 1];
        var before = GameRules.View(GameCatalog.FriendsQuiz, game);
        Assert.Equal(1, before.Round);
        Assert.Equal(4, before.Options!.Length);
        Assert.Null(before.Answer);

        Play(GameCatalog.FriendsQuiz, game, ("answer", 1), ("answer", 0));
        Assert.True(game.Complete);
        Assert.Equal(new[] { 1, 0 }, game.Scores);
        Assert.Equal(new[] { 0 }, game.WinnerSlots);
    }

    [Fact]
    public void WordGuessMarksRepeatedLettersAndHidesAnswerUntilCompletion()
    {
        var game = GameRules.Create(GameCatalog.WordPuzzle, 2, Both, new Random(1));
        game.SecretWord = "caper";
        Assert.Null(GameRules.Apply(GameCatalog.WordPuzzle, game, 0, new("guess", Text: "cacao"), Both, new Random(1)));
        Assert.Equal(new[] { "correct", "correct", "absent", "absent", "absent" }, game.Guesses[0].Marks);
        Assert.Null(GameRules.View(GameCatalog.WordPuzzle, game).Answer);
        Assert.Null(GameRules.Apply(GameCatalog.WordPuzzle, game, 1, new("guess", Text: "CAPER"), Both, new Random(1)));
        Assert.Equal("caper", GameRules.View(GameCatalog.WordPuzzle, game).Answer);
        Assert.Equal(new[] { 1 }, game.WinnerSlots);
    }

    [Fact]
    public void SnakesAndLaddersUsesJumpsAndRequiresAnExactFinish()
    {
        var game = GameRules.Create(GameCatalog.SnakesAndLadders, 2, Both, new Random(1));
        Assert.Null(GameRules.Apply(GameCatalog.SnakesAndLadders, game, 0, new("roll"), Both, new Die(4)));
        Assert.Equal(25, game.Positions[0]);
        game.Positions[1] = 98;
        Assert.Null(GameRules.Apply(GameCatalog.SnakesAndLadders, game, 1, new("roll"), Both, new Die(3)));
        Assert.Equal(98, game.Positions[1]);
        game.Positions[0] = 96;
        Assert.Null(GameRules.Apply(GameCatalog.SnakesAndLadders, game, 0, new("roll"), Both, new Die(4)));
        Assert.Equal(new[] { 0 }, game.WinnerSlots);
    }

    [Fact]
    public void LudoEnforcesTheRollPhaseCapturesAndFinishesOnExactRoll()
    {
        var game = GameRules.Create(GameCatalog.Ludo, 2, Both, new Random(1));
        Assert.NotNull(GameRules.Apply(GameCatalog.Ludo, game, 0, new("move", 0), Both, new Die(6)));
        Assert.Null(GameRules.Apply(GameCatalog.Ludo, game, 0, new("roll"), Both, new Die(6)));
        Assert.Equal(new[] { 0, 1, 2, 3 }, GameRules.View(GameCatalog.Ludo, game).LegalTokens);
        Assert.Null(GameRules.Apply(GameCatalog.Ludo, game, 0, new("move", 0), Both, new Die(6)));
        Assert.Equal(0, game.Tokens[0][0]);
        Assert.Equal(0, game.TurnSlot);

        game.Tokens[0][0] = 13;
        game.Tokens[1][0] = 2;
        Assert.Null(GameRules.Apply(GameCatalog.Ludo, game, 0, new("roll"), Both, new Die(2)));
        Assert.Null(GameRules.Apply(GameCatalog.Ludo, game, 0, new("move", 0), Both, new Die(2)));
        Assert.Equal(-1, game.Tokens[1][0]);

        game.TurnSlot = 0;
        game.Tokens[0] = [56, 56, 56, 54];
        game.Scores[0] = 3;
        Assert.Null(GameRules.Apply(GameCatalog.Ludo, game, 0, new("roll"), Both, new Die(2)));
        Assert.Null(GameRules.Apply(GameCatalog.Ludo, game, 0, new("move", 3), Both, new Die(2)));
        Assert.Equal(new[] { 0 }, game.WinnerSlots);
    }

    [Fact]
    public void DiceSprintCompletesThreeRoundsWithEightPlayers()
    {
        var gameId = GameCatalog.DiceSprint;
        var slots = Enumerable.Range(0, 8).ToArray();
        Assert.Equal(8, GameCatalog.Find(gameId)!.MaxPlayers);
        var game = GameRules.Create(gameId, slots.Length, slots, new Die(2));

        Assert.NotNull(GameRules.Apply(gameId, game, 0, new("roll", 3), slots, new Die(2)));
        Assert.Equal(0, game.TurnsTaken[0]);
        Assert.Null(GameRules.Apply(gameId, game, 0, new("roll", 2), slots, new Die(1)));
        Assert.Equal(0, game.LastRoll!.Points);
        Assert.Equal(new[] { 1, 1 }, game.LastRoll.Dice);
        GameRules.SkipTurn(gameId, game, slots);
        Assert.Equal(2, game.TurnSlot);

        for (int turn = 2; turn < 24; turn++)
        {
            Assert.False(game.Complete);
            Assert.Equal(turn % 8, game.TurnSlot);
            var die = game.TurnSlot == 7 ? new Die(6) : new Die(2);
            Assert.Null(GameRules.Apply(gameId, game, game.TurnSlot, new("roll", 1), slots, die));
        }

        Assert.True(game.Complete);
        Assert.Equal(new[] { 7 }, game.WinnerSlots);
        Assert.Equal(18, game.Scores[7]);
        Assert.Equal(3, GameRules.View(gameId, game).Round);
        Assert.All(game.TurnsTaken, turns => Assert.Equal(3, turns));
    }

    private static void Play(string gameId, GameState game, params (string Action, int Index)[] moves)
    {
        foreach (var (action, index) in moves)
            Assert.Null(GameRules.Apply(gameId, game, game.TurnSlot, new(action, index), Both, new Random(1)));
    }

    private sealed class Die(int value) : Random
    {
        public override int Next(int minValue, int maxValue) => value;
    }
}
