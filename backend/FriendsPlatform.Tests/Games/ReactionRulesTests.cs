using System.Text.Json;
using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class ReactionRulesTests
{
    private const string Reaction = GameCatalog.ReactionChallenge;
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReactionHidesTheSignalAndRanksValidResponsesAfterFalseStarts()
    {
        int[] seats = [0, 1, 2, 3];
        var random = new Random(1);
        var game = GameRules.Create(Reaction, seats.Length, seats, random, Start);
        var round = game.Reaction!;
        var view = GameRules.View(Reaction, game, Start);
        Assert.InRange((round.SignalAt - Start).TotalMilliseconds, 2000, 6000);
        Assert.DoesNotContain("SignalAt", JsonSerializer.Serialize(view), StringComparison.OrdinalIgnoreCase);
        var move = new GameAction("react");
        Assert.Null(GameRules.Apply(Reaction, game, 0, move, seats, random, Start.AddMilliseconds(10)));
        Assert.True(round.Results[0]!.FalseStart);
        Assert.Null(GameRules.Apply(Reaction, game, 1, move, seats, random,
            round.SignalAt.AddMilliseconds(210), round.SignalAt.AddMilliseconds(10)));
        Assert.Equal(200, round.Results[1]!.ElapsedMs);
        Assert.Null(GameRules.Apply(Reaction, game, 2, move, seats, random,
            round.SignalAt.AddMilliseconds(800), round.SignalAt.AddMilliseconds(700)));
        Assert.Equal(450, round.Results[2]!.ElapsedMs);
        Assert.Null(GameRules.Apply(Reaction, game, 3, move, seats, random,
            round.SignalAt.AddMilliseconds(30), round.SignalAt.AddMilliseconds(10)));
        Assert.True(round.Results[3]!.FalseStart);
        Assert.True(game.Complete);
        Assert.Equal([1], game.WinnerSlots);
    }

    [Fact]
    public void UnsignaledOrLateReactionCannotBecomeAValidScore()
    {
        int[] seats = [0, 1];
        var random = new Random(1);
        var game = GameRules.Create(Reaction, seats.Length, seats, random, Start);
        var round = game.Reaction!;
        Assert.NotNull(GameRules.Apply(Reaction, game, 0, new("react"), seats, random, round.EndsAt));
        Assert.Null(GameRules.Apply(Reaction, game, 1, new("react"), seats, random, round.SignalAt.AddSeconds(1)));
        Assert.True(round.Results[1]!.FalseStart);
        GameRules.FinishParallel(Reaction, game, seats);
        Assert.True(game.Complete);
        Assert.Empty(game.WinnerSlots);
    }
}
