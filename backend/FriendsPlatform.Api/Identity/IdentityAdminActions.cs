using System.Globalization;
using System.Text;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FriendsPlatform.Api.Identity;

internal sealed class IdentityAdminActions(IdentityDbContext db, IdentityEmail email,
    IdentityMailSignal mailSignal, IdentitySecrets secrets, FcmSessionAccess access, TimeProvider clock, FcmAccountPolicy policy,
    SocialDelivery delivery)
{
    public async Task<IResult> ListAsync(Guid? after, string? q, string? status, HttpContext context, CancellationToken ct)
    {
        if (!Permitted(context, "verification.manage"))
            return Results.Forbid();
        if (ValidateDirectoryFilter(q, status) is { } invalid) return invalid;
        var items = await DirectoryRows(after, q, status).OrderBy(row => row.Id).Take(51).ToArrayAsync(ct);
        return Results.Ok(new { items = items.Take(50), nextCursor = items.Length > 50 ? items[49].Id : (Guid?)null });
    }

    public async Task<IResult> ExportDirectoryAsync(AccountDirectoryExport input, HttpContext context,
        SocialDbContext social, SocialProtection protection, CancellationToken ct)
    {
        if (!Permitted(context, "verification.manage")) return Results.Forbid();
        if (ValidateDirectoryFilter(input.Q, input.Status) is { } invalid) return invalid;
        const int limit = 500;
        var items = await DirectoryRows(null, input.Q, input.Status).OrderBy(row => row.Id).Take(limit + 1).ToArrayAsync(ct);
        if (items.Length > limit)
            return Results.Problem(statusCode: 409, title: "Narrow the filters to 500 matching accounts or fewer.");

        var csv = new StringBuilder("\uFEFFUsername,Display name,Status,Registered UTC,Email verified UTC,Suspension ends UTC\r\n");
        foreach (var row in items)
        {
            string[] cells = [row.Username, row.DisplayName, row.Status, UtcDate(row.CreatedAt),
                UtcDate(row.EmailVerifiedAt), UtcDate(row.SuspendedUntil)];
            csv.AppendJoin(',', cells.Select(SpreadsheetCell)).Append("\r\n");
        }
        var now = clock.GetUtcNow();
        await OperationsEndpoints.Record(social, protection, context.User, "accounts.exported", null,
            $"Exported {items.Length} account records. Status filter {input.Status ?? "all"}.", now, ct);
        return Results.File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"fcm-accounts-{now:yyyyMMdd}.csv");
    }

    private static string SpreadsheetCell(string value)
    {
        var clean = string.Concat(value.Select(character => char.IsControl(character) ? ' ' : character));
        var first = clean.Normalize(NormalizationForm.FormKC)
            .FirstOrDefault(character => !char.IsWhiteSpace(character) && char.GetUnicodeCategory(character) != UnicodeCategory.Format);
        if (first is '=' or '+' or '-' or '@') clean = "'" + clean;
        return "\"" + clean.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string UtcDate(DateTimeOffset? value) => value?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? "";

    private static IResult? ValidateDirectoryFilter(string? q, string? status)
    {
        if (q is { Length: > 30 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Use a username prefix with at most 30 characters."] });
        if (status is not (null or "active" or "pending" or "suspended" or "rejected" or "archived"))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Choose a valid account status."] });
        return null;
    }

    private IQueryable<DirectoryRow> DirectoryRows(Guid? after, string? q, string? status)
    {
        var now = clock.GetUtcNow();
        var query = db.Accounts.AsNoTracking().Where(a => a.Mode == "main");
        if (!string.IsNullOrWhiteSpace(q))
        {
            var prefix = IdentityActions.Normalize(q.Trim());
            query = query.Where(a => a.NormalizedUsername.StartsWith(prefix));
        }
        if (after is Guid cursor)
            query = query.Where(a => a.Id.CompareTo(cursor) > 0);
        var gate = policy.RequireApproval;
        var rows = query.Select(a => new DirectoryRow
        {
            Id = a.Id, Username = a.Username, DisplayName = a.DisplayName, EmailVerifiedAt = a.EmailVerifiedAt,
            ContactSubmittedAt = a.ContactSubmittedAt, CreatedAt = a.CreatedAt,
            RequiresVerifiedEmail = gate,
            Status = a.Status == "suspended" && a.SuspendedUntil <= now ? a.StatusBeforeSuspension ?? "rejected" : a.Status,
            SuspendedUntil = a.SuspendedUntil > now ? a.SuspendedUntil : null
        });
        return status switch
        {
            "active" => rows.Where(row => row.Status == "approved"),
            "pending" => rows.Where(row => row.Status == "pending" || row.Status == "reverification"),
            "archived" => rows.Where(row => row.Status == "archived" || row.Status == "erased"),
            null => rows,
            _ => rows.Where(row => row.Status == status)
        };
    }

    private sealed class DirectoryRow
    {
        public Guid Id { get; init; }
        public string Username { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Status { get; init; } = "";
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? EmailVerifiedAt { get; init; }
        public DateTimeOffset? ContactSubmittedAt { get; init; }
        public DateTimeOffset? SuspendedUntil { get; init; }
        public bool RequiresVerifiedEmail { get; init; }
    }

    public async Task<IResult> ContactReviewAsync(Guid id, HttpContext context, CancellationToken ct)
    {
        if (!Permitted(context, "verification.manage"))
            return Results.Forbid();

        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main" && a.Status != "erased", ct);
        if (account is null)
            return Results.NotFound();

        var contact = ReadContact(account, secrets);
        if (policy.RequireApproval)
            contact = contact with { Email = secrets.Unprotect(account.EmailCiphertext, $"profile-email/{id}") ?? contact.Email };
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
        var archiveAction = input.Status is "archived" or "restore";
        if ((policy.RequireApproval || archiveAction) && string.IsNullOrWhiteSpace(input.Reason))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["Enter a reason for the status change."] });
        if (!Permitted(context, input.Status == "suspended" || archiveAction ? "users.suspend" : "verification.manage"))
            return Results.Forbid();
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main", ct);
        if (account is null || account.Status == "erased")
            return Results.NotFound();
        if ((account.Status == "archived") != (input.Status == "restore"))
            return Results.Problem(statusCode: 409, title: account.Status == "archived"
                ? "Restore the account before changing its status." : "Only an archived account can be restored.");
        var now = clock.GetUtcNow();
        account.RestoreExpiredSuspension(now);
        if (account.Status == "suspended" && !Permitted(context, "users.suspend"))
            return Results.Forbid();
        if (input.Status == "approved")
        {
            if (policy.RequireApproval && account.EmailVerifiedAt is null && account.Status != "approved")
                return Results.Problem(statusCode: 409, title: "The user must verify their email before approval.");
            if (account.ContactSubmittedAt is not null && input.ReviewVersion != account.Version)
                return Results.Problem(statusCode: 409, title: "Open the current contact details before approving this account.");
            if (account.ContactSubmittedAt is null && account.EmailVerifiedAt is null)
                return Results.Problem(statusCode: 409, title: "The user needs to submit their email address and phone number for review.");
        }
        if (input.Status == "reverification")
        {
            if (!policy.RequireApproval)
                return Results.Problem(statusCode: 409, title: "Registration contacts are reviewed by an Admin.");
            if (account.EmailCiphertext is null || account.EmailLookup is null)
                return Results.Problem(statusCode: 409, title: "This account does not have an email address for email verification.");
            if (!email.Available)
                return IdentityActions.EmailUnavailable();
        }
        if (policy.RequireApproval && account.Status == input.Status)
            return Results.Conflict(new { title = "The account already has this status." });

        var actor = IdentityActions.ReadId(context);
        var adminSession = IdentityActions.ReadId(context, "session_id");
        var notify = account.Status != input.Status && input.Status is "approved" or "rejected";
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
            account.Status = input.Status == "restore" ? "pending" : input.Status;
            account.Version = Guid.NewGuid();
            var security = access.Audit(account.Id, input.Status == "restore" ? "account.restored" : $"account.{input.Status}", adminSession, actor);
            if (!string.IsNullOrWhiteSpace(input.Reason))
                security.DetailCiphertext = secrets.Protect(input.Reason.Trim(), $"admin-decision/{security.Id}");
            await db.SaveChangesAsync(ct);
            if (input.Status is "suspended" or "reverification" or "rejected" or "archived" ||
                policy.RequireApproval && input.Status == "pending")
                await RevokeUserFamilySessionsAsync(account.Id, now, ct);
            if (notify)
            {
                var socialOptions = new DbContextOptionsBuilder<SocialDbContext>()
                    .UseNpgsql(db.Database.GetDbConnection()).Options;
                await using var social = new SocialDbContext(socialOptions);
                await social.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
                social.Notifications.Add(new InboxNotification
                {
                    UserId = account.Id, Kind = "account-" + account.Status, ReferenceId = account.Id, CreatedAt = now
                });
                social.Enqueue(account.Id, "NotificationCreated", now);
                if (await social.PushPreferences.AnyAsync(preference => preference.UserId == account.Id && preference.Account, ct))
                    social.PushQueue.Add(new PushJob { UserId = account.Id, Category = "account", CreatedAt = now, NextAttemptAt = now });
                await social.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }

        if (input.Status == "reverification")
            mailSignal.Wake();
        if (notify)
            delivery.Wake();
        return Results.Ok(new { account.Id, account.Status, account.EmailVerifiedAt, account.SuspendedUntil });
    }

    public async Task<IResult> RevokeAsync(Guid id, AdminRevokeInput? input, HttpContext context, CancellationToken ct)
    {
        if (!Permitted(context, "sessions.revoke"))
            return Results.Forbid();
        var reason = input?.Reason?.Trim();
        if (policy.RequireApproval && string.IsNullOrEmpty(reason) || reason is { Length: > 300 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["Enter a reason of 1–300 characters."] });
        if (!await db.Accounts.AnyAsync(a => a.Id == id && a.Mode == "main" && a.Status != "erased", ct))
            return Results.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RevokeUserFamilySessionsAsync(id, clock.GetUtcNow(), ct);
        var audit = access.Audit(id, "sessions.revoked-by-admin", IdentityActions.ReadId(context, "session_id"), IdentityActions.ReadId(context));
        if (!string.IsNullOrEmpty(reason)) audit.DetailCiphertext = secrets.Protect(reason, $"admin-decision/{audit.Id}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private async Task RevokeUserFamilySessionsAsync(Guid ownerId, DateTimeOffset now, CancellationToken ct)
    {
        await db.Sessions.Where(s => s.RevokedAt == null && db.Accounts.Any(a => a.OwnerId == ownerId && a.Id == s.AccountId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);
        await db.RefreshTokens.Where(t => t.AccountId == ownerId && t.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, now), ct);
    }

    private static bool Permitted(HttpContext context, string permission) => context.User.HasClaim("permission", permission);
}

internal sealed record AccountDirectoryExport(string? Q, string? Status);
