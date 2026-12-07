using System.Data;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Api.Identity;

internal sealed class PersistentSessions(IdentityDbContext db, FcmSessionAccess access, IdentityCookies cookies,
    RealtimeAudience realtime, TimeProvider clock, FcmAccountPolicy policy)
{
    private const string CookieName = "mobile";
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(1);

    public async Task<IResult> StatusAsync(HttpContext context, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (cookies.Read(context, CookieName) is not { Length: 43 } token ||
            cookies.Read(context, "device") is not { Length: 43 } proof)
            return Results.Ok(new { ExpiresAt = (DateTimeOffset?)null });
        var id = IdentityActions.ReadId(context);
        var hash = IdentitySecrets.HashToken(token);
        var proofHash = IdentitySecrets.HashToken(proof);
        var expires = await db.RefreshTokens.Where(t => t.TokenHash == hash && t.AccountId == id && t.ExpiresAt > now &&
                t.ConsumedAt == null && t.RevokedAt == null && db.TrustedDevices.Any(d => d.Id == t.DeviceId &&
                    d.TokenHash == proofHash && d.RevokedAt == null))
            .Select(t => (DateTimeOffset?)t.ExpiresAt).SingleOrDefaultAsync(ct);
        return Results.Ok(new { ExpiresAt = expires });
    }

    public async Task<IResult> EnrollAsync(HttpContext context, CancellationToken ct)
    {
        if (!context.User.HasClaim("status", "approved") &&
            !(policy.AllowPendingAccess && context.User.HasClaim("status", "pending")))
            return Results.Forbid();
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var proof = cookies.Read(context, "device");
        if (!await access.HasTrustedDeviceAsync(sessionId, proof, ct))
            return Results.Problem(statusCode: 403, title: "Trust this browser in Devices & sessions first.");

        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var session = await db.Sessions.SingleAsync(s => s.Id == sessionId, ct);
            if (session.DeviceId is not Guid device || session.RevokedAt != null || session.ExpiresAt <= now ||
                !await db.TrustedDevices.AnyAsync(d => d.Id == device && d.RevokedAt == null, ct))
                return Results.Forbid();
            var family = Guid.NewGuid();
            await db.RefreshTokens.Where(t => t.DeviceId == device && t.RevokedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(t => t.RevokedAt, now), ct);
            session.PersistentFamilyId = family;
            session.Version = Guid.NewGuid();
            var expires = now + MaxLifetime;
            var token = Issue(family, session.AccountId, device, expires);
            access.Audit(session.AccountId, "mobile.enrolled", session.Id);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            cookies.Write(context, CookieName, token, expires);
            return Results.Ok(new { ExpiresAt = expires });
        }
        catch (Exception error) when (Retryable(error))
        {
            return Results.Conflict();
        }
    }

    public async Task<IResult> RefreshAsync(HttpContext context, CancellationToken ct)
    {
        var proof = cookies.Read(context, "device");
        var token = cookies.Read(context, CookieName);
        if (proof is not { Length: 43 } || token is not { Length: 43 })
            return Results.Unauthorized();

        var now = clock.GetUtcNow();
        var proofHash = IdentitySecrets.HashToken(proof);
        var tokenHash = IdentitySecrets.HashToken(token);
        var allowPending = policy.AllowPendingAccess;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var match = await (from grant in db.RefreshTokens.AsNoTracking()
                               join device in db.TrustedDevices.AsNoTracking() on grant.DeviceId equals device.Id
                               join account in db.Accounts.AsNoTracking() on grant.AccountId equals account.Id
                               where grant.TokenHash == tokenHash && grant.ExpiresAt > now && grant.RevokedAt == null
                                   && device.AccountId == account.Id && device.RevokedAt == null && device.TokenHash == proofHash
                                   && account.Mode == "main" && (account.Status == "approved" || allowPending && account.Status == "pending")
                               select new { Grant = grant, Device = device, Account = account }).SingleOrDefaultAsync(ct);
            if (match is null)
                return Results.Unauthorized();

            if (match.Grant.ConsumedAt != null)
            {
                await RevokeFamilyAsync(match.Grant.FamilyId, now, ct);
                access.Audit(match.Account.Id, "mobile.refresh-reused");
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                cookies.Clear(context, CookieName);
                cookies.Clear(context, "session");
                await realtime.RevalidateAsync(ct);
                return Results.Unauthorized();
            }

            var rotating = await db.RefreshTokens.FindAsync([match.Grant.Id], ct);
            rotating!.ConsumedAt = now;
            var refreshed = Issue(rotating.FamilyId, rotating.AccountId, rotating.DeviceId, rotating.ExpiresAt);
            var old = await access.ByTokenAsync(cookies.Read(context, "session"), ct);
            if (old is not null && old.Account.Id != match.Account.Id)
                return Results.Unauthorized();
            if (old?.Session.PersistentFamilyId == rotating.FamilyId)
                await db.Sessions.Where(s => s.Id == old!.Session.Id && s.RevokedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(s => s.RevokedAt, now), ct);
            var expiry = now + SessionLifetime < rotating.ExpiresAt ? now + SessionLifetime : rotating.ExpiresAt;
            var sessionToken = IdentitySecrets.NewToken();
            var session = new IdentitySession
            {
                AccountId = match.Account.Id, DeviceId = match.Device.Id, PersistentFamilyId = rotating.FamilyId,
                SkipLocationSharing = true,
                TokenHash = IdentitySecrets.HashToken(sessionToken), DeviceLabel = match.Device.Label,
                CreatedAt = now, LastSeenAt = now, ExpiresAt = expiry
            };
            db.Sessions.Add(session);
            access.Audit(match.Account.Id, "mobile.refreshed", session.Id);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            cookies.Write(context, CookieName, refreshed, rotating.ExpiresAt);
            cookies.Write(context, "session", sessionToken, expiry);
            cookies.Clear(context, "elevation");
            return Results.Ok(new SessionView(match.Account.Id, match.Account.OwnerId, match.Account.Username,
                match.Account.DisplayName, "main", expiry, now, match.Account.Status, [], session.Id));
        }
        catch (Exception error) when (Retryable(error))
        {
            return Results.Conflict();
        }
    }

    public async Task RevokeCookieAsync(HttpContext context, CancellationToken ct)
    {
        if (cookies.Read(context, CookieName) is { Length: 43 } token &&
            cookies.Read(context, "device") is { Length: 43 } proof)
        {
            var tokenHash = IdentitySecrets.HashToken(token);
            var proofHash = IdentitySecrets.HashToken(proof);
            var family = await db.RefreshTokens.Where(t => t.TokenHash == tokenHash &&
                    db.TrustedDevices.Any(d => d.Id == t.DeviceId && d.TokenHash == proofHash))
                .Select(t => (Guid?)t.FamilyId).SingleOrDefaultAsync(ct);
            if (family is Guid id)
                await RevokeFamilyAsync(id, clock.GetUtcNow(), ct);
        }
        cookies.Clear(context, CookieName);
    }

    public async Task RemoveOtherAccountCookieAsync(HttpContext context, Guid accountId, CancellationToken ct)
    {
        if (cookies.Read(context, CookieName) is not { Length: 43 } raw)
            return;
        var hash = IdentitySecrets.HashToken(raw);
        if (!await db.RefreshTokens.AnyAsync(t => t.TokenHash == hash && t.AccountId == accountId &&
                t.ConsumedAt == null && t.RevokedAt == null && t.ExpiresAt > clock.GetUtcNow(), ct))
            await RevokeCookieAsync(context, ct);
    }

    private async Task RevokeFamilyAsync(Guid family, DateTimeOffset now, CancellationToken ct)
    {
        await db.RefreshTokens.Where(t => t.FamilyId == family && t.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(t => t.RevokedAt, now), ct);
        await db.Sessions.Where(s => s.PersistentFamilyId == family && s.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);
    }

    private string Issue(Guid family, Guid account, Guid device, DateTimeOffset expires)
    {
        var raw = IdentitySecrets.NewToken();
        db.RefreshTokens.Add(new IdentityRefreshToken { FamilyId = family, AccountId = account, DeviceId = device,
            ExpiresAt = expires, TokenHash = IdentitySecrets.HashToken(raw) });
        return raw;
    }

    private static bool Retryable(Exception error) => error is DbUpdateConcurrencyException
        or PostgresException { SqlState: PostgresErrorCodes.SerializationFailure }
        or DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.SerializationFailure } };
}
