using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Wallet;

public sealed partial class WalletDbContext
{
    public DbSet<CosmeticItem> ShopItems => Set<CosmeticItem>();
    public DbSet<CosmeticPurchase> Purchases => Set<CosmeticPurchase>();
    public DbSet<ChallengeAttempt> ChallengeAttempts => Set<ChallengeAttempt>();
    public DbSet<ExperienceEvent> ExperienceEvents => Set<ExperienceEvent>();
    public DbSet<ChallengeRankingPreference> ChallengeRankingPreferences => Set<ChallengeRankingPreference>();

    private static void ConfigureEngagement(ModelBuilder model)
    {
        model.Entity<CosmeticItem>(e =>
        {
            e.ToTable("shop_items", table => table.HasCheckConstraint("shop_price_positive", "\"Coins\" > 0"));
            e.HasKey(row => row.Id);
            e.Property(row => row.Id).HasMaxLength(32);
            e.Property(row => row.Name).HasMaxLength(60);
            e.HasData(
                new CosmeticItem { Id = "tide", Name = "Tide ring", Coins = 60, Order = 1 },
                new CosmeticItem { Id = "sunrise", Name = "Sunrise ring", Coins = 80, Order = 2 },
                new CosmeticItem { Id = "signal", Name = "Signal ring", Coins = 110, Order = 3 });
        });
        model.Entity<CosmeticPurchase>(e =>
        {
            e.ToTable("cosmetic_purchases", table => table.HasCheckConstraint("purchase_price_positive", "\"Coins\" > 0"));
            e.HasKey(row => new { row.AccountId, row.ItemId });
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<CosmeticItem>().WithMany().HasForeignKey(row => row.ItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(row => new { row.AccountId, row.OperationId }).IsUnique();
            e.HasIndex(row => row.AccountId).IsUnique().HasFilter("\"Equipped\" = TRUE");
        });
        model.Entity<ChallengeAttempt>(e =>
        {
            e.ToTable("challenge_attempts", table => table.HasCheckConstraint("challenge_attempts_bounded", "\"Number\" BETWEEN 1 AND 3"));
            e.HasKey(row => new { row.AccountId, row.Day, row.Number });
            e.Property(row => row.ChallengeId).HasMaxLength(40);
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(row => new { row.AccountId, row.OperationId }).IsUnique();
            e.HasIndex(row => new { row.AccountId, row.Day }).IsUnique().HasFilter("\"Correct\" = TRUE");
        });
        model.Entity<ExperienceEvent>(e =>
        {
            e.ToTable("xp_events", table => table.HasCheckConstraint("positive_xp_points", "\"Points\" > 0"));
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(row => new { row.AccountId, row.Day }).IsUnique();
        });
        model.Entity<ChallengeRankingPreference>(e =>
        {
            e.ToTable("challenge_ranking_preferences");
            e.HasKey(row => row.AccountId);
            e.HasOne<CoinWallet>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

public sealed class CosmeticItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Coins { get; set; }
    public int Order { get; set; }
}

public sealed class CosmeticPurchase
{
    public Guid AccountId { get; set; }
    public string ItemId { get; set; } = "";
    public Guid OperationId { get; set; }
    public int Coins { get; set; }
    public bool Equipped { get; set; }
    public DateTimeOffset PurchasedAt { get; set; }
}

public sealed class ChallengeAttempt
{
    public Guid AccountId { get; set; }
    public DateOnly Day { get; set; }
    public int Number { get; set; }
    public string ChallengeId { get; set; } = "";
    public Guid OperationId { get; set; }
    public int Choice { get; set; }
    public bool Correct { get; set; }
    public int Coins { get; set; }
    public int Experience { get; set; }
    public DateTimeOffset AttemptedAt { get; set; }
}

public sealed class ExperienceEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public DateOnly Day { get; set; }
    public int Points { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChallengeRankingPreference
{
    public Guid AccountId { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
}
