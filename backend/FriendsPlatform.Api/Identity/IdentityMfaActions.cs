using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

internal sealed class IdentityMfaActions(
    IdentityDbContext db, IdentitySecrets secrets, FcmPasswords passwords, FcmSessionAccess access, TimeProvider clock)
{
    public async Task<IResult> StatusAsync(HttpContext context, CancellationToken ct)
    {
        var account = IdentityActions.ReadId(context);
        var enabled = await db.MfaCredentials.AnyAsync(m => m.AccountId == account && m.EnabledAt != null, ct);
        return Results.Ok(new { enabled });
    }

    public async Task<IResult> SetupAsync(MfaSetupInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.MfaSetup.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var id = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var credential = await VerifyPasswordAsync(id, input.Password, now, ct);
        if (credential is null)
            return Results.Unauthorized();
        var mfa = await db.MfaCredentials.FindAsync([id], ct);
        if (mfa?.EnabledAt != null)
            return Results.Problem(statusCode: 409, title: "An authenticator is already enabled.");

        var newSecret = FcmTotp.NewSecret();
        var expires = now.AddMinutes(10);
        if (mfa is null)
        {
            mfa = new IdentityMfaCredential { AccountId = id };
            db.MfaCredentials.Add(mfa);
        }
        mfa.SecretCiphertext = secrets.Protect(newSecret, $"user-totp/{id}");
        mfa.SetupExpiresAt = expires;
        mfa.Version = Guid.NewGuid();
        access.Audit(id, "mfa.setup-started", sessionId);
        if (!await SaveAsync(ct))
            return Results.Conflict();

        var label = Uri.EscapeDataString("FCM:" + context.User.FindFirst("username")!.Value);
        var uri = $"otpauth://totp/{label}?secret={newSecret}&issuer=FCM&algorithm=SHA1&digits=6&period=30";
        return Results.Ok(new { secret = newSecret, otpauthUri = uri, expiresAt = expires });
    }

    public async Task<IResult> ConfirmAsync(MfaConfirmInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.MfaConfirm.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var id = IdentityActions.ReadId(context);
        var session = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var credential = await VerifyPasswordAsync(id, input.Password, now, ct);
        if (credential is null)
            return Results.Unauthorized();
        var mfa = await db.MfaCredentials.FindAsync([id], ct);
        if (mfa?.EnabledAt != null || mfa?.SetupExpiresAt is not { } expires || expires <= now)
            return Results.Problem(statusCode: 409, title: "Start a new authenticator setup before confirming.");

        var step = VerifyTotp(mfa, input.Code, now);
        if (step is null)
        {
            RecordFailure(credential, now);
            await SaveAsync(ct);
            return Results.Unauthorized();
        }

        var recoveryCodes = new string[8];
        for (var index = 0; index < recoveryCodes.Length; index++)
        {
            var code = IdentitySecrets.NewToken();
            recoveryCodes[index] = code;
            db.RecoveryCodes.Add(new IdentityRecoveryCode { AccountId = id, Hash = IdentitySecrets.HashToken(code) });
        }
        mfa.LastStep = step.Value;
        mfa.EnabledAt = now;
        mfa.SetupExpiresAt = null;
        mfa.Version = Guid.NewGuid();
        ClearFailures(credential);
        access.Audit(id, "mfa.enabled", session);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await SaveAsync(ct))
            return Results.Conflict();
        await RevokeOtherSessionsAsync(id, session, now, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new { enabled = true, recoveryCodes });
    }

    public async Task<IResult> DisableAsync(MfaConfirmInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.MfaConfirm.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var id = IdentityActions.ReadId(context);
        var session = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var credential = await VerifyPasswordAsync(id, input.Password, now, ct);
        if (credential is null)
            return Results.Unauthorized();
        var mfa = await db.MfaCredentials.FindAsync([id], ct);
        if (mfa?.EnabledAt is null)
            return Results.Ok(new { enabled = false });

        if (!await TryFactorAsync(mfa, input.Code, now, ct))
        {
            RecordFailure(credential, now);
            await SaveAsync(ct);
            return Results.Unauthorized();
        }

        ClearFailures(credential);
        db.MfaCredentials.Remove(mfa);
        access.Audit(id, "mfa.disabled", session);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await SaveAsync(ct))
            return Results.Conflict();
        await db.RecoveryCodes.Where(r => r.AccountId == id).ExecuteDeleteAsync(ct);
        await RevokeOtherSessionsAsync(id, session, now, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new { enabled = false });
    }

    internal async Task<(IdentityCredential? Credential, IResult? Failure)> CheckPasskeyStepUpAsync(
        Guid accountId, string password, string? code, DateTimeOffset now, CancellationToken ct)
    {
        var credential = await VerifyPasswordAsync(accountId, password, now, ct);
        if (credential is null)
            return (null, Results.Unauthorized());

        var factor = await db.MfaCredentials.SingleOrDefaultAsync(m => m.AccountId == accountId && m.EnabledAt != null, ct);
        if (factor is not null)
        {
            if (string.IsNullOrEmpty(code))
                return (null, Results.Problem(statusCode: 428, title: "Enter your authenticator or recovery code."));
            if (!await TryFactorAsync(factor, code, now, ct))
            {
                RecordFailure(credential, now);
                await SaveAsync(ct);
                return (null, Results.Unauthorized());
            }
        }
        ClearFailures(credential);
        return (credential, null);
    }

    internal async Task<bool> TryFactorAsync(IdentityMfaCredential mfa, string code, DateTimeOffset now, CancellationToken ct)
    {
        if (code.Length == 6)
        {
            var step = VerifyTotp(mfa, code, now);
            if (step is null)
                return false;
            mfa.LastStep = step.Value;
            mfa.Version = Guid.NewGuid();
            return true;
        }

        var hash = IdentitySecrets.HashToken(code);
        var recovery = await db.RecoveryCodes.SingleOrDefaultAsync(r =>
            r.AccountId == mfa.AccountId && r.Hash == hash && r.ConsumedAt == null, ct);
        if (recovery is null)
            return false;
        recovery.ConsumedAt = now;
        mfa.Version = Guid.NewGuid();
        access.Audit(mfa.AccountId, "mfa.recovery-code-used");
        return true;
    }

    internal void RecordFailure(IdentityCredential credential, DateTimeOffset now, Guid? sessionId = null)
    {
        if (credential.LockedUntil is not null)
        {
            credential.FailedAttempts = 0;
            credential.LockedUntil = null;
        }
        if (++credential.FailedAttempts >= 5)
        {
            credential.LockedUntil = now.AddMinutes(15);
            access.Audit(credential.AccountId, "credential.locked", sessionId);
        }
        credential.Version = Guid.NewGuid();
    }

    internal static void ClearFailures(IdentityCredential credential)
    {
        credential.FailedAttempts = 0;
        credential.LockedUntil = null;
        credential.Version = Guid.NewGuid();
    }

    private long? VerifyTotp(IdentityMfaCredential mfa, string code, DateTimeOffset now) =>
        code.Length == 6 ? FcmTotp.Verify(secrets.Unprotect(mfa.SecretCiphertext, $"user-totp/{mfa.AccountId}")!,
            code, mfa.LastStep, now) : null;

    private async Task<IdentityCredential?> VerifyPasswordAsync(Guid accountId, string password, DateTimeOffset now,
        CancellationToken ct)
    {
        var credential = await db.Credentials.SingleAsync(c => c.AccountId == accountId, ct);
        if (credential.LockedUntil > now)
            return null;
        if (await passwords.VerifyAsync(password, credential.PasswordHash, ct))
            return credential;

        RecordFailure(credential, now);
        await SaveAsync(ct);
        return null;
    }

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || IdentityActions.UniqueConflict(error))
        {
            return false;
        }
    }

    private Task<int> RevokeOtherSessionsAsync(Guid account, Guid current, DateTimeOffset now, CancellationToken ct) =>
        db.Sessions.Where(s => s.AccountId == account && s.Id != current && s.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now).SetProperty(s => s.Version, Guid.NewGuid()), ct);
}
