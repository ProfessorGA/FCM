using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public DbSet<IdentityAccount> Accounts => Set<IdentityAccount>();
    public DbSet<IdentityCredential> Credentials => Set<IdentityCredential>();
    public DbSet<IdentityMfaCredential> MfaCredentials => Set<IdentityMfaCredential>();
    public DbSet<IdentityRecoveryCode> RecoveryCodes => Set<IdentityRecoveryCode>();
    public DbSet<IdentityPasskey> Passkeys => Set<IdentityPasskey>();
    public DbSet<IdentityPasskeyChallenge> PasskeyChallenges => Set<IdentityPasskeyChallenge>();
    public DbSet<VerificationToken> VerificationTokens => Set<VerificationToken>();
    public DbSet<ResetToken> ResetTokens => Set<ResetToken>();
    public DbSet<PasswordRecoveryRequest> PasswordRecoveryRequests => Set<PasswordRecoveryRequest>();
    public DbSet<PasswordRecoveryMessage> PasswordRecoveryMessages => Set<PasswordRecoveryMessage>();
    public DbSet<IdentitySession> Sessions => Set<IdentitySession>();
    public DbSet<IdentityRefreshToken> RefreshTokens => Set<IdentityRefreshToken>();
    public DbSet<TrustedDevice> TrustedDevices => Set<TrustedDevice>();
    public DbSet<DeviceTransfer> DeviceTransfers => Set<DeviceTransfer>();
    public DbSet<IdentityConsent> ConsentRecords => Set<IdentityConsent>();
    public DbSet<IdentitySecurityEvent> SecurityEvents => Set<IdentitySecurityEvent>();
    public DbSet<IdentityRole> Roles => Set<IdentityRole>();
    public DbSet<IdentityPermission> Permissions => Set<IdentityPermission>();
    public DbSet<IdentityRoleGrant> RoleGrants => Set<IdentityRoleGrant>();
    public DbSet<IdentityRolePermission> RolePermissions => Set<IdentityRolePermission>();
    public DbSet<IdentityMail> Mail => Set<IdentityMail>();
    public DbSet<AdminElevation> Elevations => Set<AdminElevation>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        PasswordRecoveryModels.Configure(model);
        var accounts = model.Entity<IdentityAccount>();
        accounts.ToTable("users");
        accounts.HasIndex(a => a.NormalizedUsername).IsUnique();
        accounts.HasIndex(a => a.EmailLookup).IsUnique();
        accounts.HasIndex(a => new { a.OwnerId, a.Mode }).IsUnique();
        accounts.HasIndex(a => new { a.Mode, a.Status, a.Id });
        accounts.HasOne<IdentityAccount>().WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Restrict);
        accounts.Property(a => a.Version).IsConcurrencyToken();
        accounts.Property(a => a.Username).HasMaxLength(30);
        accounts.Property(a => a.NormalizedUsername).HasMaxLength(30);
        accounts.Property(a => a.DisplayName).HasMaxLength(70);
        accounts.Property(a => a.Mode).HasMaxLength(12);
        accounts.Property(a => a.Status).HasMaxLength(20);
        accounts.Property(a => a.StatusBeforeSuspension).HasMaxLength(20);
        accounts.Property(a => a.EmailLookup).HasMaxLength(64);
        accounts.Property(a => a.ShareSignInLocation).HasDefaultValue(true);

        var credentials = model.Entity<IdentityCredential>();
        credentials.ToTable("credentials");
        credentials.HasKey(c => c.AccountId);
        credentials.HasOne<IdentityAccount>().WithOne().HasForeignKey<IdentityCredential>(c => c.AccountId);
        credentials.Property(c => c.Version).IsConcurrencyToken();

        var mfa = model.Entity<IdentityMfaCredential>();
        mfa.ToTable("mfa_credentials");
        mfa.HasKey(m => m.AccountId);
        mfa.HasOne<IdentityAccount>().WithOne().HasForeignKey<IdentityMfaCredential>(m => m.AccountId);
        mfa.Property(m => m.Version).IsConcurrencyToken();

        var recovery = model.Entity<IdentityRecoveryCode>();
        recovery.ToTable("recovery_codes");
        recovery.HasIndex(r => new { r.AccountId, r.Hash }).IsUnique();
        recovery.HasOne<IdentityAccount>().WithMany().HasForeignKey(r => r.AccountId);
        recovery.Property(r => r.ConsumedAt).IsConcurrencyToken();

        var passkeys = model.Entity<IdentityPasskey>();
        passkeys.ToTable("user_passkeys");
        passkeys.HasOne<IdentityAccount>().WithMany().HasForeignKey(k => k.AccountId);
        passkeys.HasIndex(k => k.CredentialHash).IsUnique();
        passkeys.HasIndex(k => new { k.AccountId, k.RelyingPartyId, k.RetiredAt });
        passkeys.Property(k => k.Label).HasMaxLength(70);
        passkeys.Property(k => k.RelyingPartyId).HasMaxLength(253);
        passkeys.Property(k => k.CredentialHash).HasMaxLength(64);
        passkeys.Property(k => k.Version).IsConcurrencyToken();

        var passkeyChallenges = model.Entity<IdentityPasskeyChallenge>();
        passkeyChallenges.ToTable("passkey_challenges");
        passkeyChallenges.HasIndex(c => c.ExpiresAt);
        passkeyChallenges.HasOne<IdentityAccount>().WithMany().HasForeignKey(c => c.AccountId);
        passkeyChallenges.Property(c => c.Purpose).HasMaxLength(12);
        passkeyChallenges.Property(c => c.Label).HasMaxLength(70);
        passkeyChallenges.Property(c => c.BrowserTokenHash).HasMaxLength(64);
        passkeyChallenges.Property(c => c.Origin).HasMaxLength(300);

        var verification = model.Entity<VerificationToken>();
        verification.ToTable("email_verification_tokens");
        verification.HasIndex(t => t.Hash).IsUnique();
        verification.HasIndex(t => new { t.AccountId, t.CreatedAt });
        verification.HasOne<IdentityAccount>().WithMany().HasForeignKey(t => t.AccountId);
        verification.Property(t => t.ConsumedAt).IsConcurrencyToken();

        var reset = model.Entity<ResetToken>();
        reset.ToTable("password_reset_tokens");
        reset.HasIndex(t => t.Hash).IsUnique();
        reset.HasIndex(t => new { t.AccountId, t.CreatedAt });
        reset.HasOne<IdentityAccount>().WithMany().HasForeignKey(t => t.AccountId);
        reset.Property(t => t.ConsumedAt).IsConcurrencyToken();

        var sessions = model.Entity<IdentitySession>();
        sessions.ToTable("sessions");
        sessions.HasIndex(s => s.TokenHash).IsUnique();
        sessions.HasIndex(s => new { s.AccountId, s.ExpiresAt });
        sessions.HasOne<IdentityAccount>().WithMany().HasForeignKey(s => s.AccountId);
        sessions.HasOne<IdentitySession>().WithMany().HasForeignKey(s => s.ParentId).OnDelete(DeleteBehavior.Restrict);
        sessions.HasIndex(s => s.PersistentFamilyId);
        var refresh = model.Entity<IdentityRefreshToken>();
        refresh.ToTable("identity_refresh_tokens");
        refresh.HasIndex(t => t.TokenHash).IsUnique();
        refresh.HasIndex(t => t.FamilyId);
        refresh.HasIndex(t => new { t.DeviceId, t.ExpiresAt });
        refresh.HasOne<IdentityAccount>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
        refresh.HasOne<TrustedDevice>().WithMany().HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.Cascade);
        sessions.HasOne<TrustedDevice>().WithMany().HasForeignKey(s => s.DeviceId).OnDelete(DeleteBehavior.SetNull);
        sessions.HasOne<IdentityPasskey>().WithMany().HasForeignKey(s => s.PasskeyId).OnDelete(DeleteBehavior.SetNull);
        sessions.Property(s => s.Version).IsConcurrencyToken();

        var devices = model.Entity<TrustedDevice>();
        devices.ToTable("trusted_devices");
        devices.HasIndex(d => new { d.AccountId, d.TokenHash }).IsUnique();
        devices.HasOne<IdentityAccount>().WithMany().HasForeignKey(d => d.AccountId);
        devices.Property(d => d.Label).HasMaxLength(70);
        devices.Property(d => d.RevokedAt).IsConcurrencyToken();

        var transfers = model.Entity<DeviceTransfer>();
        transfers.ToTable("device_transfer_requests");
        transfers.HasIndex(d => d.Hash).IsUnique();
        transfers.HasOne<IdentityAccount>().WithMany().HasForeignKey(d => d.AccountId);
        transfers.HasOne<TrustedDevice>().WithMany().HasForeignKey(d => d.IssuerDeviceId).OnDelete(DeleteBehavior.Restrict);
        transfers.Property(d => d.ConsumedAt).IsConcurrencyToken();

        var consent = model.Entity<IdentityConsent>();
        consent.ToTable("consent_records");
        consent.HasIndex(c => new { c.AccountId, c.Version, c.RecordedAt });
        consent.HasOne<IdentityAccount>().WithMany().HasForeignKey(c => c.AccountId);

        var events = model.Entity<IdentitySecurityEvent>();
        events.ToTable("security_events");
        events.HasIndex(e => new { e.AccountId, e.OccurredAt });
        events.HasOne<IdentityAccount>().WithMany().HasForeignKey(e => e.AccountId);

        model.Entity<IdentityRole>().ToTable("roles").HasKey(r => r.Name);
        model.Entity<IdentityPermission>().ToTable("permissions").HasKey(p => p.Name);

        var grants = model.Entity<IdentityRoleGrant>();
        grants.ToTable("role_grants").HasKey(g => new { g.AccountId, g.RoleName });
        grants.HasOne<IdentityAccount>().WithMany().HasForeignKey(g => g.AccountId);
        grants.HasOne<IdentityRole>().WithMany().HasForeignKey(g => g.RoleName);

        var rolePermissions = model.Entity<IdentityRolePermission>();
        rolePermissions.ToTable("role_permissions").HasKey(p => new { p.RoleName, p.PermissionName });
        rolePermissions.HasOne<IdentityRole>().WithMany().HasForeignKey(p => p.RoleName);
        rolePermissions.HasOne<IdentityPermission>().WithMany().HasForeignKey(p => p.PermissionName);

        var mail = model.Entity<IdentityMail>();
        mail.ToTable("identity_mail_outbox");
        mail.HasIndex(m => new { m.CompletedAt, m.NextAttemptAt });
        mail.HasIndex(m => m.ReservedAt);
        mail.Property(m => m.Version).IsConcurrencyToken();

        var elevations = model.Entity<AdminElevation>();
        elevations.ToTable("admin_elevations");
        elevations.HasKey(e => e.SessionId);
        elevations.HasOne<IdentitySession>().WithOne().HasForeignKey<AdminElevation>(e => e.SessionId);
        elevations.HasOne<IdentityAccount>().WithMany().HasForeignKey(e => e.RequestedBy);
    }
}

public sealed class IdentityAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string Username { get; set; } = "";
    public string NormalizedUsername { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Mode { get; set; } = "main";
    public string Status { get; set; } = "pending";
    public string? StatusBeforeSuspension { get; set; }
    public DateTimeOffset? SuspendedUntil { get; set; }
    public bool Discoverable { get; set; } = true;
    public bool RequireTrustedHistory { get; set; }
    public string? FullNameCiphertext { get; set; }
    public string? EmailCiphertext { get; set; }
    public string? EmailLookup { get; set; }
    public DateTimeOffset? EmailVerifiedAt { get; set; }
    public string? ContactEmailCiphertext { get; set; }
    public string? ContactPhoneCiphertext { get; set; }
    public DateTimeOffset? ContactSubmittedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool ShareSignInLocation { get; set; } = true;
    public DateTimeOffset? SignInLocationConsentAt { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();

    public bool RestoreExpiredSuspension(DateTimeOffset now)
    {
        if (Status != "suspended" || SuspendedUntil is null || SuspendedUntil > now)
            return false;
        Status = StatusBeforeSuspension ?? "rejected";
        SuspendedUntil = null;
        StatusBeforeSuspension = null;
        return true;
    }
}

public sealed class IdentityCredential
{
    public Guid AccountId { get; set; }
    public string PasswordHash { get; set; } = "";
    public string? TotpCiphertext { get; set; }
    public long? LastTotpStep { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class IdentityMfaCredential
{
    public Guid AccountId { get; set; }
    public string SecretCiphertext { get; set; } = "";
    public DateTimeOffset? SetupExpiresAt { get; set; }
    public DateTimeOffset? EnabledAt { get; set; }
    public long? LastStep { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class IdentityRecoveryCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset? ConsumedAt { get; set; }
}

public sealed class VerificationToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

public sealed class ResetToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

public sealed class IdentitySession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Guid? ParentId { get; set; }
    public Guid? PasskeyId { get; set; }
    public Guid? DeviceId { get; set; }
    public string TokenHash { get; set; } = "";
    public string DeviceLabel { get; set; } = "";
    public string? SignInLocationCiphertext { get; set; }
    public bool SkipLocationSharing { get; set; }
    public Guid? PersistentFamilyId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class IdentityRefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FamilyId { get; set; }
    public Guid AccountId { get; set; }
    public Guid DeviceId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class TrustedDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public string TokenHash { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class DeviceTransfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Guid IssuerDeviceId { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

public sealed class IdentityConsent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public int Version { get; set; }
    public bool AnalyticsAccepted { get; set; }
    public bool PresenceAnalyticsAccepted { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

public sealed class IdentitySecurityEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? SessionId { get; set; }
    public string Kind { get; set; } = "";
    public string? DetailCiphertext { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class IdentityRole
{
    public string Name { get; set; } = "";
}

public sealed class IdentityPermission
{
    public string Name { get; set; } = "";
}

public sealed class IdentityRoleGrant
{
    public Guid AccountId { get; set; }
    public string RoleName { get; set; } = "";
}

public sealed class IdentityRolePermission
{
    public string RoleName { get; set; } = "";
    public string PermissionName { get; set; } = "";
}

public sealed class IdentityMail
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? RecipientCiphertext { get; set; }
    public string? BodyCiphertext { get; set; }
    public string Subject { get; set; } = "";
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? ReservedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class AdminElevation
{
    public Guid SessionId { get; set; }
    public Guid RequestedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
