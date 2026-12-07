using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

internal sealed class MemberPasswords(IdentityDbContext db, FcmPasswords passwords, FcmSessionAccess access,
    IdentityMfaActions mfa, IdentityCookies cookies, TimeProvider clock)
{
    internal async Task<IResult> ChangeAsync(PasswordChangeInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.PasswordChange.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var id = IdentityActions.ReadId(context);
        var session = IdentityActions.ReadId(context, "session_id");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await LockAccountAsync(db, id, ct);
        if (account is null || !await access.IsActiveAsync(session, ct))
            return Results.Unauthorized();

        var credential = await db.Credentials.SingleOrDefaultAsync(row => row.AccountId == id, ct);
        if (credential is null)
            return Results.Unauthorized();
        var now = clock.GetUtcNow();
        if (credential.LockedUntil > now)
            return Results.Problem(statusCode: 400, title: "Password confirmation is temporarily locked. Try again in 15 minutes.");

        if (!await passwords.VerifyAsync(input.CurrentPassword, credential.PasswordHash, ct))
        {
            mfa.RecordFailure(credential, now, session);
            if (!await SaveAsync(ct))
                return Changed();
            await transaction.CommitAsync(ct);
            return Results.Problem(statusCode: 400, title: "The current password is incorrect.");
        }
        if (string.Equals(input.CurrentPassword, input.NewPassword, StringComparison.Ordinal))
            return Results.Problem(statusCode: 400, title: "Choose a different new password.");

        if (!await CompleteAsync(account, credential, input.NewPassword, "password.changed", session, id, ct))
            return Changed();
        await transaction.CommitAsync(ct);
        cookies.Clear(context, "session");
        cookies.Clear(context, "mobile");
        return Results.NoContent();
    }

    internal async Task<IResult> ResetWithTemporaryAsync(TemporaryPasswordInput input, CancellationToken ct)
    {
        if (IdentityValidation.TemporaryPassword.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        if (string.Equals(input.TemporaryPassword, input.NewPassword, StringComparison.Ordinal))
            return Results.Problem(statusCode: 400, title: "Choose a new password that differs from the temporary password.");

        var hash = IdentitySecrets.HashToken(input.TemporaryPassword);
        var username = IdentityActions.Normalize(input.Username);
        var now = clock.GetUtcNow();
        var id = await (from ticket in db.PasswordRecoveryRequests
            join member in db.Accounts on ticket.AccountId equals (Guid?)member.Id
            where ticket.TemporaryHash == hash && ticket.TemporaryExpiresAt > now && ticket.ClosedAt == null
                && member.Mode == "main" && member.NormalizedUsername == username
            select (Guid?)member.Id).SingleOrDefaultAsync(ct);
        if (id is not Guid accountId)
            return InvalidTemporary();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await LockAccountAsync(db, accountId, ct);
        if (account is null || account.NormalizedUsername != username)
            return InvalidTemporary();

        now = clock.GetUtcNow();
        var request = await db.PasswordRecoveryRequests.SingleOrDefaultAsync(row => row.AccountId == accountId &&
            row.TemporaryHash == hash && row.TemporaryExpiresAt > now && row.ClosedAt == null, ct);
        var credential = await db.Credentials.SingleOrDefaultAsync(row => row.AccountId == accountId, ct);
        if (request is null || credential is null)
            return InvalidTemporary();

        request.TemporaryHash = null;
        request.TemporaryExpiresAt = null;
        request.ClosedAt = now;
        request.UpdatedAt = now;
        request.Version = Guid.NewGuid();
        if (!await CompleteAsync(account, credential, input.NewPassword, "password.temporary-used", null, null, ct))
            return InvalidTemporary();
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    internal async Task<IResult> ResetWithEmailAsync(ResetInput input, CancellationToken ct)
    {
        if (IdentityValidation.Reset.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var hash = IdentitySecrets.HashToken(input.Token);
        var now = clock.GetUtcNow();
        var id = await db.ResetTokens.Where(row => row.Hash == hash && row.ConsumedAt == null && row.ExpiresAt > now)
            .Select(row => (Guid?)row.AccountId).SingleOrDefaultAsync(ct);
        if (id is not Guid accountId)
            return InvalidLink();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await LockAccountAsync(db, accountId, ct);
        var credential = await db.Credentials.SingleOrDefaultAsync(row => row.AccountId == accountId, ct);
        now = clock.GetUtcNow();
        if (account is null || credential is null || !await db.ResetTokens.AnyAsync(row =>
            row.Hash == hash && row.ConsumedAt == null && row.ExpiresAt > now, ct))
            return InvalidLink();

        if (!await CompleteAsync(account, credential, input.Password, "password.reset", null, null, ct))
            return InvalidLink();
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static Task<IdentityAccount?> LockAccountAsync(IdentityDbContext db, Guid id, CancellationToken ct) =>
        db.Accounts.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(row => row.Mode == "main" && row.Status != "erased" && row.Status != "archived", ct);

    internal static Task<int> RevokeTemporaryAsync(IdentityDbContext db, Guid id, CancellationToken ct) =>
        db.PasswordRecoveryRequests.Where(row => row.AccountId == id && row.TemporaryHash != null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.TemporaryHash, (string?)null)
                .SetProperty(row => row.TemporaryExpiresAt, (DateTimeOffset?)null)
                .SetProperty(row => row.Version, Guid.NewGuid()), ct);

    private async Task<bool> CompleteAsync(IdentityAccount account, IdentityCredential credential, string password,
        string eventName, Guid? session, Guid? actor, CancellationToken ct)
    {
        var id = account.Id;
        credential.PasswordHash = await passwords.HashAsync(password, ct);
        IdentityMfaActions.ClearFailures(credential);
        account.Version = Guid.NewGuid();
        access.Audit(id, eventName, session, actor);
        if (!await SaveAsync(ct))
            return false;

        var now = clock.GetUtcNow();
        await RevokeTemporaryAsync(db, id, ct);
        await db.ResetTokens.Where(row => row.AccountId == id && row.ConsumedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConsumedAt, now), ct);
        var family = db.Accounts.Where(row => row.OwnerId == id).Select(row => row.Id);
        await db.Sessions.Where(row => family.Contains(row.AccountId) && row.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAt, now)
                .SetProperty(row => row.Version, Guid.NewGuid()), ct);
        await db.RefreshTokens.Where(row => row.AccountId == id && row.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.RevokedAt, now), ct);
        return true;
    }

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    private static IResult Changed() => Results.Problem(statusCode: 409, title: "The account changed. Sign in again and retry.");
    private static IResult InvalidLink() => Results.Problem(statusCode: 400, title: "This link is invalid or expired.");
    private static IResult InvalidTemporary() => Results.Problem(statusCode: 400, title: "The username or temporary password is invalid or expired.");
}
