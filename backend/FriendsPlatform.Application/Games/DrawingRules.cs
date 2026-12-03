using System.Globalization;
using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class DrawingRules
{
    private static readonly string[] Words = ["kite", "whale", "candle", "rocket", "guitar", "castle", "turtle", "umbrella",
        "carrot", "robot", "lighthouse", "mushroom", "bicycle", "cupcake", "backpack", "cactus", "snowman", "butterfly"];

    internal static DrawingRound Create(int seats, int playerCount, Random random)
    {
        var words = Enumerable.Range(0, Words.Length).ToArray();
        random.Shuffle(words.AsSpan());
        return new DrawingRound { Words = words[..(playerCount == 1 ? 3 : playerCount)], Attempts = new int[seats] };
    }

    internal static DrawingBoard View(GameState state, int viewer)
    {
        var round = state.Drawing!;
        var word = Words[round.Words[round.Number]];
        return new(round.Number + 1, round.Words.Length, state.TurnSlot, viewer == state.TurnSlot ? word : null, word.Length,
            round.Strokes.ToArray(), viewer >= 0 && viewer < round.Attempts.Length ? round.Attempts[viewer] : 0,
            round.PreviousAnswer, round.PreviousWinner);
    }

    internal static string? Apply(GameState state, int actor, GameAction move, IReadOnlyList<int> active)
    {
        var round = state.Drawing!;
        if (actor == state.TurnSlot)
        {
            if (move.Action == "clear-ink")
            {
                round.Strokes.Clear();
                return null;
            }
            if (move.Action == "next-drawing" && active.Count == 1)
            {
                Next(state, active);
                return null;
            }
            if (move.Action != "draw-ink" || round.Strokes.Count >= 96 || !ValidStroke(move.Text))
                return "Draw on the board, or clear it before adding more lines.";
            round.Strokes.Add(move.Text!);
            return null;
        }

        var guess = move.Text?.Trim() ?? "";
        if (move.Action != "draw-guess" || guess.Length is < 1 or > 32 ||
            guess.Any(letter => !char.IsAsciiLetter(letter)) || round.Attempts[actor] >= 8)
            return "Enter a word. Each player can make eight guesses per round.";
        round.Attempts[actor]++;
        if (string.Equals(guess, Words[round.Words[round.Number]], StringComparison.OrdinalIgnoreCase))
        {
            state.Scores[actor] += 2;
            state.Scores[state.TurnSlot]++;
            Next(state, active, actor);
        }
        return null;
    }

    internal static void Next(GameState state, IReadOnlyList<int> active, int? guessedBy = null)
    {
        var round = state.Drawing!;
        round.PreviousAnswer = Words[round.Words[round.Number]];
        round.PreviousWinner = guessedBy;
        if (round.Number + 1 >= round.Words.Length)
        {
            int top = active.Max(seat => state.Scores[seat]);
            GameRules.Finish(state, active.Where(seat => state.Scores[seat] == top).ToArray());
            return;
        }
        round.Number++;
        round.Strokes.Clear();
        Array.Clear(round.Attempts);
        state.TurnSlot = GameRules.Next(active, state.TurnSlot);
    }

    private static bool ValidStroke(string? text)
    {
        if (text is null || text.Length > 220) return false;
        var points = text.Split(' ');
        return points.Length is >= 2 and <= 16 && points.All(point =>
        {
            var axes = point.Split(',');
            return axes.Length == 2 && axes.All(axis =>
                int.TryParse(axis, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 1000);
        });
    }
}
