using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed record FcmSessionRecord
{
    public required IdentitySession Session { get; init; }
    public required IdentityAccount Account { get; init; }
}

public sealed record FcmRealtimeSession(Guid Id, Guid CredentialId, string Mode, bool RequireTrustedHistory, string? DeviceTokenHash);

public sealed class FcmSessionAccess(IdentityDbContext db, TimeProvider clock, FcmAccountPolicy policy)
{
    private IQueryable<FcmSessionRecord> Active()
    {
        var now = clock.GetUtcNow();
        var gate = policy.RequireApproval;
        return from session in db.Sessions.AsNoTracking()
               join account in db.Accounts.AsNoTracking() on session.AccountId equals account.Id
               join owner in db.Accounts.AsNoTracking() on account.OwnerId equals owner.Id
               where session.RevokedAt == null && session.ExpiresAt > now &&
               (session.PersistentFamilyId == null || db.RefreshTokens.Any(t => t.FamilyId == session.PersistentFamilyId &&
                   t.DeviceId == session.DeviceId && t.ConsumedAt == null && t.RevokedAt == null && t.ExpiresAt > now &&
                   db.TrustedDevices.Any(d => d.Id == t.DeviceId && d.RevokedAt == null))) &&
               ((account.Mode == "main" &&
                    (account.Status == "pending" || account.Status == "approved" ||
                     gate && (account.Status == "rejected" || account.Status == "reverification")))
                || (account.Mode == "demo" && account.Status == "approved" && owner.Mode == "main" &&
                    (owner.Status == "approved" || !gate && owner.Status == "pending" || owner.Status == "suspended" &&
                     owner.SuspendedUntil <= now && (owner.StatusBeforeSuspension == "approved" ||
                         !gate && owner.StatusBeforeSuspension == "pending")))
                || ((account.Mode == "admin" || account.Mode == "super") && account.Status == "approved"))
               select new FcmSessionRecord { Session = session, Account = account };
    }

    public async Task<FcmSessionRecord?> ByTokenAsync(string? token, CancellationToken cancellationToken)
    {
        if (token is null || token.Length != 43)
            return null;
        var hash = IdentitySecrets.HashToken(token);
        return await Active().SingleOrDefaultAsync(s => s.Session.TokenHash == hash, cancellationToken);
    }

    public async Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var active = Active();
        var current = await active.SingleOrDefaultAsync(s => s.Session.Id == sessionId, cancellationToken);
        if (current is null)
            return false;
        return current.Session.ParentId is not Guid parent || await active.AnyAsync(
            s => s.Session.Id == parent && s.Account.Mode == "admin", cancellationToken);
    }

    public Task<FcmRealtimeSession[]> ActiveRealtimeSessionsAsync(Guid[] sessionIds, CancellationToken ct = default)
    {
        var active = Active();
        var gate = policy.RequireApproval;
        return active.Where(current => sessionIds.Contains(current.Session.Id)
                && (current.Session.ParentId == null || active.Any(parent => parent.Session.Id == current.Session.ParentId
                    && parent.Account.Mode == "admin")))
            .Select(current => new FcmRealtimeSession(current.Session.Id, current.Account.Id,
                gate && current.Account.Mode == "main" && current.Account.Status != "approved" ? "limited" : current.Account.Mode,
                current.Account.RequireTrustedHistory,
                db.TrustedDevices.Where(device => device.Id == current.Session.DeviceId
                        && device.AccountId == current.Account.Id && device.RevokedAt == null)
                    .Select(device => device.TokenHash).FirstOrDefault()))
            .ToArrayAsync(ct);
    }

    public Task<bool> CanReadConversationsAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        Active().Where(s => s.Session.Id == sessionId && s.Account.Mode == "main" &&
            (!policy.RequireApproval || s.Account.Status == "approved")).AnyAsync(s =>
            !s.Account.RequireTrustedHistory || db.TrustedDevices.Any(device => device.Id == s.Session.DeviceId &&
                device.AccountId == s.Account.Id && device.RevokedAt == null), cancellationToken);

    public Task<bool> HasTrustedDeviceAsync(Guid sessionId, string? deviceToken, CancellationToken cancellationToken)
    {
        if (deviceToken is not { Length: 43 })
            return Task.FromResult(false);
        var hash = IdentitySecrets.HashToken(deviceToken);
        return Active().Where(s => s.Session.Id == sessionId).AnyAsync(s => db.TrustedDevices.Any(
            d => d.Id == s.Session.DeviceId && d.AccountId == s.Account.Id && d.RevokedAt == null &&
                d.TokenHash == hash), cancellationToken);
    }

    public async Task TouchAsync(Guid sessionId, DateTimeOffset lastSeen, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var threshold = now.AddMinutes(-5);
        if (lastSeen > threshold)
            return;
        await db.Sessions.Where(s => s.Id == sessionId && s.LastSeenAt <= threshold && s.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.LastSeenAt, now), cancellationToken);
    }

    public Task<string[]> PermissionsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        return (from grant in db.RoleGrants
                join permission in db.RolePermissions on grant.RoleName equals permission.RoleName
                where grant.AccountId == accountId
                select permission.PermissionName).Distinct().ToArrayAsync(cancellationToken);
    }

    public IdentitySecurityEvent Audit(Guid accountId, string kind, Guid? sessionId = null, Guid? actor = null)
    {
        var security = new IdentitySecurityEvent
        {
            AccountId = accountId, Kind = kind, SessionId = sessionId, ActorId = actor, OccurredAt = clock.GetUtcNow()
        };
        db.SecurityEvents.Add(security);
        return security;
    }
}
