using System.Globalization;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Api.Identity;

internal sealed class IdentityActions(
    IdentityDbContext db, FcmPasswords passwords, IdentitySecrets secrets,
    IdentityEmail email, IdentityMailSignal mailSignal, FcmSessionAccess access,
    IdentityCookies cookies, IdentityMfaActions mfa, TimeProvider clock, FcmAccountPolicy policy, PersistentSessions persistent)
{
    internal const int ConsentVersion = 1;
    internal const string ChatDisclosure = "FCM stores backend-readable chat. Authorized Super Admins can review private conversations, and FCM audits that access.";

    public async Task<IResult> RegisterAsync(RegisterInput input, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Register.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var contact = new ContactReviewInput(input.Email?.Trim() ?? "", input.Phone?.Trim() ?? "");
        var verification = policy.RequireApproval;
        if (verification && IdentityValidation.Email.Validate(new EmailInput(contact.Email)) is { IsValid: false } emailErrors)
            return Results.ValidationProblem(emailErrors.ToDictionary());
        if ((!verification || contact.Phone.Length > 0) &&
            IdentityValidation.ContactReview.Validate(contact) is { IsValid: false } contactErrors)
            return Results.ValidationProblem(contactErrors.ToDictionary());
        if (verification && !email.Available)
            return EmailUnavailable();

        var normalized = Normalize(input.Username);
        if (await db.Accounts.AnyAsync(a => a.NormalizedUsername == normalized, cancellationToken))
            return UsernameUnavailable();
        var passwordHash = await passwords.HashAsync(input.Password, cancellationToken);

        var now = clock.GetUtcNow();
        var account = new IdentityAccount
        {
            Username = input.Username, NormalizedUsername = normalized, DisplayName = input.Username,
            Mode = "main", Status = "pending", CreatedAt = now
        };
        account.OwnerId = account.Id;
        account.FullNameCiphertext = secrets.Protect(input.FullName.Trim(), $"profile-name/{account.Id}");
        if (contact.Phone.Length > 0)
            IdentityAccountActions.StoreContactForReview(account, contact, secrets, now);
        if (verification)
        {
            SetPrimaryEmail(account, contact.Email);
            email.QueueVerification(account, contact.Email, now);
        }
        db.Accounts.Add(account);
        db.Credentials.Add(new IdentityCredential { AccountId = account.Id, PasswordHash = passwordHash });
        db.ConsentRecords.Add(new IdentityConsent { AccountId = account.Id, Version = verification ? 2 : ConsentVersion, RecordedAt = now });
        access.Audit(account.Id, "account.created");
        if (account.ContactSubmittedAt != null)
            access.Audit(account.Id, "account.contact-submitted");

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (UniqueConflict(exception))
        {
            return verification ? RegistrationConflict() : UsernameUnavailable();
        }
        if (verification)
            mailSignal.Wake();
        return Results.Created("/api/v1/users/me", new { account.Status, VerificationRequired = verification,
            Delivery = verification && email.UsesLocalPickup ? "pickup" : null });
    }

    private void SetPrimaryEmail(IdentityAccount account, string address)
    {
        account.EmailCiphertext = secrets.Protect(address, $"profile-email/{account.Id}");
        account.EmailLookup = secrets.EmailLookup(address);
    }

    public async Task<IResult> AccountStatusAsync(HttpContext context, CancellationToken ct)
    {
        var id = ReadId(context);
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, ct);
        var decision = await db.SecurityEvents.AsNoTracking().Where(e => e.AccountId == id &&
                (e.Kind == "account.approved" || e.Kind == "account.rejected" || e.Kind == "account.reverification"))
            .OrderByDescending(e => e.OccurredAt).Select(e => new { e.Id, e.Kind, e.OccurredAt, e.DetailCiphertext }).FirstOrDefaultAsync(ct);
        return Results.Ok(new
        {
            account.Status, EmailVerified = account.EmailVerifiedAt != null, EmailDeliveryAvailable = email.Available,
            Decision = decision is null ? null : new { decision.Kind, decision.OccurredAt,
                Reason = secrets.Unprotect(decision.DetailCiphertext, $"admin-decision/{decision.Id}") }
        });
    }

    public async Task<IResult> SetVerificationEmailAsync(EmailInput input, HttpContext context, CancellationToken ct)
    {
        var address = input.Email?.Trim() ?? "";
        if (IdentityValidation.Email.Validate(new EmailInput(address)) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        if (!email.Available)
            return EmailUnavailable();

        var id = ReadId(context);
        var account = await db.Accounts.SingleAsync(a => a.Id == id, ct);
        if (!policy.RequireApproval || account.Status is not ("pending" or "reverification") || account.EmailVerifiedAt != null)
            return Results.Forbid();
        var now = clock.GetUtcNow();
        if (await db.VerificationTokens.AnyAsync(t => t.AccountId == id && t.CreatedAt > now.AddMinutes(-1), ct))
            return Results.Problem(title: "Wait a minute before requesting another verification link.", statusCode: 429);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.VerificationTokens.Where(t => t.AccountId == id && t.ConsumedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(t => t.ConsumedAt, now), ct);
            SetPrimaryEmail(account, address);
            account.Version = Guid.NewGuid();
            email.QueueVerification(account, address, now);
            access.Audit(id, "email.verification-requested", ReadId(context, "session_id"));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
        catch (DbUpdateException error) when (UniqueConflict(error))
        {
            return Results.Problem(title: "This email address is unavailable.", statusCode: 409);
        }
        mailSignal.Wake();
        return EmailRequestAccepted();
    }

    public async Task<IResult> ResendVerificationAsync(EmailInput input, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Email.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        if (!email.Available)
            return EmailUnavailable();

        var lookup = secrets.EmailLookup(input.Email);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.EmailLookup == lookup, cancellationToken);
        if (account is null || account.Status is "suspended" or "rejected" ||
            account.EmailVerifiedAt is not null && account.Status != "reverification")
            return EmailRequestAccepted();

        var now = clock.GetUtcNow();
        var threshold = now.AddMinutes(-10);
        if (await db.VerificationTokens.AnyAsync(t => t.AccountId == account.Id && t.CreatedAt > threshold, cancellationToken))
            return EmailRequestAccepted();

        account.Version = Guid.NewGuid();
        email.QueueVerification(account, secrets.Unprotect(account.EmailCiphertext, $"profile-email/{account.Id}")!, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            mailSignal.Wake();
        }
        catch (DbUpdateConcurrencyException)
        {
            return EmailRequestAccepted();
        }
        return EmailRequestAccepted();
    }

    public async Task<IResult> VerifyAsync(TokenInput input, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Token.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var hash = IdentitySecrets.HashToken(input.Token);
        var now = clock.GetUtcNow();
        var token = await db.VerificationTokens.SingleOrDefaultAsync(t => t.Hash == hash &&
            t.ConsumedAt == null && t.ExpiresAt > now, cancellationToken);
        if (token is null)
            return InvalidToken();

        var account = await db.Accounts.SingleAsync(a => a.Id == token.AccountId, cancellationToken);
        if (account.Status is not ("pending" or "approved" or "reverification"))
            return InvalidToken();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            token.ConsumedAt = now;
            account.EmailVerifiedAt = now;
            if (account.Status == "reverification")
                account.Status = "pending";
            account.Version = Guid.NewGuid();
            access.Audit(account.Id, "email.verified");
            await db.SaveChangesAsync(cancellationToken);
            await db.VerificationTokens.Where(t => t.AccountId == account.Id && t.ConsumedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.ConsumedAt, now), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        }
        catch (DbUpdateConcurrencyException)
        {
            return InvalidToken();
        }
    }

    public async Task<IResult> ForgotAsync(EmailInput input, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Email.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        if (!email.Available)
            return EmailUnavailable();

        var lookup = secrets.EmailLookup(input.Email);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.EmailLookup == lookup && a.EmailVerifiedAt != null, cancellationToken);
        if (account is null)
            return EmailRequestAccepted();

        var now = clock.GetUtcNow();
        var threshold = now.AddMinutes(-10);
        if (await db.ResetTokens.AnyAsync(t => t.AccountId == account.Id && t.CreatedAt > threshold, cancellationToken))
            return EmailRequestAccepted();
        account.Version = Guid.NewGuid();
        email.QueueReset(account, secrets.Unprotect(account.EmailCiphertext, $"profile-email/{account.Id}")!, now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            mailSignal.Wake();
        }
        catch (DbUpdateConcurrencyException)
        {
            return EmailRequestAccepted();
        }
        return EmailRequestAccepted();
    }

    public async Task<IResult> ResetAsync(ResetInput input, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Reset.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var hash = IdentitySecrets.HashToken(input.Token);
        var now = clock.GetUtcNow();
        var token = await db.ResetTokens.SingleOrDefaultAsync(t => t.Hash == hash &&
            t.ConsumedAt == null && t.ExpiresAt > now, cancellationToken);
        if (token is null)
            return InvalidToken();

        var credential = await db.Credentials.SingleAsync(c => c.AccountId == token.AccountId, cancellationToken);
        credential.PasswordHash = await passwords.HashAsync(input.Password, cancellationToken);
        credential.Version = Guid.NewGuid();
        credential.LockedUntil = null;
        credential.FailedAttempts = 0;
        token.ConsumedAt = now;
        access.Audit(token.AccountId, "password.reset");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await db.ResetTokens.Where(t => t.AccountId == token.AccountId && t.ConsumedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.ConsumedAt, now), cancellationToken);
            await RevokeAccountSessionsAsync(token.AccountId, now, cancellationToken);
            await db.RefreshTokens.Where(t => t.AccountId == token.AccountId && t.RevokedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(t => t.RevokedAt, now), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        }
        catch (DbUpdateConcurrencyException)
        {
            return InvalidToken();
        }
    }

    public async Task<IResult> LoginAsync(LoginInput input, HttpContext context, bool admin, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Login.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var now = clock.GetUtcNow();
        var normalized = Normalize(input.Username);
        var identity = await FindCredentialsAsync(normalized, admin ? ["admin"] : ["main", "demo"], cancellationToken);
        var allowed = await ValidatePasswordAsync(identity, input.Password, now, cancellationToken);
        if (!allowed || identity is null)
            return Results.Unauthorized();

        var account = identity.Account;
        if (account.Mode == "main" && account.RestoreExpiredSuspension(now))
            access.Audit(account.Id, "account.suspension-elapsed");
        if (account.Mode == "demo")
        {
            var gate = policy.RequireApproval;
            var ownerValid = await db.Accounts.AnyAsync(a => a.Id == account.OwnerId && a.Mode == "main" &&
                (a.Status == "approved" || !gate && a.Status == "pending" || a.Status == "suspended" && a.SuspendedUntil <= now &&
                 (a.StatusBeforeSuspension == "approved" || !gate && a.StatusBeforeSuspension == "pending")), cancellationToken);
            if (!ownerValid || account.Status != "approved")
                return InactiveAccount();
        }
        else if (account.Mode == "main" && !policy.CanSignIn(account) ||
                 account.Mode == "admin" && account.Status != "approved")
        {
            return InactiveAccount();
        }

        if (account.Mode == "main")
        {
            var authenticator = await db.MfaCredentials.SingleOrDefaultAsync(m => m.AccountId == account.Id &&
                m.EnabledAt != null, cancellationToken);
            if (authenticator is not null)
            {
                if (string.IsNullOrEmpty(input.Code))
                    return Results.Problem(statusCode: 428, title: "Enter your authenticator or recovery code.");
                if (!await mfa.TryFactorAsync(authenticator, input.Code, now, cancellationToken))
                {
                    mfa.RecordFailure(identity.Credential, now);
                    await SaveSafelyAsync(cancellationToken);
                    return Results.Unauthorized();
                }
            }
        }
        IdentityMfaActions.ClearFailures(identity.Credential);
        return await StartSessionAsync(account, input.DurationMinutes, context, now, cancellationToken, location: input.Location);
    }

    internal async Task<IResult> SignInWithPasskeyAsync(IdentityAccount account, IdentityPasskey passkey,
        int duration, HttpContext context, DateTimeOffset now, CancellationToken cancellationToken, SignInLocation? location)
    {
        if (account.Mode != "main")
            return Results.Unauthorized();
        if (account.RestoreExpiredSuspension(now))
            access.Audit(account.Id, "account.suspension-elapsed");
        if (!policy.CanSignIn(account))
            return Results.Unauthorized();

        var credential = await db.Credentials.FindAsync([account.Id], cancellationToken);
        if (credential is null || credential.LockedUntil > now)
            return Results.Unauthorized();
        IdentityMfaActions.ClearFailures(credential);
        return await StartSessionAsync(account, duration, context, now, cancellationToken, passkey.Id, location);
    }

    private async Task<IResult> StartSessionAsync(IdentityAccount account, int duration,
        HttpContext context, DateTimeOffset now, CancellationToken cancellationToken, Guid? passkeyId = null,
        SignInLocation? location = null)
    {
        await persistent.RemoveOtherAccountCookieAsync(context, account.Id, cancellationToken);
        var previous = await access.ByTokenAsync(cookies.Read(context, "session"), cancellationToken);
        if (previous is not null)
        {
            var prior = await db.Sessions.SingleAsync(s => s.Id == previous.Session.Id, cancellationToken);
            prior.RevokedAt = now;
            prior.Version = Guid.NewGuid();
        }

        var device = await CurrentDeviceAsync(account.Id, context, cancellationToken);
        var (session, sessionToken) = CreateSession(account, now, now.AddMinutes(duration), device);
        session.PasskeyId = passkeyId;
        if (policy.SessionMode(account) == "main" && !policy.RequireApproval)
            session.SignInLocationCiphertext = location?.Protect(secrets, session.Id);
        access.Audit(account.Id, device is null ? "session.new-device" : "session.started", session.Id);
        if (passkeyId is not null)
            access.Audit(account.Id, "passkey.signed-in", session.Id);
        account.Version = Guid.NewGuid();
        if (!await SaveSafelyAsync(cancellationToken))
            return Results.Conflict();

        cookies.Write(context, "session", sessionToken, session.ExpiresAt);
        cookies.Clear(context, PasskeyActions.BrowserCookie);
        cookies.Clear(context, "elevation");
        return Results.Ok(await ViewAsync(account, session, cancellationToken));
    }

    public static IResult Session(HttpContext context) =>
        Results.Ok(new SessionView(ReadId(context), context.User.HasClaim("mode", "demo") ? ReadId(context) : ReadId(context, "owner_id"),
            context.User.FindFirst("username")!.Value, context.User.Identity!.Name!,
            context.User.FindFirst("mode")!.Value,
            DateTimeOffset.Parse(context.User.FindFirst("session_expires_at")!.Value, CultureInfo.InvariantCulture),
            context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(), context.User.FindFirst("status")!.Value,
            context.User.FindAll("permission").Select(c => c.Value).ToArray(), ReadId(context, "session_id")));

    public async Task<IResult> ExtendAsync(DurationInput input, HttpContext context, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Duration.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var sessionId = ReadId(context, "session_id");
        var accountId = ReadId(context, System.Security.Claims.ClaimTypes.NameIdentifier);
        var session = await db.Sessions.SingleAsync(s => s.Id == sessionId, cancellationToken);
        var now = clock.GetUtcNow();
        if (session.RevokedAt is not null || session.ExpiresAt <= now)
            return Results.Unauthorized();

        var extended = session.ExpiresAt.AddMinutes(input.DurationMinutes);
        if (session.PersistentFamilyId is Guid family)
        {
            var deadline = await db.RefreshTokens.Where(t => t.FamilyId == family && t.ConsumedAt == null && t.RevokedAt == null)
                .MaxAsync(t => (DateTimeOffset?)t.ExpiresAt, cancellationToken);
            if (deadline is null || deadline <= now)
                return Results.Unauthorized();
            if (extended > deadline) extended = deadline.Value;
        }
        session.ExpiresAt = extended;
        session.LastSeenAt = now;
        session.Version = Guid.NewGuid();
        access.Audit(accountId, "session.extended", sessionId);
        if (!await SaveSafelyAsync(cancellationToken))
            return Results.Conflict();

        cookies.Write(context, "session", cookies.Read(context, "session")!, session.ExpiresAt);
        var account = await db.Accounts.FindAsync([accountId], cancellationToken);
        return Results.Ok(await ViewAsync(account!, session, cancellationToken));
    }

    public async Task<IResult> LogoutAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var existing = await access.ByTokenAsync(cookies.Read(context, "session"), cancellationToken);
        await persistent.RevokeCookieAsync(context, cancellationToken);
        if (existing is not null)
        {
            var now = clock.GetUtcNow();
            var session = existing.Session;
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Sessions.Where(s => (s.Id == session.Id || s.ParentId == session.Id) && s.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.Version, Guid.NewGuid()), cancellationToken);
            access.Audit(existing.Account.Id, "session.logged-out", session.Id);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        cookies.Clear(context, "session");
        cookies.Clear(context, PasskeyActions.BrowserCookie);
        cookies.Clear(context, "elevation");
        return Results.NoContent();
    }

    public async Task<IResult> ChangeAdminPasswordAsync(AdminPasswordInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.AdminPassword.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var accountId = ReadId(context);
        var sessionId = ReadId(context, "session_id");
        var baseSessionId = ReadId(context, "base_session_id");
        var mode = context.User.FindFirst("mode")!.Value;
        var isElevated = mode == "super";
        var candidate = await (from account in db.Accounts
                               join credential in db.Credentials on account.Id equals credential.AccountId
                               where account.Id == accountId && account.Mode == mode && account.Status == "approved"
                               select new Candidate(account, credential)).SingleOrDefaultAsync(ct);
        if (candidate is null)
            return Results.Unauthorized();

        var now = clock.GetUtcNow();
        if (!await ValidatePasswordAsync(candidate, input.CurrentPassword, now, ct))
            return Results.Problem(statusCode: 400, title: candidate.Credential.LockedUntil > now
                ? "Password confirmation is temporarily locked. Try again after 15 minutes."
                : "The current password is incorrect. Try again.");
        if (string.Equals(input.CurrentPassword, input.NewPassword, StringComparison.Ordinal))
            return Results.Problem(statusCode: 400, title: "Choose a new password that differs from your current password.");

        var hash = await passwords.HashAsync(input.NewPassword, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        now = clock.GetUtcNow();
        var browserSessions = await db.Sessions.Where(s => (s.Id == sessionId || s.Id == baseSessionId) &&
            s.RevokedAt == null && s.ExpiresAt > now).ToArrayAsync(ct);
        if (browserSessions.Length != (isElevated ? 2 : 1) || !await access.IsActiveAsync(sessionId, ct))
            return Results.Unauthorized();

        candidate.Credential.PasswordHash = hash;
        IdentityMfaActions.ClearFailures(candidate.Credential);
        candidate.Account.Version = Guid.NewGuid();
        foreach (var session in browserSessions)
        {
            session.RevokedAt = now;
            session.Version = Guid.NewGuid();
        }

        access.Audit(accountId, "admin.password-changed", sessionId, accountId);
        if (!await SaveSafelyAsync(ct))
            return Results.Problem(statusCode: 409, title: "The account or session changed. Sign in again and retry.");

        var affectedParents = db.Sessions.Where(s => s.AccountId == accountId || isElevated && s.Id == baseSessionId);
        await db.Sessions.Where(s => s.RevokedAt == null && (s.AccountId == accountId ||
            affectedParents.Any(parent => parent.Id == s.ParentId)))
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);
        await transaction.CommitAsync(ct);

        cookies.Clear(context, "session");
        cookies.Clear(context, "elevation");
        cookies.Clear(context, PasskeyActions.BrowserCookie);
        return Results.NoContent();
    }

    public async Task<IResult> ElevateAsync(ElevationInput input, HttpContext context, CancellationToken cancellationToken)
    {
        if (IdentityValidation.Elevation.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var now = clock.GetUtcNow();
        var parentId = ReadId(context, "base_session_id");
        var adminId = ReadId(context, System.Security.Claims.ClaimTypes.NameIdentifier);
        var identity = await FindCredentialsAsync(Normalize(input.Username), ["super"], cancellationToken);
        var allowed = await ValidatePasswordAsync(identity, input.Password, now, cancellationToken);
        var credential = identity?.Credential;
        var secret = credential is null ? null : secrets.Unprotect(credential.TotpCiphertext, $"totp/{credential.AccountId}");
        var step = secret == null || !allowed ? null : FcmTotp.Verify(secret, input.Code, credential?.LastTotpStep, now);
        if (identity is null || !allowed || step is null || credential is null || identity.Account.Status != "approved")
        {
            access.Audit(adminId, "elevation.denied", parentId);
            if (allowed && credential is not null)
                mfa.RecordFailure(credential, now, parentId);
            await SaveSafelyAsync(cancellationToken);
            return Results.Unauthorized();
        }

        var parentSession = await access.ByTokenAsync(cookies.Read(context, "session"), cancellationToken);
        if (parentSession?.Session.Id != parentId)
            return Results.Unauthorized();

        // A concurrent revocation of the parent session must invalidate this elevation.
        db.Sessions.Attach(parentSession.Session);
        parentSession.Session.Version = Guid.NewGuid();
        var expires = now.AddMinutes(10);
        if (parentSession.Session.ExpiresAt < expires)
            expires = parentSession.Session.ExpiresAt;
        var (session, sessionToken) = CreateSession(identity.Account, now, expires, parent: parentId);
        db.Elevations.Add(new AdminElevation { SessionId = session.Id, RequestedBy = adminId, CreatedAt = now });
        credential.LastTotpStep = step.Value;
        IdentityMfaActions.ClearFailures(credential);
        access.Audit(adminId, "elevation.started", session.Id, identity.Account.Id);
        if (!await SaveSafelyAsync(cancellationToken))
            return Results.Conflict();

        cookies.Write(context, "elevation", sessionToken, expires);
        return Results.Ok(await ViewAsync(identity.Account, session, cancellationToken));
    }

    public async Task<IResult> ExitElevationAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sessionId = ReadId(context, "session_id");
        var active = await access.ByTokenAsync(cookies.Read(context, "session"), cancellationToken);
        if (active is null)
            return Results.Unauthorized();

        var now = clock.GetUtcNow();
        var elevation = await db.Sessions.SingleAsync(s => s.Id == sessionId, cancellationToken);
        elevation.RevokedAt = now;
        elevation.Version = Guid.NewGuid();
        access.Audit(elevation.AccountId, "elevation.ended", sessionId, active.Account.Id);
        if (!await SaveSafelyAsync(cancellationToken))
            return Results.Conflict();
        cookies.Clear(context, "elevation");
        return Results.Ok(await ViewAsync(active.Account, active.Session, cancellationToken));
    }

    private record Candidate(IdentityAccount Account, IdentityCredential Credential);

    private Task<Candidate?> FindCredentialsAsync(string username, string[] modes, CancellationToken cancellationToken) =>
        (from account in db.Accounts
         join credential in db.Credentials on account.Id equals credential.AccountId
         where account.NormalizedUsername == username && modes.Contains(account.Mode)
         select new Candidate(account, credential)).SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> ValidatePasswordAsync(Candidate? identity, string password,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var credential = identity?.Credential;
        var locked = credential?.LockedUntil > now;
        var valid = await passwords.VerifyAsync(password, locked ? null : credential?.PasswordHash, cancellationToken);
        if (credential is null || locked)
            return false;
        if (!valid)
        {
            mfa.RecordFailure(credential, now);
            await SaveSafelyAsync(cancellationToken);
            return false;
        }
        return true;
    }

    private async Task<TrustedDevice?> CurrentDeviceAsync(Guid accountId, HttpContext context, CancellationToken cancellationToken)
    {
        var raw = cookies.Read(context, "device");
        if (raw is not { Length: 43 })
            return null;
        var hash = IdentitySecrets.HashToken(raw);
        return await db.TrustedDevices.SingleOrDefaultAsync(d => d.AccountId == accountId && d.TokenHash == hash &&
            d.RevokedAt == null, cancellationToken);
    }

    private (IdentitySession Session, string Token) CreateSession(IdentityAccount account, DateTimeOffset now,
        DateTimeOffset expiry, TrustedDevice? device = null, Guid? parent = null)
    {
        var raw = IdentitySecrets.NewToken();
        var session = new IdentitySession
        {
            AccountId = account.Id, DeviceId = device?.Id, ParentId = parent, TokenHash = IdentitySecrets.HashToken(raw),
            DeviceLabel = device?.Label ?? "Untrusted browser", CreatedAt = now, LastSeenAt = now, ExpiresAt = expiry
        };
        db.Sessions.Add(session);
        return (session, raw);
    }

    private async Task<SessionView> ViewAsync(IdentityAccount account, IdentitySession session, CancellationToken cancellationToken) =>
        new(account.Id, account.Mode == "demo" ? account.Id : account.OwnerId, account.Username, account.DisplayName,
            policy.SessionMode(account), session.ExpiresAt, clock.GetUtcNow(),
            account.Status, account.Mode is "admin" or "super" ? await access.PermissionsAsync(account.Id, cancellationToken) : [], session.Id);

    private async Task<bool> SaveSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private Task<int> RevokeAccountSessionsAsync(Guid accountId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Sessions.Where(s => s.AccountId == accountId && s.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), cancellationToken);

    internal static Guid ReadId(HttpContext context, string claim = System.Security.Claims.ClaimTypes.NameIdentifier) =>
        Guid.Parse(context.User.FindFirst(claim)!.Value);

    internal static string Normalize(string username) => username.ToUpperInvariant();

    internal static bool UniqueConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private IResult EmailRequestAccepted() => email.UsesLocalPickup
        ? Results.Accepted(value: new { delivery = "pickup" })
        : Results.Accepted();

    internal static IResult EmailUnavailable() => Results.Problem(statusCode: 503,
        title: "Email delivery is unavailable.");
    private static IResult InvalidToken() => Results.Problem(statusCode: 400, title: "This link is invalid or expired.");
    private static IResult UsernameUnavailable() => Results.Problem(statusCode: 409, title: "This username is unavailable.");
    private static IResult RegistrationConflict() => Results.Problem(statusCode: 409, title: "The username or email address is unavailable.");
    private static IResult InactiveAccount() => Results.Problem(statusCode: 403,
        title: "This account is unavailable. Contact support to resume access.");
}
