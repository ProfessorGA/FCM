using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FriendsPlatform.Infrastructure.Wallet;

// Payment work uses the message or game DbContext's existing physical transaction.
public sealed class WalletPayments(TimeProvider clock, TimeZoneInfo zone, bool enabled = true, bool allowPending = false)
{
    public Task ChargeMessageAsync(DbContext source, Guid accountId, Guid messageId, string body,
        Guid? quoteVersion, CancellationToken ct) =>
        Within(source, wallet => wallet.ChargeTextAsync(accountId, messageId, messageId, body, null, quoteVersion, ct), ct);

    public Task ChargeEditAsync(DbContext source, Guid accountId, Guid messageId, Guid operationId, string body,
        string previousBody, Guid? quoteVersion, CancellationToken ct) =>
        Within(source, wallet => wallet.ChargeTextAsync(accountId, messageId, operationId, body, previousBody, quoteVersion, ct), ct);

    public Task ChargeGameAsync(DbContext source, Guid roomId, IReadOnlyCollection<Guid> participants,
        Guid? quoteVersion, CancellationToken ct) =>
        Within(source, wallet => wallet.ChargeGameAsync(roomId, participants, quoteVersion, ct), ct);

    public Task ChargeAttachmentAsync(DbContext source, Guid owner, Guid messageId, string kind,
        Guid quoteVersion, CancellationToken ct) =>
        Within(source, wallet => wallet.ChargeAttachmentAsync(owner, messageId, kind, quoteVersion, ct), ct);

    private async Task Within(DbContext source, Func<WalletService, Task> work, CancellationToken ct)
    {
        if (!enabled)
            return;
        var transaction = source.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Wallet charges require an open transaction.");
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(source.Database.GetDbConnection()).Options;
        await using var db = new WalletDbContext(options);
        await db.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        await work(new WalletService(db, clock, zone, allowPending));
        await db.SaveChangesAsync(ct);
    }
}

public sealed partial class WalletService
{
    internal async Task ChargeAttachmentAsync(Guid owner, Guid messageId, string kind, Guid expectedPrice, CancellationToken ct)
    {
        await LockWalletOwners(owner, owner, requireFriendship: false, ct);
        var wallet = (await LockWallets(owner, owner, ct)).Single();
        var quote = await QuoteAsync(kind, null, ct);
        RequireCurrentPrice(expectedPrice, quote);
        if (!wallet.Unlimited && wallet.Balance < quote.Coins)
            throw new WalletProblem(409, "You need more coins to send this attachment.");
        Record(wallet, messageId, "media-" + kind + (wallet.Unlimited ? "-waived" : ""),
            wallet.Unlimited ? 0 : -quote.Coins, clock.GetUtcNow());
    }
    internal async Task ChargeTextAsync(Guid owner, Guid messageId, Guid operationId, string body, string? previousBody,
        Guid? expectedPrice, CancellationToken ct)
    {
        await LockWalletOwners(owner, owner, requireFriendship: false, ct);
        var wallet = (await LockWallets(owner, owner, ct)).Single();
        var now = clock.GetUtcNow();
        var quote = await QuoteAsync("text", body, ct);
        RequireCurrentPrice(expectedPrice, quote);

        var tracked = await db.MessageUnits.FindAsync([messageId], ct);
        var units = tracked?.HighestUnits ?? (previousBody is null ? 0 : WalletRules.TextUnits(previousBody));
        var additional = Math.Max(0, quote.Units - units);
        var price = quote.Coins / quote.Units * additional;
        var kind = previousBody is null ? "message" : "message-edit";
        if (additional > 0 || previousBody is null)
        {
            if (wallet.Unlimited)
                Record(wallet, operationId, kind + "-waived", 0, now);
            else if (wallet.Balance == 0 && price > 0 && quote.Units == 1 && previousBody is null)
            {
                var day = Day(now);
                var usage = await db.FreeMessages.FindAsync([owner, day], ct);
                if (usage?.Used >= 10)
                    throw new WalletProblem(409, "Today's ten free short messages are used.");
                if (usage is null)
                    db.FreeMessages.Add(new FreeMessageDay { AccountId = owner, Day = day, Used = 1 });
                else usage.Used++;
                Record(wallet, operationId, "message-free", 0, now);
            }
            else
            {
                if (wallet.Balance < price)
                    throw new WalletProblem(409, "You need more coins to post this message.");
                Record(wallet, operationId, kind, -price, now);
            }
        }

        if (tracked is null)
            db.MessageUnits.Add(new MessagePriceUnits { MessageId = messageId, HighestUnits = Math.Max(quote.Units, units) });
        else if (quote.Units > tracked.HighestUnits)
            tracked.HighestUnits = quote.Units;
    }

    internal async Task ChargeGameAsync(Guid roomId, IReadOnlyCollection<Guid> participants,
        Guid? expectedPrice, CancellationToken ct)
    {
        var ids = participants.Distinct().ToArray();
        var owners = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM public.users
            WHERE "Mode" = 'main' AND ("Status" = 'approved' OR ({allowPending} AND "Status" = 'pending'))
                AND "Id" = ANY({ids})
            ORDER BY "Id" FOR SHARE
            """).ToListAsync(ct);
        if (owners.Count != ids.Length)
            throw new WalletProblem(409, "Each player needs an active account to start a match.");

        var wallets = await db.Wallets.FromSqlInterpolated($"""
            SELECT * FROM wallet.wallets WHERE "AccountId" = ANY({ids}) ORDER BY "AccountId" FOR UPDATE
            """).ToListAsync(ct);
        if (wallets.Count != ids.Length)
            throw new WalletProblem(409, "A player wallet is unavailable.");
        var alreadyCharged = await db.Entries.AsNoTracking().Where(e => e.OperationId == roomId &&
            ids.Contains(e.AccountId) && (e.Kind == "game-entry" || e.Kind == "game-entry-waived"))
            .Select(e => e.AccountId).ToArrayAsync(ct);
        if (alreadyCharged.Length == ids.Length)
            return;
        if (alreadyCharged.Length > 0)
            throw new WalletProblem(409, "Match billing is incomplete. Start a new room.");

        var quote = await QuoteAsync("game", null, ct);
        RequireCurrentPrice(expectedPrice, quote);
        if (wallets.Any(w => !w.Unlimited && w.Balance < quote.Coins))
            throw new WalletProblem(409, "Every player needs enough coins to start the match.");
        var now = clock.GetUtcNow();
        foreach (var wallet in wallets)
            Record(wallet, roomId, wallet.Unlimited ? "game-entry-waived" : "game-entry",
                wallet.Unlimited ? 0 : -quote.Coins, now);
    }

    private static void RequireCurrentPrice(Guid? expected, WalletQuote current)
    {
        if (expected is not null && expected != current.Version)
            throw new WalletProblem(409, "The price changed. Review the updated quote and try again.");
    }
}
