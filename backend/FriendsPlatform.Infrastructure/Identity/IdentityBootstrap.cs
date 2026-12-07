using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class IdentityDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Platform") ??
            "Host=localhost;Database=fcm_design_time;Username=fcm";
        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(connection, postgres => postgres.MigrationsHistoryTable("__IdentityMigrations")).Options;
        return new IdentityDbContext(options);
    }
}

public static partial class IdentityBootstrap
{
    private const string Verification = "verification.manage";
    private const string Suspend = "users.suspend";
    private const string Sessions = "sessions.revoke";
    private const string Review = "chat.review";
    private const string Audit = "security.audit";
    private const string ManageAdmins = "admin.manage";
    private const string ManagePrivacy = "privacy.manage";
    private const string ManageGroups = "groups.manage";
    private const string ManageSettings = "settings.manage";
    public const string CoinGrantPermission = "wallet.grant";
    public const string CoinGrantRole = "coin-grant-admin";
    public const string PasswordRecoveryPermission = "users.password-recover";
    public const string PasswordRecoveryRole = "password-recovery-admin";

    public static async Task InitializeFcmIdentityAsync(this IServiceProvider provider, CancellationToken cancellationToken = default)
    {
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<IdentityDbContext>();
        var config = services.GetRequiredService<IConfiguration>();
        var clock = services.GetRequiredService<TimeProvider>();
        var passwords = services.GetRequiredService<FcmPasswords>();
        var secrets = services.GetRequiredService<IdentitySecrets>();
        await db.Database.MigrateAsync(cancellationToken);

        var adminUsername = ConfigValue(config["Identity:Bootstrap:AdminUsername"]);
        var adminPassword = ConfigValue(config["Identity:Bootstrap:AdminPassword"]);
        var superUsername = ConfigValue(config["Identity:Bootstrap:SuperUsername"]);
        var superPassword = ConfigValue(config["Identity:Bootstrap:SuperPassword"]);
        var totp = ConfigValue(config["Identity:Bootstrap:SuperTotpSecret"]);
        ValidateAccountConfig(adminUsername, adminPassword, "Admin");
        ValidateAccountConfig(superUsername, superPassword, "Super");
        if (superUsername is not null)
        {
            if (adminUsername is not null && string.Equals(adminUsername, superUsername, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Configure different usernames for the normal and Super Admin accounts.");
            if (string.IsNullOrWhiteSpace(totp))
                throw new InvalidOperationException("An initial Super Admin requires a Base32 Identity__Bootstrap__SuperTotpSecret.");
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(FcmTotp.DecodeSecret(totp));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1145111157)", cancellationToken);
        var rolePermissions = new Dictionary<string, string[]>
        {
            ["normal-admin"] = [Verification],
            ["account-moderator"] = [Suspend],
            ["session-moderator"] = [Sessions],
            [CoinGrantRole] = [CoinGrantPermission],
            [PasswordRecoveryRole] = [PasswordRecoveryPermission],
            ["super-admin"] = [Verification, Suspend, Sessions, Review, Audit, ManageAdmins, ManagePrivacy, ManageGroups, ManageSettings,
                CoinGrantPermission, PasswordRecoveryPermission]
        };
        foreach (var role in rolePermissions)
        {
            if (await db.Roles.FindAsync([role.Key], cancellationToken) is null)
                db.Roles.Add(new IdentityRole { Name = role.Key });
            foreach (var permission in role.Value)
            {
                if (await db.Permissions.FindAsync([permission], cancellationToken) is null)
                    db.Permissions.Add(new IdentityPermission { Name = permission });
                if (await db.RolePermissions.FindAsync([role.Key, permission], cancellationToken) is null)
                    db.RolePermissions.Add(new IdentityRolePermission { RoleName = role.Key, PermissionName = permission });
            }
        }

        if (adminUsername is not null)
        {
            var roles = new List<string> { "normal-admin" };
            if (config.GetValue("Identity:Bootstrap:AdminMaySuspend", false))
                roles.Add("account-moderator");
            if (config.GetValue("Identity:Bootstrap:AdminMayRevokeSessions", false))
                roles.Add("session-moderator");
            if (config.GetValue("Identity:Bootstrap:AdminMayGrantCoins", false))
                roles.Add(CoinGrantRole);
            if (config.GetValue("Identity:Bootstrap:AdminMayRecoverPasswords", false))
                roles.Add(PasswordRecoveryRole);
            await SeedAccountAsync(adminUsername, adminPassword!, mode: "admin", roles, null);
        }

        if (superUsername is not null)
            await SeedAccountAsync(superUsername, superPassword!, mode: "super", ["super-admin"], totp);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        async Task SeedAccountAsync(string username, string password, string mode, IEnumerable<string> roles, string? totpSecret)
        {
            var normalized = username.ToUpperInvariant();
            var existing = await db.Accounts.SingleOrDefaultAsync(a => a.NormalizedUsername == normalized, cancellationToken);
            if (existing is not null)
            {
                if (existing.Mode != mode)
                    throw new InvalidOperationException($"The configured {mode} bootstrap username is already in use.");
                return;
            }

            var account = new IdentityAccount
            {
                Username = username, NormalizedUsername = normalized, DisplayName = username, Mode = mode,
                Status = "approved", Discoverable = false, CreatedAt = clock.GetUtcNow()
            };
            account.OwnerId = account.Id;
            db.Accounts.Add(account);
            db.Credentials.Add(new IdentityCredential
            {
                AccountId = account.Id, PasswordHash = await passwords.HashAsync(password, cancellationToken),
                TotpCiphertext = totpSecret is null ? null : secrets.Protect(totpSecret, $"totp/{account.Id}")
            });
            foreach (var role in roles)
                db.RoleGrants.Add(new IdentityRoleGrant { AccountId = account.Id, RoleName = role });
        }
    }

    private static string? ConfigValue(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static void ValidateAccountConfig(string? username, string? password, string kind)
    {
        if (username is null && password is null)
            return;
        if (username is null || password is not { Length: >= 16 and <= 128 } || !UsernamePattern().IsMatch(username))
            throw new InvalidOperationException($"Configure a valid {kind} bootstrap username and a password of 16–128 characters.");
    }

    [GeneratedRegex(@"\A[a-zA-Z][a-zA-Z0-9_.-]{2,29}\z")]
    private static partial Regex UsernamePattern();
}
