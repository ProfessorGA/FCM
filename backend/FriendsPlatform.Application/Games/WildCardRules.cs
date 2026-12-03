using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class WildCardRules
{
    private const string Bridge = "bridge";
    private const string Echo = "echo";
    private const string Prism = "prism";
    private const int SparksToWin = 12;
    private static readonly string[] Suits = ["coral", "mint", "ink", "gold"];
    private static readonly WildCard[] Cards = MakeDeck();

    internal static WildCardsRound Create(GameState game, IReadOnlyList<int> active, Random random)
    {
        var round = new WildCardsRound();
        Deal(game, round, active[random.Next(active.Count)], active, random);
        return round;
    }

    internal static WildCardsBoard View(GameState game, WildCardsRound round, int viewer)
    {
        bool seated = viewer >= 0 && viewer < round.Hands.Length;
        return new WildCardsBoard(
            round.Number,
            round.Lanes.Select((card, lane) => new WildLane(Cards[card], round.Suits[lane])).ToArray(),
            seated ? round.Hands[viewer].Select(id => Cards[id]).ToArray() : [],
            seated && viewer == game.TurnSlot && !game.Complete ? Options(round, viewer).ToArray() : [],
            round.Hands.Select(hand => hand.Count).ToArray(), round.Draw.Count,
            round.EchoLane >= 0 ? round.EchoLane : null, round.LastWinner, round.LastAward, SparksToWin);
    }

    internal static string? Apply(GameState game, WildCardsRound round, GameAction move, IReadOnlyList<int> active, Random random)
    {
        int actor = game.TurnSlot;
        if (move.Action == "pull-card" && move.Index is null && move.Text is null)
        {
            if (round.EchoLane >= 0)
                return "Play in the highlighted lane or pass the Echo.";
            if (DrawCard(round, random) is int drawn)
            {
                round.Hands[actor].Add(drawn);
                round.ConsecutiveEmptyDraws = 0;
            }
            else if (++round.ConsecutiveEmptyDraws >= active.Count)
            {
                int score = active.Max(slot => game.Scores[slot]);
                GameRules.Finish(game, active.Where(slot => game.Scores[slot] == score).ToArray());
                return null;
            }
            game.TurnSlot = GameRules.Next(active, actor);
            return null;
        }
        if (move.Action == "pass-echo" && move.Index is null && move.Text is null && round.EchoLane >= 0)
        {
            round.EchoLane = -1;
            game.TurnSlot = GameRules.Next(active, actor);
            return null;
        }
        if (move.Action != "play-card" || move.Index is not int encoded || encoded < 0 || encoded >= Cards.Length * 2)
            return "Choose a card and lane, or draw to end your turn.";
        int id = encoded / 2, lane = encoded % 2;
        var card = Cards[id];
        if (!round.Hands[actor].Contains(id) || !Matches(round, card, lane))
            return "That card cannot play in this lane.";
        if (card.Face == Prism ? !Suits.Contains(move.Text) : move.Text is not null)
            return "Select the active suit when you play a Prism.";

        bool echoPlay = round.EchoLane >= 0;
        if (card.Suit == round.Suits[lane] && card.Face == Cards[round.Lanes[lane]].Face)
            game.Scores[actor]++;
        round.Hands[actor].Remove(id);
        round.ConsecutiveEmptyDraws = 0;
        round.Discard.Add(round.Lanes[lane]);
        round.Lanes[lane] = id;
        round.Suits[lane] = card.Suit ?? move.Text!;
        round.EchoLane = -1;
        if (card.Face == Bridge)
            (round.Suits[0], round.Suits[1]) = (round.Suits[1], round.Suits[0]);

        if (round.Hands[actor].Count == 0)
        {
            int award = 3 + active.Count(slot => slot != actor && round.Hands[slot].Count >= 4);
            game.Scores[actor] += award;
            round.LastWinner = actor;
            round.LastAward = award;
            int top = active.Max(slot => game.Scores[slot]);
            if (top >= SparksToWin)
                GameRules.Finish(game, active.Where(slot => game.Scores[slot] == top).ToArray());
            else
                Deal(game, round, GameRules.Next(active, round.Dealer), active, random);
            return null;
        }

        if (card.Face == Echo && !echoPlay)
            round.EchoLane = 1 - lane;
        else
            game.TurnSlot = GameRules.Next(active, actor);
        return null;
    }

    internal static GameAction BotMove(WildCardsRound round, int actor, Random random)
    {
        var best = Options(round, actor).MaxBy(option =>
        {
            var card = Cards[option.CardId];
            bool exact = card.Suit == round.Suits[option.Lane] && card.Face == Cards[round.Lanes[option.Lane]].Face;
            return (exact ? 50 : 0) + (card.Face == Echo && round.EchoLane < 0 ? 25 : 0)
                - (card.Face == Prism ? 10 : 0) + random.Next(8);
        });
        if (best is null)
            return new(round.EchoLane >= 0 ? "pass-echo" : "pull-card");
        var chosen = Cards[best.CardId];
        string? suit = chosen.Face == Prism
            ? Suits.MaxBy(candidate => round.Hands[actor].Count(id => Cards[id].Suit == candidate))
            : null;
        return new("play-card", best.CardId * 2 + best.Lane, suit);
    }

    private static void Deal(GameState game, WildCardsRound round, int dealer, IReadOnlyList<int> active, Random random)
    {
        var shuffled = Enumerable.Range(0, Cards.Length).ToArray();
        random.Shuffle(shuffled.AsSpan());
        round.Number++;
        round.Dealer = dealer;
        round.Draw = shuffled.ToList();
        round.Discard.Clear();
        round.Hands = Enumerable.Range(0, game.Scores.Length).Select(_ => new List<int>()).ToArray();
        for (int count = 0; count < 6; count++)
        {
            foreach (int seat in active)
                round.Hands[seat].Add(Pop(round.Draw));
        }
        for (int lane = 0; lane < 2; lane++)
        {
            int top = round.Draw.FindLastIndex(id => Cards[id].Suit is not null);
            round.Lanes[lane] = round.Draw[top];
            round.Suits[lane] = Cards[round.Lanes[lane]].Suit!;
            round.Draw.RemoveAt(top);
        }
        round.EchoLane = -1;
        round.ConsecutiveEmptyDraws = 0;
        game.TurnSlot = GameRules.Next(active, dealer);
    }

    private static IEnumerable<WildOption> Options(WildCardsRound round, int actor) =>
        from id in round.Hands[actor]
        from lane in Enumerable.Range(0, 2)
        where Matches(round, Cards[id], lane)
        select new WildOption(id, lane);

    private static bool Matches(WildCardsRound round, WildCard card, int lane) =>
        (round.EchoLane < 0 || round.EchoLane == lane) &&
        (card.Face == Prism || card.Suit == round.Suits[lane] || card.Face == Cards[round.Lanes[lane]].Face);

    private static int? DrawCard(WildCardsRound round, Random random)
    {
        if (round.Draw.Count == 0 && round.Discard.Count > 0)
        {
            var recycled = round.Discard.ToArray();
            random.Shuffle(recycled.AsSpan());
            round.Draw.AddRange(recycled);
            round.Discard.Clear();
        }
        return round.Draw.Count > 0 ? Pop(round.Draw) : null;
    }

    private static int Pop(List<int> pile)
    {
        int card = pile[^1];
        pile.RemoveAt(pile.Count - 1);
        return card;
    }

    private static WildCard[] MakeDeck()
    {
        var cards = new List<WildCard>(80);
        foreach (string suit in Suits)
        {
            for (int copy = 0; copy < 2; copy++)
            {
                for (int number = 1; number <= 7; number++)
                    cards.Add(new(cards.Count, suit, number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                cards.Add(new(cards.Count, suit, Bridge));
                cards.Add(new(cards.Count, suit, Echo));
            }
        }
        for (int card = 0; card < 8; card++)
            cards.Add(new(cards.Count, null, Prism));
        return cards.ToArray();
    }
}
