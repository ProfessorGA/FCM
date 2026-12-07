using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Tests.Wallet;

public sealed class WalletTests
{
    [Fact]
    public void TextQuotesUseNormalizedGraphemesAndStartedHundreds()
    {
        Assert.Equal(0, WalletRules.TextUnits("  "));
        Assert.Equal(1, WalletRules.TextUnits(string.Concat(Enumerable.Repeat("e\u0301", 100))));
        Assert.Equal(2, WalletRules.TextUnits(string.Concat(Enumerable.Repeat("👩🏽‍💻", 101))));
    }

    [Fact]
    public void DailyRewardProgressesThroughSevenLevelsAndMissedDaysReduceIt()
    {
        Assert.Equal(new[] { 10, 20, 30, 40, 50, 75, 100 }, Enumerable.Range(1, 7).Select(WalletRules.RewardCoins));
        Assert.Equal(1, WalletRules.NextRewardLevel(null, 0));
        Assert.Equal(6, WalletRules.NextRewardLevel(5, 0));
        Assert.Equal(7, WalletRules.NextRewardLevel(7, 0));
        Assert.Equal(4, WalletRules.NextRewardLevel(5, 1));
        Assert.Equal(1, WalletRules.NextRewardLevel(5, 20));
    }

    [WalletDatabaseFact]
    public async Task UpgradeAndWalletWritesPreserveBalancesUnderRetriesAndConcurrency()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FCM_TEST_POSTGRES"));
        var database = "fcm_wallet_" + Guid.NewGuid().ToString("N");
        await using var control = new NpgsqlConnection(connection.ConnectionString);
        await control.OpenAsync();
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + database, control))
            await create.ExecuteNonQueryAsync();
        connection.Database = database;
        try
        {
            var first = CreateOwner("walletfirst", "approved");
            var second = CreateOwner("walletsecond", "pending");
            var identityOptions = new DbContextOptionsBuilder<IdentityDbContext>();
            identityOptions.UseNpgsql(connection.ConnectionString, pg => pg.MigrationsHistoryTable("__IdentityMigrations"));
            await using var identity = new IdentityDbContext(identityOptions.Options);
            await identity.Database.MigrateAsync("20261201175503_SignInLocation");
            foreach (var account in new[] { first, second })
                await identity.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO public.users ("Id", "OwnerId", "Username", "NormalizedUsername", "DisplayName",
                        "Mode", "Status", "Discoverable", "RequireTrustedHistory", "CreatedAt", "Version")
                    VALUES ({account.Id}, {account.OwnerId}, {account.Username}, {account.NormalizedUsername},
                        {account.DisplayName}, {account.Mode}, {account.Status}, TRUE, FALSE, {account.CreatedAt}, {Guid.NewGuid()})
                    """);

            var socialOptions = new DbContextOptionsBuilder<SocialDbContext>();
            SocialDbContext.Configure(socialOptions, connection.ConnectionString);
            await using var social = new SocialDbContext(socialOptions.Options);
            await social.Database.MigrateAsync();
            social.Friendships.Add(new Friendship
            {
                LeftId = first.Id, RightId = second.Id, CreatedAt = DateTimeOffset.UtcNow
            });
            await social.SaveChangesAsync();

            var options = new DbContextOptionsBuilder<WalletDbContext>();
            WalletDbContext.Configure(options, connection.ConnectionString);
            var clock = new MutableClock(new(2026, 12, 2, 18, 29, 40, TimeSpan.Zero));
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
            async Task<T> Use<T>(Func<WalletService, Task<T>> work)
            {
                await using var db = new WalletDbContext(options.Options);
                return await work(new WalletService(db, clock, zone));
            }
            var ct = CancellationToken.None;
            await using var wallet = new WalletDbContext(options.Options);
            await wallet.Database.MigrateAsync(ct);
            await wallet.Database.MigrateAsync(ct);
            var provisioned = await wallet.Wallets.AsNoTracking().ToDictionaryAsync(row => row.AccountId, row => row.Balance, ct);
            Assert.Equal(2, provisioned.Count);
            Assert.Equal(500, provisioned[first.Id]);
            Assert.Equal(0, provisioned[second.Id]);
            Assert.Equal(500, await wallet.Entries.SumAsync(x => x.Delta, ct));
            foreach (var status in new[] { "approved", "rejected", "approved" })
                await identity.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE public.users SET \"Status\" = {status} WHERE \"Id\" = {second.Id}", ct);
            Assert.Equal(2, await wallet.Entries.CountAsync(x => x.Kind == "joining-bonus", ct));
            await Assert.ThrowsAsync<PostgresException>(() => wallet.Entries.Where(x => x.AccountId == first.Id)
                .ExecuteDeleteAsync(ct));
            social.PushPreferences.Add(new PushPreference { UserId = first.Id, Wallet = true, Challenges = true });
            await social.SaveChangesAsync(ct);

            var firstClaims = await Task.WhenAll(
                Use(w => w.ClaimAsync(first.Id, ct)), Use(w => w.ClaimAsync(first.Id, ct)));
            Assert.All(firstClaims, claim => Assert.Equal(510, claim.Balance));
            Assert.Equal(new DateOnly(2026, 12, 2), firstClaims[0].Day);
            Assert.Equal(1, await social.Notifications.CountAsync(row => row.UserId == first.Id && row.Kind == "daily-reward", ct));
            Assert.Equal(1, await social.PushQueue.CountAsync(row => row.UserId == first.Id && row.Category == "wallet", ct));
            clock.Now = clock.Now.AddSeconds(30);
            var next = await Use(w => w.ClaimAsync(first.Id, ct));
            Assert.Equal(new DateOnly(2026, 12, 3), next.Day);
            Assert.Equal(530, next.Balance);
            Assert.Equal(2, next.RewardLevel);

            var operation = Guid.NewGuid();
            var sent = await Use(w => w.SendAsync(first.Id, second.Id, 429, operation, ct));
            var replay = await Use(w => w.SendAsync(first.Id, second.Id, 429, operation, ct));
            Assert.Equal(1, await social.Notifications.CountAsync(row => row.UserId == second.Id && row.Kind == "coin-received", ct));
            Assert.False(await social.PushQueue.AnyAsync(row => row.UserId == second.Id && row.Category == "wallet", ct));
            Assert.Equal(sent.Id, replay.Id);
            Assert.Equal(100, (await Use(w => w.SummaryAsync(first.Id, ct))).Balance);
            Assert.Equal(929, (await Use(w => w.SummaryAsync(second.Id, ct))).Balance);
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() => Use(w => w.SendAsync(first.Id, second.Id, 1,
                Guid.NewGuid(), ct)))).Status);

            async Task<int> SendFromSecond()
            {
                try
                {
                    await Use(w => w.SendAsync(second.Id, first.Id, 420, Guid.NewGuid(), ct));
                    return 200;
                }
                catch (WalletProblem error) { return error.Status; }
            }
            Assert.Equal(new[] { 200, 409 }, (await Task.WhenAll(SendFromSecond(), SendFromSecond())).Order());

            var request = await Use(w => w.RequestAsync(first.Id, second.Id, 15, Guid.NewGuid(), ct));
            Assert.Equal(508, (await Use(w => w.SummaryAsync(second.Id, ct))).Balance);
            var accepts = await Task.WhenAll(
                Use(w => w.RespondAsync(second.Id, request.Id, "accept", ct)),
                Use(w => w.RespondAsync(second.Id, request.Id, "accept", ct)));
            Assert.All(accepts, result => Assert.Equal("accepted", result.State));
            Assert.Equal(492, (await Use(w => w.SummaryAsync(second.Id, ct))).Balance);
            Assert.Equal(3, await wallet.Transfers.CountAsync(ct));
            Assert.Equal(3, (await Use(w => w.AuditAsync(ct))).Burned);
            Assert.True((await Use(w => w.AuditAsync(ct))).Reconciled);

            await Use(w => w.AdjustAsync(second.Id, Guid.NewGuid(), Guid.NewGuid(), 0, true, "Fixture entitlement", ct));
            Assert.True((await Use(w => w.SummaryAsync(second.Id, ct))).Unlimited);
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() => Use(w => w.SendAsync(second.Id, first.Id, 393,
                Guid.NewGuid(), ct)))).Status);
            clock.Now = clock.Now.AddDays(2);
            Assert.Equal(1, (await Use(w => w.ClaimAsync(first.Id, ct))).RewardLevel);

            var charges = new WalletPayments(clock, zone);
            async Task Pay(Func<SocialDbContext, Task> action, bool commit = true)
            {
                await using var source = new SocialDbContext(socialOptions.Options);
                await using var transaction = await source.Database.BeginTransactionAsync(ct);
                await action(source);
                if (commit)
                    await transaction.CommitAsync(ct);
            }

            var originalBalance = (await Use(w => w.SummaryAsync(first.Id, ct))).Balance;
            var rolledBack = Guid.NewGuid();
            await Pay(source => charges.ChargeMessageAsync(source, first.Id, rolledBack, "This write rolls back", null, ct), commit: false);
            Assert.Equal(originalBalance, (await Use(w => w.SummaryAsync(first.Id, ct))).Balance);
            Assert.False(await wallet.Entries.AnyAsync(x => x.OperationId == rolledBack, ct));

            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() => Pay(source =>
                charges.ChargeMessageAsync(source, first.Id, Guid.NewGuid(), "Quote mismatch", Guid.NewGuid(), ct)))).Status);
            var quote = await Use(w => w.QuoteAsync("text", null, ct));
            var messageId = Guid.NewGuid();
            var longBody = new string('a', 120);
            await Pay(source => charges.ChargeMessageAsync(source, first.Id, messageId, longBody, quote.Version, ct));
            await Pay(source => charges.ChargeEditAsync(source, first.Id, messageId, Guid.NewGuid(), "Shorter", longBody, quote.Version, ct));
            await Pay(source => charges.ChargeEditAsync(source, first.Id, messageId, Guid.NewGuid(), new string('b', 250),
                "Shorter", quote.Version, ct));
            Assert.Equal(originalBalance - 3, (await Use(w => w.SummaryAsync(first.Id, ct))).Balance);
            await Use(w => w.AdjustAsync(first.Id, Guid.NewGuid(), Guid.NewGuid(), -(int)(originalBalance - 3),
                null, "Fixture exhausted balance", ct));

            async Task<int> FreeMessage()
            {
                try
                {
                    await Pay(source => charges.ChargeMessageAsync(source, first.Id, Guid.NewGuid(), "Short", quote.Version, ct));
                    return 200;
                }
                catch (WalletProblem error) { return error.Status; }
            }
            var freeAttempts = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => FreeMessage()));
            Assert.Equal(10, freeAttempts.Count(status => status == 200));
            Assert.Equal(2, freeAttempts.Count(status => status == 409));
            Assert.Equal(0, (await Use(w => w.SummaryAsync(first.Id, ct))).FreeMessages);
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() => Pay(source =>
                charges.ChargeMessageAsync(source, first.Id, Guid.NewGuid(), longBody, quote.Version, ct)))).Status);

            var game = Guid.NewGuid();
            var players = new[] { first.Id, second.Id };
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() =>
                Pay(source => charges.ChargeGameAsync(source, game, players, null, ct)))).Status);
            Assert.False(await wallet.Entries.AnyAsync(x => x.OperationId == game, ct));
            await Use(w => w.AdjustAsync(first.Id, Guid.NewGuid(), Guid.NewGuid(), 20, null, "Fixture game credit", ct));
            await Pay(source => charges.ChargeGameAsync(source, game, players, null, ct), commit: false);
            Assert.False(await wallet.Entries.AnyAsync(x => x.OperationId == game, ct));
            await Pay(source => charges.ChargeGameAsync(source, game, players, null, ct));
            await Pay(source => charges.ChargeGameAsync(source, game, players, null, ct));
            Assert.Equal(10, (await Use(w => w.SummaryAsync(first.Id, ct))).Balance);
            Assert.Equal(2, await wallet.Entries.CountAsync(x => x.OperationId == game, ct));
            Assert.Single(await wallet.Entries.Where(x => x.OperationId == game && x.Kind == "game-entry-waived").ToArrayAsync(ct));

            var effective = clock.Now.AddMinutes(5);
            var priceId = Guid.NewGuid();
            var actorId = Guid.NewGuid();
            var price = await Use(w => w.SchedulePriceAsync("text", 2, effective, priceId,
                actorId, "Fixture price version", ct));
            var priceReplay = await Use(w => w.SchedulePriceAsync("text", 2, effective, priceId,
                actorId, "Fixture price version", ct));
            Assert.Equal(price.Id, priceReplay.Id);
            Assert.Equal(1, (await Use(w => w.QuoteAsync("text", null, ct))).Coins);
            clock.Now = effective;
            Assert.Equal(priceId, (await Use(w => w.QuoteAsync("text", null, ct))).Version);
            Assert.Equal(2, (await Use(w => w.QuoteAsync("text", null, ct))).Coins);
            Assert.Equal(actorId, price.ActorId);
            Assert.Equal("Fixture price version", price.Reason);
            await Assert.ThrowsAsync<PostgresException>(() => wallet.Prices.Where(p => p.Id == priceId).ExecuteDeleteAsync(ct));

            await wallet.Wallets.Where(w => w.AccountId == first.Id).ExecuteUpdateAsync(
                set => set.SetProperty(w => w.Balance, w => w.Balance + 1), ct);
            await wallet.Wallets.Where(w => w.AccountId == second.Id).ExecuteUpdateAsync(
                set => set.SetProperty(w => w.Balance, w => w.Balance - 1), ct);
            var driftAudit = await Use(w => w.AuditAsync(ct));
            Assert.Equal(driftAudit.Balance, driftAudit.LedgerNet);
            Assert.Equal(2, driftAudit.MismatchedWallets);
            Assert.False(driftAudit.Reconciled);
            await wallet.Wallets.Where(w => w.AccountId == first.Id).ExecuteUpdateAsync(
                set => set.SetProperty(w => w.Balance, w => w.Balance - 1), ct);
            await wallet.Wallets.Where(w => w.AccountId == second.Id).ExecuteUpdateAsync(
                set => set.SetProperty(w => w.Balance, w => w.Balance + 1), ct);

            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() =>
                Use(w => w.PurchaseAsync(first.Id, "tide", 60, Guid.NewGuid(), ct)))).Status);
            await Use(w => w.AdjustAsync(first.Id, actorId, Guid.NewGuid(), 200,
                null, "Fixture cosmetic credit", ct));
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() =>
                Use(w => w.PurchaseAsync(first.Id, "tide", 59, Guid.NewGuid(), ct)))).Status);
            var purchaseId = Guid.NewGuid();
            var purchases = await Task.WhenAll(Use(w => w.PurchaseAsync(first.Id, "tide", 60, purchaseId, ct)),
                Use(w => w.PurchaseAsync(first.Id, "tide", 60, purchaseId, ct)));
            Assert.Equal(purchases[0], purchases[1]);
            Assert.Equal(150, (await Use(w => w.ShopAsync(first.Id, ct))).Balance);
            Assert.Equal(404, (await Assert.ThrowsAsync<WalletProblem>(() =>
                Use(w => w.EquipFrameAsync(second.Id, "tide", ct)))).Status);
            Assert.Equal("tide", await Use(w => w.EquipFrameAsync(first.Id, "tide", ct)));
            await Use(w => w.PurchaseAsync(first.Id, "sunrise", 80, Guid.NewGuid(), ct));
            Assert.Equal("sunrise", await Use(w => w.EquipFrameAsync(first.Id, "sunrise", ct)));
            Assert.Equal("sunrise", await Use(w => w.FrameAsync(first.Id, ct)));
            Assert.Single((await Use(w => w.ShopAsync(first.Id, ct))).Items, item => item.Equipped);
            Assert.Null(await Use(w => w.EquipFrameAsync(first.Id, null, ct)));
            var secondBalance = (await Use(w => w.SummaryAsync(second.Id, ct))).Balance;
            await Use(w => w.PurchaseAsync(second.Id, "signal", 110, Guid.NewGuid(), ct));
            Assert.Equal(secondBalance - 110, (await Use(w => w.SummaryAsync(second.Id, ct))).Balance);

            clock.Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
            var challenge = await Use(w => w.DailyChallengeAsync(first.Id, ct));
            Assert.Equal("quiz-octopus", challenge.Id);
            Assert.DoesNotContain("CorrectIndex", System.Text.Json.JsonSerializer.Serialize(challenge));
            Assert.Equal(3, challenge.AttemptsLeft);
            var answerId = Guid.NewGuid();
            var challengeBefore = (await Use(w => w.SummaryAsync(first.Id, ct))).Balance;
            var answerResults = await Task.WhenAll(
                Use(w => w.AttemptChallengeAsync(first.Id, challenge.Day, challenge.Id, 2, answerId, ct)),
                Use(w => w.AttemptChallengeAsync(first.Id, challenge.Day, challenge.Id, 2, answerId, ct)));
            Assert.All(answerResults, answer => Assert.True(answer.Correct));
            Assert.Equal(answerResults[0], answerResults[1]);
            Assert.Equal(challengeBefore + 20, (await Use(w => w.SummaryAsync(first.Id, ct))).Balance);
            Assert.Equal(15, (await Use(w => w.DailyChallengeAsync(first.Id, ct))).Experience);
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() => Use(w =>
                w.AttemptChallengeAsync(first.Id, challenge.Day, challenge.Id, 2, Guid.NewGuid(), ct)))).Status);
            await Use(w => w.AttemptChallengeAsync(second.Id, challenge.Day, challenge.Id, 2, Guid.NewGuid(), ct));
            Assert.Equal(1, await social.PushQueue.CountAsync(row => row.UserId == first.Id && row.Category == "challenges", ct));
            Assert.False(await social.PushQueue.AnyAsync(row => row.UserId == second.Id && row.Category == "challenges", ct));

            var progress = new WalletService(wallet, clock, zone);
            var privateProgress = await progress.ChallengeProgressAsync(first.Id, "week", ct);
            Assert.False(privateProgress.Participating);
            Assert.Empty(privateProgress.Rankings);
            Assert.Equal(challenge.Day, privateProgress.Achievements[0].EarnedOn);
            Assert.Null(privateProgress.Achievements[1].EarnedOn);
            await progress.SetChallengeRankingAsync(first.Id, true, ct);
            Assert.Equal(first.Id, Assert.Single((await progress.ChallengeProgressAsync(first.Id, "week", ct)).Rankings).AccountId);
            await progress.SetChallengeRankingAsync(second.Id, true, ct);
            await progress.SetChallengeRankingAsync(second.Id, true, ct);
            var weekly = await progress.ChallengeProgressAsync(first.Id, "week", ct);
            Assert.Equal(new DateOnly(2026, 12, 7), weekly.WindowStart);
            Assert.Equal(2, weekly.Rankings.Count);
            Assert.All(weekly.Rankings, member => Assert.Equal(15, member.Experience));
            clock.Now = clock.Now.AddDays(7);
            Assert.Empty((await progress.ChallengeProgressAsync(first.Id, "week", ct)).Rankings);
            Assert.Equal(2, (await progress.ChallengeProgressAsync(first.Id, "month", ct)).Rankings.Count);
            clock.Now = clock.Now.AddDays(-7);
            var block = new UserBlock { OwnerId = second.Id, BlockedId = first.Id, CreatedAt = clock.Now };
            social.Blocks.Add(block);
            await social.SaveChangesAsync(ct);
            Assert.Equal(first.Id, Assert.Single((await progress.ChallengeProgressAsync(first.Id, "week", ct)).Rankings).AccountId);
            social.Blocks.Remove(block);
            await social.SaveChangesAsync(ct);
            await progress.SetChallengeRankingAsync(second.Id, false, ct);
            Assert.Equal(first.Id, Assert.Single((await progress.ChallengeProgressAsync(first.Id, "week", ct)).Rankings).AccountId);
            await progress.SetChallengeRankingAsync(second.Id, true, ct);

            clock.Now = clock.Now.AddDays(1);
            var nextChallenge = await Use(w => w.DailyChallengeAsync(first.Id, ct));
            Assert.Equal("puzzle-sequence", nextChallenge.Id);
            var stale = await Assert.ThrowsAsync<WalletProblem>(() => Use(w =>
                w.AttemptChallengeAsync(first.Id, challenge.Day, challenge.Id, 2, Guid.NewGuid(), ct)));
            Assert.Equal(409, stale.Status);
            var retained = await Use(w => w.AttemptChallengeAsync(first.Id, challenge.Day, challenge.Id, 2, answerId, ct));
            Assert.Equal(answerResults[0], retained);
            for (var wrong = 0; wrong < 3; wrong++)
                Assert.False((await Use(w => w.AttemptChallengeAsync(first.Id, nextChallenge.Day, nextChallenge.Id,
                    wrong, Guid.NewGuid(), ct))).Correct);
            Assert.Equal(0, (await Use(w => w.DailyChallengeAsync(first.Id, ct))).AttemptsLeft);
            Assert.Equal(409, (await Assert.ThrowsAsync<WalletProblem>(() => Use(w =>
                w.AttemptChallengeAsync(first.Id, nextChallenge.Day, nextChallenge.Id, 3, Guid.NewGuid(), ct)))).Status);

            var pending = await Use(w => w.RequestAsync(first.Id, second.Id, 1, Guid.NewGuid(), ct));
            await Use(w => w.ClaimAsync(second.Id, ct));
            Assert.True(await wallet.Opens.AnyAsync(o => o.AccountId == second.Id, ct));
            await identity.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE public.users SET \"Status\" = 'erased' WHERE \"Id\" = {second.Id}", ct);
            var erased = await wallet.Wallets.AsNoTracking().SingleAsync(w => w.AccountId == second.Id, ct);
            Assert.Equal(0, erased.Balance);
            Assert.False(erased.Unlimited);
            Assert.False(await wallet.Opens.AnyAsync(o => o.AccountId == second.Id, ct));
            Assert.False(await wallet.Claims.AnyAsync(c => c.AccountId == second.Id, ct));
            Assert.False(await wallet.Purchases.AnyAsync(p => p.AccountId == second.Id, ct));
            Assert.False(await wallet.ChallengeAttempts.AnyAsync(c => c.AccountId == second.Id, ct));
            Assert.False(await wallet.ExperienceEvents.AnyAsync(x => x.AccountId == second.Id, ct));
            Assert.False(await wallet.ChallengeRankingPreferences.AnyAsync(x => x.AccountId == second.Id, ct));
            Assert.Equal("canceled", await wallet.Requests.Where(r => r.Id == pending.Id).Select(r => r.State).SingleAsync(ct));
            Assert.Single(await wallet.Entries.Where(e => e.AccountId == second.Id && e.Kind == "account-erasure").ToArrayAsync(ct));
            Assert.True((await Use(w => w.AuditAsync(ct))).Reconciled);
        }
        finally
        {
            await using var drop = new NpgsqlCommand("DROP DATABASE " + database + " WITH (FORCE)", control);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static IdentityAccount CreateOwner(string name, string status)
    {
        var id = Guid.NewGuid();
        return new IdentityAccount
        {
            Id = id, OwnerId = id, Username = name, NormalizedUsername = name.ToUpperInvariant(),
            Mode = "main", Status = status, DisplayName = name, CreatedAt = DateTimeOffset.UtcNow
        };
    }

    private sealed class MutableClock(DateTimeOffset time) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = time;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

internal sealed class WalletDatabaseFactAttribute : FactAttribute
{
    public WalletDatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FCM_TEST_POSTGRES")))
            Skip = "Set FCM_TEST_POSTGRES to an isolated PostgreSQL fixture server.";
    }
}
