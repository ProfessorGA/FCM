using FriendsPlatform.Domain.Games;

namespace FriendsPlatform.Application.Games;

internal static class ReactionRules
{
    internal static ReactionRound Create(int slots, Random random, DateTimeOffset now) => new()
    {
        SignalAt = now.AddMilliseconds(random.Next(2000, 6001)),
        EndsAt = now.AddSeconds(12),
        Results = new ReactionResult?[slots]
    };

    internal static string? Apply(GameState game, int actor, GameAction move, IReadOnlyList<int> active,
        DateTimeOffset now, DateTimeOffset? signalIssuedAt)
    {
        var round = game.Reaction!;
        if (move.Action != "react" || move.Index is not null || move.Text is not null)
            return "Use the reaction button for your attempt.";
        if (round.Results[actor] is not null)
            return "You have already tried this round.";
        if (now >= round.EndsAt)
            return "This round has ended.";

        if (now < round.SignalAt || signalIssuedAt is null || signalIssuedAt > now)
            round.Results[actor] = new(actor, null, true);
        else
        {
            // Credit bounded server scheduling delay. The result still includes network transit and device delay.
            var latestCredit = round.SignalAt.AddMilliseconds(350);
            var begins = signalIssuedAt < latestCredit ? signalIssuedAt.Value : latestCredit;
            int elapsed = (int)(now - begins).TotalMilliseconds;
            round.Results[actor] = elapsed < 60 ? new(actor, null, true) : new(actor, elapsed, false);
            game.Scores[actor] = elapsed < 60 ? 0 : elapsed;
        }
        if (active.All(seat => round.Results[seat] is not null))
            Finish(game, active);
        return null;
    }

    internal static void Finish(GameState game, IReadOnlyList<int> active)
    {
        var valid = active.Select(seat => game.Reaction!.Results[seat]).OfType<ReactionResult>()
            .Where(result => result.ElapsedMs is not null).ToArray();
        if (valid.Length == 0)
        {
            GameRules.Finish(game, []);
            return;
        }
        int fastest = valid.Min(result => result.ElapsedMs!.Value);
        GameRules.Finish(game, valid.Where(result => result.ElapsedMs == fastest).Select(result => result.Slot).ToArray());
    }
}
