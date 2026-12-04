using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Wallet;

public sealed record ChallengeMilestone(string Label, int Target, DateOnly? EarnedOn);
public sealed record ChallengeRank(Guid AccountId, string Username, string DisplayName, long Experience);
public sealed record ChallengeProgress(bool Participating, string Period, DateOnly WindowStart,
    IReadOnlyList<ChallengeMilestone> Achievements, IReadOnlyList<ChallengeRank> Rankings);

public sealed partial class WalletService
{
    private static readonly (string Label, int Target)[] Milestones =
        [("First solve", 1), ("Five challenges", 5), ("Twenty challenges", 20)];

    public async Task<ChallengeProgress> ChallengeProgressAsync(Guid owner, string? period, CancellationToken ct)
    {
        period ??= "week";
        if (period is not ("week" or "month"))
            throw new WalletProblem(400, "Choose the week or month leaderboard.");
        await LockApprovedOwners(owner, owner, requireFriendship: false, ct);
        var day = Day(clock.GetUtcNow());
        var daysSinceMonday = ((int)day.DayOfWeek + 6) % 7;
        var start = period == "week" ? day.AddDays(-daysSinceMonday) : day.AddDays(1 - day.Day);
        var solved = await db.ChallengeAttempts.AsNoTracking().Where(row => row.AccountId == owner && row.Correct)
            .OrderBy(row => row.Day).Take(Milestones[^1].Target).Select(row => row.Day).ToArrayAsync(ct);
        var achievements = Milestones.Select(m => new ChallengeMilestone(m.Label, m.Target,
            solved.Length < m.Target ? null : solved[m.Target - 1])).ToArray();
        var optedIn = await db.ChallengeRankingPreferences.AnyAsync(pref => pref.AccountId == owner, ct);
        if (!optedIn) return new(false, period, start, achievements, []);

        var rankings = await db.Database.SqlQuery<ChallengeRank>($"""
            WITH friends ("Id") AS (
                SELECT {owner}::uuid
                UNION SELECT "RightId" FROM social.friendships WHERE "LeftId" = {owner}
                UNION SELECT "LeftId" FROM social.friendships WHERE "RightId" = {owner}
            )
            SELECT member."Id" AS "AccountId", member."Username", member."DisplayName", SUM(xp."Points") AS "Experience"
            FROM friends
            JOIN public.users member ON member."Id" = friends."Id"
            JOIN wallet.challenge_ranking_preferences preference ON preference."AccountId" = member."Id"
            JOIN wallet.xp_events xp ON xp."AccountId" = member."Id" AND xp."Day" BETWEEN {start} AND {day}
            WHERE member."Mode" = 'main' AND member."Status" = 'approved'
                AND EXISTS (SELECT 1 FROM wallet.challenge_ranking_preferences WHERE "AccountId" = {owner})
                AND EXISTS (SELECT 1 FROM public.users WHERE "Id" = {owner} AND "Mode" = 'main' AND "Status" = 'approved')
                AND NOT EXISTS (SELECT 1 FROM social.user_blocks
                    WHERE ("OwnerId" = {owner} AND "BlockedId" = member."Id") OR ("BlockedId" = {owner} AND "OwnerId" = member."Id"))
            GROUP BY member."Id", member."Username", member."DisplayName"
            ORDER BY "Experience" DESC, member."Id"
            LIMIT 25
            """).ToArrayAsync(ct);
        return new(true, period, start, achievements, rankings);
    }

    public async Task SetChallengeRankingAsync(Guid owner, bool participating, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockApprovedOwners(owner, owner, requireFriendship: false, ct);
        if (participating)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO wallet.challenge_ranking_preferences ("AccountId", "JoinedAt")
                VALUES ({owner}, {clock.GetUtcNow()}) ON CONFLICT ("AccountId") DO NOTHING
                """, ct);
        else
            await db.ChallengeRankingPreferences.Where(row => row.AccountId == owner).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
