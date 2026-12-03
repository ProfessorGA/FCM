using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class TypingRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 1, 0, 0, TimeSpan.Zero);
    private static readonly int[] Seats = Enumerable.Range(0, 10).ToArray();
    private const string Typing = GameCatalog.TypingChallenge;

    [Fact]
    public void TenSeatsShareOneHiddenPassageAndServerScoresConcurrentOrderIndependently()
    {
        var random = new Random(7);
        var game = GameRules.Create(Typing, Seats.Length, Seats, random, Start, 30);
        var round = game.Typing!;
        Assert.Null(GameRules.View(Typing, game, Start).Typing!.Prompt);
        Assert.Equal(round.Prompt, GameRules.View(Typing, game, Start.AddSeconds(3)).Typing!.Prompt);
        Assert.NotNull(GameRules.Apply(Typing, game, 9, new("typing-done", Text: round.Prompt), Seats, random, Start.AddSeconds(2)));
        Assert.NotNull(GameRules.Apply(Typing, game, 9, new("typing-done", Text: round.Prompt), Seats, random, Start.AddSeconds(4)));

        foreach (int slot in Seats.Reverse())
        {
            string text = slot is 0 or 9 ? round.Prompt : round.Prompt[..(round.Prompt.Length - 3)] + "X";
            var received = round.StartsAt.AddSeconds(slot == 0 ? 30 : slot == 9 ? 6 : 5);
            if (slot == 0)
                Assert.NotNull(GameRules.Apply(Typing, game, slot, new("typing-done", Text: text), Seats, random, received));
            Assert.Null(GameRules.Apply(Typing, game, slot, new("typing-done", Text: text), Seats, random,
                slot == 0 ? round.StartsAt.AddSeconds(8) : received));
            if (slot == 9)
                Assert.NotNull(GameRules.Apply(Typing, game, 9, new("typing-done", Text: text), Seats, random, received));
        }
        Assert.True(game.Complete);
        Assert.Equal([9], game.WinnerSlots);
        Assert.Equal(10000, round.Results[9]!.AccuracyBps);
        Assert.Equal(round.Prompt.Length * 2, round.Results[9]!.HundredthsWpm / 100);
        Assert.InRange(round.Results[1]!.AccuracyBps, 1, 9999);
    }
}
