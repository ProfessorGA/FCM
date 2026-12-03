using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FriendsPlatform.Infrastructure.Wallet;

public sealed partial class WalletDbContext(DbContextOptions<WalletDbContext> options) : DbContext(options)
{
    public DbSet<CoinWallet> Wallets => Set<CoinWallet>();
    public DbSet<WalletEntry> Entries => Set<WalletEntry>();
    public DbSet<WalletOpen> Opens => Set<WalletOpen>();
    public DbSet<RewardClaim> Claims => Set<RewardClaim>();
    public DbSet<CoinTransfer> Transfers => Set<CoinTransfer>();
    public DbSet<CoinRequest> Requests => Set<CoinRequest>();
    public DbSet<WalletPrice> Prices => Set<WalletPrice>();
    public DbSet<FreeMessageDay> FreeMessages => Set<FreeMessageDay>();
    public DbSet<MessagePriceUnits> MessageUnits => Set<MessagePriceUnits>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__WalletMigrations"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("wallet");
        ConfigureEngagement(model);
        model.Entity<CoinWallet>(e =>
        {
            e.ToTable("wallets", t => t.HasCheckConstraint("wallet_balance_nonnegative", "\"Balance\" >= 0"));
            e.HasKey(x => x.AccountId);
        });
        model.Entity<WalletEntry>(e =>
        {
            e.ToTable("wallet_ledger");
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.AccountId, x.CreatedAt, x.Id });
            e.HasIndex(x => new { x.AccountId, x.OperationId, x.Kind }).IsUnique();
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Reason).HasMaxLength(300);
        });
        model.Entity<WalletOpen>(e =>
        {
            e.ToTable("daily_login_activity");
            e.HasKey(x => new { x.AccountId, x.Day });
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<RewardClaim>(e =>
        {
            e.ToTable("daily_reward_claims");
            e.HasKey(x => new { x.AccountId, x.Day });
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<CoinTransfer>(e =>
        {
            e.ToTable("coin_transfers", t => t.HasCheckConstraint("transfer_amount_positive", "\"Amount\" > 0 AND \"SenderId\" <> \"RecipientId\""));
            e.HasIndex(x => new { x.SenderId, x.OperationId }).IsUnique();
            e.HasIndex(x => x.RequestId).IsUnique();
        });
        model.Entity<CoinRequest>(e =>
        {
            e.ToTable("coin_requests", t => t.HasCheckConstraint("request_amount_positive", "\"Amount\" > 0 AND \"RequesterId\" <> \"PayerId\""));
            e.HasIndex(x => new { x.RequesterId, x.OperationId }).IsUnique();
            e.HasIndex(x => new { x.RequesterId, x.CreatedAt, x.Id });
            e.HasIndex(x => new { x.PayerId, x.CreatedAt, x.Id });
            e.Property(x => x.State).HasMaxLength(12);
        });
        model.Entity<WalletPrice>(e =>
        {
            e.ToTable("pricing_versions", t => t.HasCheckConstraint("wallet_price_nonnegative", "\"Coins\" >= 0"));
            e.HasIndex(x => new { x.Feature, x.EffectiveAt }).IsUnique();
            e.Property(x => x.Feature).HasMaxLength(24);
            e.Property(x => x.Reason).HasMaxLength(300);
        });
        model.Entity<FreeMessageDay>(e =>
        {
            e.ToTable("free_message_usage", t => t.HasCheckConstraint("free_message_daily_count", "\"Used\" BETWEEN 0 AND 10"));
            e.HasKey(x => new { x.AccountId, x.Day });
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<MessagePriceUnits>(e =>
        {
            e.ToTable("message_price_units", t => t.HasCheckConstraint("positive_message_price_units", "\"HighestUnits\" > 0"));
            e.HasKey(x => x.MessageId);
        });
    }
}

public sealed class WalletDbContextFactory : IDesignTimeDbContextFactory<WalletDbContext>
{
    public WalletDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<WalletDbContext>();
        WalletDbContext.Configure(options, "Host=127.0.0.1;Database=fcm_design;Username=fcm");
        return new(options.Options);
    }
}

public sealed class CoinWallet
{
    public Guid AccountId { get; set; }
    public long Balance { get; set; }
    public bool Unlimited { get; set; }
}

public sealed class WalletEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Guid OperationId { get; set; }
    public string Kind { get; set; } = "";
    public long Delta { get; set; }
    public long BeforeBalance { get; set; }
    public long AfterBalance { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ActorId { get; set; }
    public string? Reason { get; set; }
    public bool? BeforeUnlimited { get; set; }
    public bool? AfterUnlimited { get; set; }
}

public sealed class WalletOpen
{
    public Guid AccountId { get; set; }
    public DateOnly Day { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
}

public sealed class RewardClaim
{
    public Guid AccountId { get; set; }
    public DateOnly Day { get; set; }
    public int Level { get; set; }
    public int Amount { get; set; }
    public DateTimeOffset ClaimedAt { get; set; }
}

public sealed class CoinTransfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SenderId { get; set; }
    public Guid RecipientId { get; set; }
    public Guid OperationId { get; set; }
    public Guid? RequestId { get; set; }
    public long Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CoinRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RequesterId { get; set; }
    public Guid PayerId { get; set; }
    public Guid OperationId { get; set; }
    public long Amount { get; set; }
    public string State { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class WalletPrice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Feature { get; set; } = "";
    public int Coins { get; set; }
    public DateTimeOffset EffectiveAt { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public Guid ActorId { get; set; }
    public string? Reason { get; set; }
}

public sealed class FreeMessageDay
{
    public Guid AccountId { get; set; }
    public DateOnly Day { get; set; }
    public int Used { get; set; }
}

public sealed class MessagePriceUnits
{
    public Guid MessageId { get; set; }
    public int HighestUnits { get; set; }
}
