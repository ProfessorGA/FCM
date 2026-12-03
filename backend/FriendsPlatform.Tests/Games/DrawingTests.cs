using System.Text.Json;
using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class DrawingTests
{
    [Fact]
    public void OnlyTheDrawerSeesTheWordAndAValidatedGuessAdvancesTheRound()
    {
        var players = Enumerable.Range(0, 10).ToArray();
        var random = new Random(18);
        var state = GameRules.Create(GameCatalog.DrawAndGuess, 10, players, random);
        var word = GameRules.View(GameCatalog.DrawAndGuess, state, viewer: 0).Drawing!.Word!;
        Assert.NotEmpty(word);
        Assert.Null(GameRules.View(GameCatalog.DrawAndGuess, state, viewer: 1).Drawing!.Word);
        Assert.Null(GameRules.View(GameCatalog.DrawAndGuess, state).Drawing!.Word);
        Assert.NotNull(GameRules.Apply(GameCatalog.DrawAndGuess, state, 1, new("draw-ink", Text: "12,19 18,23"), players, random));
        Assert.NotNull(GameRules.Apply(GameCatalog.DrawAndGuess, state, 0, new("draw-ink", Text: "0,0 1001,0"), players, random));
        Assert.Null(GameRules.Apply(GameCatalog.DrawAndGuess, state, 0, new("draw-ink", Text: "12,19 18,23"), players, random));
        state = JsonSerializer.Deserialize<GameState>(JsonSerializer.Serialize(state))!;
        Assert.Equal("12,19 18,23", Assert.Single(GameRules.View(GameCatalog.DrawAndGuess, state, viewer: 9).Drawing!.Strokes));
        Assert.Null(GameRules.Apply(GameCatalog.DrawAndGuess, state, 9, new("draw-guess", Text: word.ToUpperInvariant()), players, random));
        Assert.Equal(1, state.Scores[0]);
        Assert.Equal(2, state.Scores[9]);
        var next = GameRules.View(GameCatalog.DrawAndGuess, state, viewer: 9).Drawing!;
        Assert.Equal(2, next.Round);
        Assert.Equal(10, next.TotalRounds);
        Assert.Equal(1, state.TurnSlot);
        Assert.Equal(word, next.PreviousAnswer);
        Assert.Empty(next.Strokes);
        Assert.Null(next.Word);
    }

    [Fact]
    public void SoloPracticeFinishesAfterThreePrompts()
    {
        var random = new Random(10);
        int[] players = [0];
        var state = GameRules.Create(GameCatalog.DrawAndGuess, 1, players, random);
        for (int i = 0; i < 3; i++)
            Assert.Null(GameRules.Apply(GameCatalog.DrawAndGuess, state, 0, new("next-drawing"), players, random));
        Assert.True(state.Complete);
    }

    [Fact]
    public void TenQuizPlayersHaveThreeUniqueQuestionsEach()
    {
        var players = Enumerable.Range(0, 10).ToArray();
        var state = GameRules.Create(GameCatalog.FriendsQuiz, 10, players, new Random(18));
        Assert.Equal(30, state.Questions.Distinct().Count());
    }
}
