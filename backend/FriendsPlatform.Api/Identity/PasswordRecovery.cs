using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

internal sealed class PasswordRecovery(
    IdentityDbContext db, IdentitySecrets secrets, IdentityCookies cookies, FcmSessionAccess access, TimeProvider clock)
{
    private const string Cookie = "password-recovery";
    private const int PageSize = 40;
    private const int MessageLimit = 60;
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan PasswordLifetime = TimeSpan.FromMinutes(30);

    internal static void Map(RouteGroupBuilder api, string authRate, string restricted)
    {
        var member = api.MapGroup("/auth/password-recovery").AllowAnonymous().WithTags("Password recovery");
        member.MapPost("", (RecoveryRequestInput input, HttpContext context, PasswordRecovery help, CancellationToken ct) =>
            help.StartAsync(input, context, ct)).RequireRateLimiting(restricted);
        member.MapGet("", (HttpContext context, PasswordRecovery help, CancellationToken ct) =>
            help.ReadAsync(context, ct));
        member.MapPost("/messages", (RecoveryMessageInput input, HttpContext context, PasswordRecovery help, CancellationToken ct) =>
            help.AddMemberMessageAsync(input, context, ct)).RequireRateLimiting(authRate);
        member.MapPost("/replace", (TemporaryPasswordInput input, MemberPasswords passwords, CancellationToken ct) =>
            passwords.ResetWithTemporaryAsync(input, ct)).RequireRateLimiting(restricted).RevalidateRealtimeSessions();

        api.MapPost("/auth/password", (PasswordChangeInput input, HttpContext context, MemberPasswords passwords, CancellationToken ct) =>
            passwords.ChangeAsync(input, context, ct)).RequireAuthorization(FcmIdentityPolicies.Account)
            .RequireRateLimiting(restricted).RevalidateRealtimeSessions().WithTags("Password recovery");

        var admin = api.MapGroup("/admin/password-recovery").RequireAuthorization(FcmIdentityPolicies.Admin).WithTags("Password recovery");
        admin.MapGet("", (string? before, bool? closed, PasswordRecovery help, CancellationToken ct) =>
            help.ListAsync(before, closed == true, ct));
        admin.MapGet("/{id:guid}", (Guid id, HttpContext context, PasswordRecovery help, CancellationToken ct) =>
            help.AdminReadAsync(id, context, ct));
        admin.MapPost("/{id:guid}/messages", (Guid id, RecoveryMessageInput input, PasswordRecovery help, CancellationToken ct) =>
            help.AddAdminMessageAsync(id, input, ct)).RequireRateLimiting("social-write");
        admin.MapPost("/{id:guid}/close", (Guid id, PasswordRecovery help, CancellationToken ct) =>
            help.CloseAsync(id, ct)).RequireRateLimiting("social-write");
        admin.MapPost("/{id:guid}/temporary-password", (Guid id, IssueTemporaryInput input, HttpContext context,
            PasswordRecovery help, CancellationToken ct) => help.IssueAsync(id, input, context, ct))
            .RequireAuthorization(policy => policy.RequireClaim("permission", IdentityBootstrap.PasswordRecoveryPermission))
            .RequireRateLimiting("social-write");
    }

    private async Task<IResult> StartAsync(RecoveryRequestInput input, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (IdentityValidation.RecoveryRequest.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var now = clock.GetUtcNow();
        var previous = await FindBrowserRequestAsync(context, ct);
        if (previous is { ClosedAt: null } && string.Equals(previous.Username, input.Username, StringComparison.OrdinalIgnoreCase))
            return Results.Ok(await ThreadAsync(previous, ct));

        var older = now - RequestLifetime;
        await db.PasswordRecoveryRequests.Where(row => row.CreatedAt <= older).OrderBy(row => row.CreatedAt)
            .Take(50).ExecuteDeleteAsync(ct);

        var username = IdentityActions.Normalize(input.Username);
        var id = await db.Accounts.AsNoTracking().Where(account => account.Mode == "main" &&
            account.Status != "erased" && account.NormalizedUsername == username).Select(account => (Guid?)account.Id).SingleOrDefaultAsync(ct);
        var raw = IdentitySecrets.NewToken();
        var request = new PasswordRecoveryRequest
        {
            AccountId = id, Username = input.Username, AccessHash = IdentitySecrets.HashToken(raw),
            CreatedAt = now, UpdatedAt = now
        };
        db.PasswordRecoveryRequests.Add(request);
        if (!string.IsNullOrWhiteSpace(input.Message))
            AddMessage(request.Id, input.Message.Trim(), false, now);
        await db.SaveChangesAsync(ct);
        cookies.Write(context, Cookie, raw, now + RequestLifetime);
        return Results.Ok(await ThreadAsync(request, ct));
    }

    private async Task<IResult> ReadAsync(HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var request = await FindBrowserRequestAsync(context, ct);
        return request is null ? Results.NotFound() : Results.Ok(await ThreadAsync(request, ct));
    }

    private async Task<PasswordRecoveryRequest?> FindBrowserRequestAsync(HttpContext context, CancellationToken ct)
    {
        if (cookies.Read(context, Cookie) is not { Length: 43 } raw)
            return null;
        var hash = IdentitySecrets.HashToken(raw);
        return await Current().SingleOrDefaultAsync(row => row.AccessHash == hash, ct);
    }

    private IQueryable<PasswordRecoveryRequest> Current()
    {
        var since = clock.GetUtcNow() - RequestLifetime;
        return db.PasswordRecoveryRequests.Where(row => row.CreatedAt > since);
    }

    private async Task<IResult> ListAsync(string? before, bool closed, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid recovery inbox cursor.");
        var query = Current().AsNoTracking().Where(row => (row.ClosedAt != null) == closed);
        if (before != null)
            query = query.Where(row => row.UpdatedAt < timestamp || row.UpdatedAt == timestamp && row.Id.CompareTo(id) < 0);
        var rows = await query.OrderByDescending(row => row.UpdatedAt).ThenByDescending(row => row.Id)
            .Select(row => new { row.Id, row.Username, row.UpdatedAt, row.ClosedAt }).Take(PageSize + 1).ToArrayAsync(ct);
        return Results.Ok(new
        {
            Items = rows.Take(PageSize),
            NextCursor = rows.Length > PageSize ? SocialModule.Cursor(rows[PageSize - 1].UpdatedAt, rows[PageSize - 1].Id) : null
        });
    }

    private async Task<IResult> AdminReadAsync(Guid id, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var row = await Current().AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);
        if (row is null)
            return Results.NotFound();
        var account = await db.Accounts.AsNoTracking().Where(account => account.Id == row.AccountId &&
            account.Mode == "main" && account.Status != "erased" && account.Status != "archived")
            .Select(account => new { account.Id, account.Status }).SingleOrDefaultAsync(ct);
        var thread = await ThreadAsync(row, ct);
        return Results.Ok(new { Thread = thread, Account = account, row.TemporaryExpiresAt });
    }

    private async Task<IResult> AddMemberMessageAsync(RecoveryMessageInput input, HttpContext context, CancellationToken ct) =>
        await ReplyAsync(await FindBrowserRequestAsync(context, ct), input, false, ct);

    private async Task<IResult> AddAdminMessageAsync(Guid id, RecoveryMessageInput input, CancellationToken ct) =>
        await ReplyAsync(await Current().SingleOrDefaultAsync(row => row.Id == id, ct), input, true, ct);

    private async Task<IResult> ReplyAsync(PasswordRecoveryRequest? row, RecoveryMessageInput input, bool admin, CancellationToken ct)
    {
        if (row is null)
            return Results.NotFound();
        var message = input.Message?.Trim();
        if (message is not { Length: > 0 and <= 500 })
            return SocialModule.Invalid("Enter a message of up to 500 characters.");
        if (row.ClosedAt != null)
            return SocialModule.Conflict("This password request is closed.");
        if (await db.PasswordRecoveryMessages.CountAsync(item => item.RequestId == row.Id, ct) >= MessageLimit)
            return SocialModule.Conflict("This thread has reached its message limit. Open a new request to continue.");

        var now = clock.GetUtcNow();
        AddMessage(row.Id, message, admin, now);
        row.UpdatedAt = now;
        row.Version = Guid.NewGuid();
        return await SaveAsync(ct) ? Results.Ok(await ThreadAsync(row, ct)) : Conflict();
    }

    private async Task<IResult> CloseAsync(Guid id, CancellationToken ct)
    {
        var row = await Current().SingleOrDefaultAsync(item => item.Id == id, ct);
        if (row is null)
            return Results.NotFound();
        if (row.ClosedAt is null)
        {
            row.ClosedAt = row.UpdatedAt = clock.GetUtcNow();
            row.TemporaryHash = null;
            row.TemporaryExpiresAt = null;
            row.Version = Guid.NewGuid();
        }
        return await SaveAsync(ct) ? Results.NoContent() : Conflict();
    }

    private async Task<IResult> IssueAsync(Guid id, IssueTemporaryInput input, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!input.VerifiedOwnership || input.Channel is not ("phone" or "email"))
            return SocialModule.Invalid("Verify ownership using the saved phone or email before issuing a temporary password.");

        var accountId = await Current().Where(row => row.Id == id && row.ClosedAt == null)
            .Select(row => row.AccountId).SingleOrDefaultAsync(ct);
        if (accountId is not Guid target)
            return Results.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await MemberPasswords.LockAccountAsync(db, target, ct);
        if (account is null)
            return Results.NotFound();
        if (input.ReviewVersion != account.Version)
            return SocialModule.Conflict("The account changed. Review the saved contact details again.");
        var contact = IdentityAdminActions.ReadContact(account, secrets);
        var confirmedContact = input.Channel == "phone" ? contact.Phone : contact.Email;
        if (string.IsNullOrWhiteSpace(confirmedContact))
            return SocialModule.Invalid("This account has no saved contact for the selected method.");
        if (!await db.Credentials.AnyAsync(row => row.AccountId == target, ct))
            return SocialModule.Conflict("This account has no password credential.");

        await MemberPasswords.RevokeTemporaryAsync(db, target, ct);
        var row = await Current().SingleOrDefaultAsync(item => item.Id == id && item.ClosedAt == null, ct);
        if (row is null)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        var temp = IdentitySecrets.NewToken();
        var expiry = now + PasswordLifetime;
        row.TemporaryHash = IdentitySecrets.HashToken(temp);
        row.TemporaryExpiresAt = expiry;
        row.UpdatedAt = now;
        row.Version = Guid.NewGuid();
        access.Audit(target, "password.temporary-issued", IdentityActions.ReadId(context, "session_id"), IdentityActions.ReadId(context));
        if (!await SaveAsync(ct))
            return Conflict();
        await transaction.CommitAsync(ct);
        return Results.Ok(new { TemporaryPassword = temp, ExpiresAt = expiry });
    }

    private void AddMessage(Guid id, string body, bool admin, DateTimeOffset at)
    {
        var row = new PasswordRecoveryMessage { RequestId = id, FromAdmin = admin, CreatedAt = at };
        row.BodyCiphertext = secrets.Protect(body, $"password-recovery-message/{row.Id}");
        db.PasswordRecoveryMessages.Add(row);
    }

    private async Task<RecoveryThread> ThreadAsync(PasswordRecoveryRequest row, CancellationToken ct)
    {
        var entries = await db.PasswordRecoveryMessages.AsNoTracking().Where(item => item.RequestId == row.Id)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).Take(MessageLimit).ToArrayAsync(ct);
        return new RecoveryThread(row.Id, row.Username, row.ClosedAt != null, row.CreatedAt + RequestLifetime,
            entries.Select(item => new MessageView(item.Id, item.FromAdmin, item.CreatedAt,
                secrets.Unprotect(item.BodyCiphertext, $"password-recovery-message/{item.Id}")!)).ToArray());
    }

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
    }

    private static IResult Conflict() => SocialModule.Conflict("This request changed. Refresh and try again.");

    private sealed record RecoveryThread(Guid Id, string Username, bool Closed, DateTimeOffset ExpiresAt, MessageView[] Messages);
    private sealed record MessageView(Guid Id, bool FromAdmin, DateTimeOffset CreatedAt, string Body);
}

internal sealed record RecoveryMessageInput(string? Message);
internal sealed record IssueTemporaryInput(bool VerifiedOwnership, string? Channel, Guid ReviewVersion);
