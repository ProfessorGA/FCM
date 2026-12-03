using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Wallet;

public sealed record ShopOffer(string Id, string Name, int Coins, bool Owned, bool Equipped);
public sealed record ShopView(long Balance, IReadOnlyList<ShopOffer> Items);
public sealed record CosmeticReceipt(string ItemId, int Coins, DateTimeOffset PurchasedAt);
public sealed record DailyChallengeView(string Id, string Category, string Question, IReadOnlyList<string> Choices,
    DateOnly Day, bool Solved, int AttemptsLeft, int[] TriedChoices, int RewardCoins, int RewardXp, long Experience,
    DateTimeOffset NextDayAt);
public sealed record ChallengeReceipt(DateOnly Day, string ChallengeId, int Number, bool Correct, int Coins, int Experience);

public sealed partial class WalletService
{
    private const int ChallengeAttemptCap = 3;
    private const int ChallengeCoins = 20;
    private const int ChallengeXp = 15;

    public async Task<ShopView> ShopAsync(Guid owner, CancellationToken ct)
    {
        var balance = await db.Wallets.AsNoTracking().Where(w => w.AccountId == owner)
            .Select(w => (long?)w.Balance).SingleOrDefaultAsync(ct) ?? throw MissingWallet();
        var items = await db.ShopItems.AsNoTracking().OrderBy(item => item.Order).Select(item => new ShopOffer(
            item.Id, item.Name, item.Coins,
            db.Purchases.Any(purchase => purchase.AccountId == owner && purchase.ItemId == item.Id),
            db.Purchases.Any(purchase => purchase.AccountId == owner && purchase.ItemId == item.Id && purchase.Equipped)))
            .ToArrayAsync(ct);
        return new(balance, items);
    }

    public async Task<CosmeticReceipt> PurchaseAsync(Guid owner, string? itemId, int expectedCoins,
        Guid operationId, CancellationToken ct)
    {
        if (operationId == Guid.Empty || !ValidItemId(itemId) || expectedCoins <= 0)
            throw new WalletProblem(400, "Choose an item and a valid price quote.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockApprovedOwners(owner, owner, requireFriendship: false, ct);
        var wallet = (await LockWallets(owner, owner, ct)).Single();
        var replay = await db.Purchases.AsNoTracking().SingleOrDefaultAsync(p =>
            p.AccountId == owner && p.OperationId == operationId, ct);
        if (replay is not null)
        {
            if (replay.ItemId != itemId || replay.Coins != expectedCoins)
                throw new WalletProblem(409, "This operation ID is already in use.");
            return new(replay.ItemId, replay.Coins, replay.PurchasedAt);
        }
        var owned = await db.Purchases.AsNoTracking().SingleOrDefaultAsync(p =>
            p.AccountId == owner && p.ItemId == itemId, ct);
        if (owned is not null)
            return new(owned.ItemId, owned.Coins, owned.PurchasedAt);
        var item = await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(p => p.Id == itemId, ct)
            ?? throw new WalletProblem(404, "This item is unavailable.");
        if (item.Coins != expectedCoins)
            throw new WalletProblem(409, "The price changed. Refresh the shop before buying.");
        if (wallet.Balance < item.Coins)
            throw new WalletProblem(409, "You need more coins to buy this item.");
        var now = clock.GetUtcNow();
        db.Purchases.Add(new CosmeticPurchase
        {
            AccountId = owner, ItemId = item.Id, Coins = item.Coins, OperationId = operationId, PurchasedAt = now
        });
        Record(wallet, operationId, "shop-purchase", -item.Coins, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(item.Id, item.Coins, now);
    }

    public Task<string?> FrameAsync(Guid owner, CancellationToken ct) => db.Purchases.AsNoTracking()
        .Where(row => row.AccountId == owner && row.Equipped).Select(row => row.ItemId).SingleOrDefaultAsync(ct);

    public async Task<string?> EquipFrameAsync(Guid owner, string? itemId, CancellationToken ct)
    {
        if (itemId is not null && !ValidItemId(itemId))
            throw new WalletProblem(400, "Choose a valid frame.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockApprovedOwners(owner, owner, requireFriendship: false, ct);
        await LockWallets(owner, owner, ct);
        var inventory = db.Purchases.Where(p => p.AccountId == owner);
        if (itemId is not null && !await inventory.AnyAsync(row => row.ItemId == itemId, ct))
            throw new WalletProblem(404, "This frame is not in your inventory.");
        await inventory.Where(p => p.Equipped && (itemId == null || p.ItemId != itemId))
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.Equipped, false), ct);
        if (itemId is not null)
            await inventory.Where(p => p.ItemId == itemId && !p.Equipped)
                .ExecuteUpdateAsync(update => update.SetProperty(p => p.Equipped, true), ct);
        await transaction.CommitAsync(ct);
        return itemId;
    }

    public async Task<DailyChallengeView> DailyChallengeAsync(Guid owner, CancellationToken ct)
    {
        if (!await db.Wallets.AnyAsync(w => w.AccountId == owner, ct))
            throw MissingWallet();
        var day = Day(clock.GetUtcNow());
        var question = DailyChallengeCatalog.ForDay(day);
        var attempts = await db.ChallengeAttempts.AsNoTracking().Where(row => row.AccountId == owner && row.Day == day)
            .OrderBy(row => row.Number).ToArrayAsync(ct);
        var xp = await db.ExperienceEvents.Where(row => row.AccountId == owner).SumAsync(row => (long)row.Points, ct);
        return new(question.Id, question.Category, question.Question, question.Choices, day, attempts.Any(row => row.Correct),
            ChallengeAttemptCap - attempts.Length, attempts.Select(row => row.Choice).ToArray(),
            ChallengeCoins, ChallengeXp, xp, RewardDayEnd(day));
    }

    public async Task<ChallengeReceipt> AttemptChallengeAsync(Guid owner, DateOnly day, string? challengeId,
        int choice, Guid operationId, CancellationToken ct)
    {
        if (operationId == Guid.Empty || challengeId is null || challengeId.Length is < 1 or > 40 || choice < 0)
            throw new WalletProblem(400, "Choose an answer and submit your attempt.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockApprovedOwners(owner, owner, requireFriendship: false, ct);
        var wallet = (await LockWallets(owner, owner, ct)).Single();
        var replay = await db.ChallengeAttempts.AsNoTracking().SingleOrDefaultAsync(row =>
            row.AccountId == owner && row.OperationId == operationId, ct);
        if (replay is not null)
        {
            if (replay.Day != day || replay.ChallengeId != challengeId || replay.Choice != choice)
                throw new WalletProblem(409, "This operation ID is already in use.");
            return Receipt(replay);
        }
        var now = clock.GetUtcNow();
        var today = Day(now);
        var question = DailyChallengeCatalog.ForDay(today);
        if (day != today || challengeId != question.Id)
            throw new WalletProblem(409, "The daily challenge changed. Open today's prompt and try again.");
        if (choice >= question.Choices.Count)
            throw new WalletProblem(400, "Choose one of the listed answers.");
        var attempts = await db.ChallengeAttempts.AsNoTracking().Where(row => row.AccountId == owner && row.Day == day)
            .OrderBy(row => row.Number).ToArrayAsync(ct);
        if (attempts.Length >= ChallengeAttemptCap || attempts.Any(row => row.Correct))
            throw new WalletProblem(409, "Today's challenge is closed.");
        if (attempts.Any(row => row.Choice == choice))
            throw new WalletProblem(409, "You already tried this answer.");
        var correct = choice == question.CorrectIndex;
        var attempt = new ChallengeAttempt
        {
            AccountId = owner, Day = day, Number = attempts.Length + 1, ChallengeId = question.Id,
            OperationId = operationId, Choice = choice, Correct = correct, Coins = correct ? ChallengeCoins : 0,
            Experience = correct ? ChallengeXp : 0, AttemptedAt = now
        };
        db.ChallengeAttempts.Add(attempt);
        if (correct)
        {
            Record(wallet, operationId, "challenge-reward", ChallengeCoins, now);
            db.ExperienceEvents.Add(new ExperienceEvent { AccountId = owner, Day = day, Points = ChallengeXp, CreatedAt = now });
            await Notify(owner, "challenge-reward", operationId, now, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Receipt(attempt);
    }

    private static ChallengeReceipt Receipt(ChallengeAttempt row) =>
        new(row.Day, row.ChallengeId, row.Number, row.Correct, row.Coins, row.Experience);

    private static bool ValidItemId(string? id) => id is { Length: > 0 and <= 32 };
}
