using FriendsPlatform.Application.Games;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Tests.Games;

public sealed class WildCardsTests
{
    [Fact]
    public void TenSeatsReceiveDistinctHandsAndEachViewExposesOnlyItsOwnCards()
    {
        var active = Enumerable.Range(0, 10).ToArray();
        var state = GameRules.Create(GameCatalog.WildCards, 10, active, new Random(12));
        var round = state.WildCards!;
        Assert.Equal(60, round.Hands.SelectMany(hand => hand).Distinct().Count());
        Assert.All(round.Hands, hand => Assert.Equal(6, hand.Count));
        Assert.Empty(GameRules.View(GameCatalog.WildCards, state).WildCards!.Hand);
        for (int seat = 0; seat < active.Length; seat++)
        {
            var view = GameRules.View(GameCatalog.WildCards, state, viewer: seat).WildCards!;
            Assert.Equal(round.Hands[seat], view.Hand.Select(card => card.Id));
        }
        int turn = state.TurnSlot;
        Assert.NotNull(GameRules.Apply(GameCatalog.WildCards, state, turn,
            new("play-card", round.Hands[(turn + 1) % 10][0] * 2), active, new Random(12)));
    }

    [Fact]
    public void AutomatedPlayersCompleteAnOriginalSparksMatch()
    {
        var random = new Random(27);
        var slots = new[] { 0, 1 };
        var game = GameRules.Create(GameCatalog.WildCards, 2, slots, random);
        for (int turn = 0; turn < 450 && !game.Complete; turn++)
        {
            var slot = game.TurnSlot;
            Assert.Null(GameRules.Apply(GameCatalog.WildCards, game, slot,
                GameRules.BotMove(GameCatalog.WildCards, game, slot, random), slots, random));
        }
        Assert.True(game.Complete);
        Assert.NotEmpty(game.WinnerSlots);
        Assert.True(game.Scores.Max() >= 12);
    }
}
