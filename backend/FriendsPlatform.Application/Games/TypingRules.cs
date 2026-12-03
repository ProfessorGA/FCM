using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class TypingRules
{
    private static readonly string[] Passages =
    [
        "A small boat crossed the quiet lake while the first light of morning reached the hills.",
        "We packed fresh bread and oranges for the walk and set off before the afternoon rain.",
        "The old clock in the library rang twice, then returned to its steady rhythm.",
        "She placed a blue cup beside the window and opened a book from the lowest shelf.",
        "A warm wind carried the smell of pine across the empty path after sunset.",
        "Our neighbors shared a basket of ripe peaches with everyone on the narrow street.",
        "At the market, a vendor arranged bright flowers beside jars of honey and mint.",
        "The street grew quiet as the last train left the station and vanished beyond the bend."
    ];

    internal static TypingRound Create(int slots, Random random, DateTimeOffset now, int seconds)
    {
        var start = now.AddSeconds(3);
        return new TypingRound
        {
            StartsAt = start,
            EndsAt = start.AddSeconds(seconds),
            Prompt = Passages[random.Next(Passages.Length)],
            Results = new TypingResult?[slots]
        };
    }

    internal static TypingBoard View(TypingRound state, DateTimeOffset now) =>
        new(state.StartsAt, now >= state.StartsAt ? state.Prompt : null, state.Results.OfType<TypingResult>().ToArray());

    internal static string? Apply(GameState game, int actor, GameAction move, IReadOnlyList<int> active, DateTimeOffset now)
    {
        var round = game.Typing!;
        if (move.Action != "typing-done" || move.Index is not null || string.IsNullOrWhiteSpace(move.Text)
            || move.Text.Length > GameRules.MaxTypingLength || move.Text.Any(c => c is < ' ' or > '~'))
            return "Type the passage and submit one attempt using the displayed characters.";
        if (round.Results[actor] is not null)
            return "You have already submitted an attempt.";
        if (now < round.StartsAt)
            return "The countdown has not ended.";
        if (now >= round.EndsAt)
            return "This round has ended.";
        int ms = (int)(now - round.StartsAt).TotalMilliseconds;
        if (ms < 1500 || move.Text.Length * 1000 > 30 * ms)
            return "That submission arrived too quickly. Continue typing before you submit.";

        int prefix = Math.Min(round.Prompt.Length, move.Text.Length);
        int correct = Math.Max(0, prefix - EditDistance(round.Prompt.AsSpan(0, prefix), move.Text.AsSpan()));
        int accuracy = correct * 10_000 / move.Text.Length;
        int speed = (int)((long)correct * 6_000_000 / (5 * ms));
        round.Results[actor] = new(actor, correct, accuracy, speed, ms);
        game.Scores[actor] = speed / 100;
        if (active.All(seat => round.Results[seat] is not null))
            Finish(game, active);
        return null;
    }

    internal static void Finish(GameState game, IReadOnlyList<int> active)
    {
        var results = active.Select(seat => game.Typing!.Results[seat]).OfType<TypingResult>()
            .Where(result => result.CorrectCharacters > 0)
            .OrderByDescending(result => result.CorrectCharacters)
            .ThenByDescending(result => result.HundredthsWpm).ThenByDescending(result => result.AccuracyBps).ToArray();
        if (results.Length == 0)
        {
            GameRules.Finish(game, []);
            return;
        }
        var first = results[0];
        GameRules.Finish(game, results
            .Where(result => result.CorrectCharacters == first.CorrectCharacters
                && result.HundredthsWpm == first.HundredthsWpm && result.AccuracyBps == first.AccuracyBps)
            .Select(result => result.Slot).ToArray());
    }

    private static int EditDistance(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        Span<int> row = stackalloc int[right.Length + 1];
        for (int column = 0; column < row.Length; column++) row[column] = column;
        for (int line = 0; line < left.Length; line++)
        {
            int diagonal = row[0];
            row[0] = line + 1;
            for (int column = 0; column < right.Length; column++)
            {
                int previous = row[column + 1];
                row[column + 1] = Math.Min(diagonal + (left[line] == right[column] ? 0 : 1),
                    1 + Math.Min(previous, row[column]));
                diagonal = previous;
            }
        }
        return row[^1];
    }
}
