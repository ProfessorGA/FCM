using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class IdentityPasskey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public string RelyingPartyId { get; set; } = "";
    public string CredentialHash { get; set; } = "";
    public byte[] CredentialId { get; set; } = [];
    public byte[] PublicKey { get; set; } = [];
    public string[] Transports { get; set; } = [];
    public string Label { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public long SignCount { get; set; }
    public bool IsUserVerified { get; set; }
    public bool IsBackupEligible { get; set; }
    public bool IsBackedUp { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();

    public UserPasskeyInfo ForVerification() => new(CredentialId, PublicKey, CreatedAt, checked((uint)SignCount),
        Transports, IsUserVerified, IsBackupEligible, IsBackedUp, [], []);
}

public sealed class IdentityPasskeyChallenge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? AccountId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? CredentialVersion { get; set; }
    public string Purpose { get; set; } = "";
    public string Origin { get; set; } = "";
    public string? BrowserTokenHash { get; set; }
    public string? StateCiphertext { get; set; }
    public string? Label { get; set; }
    public int? DurationMinutes { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

public sealed class FcmPasskeyStore(IdentityDbContext db) : IUserPasskeyStore<IdentityAccount>
{
    public string? RelyingPartyId { get; set; }
    public IdentityPasskey? VerifiedCandidate { get; private set; }

    public Task<IdentityAccount?> FindByIdAsync(string userId, CancellationToken ct) =>
        Guid.TryParseExact(userId, "D", out var id)
            ? db.Accounts.SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main", ct)
            : Task.FromResult<IdentityAccount?>(null);

    public async Task<IdentityAccount?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken ct)
    {
        var hash = GetCredentialHash(credentialId);
        return await (from key in db.Passkeys
                      join account in db.Accounts on key.AccountId equals account.Id
                      where key.CredentialHash == hash
                      select account).FirstOrDefaultAsync(ct);
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(IdentityAccount user, CancellationToken ct)
    {
        var registered = await Active(user.Id).AsNoTracking().Take(10).ToArrayAsync(ct);
        return registered.Select(k => k.ForVerification()).ToArray();
    }

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(IdentityAccount user, byte[] credentialId, CancellationToken ct)
    {
        var hash = GetCredentialHash(credentialId);
        VerifiedCandidate = await Active(user.Id).SingleOrDefaultAsync(k => k.CredentialHash == hash, ct);
        return VerifiedCandidate?.ForVerification();
    }

    private IQueryable<IdentityPasskey> Active(Guid userId) =>
        db.Passkeys.Where(k => k.AccountId == userId && k.RelyingPartyId == RelyingPartyId && k.RetiredAt == null);

    public static string GetCredentialHash(byte[] credentialId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(credentialId));

    public Task<string> GetUserIdAsync(IdentityAccount user, CancellationToken ct) => Task.FromResult(user.Id.ToString("D"));
    public Task<string?> GetUserNameAsync(IdentityAccount user, CancellationToken ct) => Task.FromResult<string?>(user.Username);
    public Task<string?> GetNormalizedUserNameAsync(IdentityAccount user, CancellationToken ct) =>
        Task.FromResult<string?>(user.NormalizedUsername);

    public Task<IdentityAccount?> FindByNameAsync(string normalizedUserName, CancellationToken ct) =>
        db.Accounts.SingleOrDefaultAsync(a => a.Mode == "main" && a.NormalizedUsername == normalizedUserName, ct);

    // FCM owns account changes and persists a verified passkey with its audit and concurrency checks.
    public Task<IdentityResult> CreateAsync(IdentityAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> UpdateAsync(IdentityAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> DeleteAsync(IdentityAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task SetUserNameAsync(IdentityAccount user, string? userName, CancellationToken ct) => throw new NotSupportedException();
    public Task SetNormalizedUserNameAsync(IdentityAccount user, string? normalizedName, CancellationToken ct) => throw new NotSupportedException();
    public Task AddOrUpdatePasskeyAsync(IdentityAccount user, UserPasskeyInfo passkey, CancellationToken ct) => throw new NotSupportedException();
    public Task RemovePasskeyAsync(IdentityAccount user, byte[] credentialId, CancellationToken ct) => throw new NotSupportedException();
    public void Dispose() { }
}
