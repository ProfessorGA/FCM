using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

public sealed record AdminProvisionInput(string Username, string Password, bool MaySuspend, bool MayRevokeSessions,
    bool MayGrantCoins = false, bool MayRecoverPasswords = false);
public sealed record AdminEditInput(bool? Active, bool? MaySuspend, bool? MayRevokeSessions, string? Password,
    bool? MayGrantCoins = null, bool? MayRecoverPasswords = null);

internal sealed class IdentityAdminDirectory(
    IdentityDbContext db, FcmPasswords passwords, FcmSessionAccess access, TimeProvider clock)
{
    private const string NormalRole = "normal-admin";
    private const string SuspendRole = "account-moderator";
    private const string RevokeRole = "session-moderator";

    public async Task<IResult> ListAsync(Guid? after, CancellationToken ct)
    {
        var query = db.Accounts.AsNoTracking().Where(a => a.Mode == "admin");
        if (after is Guid cursor)
            query = query.Where(a => a.Id.CompareTo(cursor) > 0);
        var rows = await query.OrderBy(a => a.Id).Take(51)
            .Select(a => new AdminView(a.Id, a.Username, a.Status, a.CreatedAt,
                db.RoleGrants.Any(g => g.AccountId == a.Id && g.RoleName == SuspendRole),
                db.RoleGrants.Any(g => g.AccountId == a.Id && g.RoleName == RevokeRole),
                db.RoleGrants.Any(g => g.AccountId == a.Id && g.RoleName == IdentityBootstrap.CoinGrantRole),
                db.RoleGrants.Any(g => g.AccountId == a.Id && g.RoleName == IdentityBootstrap.PasswordRecoveryRole)))
            .ToArrayAsync(ct);
        return Results.Ok(new { items = rows.Take(50), nextCursor = rows.Length > 50 ? rows[49].Id : (Guid?)null });
    }

    public async Task<IResult> ProvisionAsync(AdminProvisionInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.AdminProvision.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var now = clock.GetUtcNow();
        var account = new IdentityAccount
        {
            Username = input.Username, NormalizedUsername = IdentityActions.Normalize(input.Username),
            DisplayName = input.Username, Mode = "admin", Status = "approved", CreatedAt = now, Discoverable = false
        };
        account.OwnerId = account.Id;
        db.Accounts.Add(account);
        db.Credentials.Add(new IdentityCredential
        {
            AccountId = account.Id, PasswordHash = await passwords.HashAsync(input.Password, ct)
        });
        db.RoleGrants.Add(new IdentityRoleGrant { AccountId = account.Id, RoleName = NormalRole });
        if (input.MaySuspend)
            db.RoleGrants.Add(new IdentityRoleGrant { AccountId = account.Id, RoleName = SuspendRole });
        if (input.MayRevokeSessions)
            db.RoleGrants.Add(new IdentityRoleGrant { AccountId = account.Id, RoleName = RevokeRole });
        if (input.MayGrantCoins)
            db.RoleGrants.Add(new IdentityRoleGrant { AccountId = account.Id, RoleName = IdentityBootstrap.CoinGrantRole });
        if (input.MayRecoverPasswords)
            db.RoleGrants.Add(new IdentityRoleGrant { AccountId = account.Id, RoleName = IdentityBootstrap.PasswordRecoveryRole });
        Audit(account.Id, "admin.provisioned", context);
        if (!await SaveAsync(ct))
            return Results.Problem(statusCode: 409, title: "This administrator username is unavailable.");
        return Results.Ok(new AdminView(account.Id, account.Username, account.Status, account.CreatedAt,
            input.MaySuspend, input.MayRevokeSessions, input.MayGrantCoins, input.MayRecoverPasswords));
    }

    public async Task<IResult> EditAsync(Guid id, AdminEditInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.AdminEdit.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id && a.Mode == "admin", ct);
        if (account is null)
            return Results.NotFound();

        if (input.Active == false)
        {
            var primary = IdentityActions.ReadId(context, "base_session_id");
            if (await db.Sessions.AnyAsync(s => s.Id == primary && s.AccountId == account.Id, ct))
                return Results.Problem(statusCode: 409, title: "Use a different administrator account to disable this sign-in.");
        }

        var revoke = false;
        if (input.Active is bool active && active != (account.Status == "approved"))
        {
            account.Status = active ? "approved" : "suspended";
            Audit(id, active ? "admin.reactivated" : "admin.disabled", context);
            revoke = true;
        }

        if (input.Password is not null)
        {
            var credential = await db.Credentials.SingleAsync(c => c.AccountId == id, ct);
            credential.PasswordHash = await passwords.HashAsync(input.Password, ct);
            IdentityMfaActions.ClearFailures(credential);
            Audit(id, "admin.password-replaced", context);
            revoke = true;
        }

        var suspendGrant = await SetGrantAsync(id, SuspendRole, input.MaySuspend, ct);
        var revokeGrant = await SetGrantAsync(id, RevokeRole, input.MayRevokeSessions, ct);
        var coinGrant = await SetGrantAsync(id, IdentityBootstrap.CoinGrantRole, input.MayGrantCoins, ct);
        var recoveryGrant = await SetGrantAsync(id, IdentityBootstrap.PasswordRecoveryRole, input.MayRecoverPasswords, ct);
        if (suspendGrant.Changed || revokeGrant.Changed || coinGrant.Changed || recoveryGrant.Changed)
        {
            Audit(id, "admin.permissions-changed", context);
            revoke = true;
        }

        account.Version = Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await SaveAsync(ct))
            return Results.Conflict();
        if (revoke)
        {
            var now = clock.GetUtcNow();
            await db.Sessions.Where(s => s.AccountId == id && s.RevokedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.Version, Guid.NewGuid()), ct);
        }
        await transaction.CommitAsync(ct);
        return Results.Ok(new AdminView(account.Id, account.Username, account.Status, account.CreatedAt,
            suspendGrant.Enabled, revokeGrant.Enabled, coinGrant.Enabled, recoveryGrant.Enabled));
    }

    private async Task<(bool Enabled, bool Changed)> SetGrantAsync(Guid id, string role, bool? requested, CancellationToken ct)
    {
        var grant = await db.RoleGrants.FindAsync([id, role], ct);
        var present = grant is not null;
        if (requested is not bool enabled || enabled == present)
            return (present, false);
        if (enabled)
            db.RoleGrants.Add(new IdentityRoleGrant { AccountId = id, RoleName = role });
        else
            db.RoleGrants.Remove(grant!);
        return (enabled, true);
    }

    private void Audit(Guid target, string kind, HttpContext context) =>
        access.Audit(target, kind, IdentityActions.ReadId(context, "session_id"), IdentityActions.ReadId(context));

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

    private sealed record AdminView(Guid Id, string Username, string Status, DateTimeOffset CreatedAt,
        bool MaySuspend, bool MayRevokeSessions, bool MayGrantCoins, bool MayRecoverPasswords);
}
