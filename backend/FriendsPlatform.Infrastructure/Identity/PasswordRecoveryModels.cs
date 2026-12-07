using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class PasswordRecoveryRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? AccountId { get; set; }
    public string Username { get; set; } = "";
    public string AccessHash { get; set; } = "";
    public string? TemporaryHash { get; set; }
    public DateTimeOffset? TemporaryExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class PasswordRecoveryMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RequestId { get; set; }
    public bool FromAdmin { get; set; }
    public string BodyCiphertext { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

internal static class PasswordRecoveryModels
{
    internal static void Configure(ModelBuilder model)
    {
        var requests = model.Entity<PasswordRecoveryRequest>();
        requests.ToTable("identity_password_recovery_requests");
        requests.HasOne<IdentityAccount>().WithMany().HasForeignKey(row => row.AccountId).OnDelete(DeleteBehavior.Cascade);
        requests.Property(row => row.Username).HasMaxLength(30);
        requests.Property(row => row.AccessHash).HasMaxLength(64);
        requests.Property(row => row.TemporaryHash).HasMaxLength(64);
        requests.Property(row => row.Version).IsConcurrencyToken();
        requests.HasIndex(row => row.AccessHash).IsUnique();
        requests.HasIndex(row => row.AccountId).IsUnique().HasFilter("\"TemporaryHash\" IS NOT NULL");
        requests.HasIndex(row => row.TemporaryHash).IsUnique().HasFilter("\"TemporaryHash\" IS NOT NULL");
        requests.HasIndex(row => row.CreatedAt);
        requests.HasIndex(row => new { row.UpdatedAt, row.Id });

        var messages = model.Entity<PasswordRecoveryMessage>();
        messages.ToTable("identity_password_recovery_messages");
        messages.HasOne<PasswordRecoveryRequest>().WithMany().HasForeignKey(row => row.RequestId);
        messages.HasIndex(row => new { row.RequestId, row.CreatedAt, row.Id });
    }
}
