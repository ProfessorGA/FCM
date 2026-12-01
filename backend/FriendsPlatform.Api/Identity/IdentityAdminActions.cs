using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

internal sealed class IdentityAdminActions(IdentityDbContext db, IdentityEmail email,
    IdentityMailSignal mailSignal, IdentitySecrets secrets, FcmSessionAccess access, TimeProvider clock)
{
    public async Task<IResult> ListAsync(Guid? after, string? q, HttpContext context, CancellationToken ct)
    {
        if (!Permitted(context, "verification.manage"))
            return Results.Forbid();

        var now = clock.GetUtcNow();
        var query = db.Accounts.AsNoTracking().Where(a => a.Mode == "main");
        if (q is { Length: > 30 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Use a username prefix with at most 30 characters."] });
        if (!string.IsNullOrWhiteSpace(q))
        {
            var prefix = IdentityActions.Normalize(q.Trim());
            query = query.Where(a => a.NormalizedUsername.StartsWith(prefix));
        }
        if (after is Guid cursor)
            query = query.Where(a => a.Id.CompareTo(cursor) > 0);
        var items = await query.OrderBy(a => a.Id).Take(51).Select(a => new
        {
            a.Id, a.Username, a.DisplayName, a.EmailVerifiedAt, a.ContactSubmittedAt, a.CreatedAt,
            status = a.Status == "suspended" && a.SuspendedUntil <= now ? a.StatusBeforeSuspension ?? "rejected" : a.Status,
            suspendedUntil = a.SuspendedUntil > now ? a.SuspendedUntil : null
        }).ToArrayAsync(ct);
        return Results.Ok(new { items = items.Take(50), nextCursor = items.Length > 50 ? items[49].Id : (Guid?)null });
    }

    public async Task<IResult> ContactReviewAsync(Guid id, HttpContext context, CancellationToken ct)
    {
        if (!Permitted(context, "verification.manage"))
            return Results.Forbid();

        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main" && a.Status != "erased", ct);
        if (account is null)
            return Results.NotFound();

        var contact = ReadContact(account, secrets);
        access.Audit(id, "account.contact-reviewed", IdentityActions.ReadId(context, "session_id"), IdentityActions.ReadId(context));
        await db.SaveChangesAsync(ct);
        return Results.Ok(contact);
    }

    internal static ContactDetails ReadContact(IdentityAccount account, IdentitySecrets secrets) => new(
        secrets.Unprotect(account.FullNameCiphertext, $"profile-name/{account.Id}"),
        secrets.Unprotect(account.ContactEmailCiphertext, $"contact-email/{account.Id}") ??
            secrets.Unprotect(account.EmailCiphertext, $"profile-email/{account.Id}"),
        secrets.Unprotect(account.ContactPhoneCiphertext, $"contact-phone/{account.Id}"),
        account.ContactSubmittedAt, account.Version);

    internal sealed record ContactDetails(string? FullName, string? Email, string? Phone, DateTimeOffset? SubmittedAt, Guid ReviewVersion);

    public async Task<IResult> UpdateAsync(Guid id, AdminDecisionInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.AdminDecision.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        if (!Permitted(context, input.Status == "suspended" ? "users.suspend" : "verification.manage"))
            return Results.Forbid();
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main", ct);
        if (account is null || account.Status == "erased")
            return Results.NotFound();
        var now = clock.GetUtcNow();
        account.RestoreExpiredSuspension(now);
        if (account.Status == "suspended" && !Permitted(context, "users.suspend"))
            return Results.Forbid();
        if (input.Status == "approved")
        {
            if (account.ContactSubmittedAt is not null && input.ReviewVersion != account.Version)
                return Results.Problem(statusCode: 409, title: "Open the current contact details before approving this account.");
            if (account.ContactSubmittedAt is null && account.EmailVerifiedAt is null)
                return Results.Problem(statusCode: 409, title: "The user needs to submit their email address and phone number for review.");
        }
        if (input.Status == "reverification")
        {
            if (account.EmailCiphertext is null || account.EmailLookup is null)
                return Results.Problem(statusCode: 409, title: "This account does not have an email address for email verification.");
            if (!email.Available)
                return IdentityActions.EmailUnavailable();
        }

        var actor = IdentityActions.ReadId(context);
        var adminSession = IdentityActions.ReadId(context, "session_id");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (input.Status == "reverification")
            {
                await db.VerificationTokens.Where(t => t.AccountId == id && t.ConsumedAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.ConsumedAt, now), ct);
                account.EmailVerifiedAt = null;
                email.QueueVerification(account, secrets.Unprotect(account.EmailCiphertext, $"profile-email/{account.Id}")!, now);
            }

            if (input.Status == "suspended")
            {
                if (account.Status != "suspended")
                    account.StatusBeforeSuspension = account.Status;
                account.SuspendedUntil = now.AddMinutes(input.SuspendMinutes ?? 1440);
            }
            else
            {
                account.StatusBeforeSuspension = null;
                account.SuspendedUntil = null;
            }
            account.Status = input.Status;
            account.Version = Guid.NewGuid();
            var security = access.Audit(account.Id, $"account.{input.Status}", adminSession, actor);
            if (!string.IsNullOrWhiteSpace(input.Reason))
                security.DetailCiphertext = secrets.Protect(input.Reason.Trim(), $"admin-decision/{security.Id}");
            await db.SaveChangesAsync(ct);
            if (input.Status is "suspended" or "reverification" or "rejected")
                await RevokeUserFamilySessionsAsync(account.Id, now, ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }

        if (input.Status == "reverification")
            mailSignal.Wake();
        return Results.Ok(new { account.Id, account.Status, account.EmailVerifiedAt, account.SuspendedUntil });
    }

    public async Task<IResult> RevokeAsync(Guid id, HttpContext context, CancellationToken ct)
    {
        if (!Permitted(context, "sessions.revoke"))
            return Results.Forbid();
        if (!await db.Accounts.AnyAsync(a => a.Id == id && a.Mode == "main" && a.Status != "erased", ct))
            return Results.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RevokeUserFamilySessionsAsync(id, clock.GetUtcNow(), ct);
        access.Audit(id, "sessions.revoked-by-admin", IdentityActions.ReadId(context, "session_id"), IdentityActions.ReadId(context));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private Task<int> RevokeUserFamilySessionsAsync(Guid ownerId, DateTimeOffset now, CancellationToken ct) =>
        db.Sessions.Where(s => s.RevokedAt == null && db.Accounts.Any(a => a.OwnerId == ownerId && a.Id == s.AccountId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);

    private static bool Permitted(HttpContext context, string permission) => context.User.HasClaim("permission", permission);
}
