using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Wallet;

public sealed record WalletSummary(long Balance, bool Unlimited, DateOnly Day, int RewardLevel, int RewardAmount,
    bool ClaimedToday, DateTimeOffset NextDayAt, int FreeMessages, WalletQuote TextPrice);
public sealed record WalletQuote(string Feature, Guid Version, int Units, int Coins);
public sealed record WalletAudit(long Balance, long LedgerNet, long Issued, long Spent, long Burned, long Transferred,
    int PendingRequests, int MismatchedWallets, bool Reconciled);

public sealed class WalletProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed partial class WalletService(WalletDbContext db, TimeProvider clock, TimeZoneInfo rewardTimeZone,
    bool allowPending = false)
{
    private static readonly Guid InitialPriceVersion = Guid.Parse("4c15424e-0f67-404b-a759-f92d48a86744");

    public async Task<WalletSummary> SummaryAsync(Guid accountId, CancellationToken ct)
    {
        var wallet = await db.Wallets.AsNoTracking().SingleOrDefaultAsync(w => w.AccountId == accountId, ct)
            ?? throw MissingWallet();
        return await BuildSummary(wallet, clock.GetUtcNow(), ct);
    }

    public async Task RecordOpenAsync(Guid accountId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await RecordOpen(accountId, Day(now), now, ct);
    }

    public async Task<WalletSummary> ClaimAsync(Guid accountId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockWalletOwners(accountId, accountId, requireFriendship: false, ct);
        var wallet = (await LockWallets(accountId, accountId, ct)).Single();
        var now = clock.GetUtcNow();
        var day = Day(now);
        await RecordOpen(accountId, day, now, ct);
        var view = await BuildSummary(wallet, now, ct);
        if (!view.ClaimedToday)
        {
            db.Claims.Add(new RewardClaim
            {
                AccountId = accountId, Day = day, Amount = view.RewardAmount, Level = view.RewardLevel, ClaimedAt = now
            });
            var claim = Record(wallet, Guid.NewGuid(), "daily-reward", view.RewardAmount, now);
            await Notify(accountId, "daily-reward", claim.Id, now, ct);
            await db.SaveChangesAsync(ct);
            view = view with { Balance = wallet.Balance, ClaimedToday = true };
        }
        await tx.CommitAsync(ct);
        return view;
    }

    public async Task<CoinTransfer> SendAsync(Guid senderId, Guid recipientId, long amount, Guid operationId, CancellationToken ct)
    {
        ValidateOperation(senderId, recipientId, amount, operationId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockSocialWrites(ct);
        var existing = await db.Transfers.AsNoTracking()
            .SingleOrDefaultAsync(t => t.SenderId == senderId && t.OperationId == operationId, ct);
        if (existing is not null)
        {
            if (existing.RecipientId != recipientId || existing.Amount != amount || existing.RequestId is not null)
                throw new WalletProblem(409, "This operation ID is already in use.");
            return existing;
        }
        await LockWalletOwners(senderId, recipientId, requireFriendship: true, ct);
        var transaction = await Transfer(senderId, recipientId, amount, operationId, null, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return transaction;
    }

    public async Task<CoinRequest> RequestAsync(Guid requesterId, Guid payerId, long amount, Guid operationId, CancellationToken ct)
    {
        ValidateOperation(requesterId, payerId, amount, operationId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockSocialWrites(ct);
        var existing = await db.Requests.AsNoTracking()
            .SingleOrDefaultAsync(t => t.RequesterId == requesterId && t.OperationId == operationId, ct);
        if (existing is not null)
        {
            if (existing.PayerId != payerId || existing.Amount != amount)
                throw new WalletProblem(409, "This operation ID is already in use.");
            return existing;
        }
        await LockWalletOwners(requesterId, payerId, requireFriendship: true, ct);
        var now = clock.GetUtcNow();
        var recent = now.AddDays(-1);
        if (await db.Requests.CountAsync(r => r.RequesterId == requesterId && r.CreatedAt > recent, ct) >= 20)
            throw new WalletProblem(429, "The daily coin request limit was reached.");
        if (await db.Requests.AnyAsync(r => r.RequesterId == requesterId && r.PayerId == payerId &&
            r.State == "pending" && r.ExpiresAt > now, ct))
            throw new WalletProblem(409, "There is already an open request for this friend.");

        var request = new CoinRequest
        {
            RequesterId = requesterId, PayerId = payerId, OperationId = operationId, Amount = amount,
            CreatedAt = now, ExpiresAt = now.AddDays(7)
        };
        db.Requests.Add(request);
        await Notify(payerId, "coin-request", request.Id, now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return request;
    }

    public async Task<CoinRequest> RespondAsync(Guid accountId, Guid requestId, string action, CancellationToken ct)
    {
        if (action is not ("accept" or "reject" or "cancel"))
            throw new WalletProblem(400, "Choose accept, reject or cancel.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockSocialWrites(ct);
        var request = await db.Requests.SingleOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || (action == "cancel" ? request.RequesterId : request.PayerId) != accountId)
            throw new WalletProblem(404, "Coin request was not found.");
        var expected = action switch { "accept" => "accepted", "reject" => "rejected", _ => "canceled" };
        if (request.State == expected)
            return request;
        var now = clock.GetUtcNow();
        if (request.State != "pending" || request.ExpiresAt <= now)
            throw new WalletProblem(409, "This coin request is closed.");
        if (action == "accept")
        {
            await LockWalletOwners(request.PayerId, request.RequesterId, requireFriendship: true, ct);
            var operation = Guid.NewGuid();
            await Transfer(accountId, request.RequesterId, request.Amount, operation, request.Id, now, ct);
        }
        request.State = expected;
        request.ResolvedAt = now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return request;
    }

    public async Task<WalletQuote> QuoteAsync(string feature, string? text, CancellationToken ct)
    {
        var defaultPrice = WalletRules.DefaultPrice(feature) ?? throw new WalletProblem(400, "Unknown feature.");
        if (text?.Length > 8000)
            throw new WalletProblem(400, "The text exceeds the quote limit.");
        var units = feature == "text" && text is not null ? WalletRules.TextUnits(text) : 1;
        if (units == 0)
            throw new WalletProblem(400, "Enter a message to get a quote.");
        var now = clock.GetUtcNow();
        var price = await db.Prices.AsNoTracking().Where(p => p.Feature == feature && p.EffectiveAt <= now)
            .OrderByDescending(p => p.EffectiveAt).FirstOrDefaultAsync(ct);
        return new(feature, price?.Id ?? InitialPriceVersion, units, (price?.Coins ?? defaultPrice) * units);
    }

    public async Task<WalletEntry> AdjustAsync(Guid accountId, Guid actorId, Guid operationId,
        int delta, bool? unlimited, string? reason, CancellationToken ct)
    {
        if (operationId == Guid.Empty || delta is < -WalletRules.MaximumOperation or > WalletRules.MaximumOperation ||
            delta == 0 && unlimited is null || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 300)
            throw new WalletProblem(400, "Enter a reason and a coin or entitlement change.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockWalletOwners(accountId, accountId, requireFriendship: false, ct);
        var wallet = (await LockWallets(accountId, accountId, ct)).Single();
        var kind = unlimited switch { true => "admin-enable-unlimited", false => "admin-revoke-unlimited", _ => "admin-adjustment" };
        var existing = await db.Entries.AsNoTracking().SingleOrDefaultAsync(e =>
            e.AccountId == accountId && e.OperationId == operationId && e.Kind.StartsWith("admin-"), ct);
        if (existing is not null)
        {
            if (existing.Delta != delta || existing.ActorId != actorId || existing.Kind != kind || existing.Reason != reason.Trim())
                throw new WalletProblem(409, "This operation ID is already in use.");
            return existing;
        }
        var entry = Record(wallet, operationId, kind, delta, clock.GetUtcNow());
        entry.ActorId = actorId;
        entry.Reason = reason.Trim();
        if (unlimited.HasValue)
        {
            entry.BeforeUnlimited = wallet.Unlimited;
            entry.AfterUnlimited = unlimited.Value;
            wallet.Unlimited = unlimited.Value;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return entry;
    }

    public async Task<WalletAudit> AuditAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var balance = await db.Wallets.SumAsync(w => w.Balance, ct);
        var transactions = await db.Entries.GroupBy(e => e.Kind).Select(g => new
        {
            Kind = g.Key, Net = g.Sum(e => e.Delta), Credits = g.Sum(e => e.Delta > 0 ? e.Delta : 0),
            Debits = g.Sum(e => e.Delta < 0 ? -e.Delta : 0)
        }).ToListAsync(ct);
        var requests = await db.Requests.CountAsync(r => r.State == "pending" && r.ExpiresAt > now, ct);
        var total = transactions.Sum(t => t.Net);
        var mismatches = await db.Wallets.CountAsync(w => w.Balance !=
            db.Entries.Where(e => e.AccountId == w.AccountId).Sum(e => e.Delta), ct);
        var (incoming, outgoing, fees) = ("transfer-in", "transfer-out", "transfer-fee");
        return new(balance, total, transactions.Where(t => t.Kind != incoming).Sum(t => t.Credits),
            transactions.Where(t => t.Kind != outgoing && t.Kind != fees).Sum(t => t.Debits),
            transactions.Where(t => t.Kind == fees).Sum(t => t.Debits),
            transactions.Where(t => t.Kind == incoming).Sum(t => t.Credits), requests, mismatches,
            balance == total && mismatches == 0);
    }

    public async Task<WalletPrice> SchedulePriceAsync(string feature, int coins, DateTimeOffset? effectiveAt,
        Guid operationId, Guid actorId, string? reason, CancellationToken ct)
    {
        if (WalletRules.DefaultPrice(feature) is null || coins is < 0 or > WalletRules.MaximumOperation ||
            operationId == Guid.Empty || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 300)
            throw new WalletProblem(400, "Choose a feature, whole coin price and reason.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(171396208, 28)", ct);
        var requestedEffective = effectiveAt is { } requested
            ? DateTimeOffset.FromUnixTimeMilliseconds(requested.ToUnixTimeMilliseconds())
            : (DateTimeOffset?)null;
        var existing = await db.Prices.AsNoTracking().SingleOrDefaultAsync(p => p.Id == operationId, ct);
        if (existing is not null)
        {
            if (existing.Feature != feature || existing.Coins != coins || existing.ActorId != actorId ||
                existing.Reason != reason.Trim() || requestedEffective is not null && existing.EffectiveAt != requestedEffective)
                throw new WalletProblem(409, "This operation ID is already in use.");
            return existing;
        }

        var now = DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());
        var effective = requestedEffective ?? now;
        if (effective < now || effective > now.AddYears(1))
            throw new WalletProblem(400, "Enter a future date within the next year, or leave it blank for an immediate change.");
        if (await db.Prices.AnyAsync(p => p.Feature == feature && p.EffectiveAt == effective, ct))
            throw new WalletProblem(409, "A price already takes effect at that time for this feature.");
        var price = new WalletPrice
        {
            Id = operationId, Feature = feature, Coins = coins, ActorId = actorId,
            CreatedAt = now, EffectiveAt = effective, Reason = reason.Trim()
        };
        db.Prices.Add(price);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return price;
    }

    private DateOnly Day(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, rewardTimeZone).DateTime);

    private async Task<WalletSummary> BuildSummary(CoinWallet wallet, DateTimeOffset now, CancellationToken ct)
    {
        var day = Day(now);
        var prior = await db.Claims.AsNoTracking().Where(c => c.AccountId == wallet.AccountId && c.Day <= day)
            .OrderByDescending(c => c.Day).FirstOrDefaultAsync(ct);
        var claimed = prior?.Day == day;
        var level = prior?.Level ?? 1;
        if (!claimed && prior is not null)
        {
            var qualifyingOpens = await db.Opens.CountAsync(o => o.AccountId == wallet.AccountId && o.Day > prior.Day && o.Day < day, ct);
            var missed = day.DayNumber - prior.Day.DayNumber - 1 - qualifyingOpens;
            level = WalletRules.NextRewardLevel(prior.Level, missed);
        }
        var used = await db.FreeMessages.AsNoTracking().Where(u => u.AccountId == wallet.AccountId && u.Day == day)
            .Select(u => (int?)u.Used).SingleOrDefaultAsync(ct) ?? 0;
        return new(wallet.Balance, wallet.Unlimited, day, level, WalletRules.RewardCoins(level), claimed,
            RewardDayEnd(day), 10 - used,
            await QuoteAsync("text", null, ct));
    }

    private DateTimeOffset RewardDayEnd(DateOnly day)
    {
        var nextDay = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        while (rewardTimeZone.IsInvalidTime(nextDay))
            nextDay = nextDay.AddMinutes(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(nextDay, rewardTimeZone));
    }

    private Task RecordOpen(Guid accountId, DateOnly day, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO wallet.daily_login_activity ("AccountId", "Day", "OpenedAt")
            SELECT "AccountId", {day}, {now} FROM wallet.wallets WHERE "AccountId" = {accountId}
            ON CONFLICT ("AccountId", "Day") DO NOTHING
            """, ct);

    private Task LockSocialWrites(CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(171396208, 3)", ct);

    private async Task LockWalletOwners(Guid first, Guid second, bool requireFriendship, CancellationToken ct)
    {
        var includePending = allowPending && !requireFriendship;
        var owners = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM public.users
            WHERE "Mode" = 'main' AND ("Status" = 'approved' OR ({includePending} AND "Status" = 'pending'))
                AND "Id" IN ({first}, {second})
            ORDER BY "Id" FOR SHARE
            """).ToListAsync(ct);
        if (owners.Count != (first == second ? 1 : 2))
            throw UnavailableOwner(requireFriendship);
        if (!requireFriendship)
            return;
        var relationship = await db.Database.SqlQuery<bool>($"""
            SELECT (EXISTS (
                SELECT 1 FROM social.friendships
                WHERE ("LeftId" = {first} AND "RightId" = {second}) OR ("LeftId" = {second} AND "RightId" = {first})
            ) AND NOT EXISTS (
                SELECT 1 FROM social.user_blocks
                WHERE ("OwnerId" = {first} AND "BlockedId" = {second}) OR ("OwnerId" = {second} AND "BlockedId" = {first})
            )) AS "Value"
            """).SingleAsync(ct);
        if (!relationship)
            throw UnavailableOwner(true);
    }

    private async Task<List<CoinWallet>> LockWallets(Guid first, Guid second, CancellationToken ct)
    {
        var wallets = await db.Wallets.FromSqlInterpolated($"""
            SELECT * FROM wallet.wallets WHERE "AccountId" IN ({first}, {second}) ORDER BY "AccountId" FOR UPDATE
            """).ToListAsync(ct);
        if (wallets.Count != (first == second ? 1 : 2))
            throw MissingWallet();
        return wallets;
    }

    private async Task<CoinTransfer> Transfer(Guid senderId, Guid recipientId, long amount, Guid operationId,
        Guid? requestId, DateTimeOffset now, CancellationToken ct)
    {
        var wallets = await LockWallets(senderId, recipientId, ct);
        var sender = wallets.Single(w => w.AccountId == senderId);
        var recipient = wallets.Single(w => w.AccountId == recipientId);
        if (!WalletRules.CanTransfer(sender.Balance, amount))
            throw new WalletProblem(409, "The transfer needs the amount, a 1-coin fee and a 100-coin balance afterward.");
        var transfer = new CoinTransfer
        {
            SenderId = senderId, RecipientId = recipientId, Amount = amount, OperationId = operationId,
            RequestId = requestId, CreatedAt = now
        };
        db.Transfers.Add(transfer);
        // Give every ledger leg the same immutable transaction reference.
        Record(sender, transfer.Id, "transfer-out", -amount, now);
        Record(sender, transfer.Id, "transfer-fee", -WalletRules.TransferFee, now);
        Record(recipient, transfer.Id, "transfer-in", amount, now);
        await Notify(recipientId, "coin-received", transfer.Id, now, ct);
        return transfer;
    }

    private WalletEntry Record(CoinWallet wallet, Guid operationId, string kind, long delta, DateTimeOffset now)
    {
        var balance = checked(wallet.Balance + delta);
        if (balance is < 0 or > WalletRules.MaximumBalance)
            throw new WalletProblem(409, "The balance cannot be updated by that amount.");
        var entry = new WalletEntry
        {
            AccountId = wallet.AccountId, OperationId = operationId, Kind = kind, Delta = delta,
            BeforeBalance = wallet.Balance, AfterBalance = balance, CreatedAt = now
        };
        db.Entries.Add(entry);
        wallet.Balance = balance;
        return entry;
    }

    private Task Notify(Guid accountId, string kind, Guid reference, DateTimeOffset now, CancellationToken ct)
    {
        var category = kind == "challenge-reward" ? "challenges" : "wallet";
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO social.notifications ("Id", "UserId", "ReferenceId", "Kind", "CreatedAt")
            VALUES ({Guid.NewGuid()}, {accountId}, {reference}, {kind}, {now});
            INSERT INTO social.delivery_outbox ("UserId", "Kind", "CreatedAt", "NextAttemptAt", "Attempts")
            VALUES ({accountId}, 'NotificationCreated', {now}, {now}, 0);
            INSERT INTO social.push_outbox ("Id", "UserId", "Category", "CreatedAt", "NextAttemptAt", "Attempts")
            SELECT {Guid.NewGuid()}, {accountId}, {category}, {now}, {now}, 0
            WHERE EXISTS (SELECT 1 FROM social.notification_preferences preference WHERE preference."UserId" = {accountId}
                AND CASE WHEN {category} = 'challenges' THEN preference."Challenges" ELSE preference."Wallet" END);
            """, ct);
    }

    private static void ValidateOperation(Guid from, Guid to, long amount, Guid operationId)
    {
        if (operationId == Guid.Empty || to == Guid.Empty || from == to || amount is <= 0 or > WalletRules.MaximumOperation)
            throw new WalletProblem(400, "Select another friend and enter a positive whole coin amount.");
    }

    private static WalletProblem MissingWallet() => new(404, "Your wallet is unavailable.");
    private static WalletProblem UnavailableOwner(bool friend) => friend
        ? new(404, "This friend is unavailable for coin operations.")
        : new(403, "An active account is required.");
}
