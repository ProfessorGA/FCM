using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

internal sealed class IdentityAccountActions(
    IdentityDbContext db, IdentitySecrets secrets, FcmPasswords passwords,
    FcmSessionAccess access, IdentityCookies cookies, TimeProvider clock, FcmAccountPolicy policy)
{
    public async Task<IResult> ProfileAsync(HttpContext context, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == id, ct);
        return Results.Ok(ProfileView(account));
    }

    public async Task<IResult> UpdateProfileAsync(ProfileInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.Profile.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var id = IdentityActions.ReadId(context);
        var account = await db.Accounts.SingleAsync(a => a.Id == id, ct);
        account.DisplayName = input.DisplayName.Trim();
        account.FullNameCiphertext = secrets.Protect(input.FullName.Trim(), $"profile-name/{id}");
        account.Discoverable = input.Discoverable;
        if (input.RequireTrustedHistory is bool requiresTrust && requiresTrust != account.RequireTrustedHistory)
        {
            var session = IdentityActions.ReadId(context, "session_id");
            if (!await access.HasTrustedDeviceAsync(session, cookies.Read(context, "device"), ct))
                return Results.Problem(statusCode: 409, title: "Use a trusted device to change the history policy.");
            account.RequireTrustedHistory = requiresTrust;
            access.Audit(account.Id, requiresTrust ? "history.device-required" : "history.device-optional", session);
        }
        account.Version = Guid.NewGuid();
        try
        {
            await db.SaveChangesAsync(ct);
            return Results.Ok(ProfileView(account));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
    }

    public async Task<IResult> SubmitContactReviewAsync(ContactReviewInput input, HttpContext context, CancellationToken ct)
    {
        var contact = new ContactReviewInput(input.Email?.Trim() ?? "", input.Phone?.Trim() ?? "");
        if (IdentityValidation.ContactReview.Validate(contact) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var id = IdentityActions.ReadId(context);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main", ct);
        if (account is null || account.Status is not ("pending" or "approved"))
            return Results.Forbid();

        if (account.ContactSubmittedAt is not null &&
            contact.Email == secrets.Unprotect(account.ContactEmailCiphertext, $"contact-email/{id}") &&
            contact.Phone == secrets.Unprotect(account.ContactPhoneCiphertext, $"contact-phone/{id}"))
            return Results.Ok(ProfileView(account));

        StoreContactForReview(account, contact, secrets, clock.GetUtcNow());
        if (!policy.RequireApproval)
            account.Status = "pending";
        account.Version = Guid.NewGuid();
        access.Audit(id, "account.contact-submitted", IdentityActions.ReadId(context, "session_id"));

        try
        {
            await db.SaveChangesAsync(ct);
            return Results.Ok(ProfileView(account));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
    }

    internal static void StoreContactForReview(IdentityAccount account, ContactReviewInput contact, IdentitySecrets secrets, DateTimeOffset submittedAt)
    {
        account.ContactEmailCiphertext = secrets.Protect(contact.Email, $"contact-email/{account.Id}");
        account.ContactPhoneCiphertext = secrets.Protect(contact.Phone, $"contact-phone/{account.Id}");
        account.ContactSubmittedAt = submittedAt;
    }

    public async Task<IResult> DemoAsync(DemoInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.Demo.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var ownerId = IdentityActions.ReadId(context);
        var normalized = IdentityActions.Normalize(input.Username);
        var now = clock.GetUtcNow();
        var passwordHash = await passwords.HashAsync(input.Password, ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.OwnerId == ownerId && a.Mode == "demo", ct);
        var isNew = account is null;
        if (account is null)
        {
            account = new IdentityAccount { OwnerId = ownerId, Mode = "demo", Status = "approved", CreatedAt = now, Discoverable = false };
            db.Accounts.Add(account);
            db.Credentials.Add(new IdentityCredential { AccountId = account.Id, PasswordHash = passwordHash });
        }
        else
        {
            var credential = await db.Credentials.SingleAsync(c => c.AccountId == account.Id, ct);
            credential.PasswordHash = passwordHash;
            credential.FailedAttempts = 0;
            credential.LockedUntil = null;
            credential.Version = Guid.NewGuid();
        }
        account.Username = input.Username;
        account.NormalizedUsername = normalized;
        account.DisplayName = input.DisplayName.Trim();
        account.Version = Guid.NewGuid();
        access.Audit(ownerId, isNew ? "demo.created" : "demo.credentials-replaced", IdentityActions.ReadId(context, "session_id"));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
            if (!isNew)
                await db.Sessions.Where(s => s.AccountId == account.Id && s.RevokedAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                        .SetProperty(s => s.Version, Guid.NewGuid()), ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new { account.Username, account.DisplayName });
        }
        catch (DbUpdateException exception) when (IdentityActions.UniqueConflict(exception) || exception is DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: 409, title: "The username is unavailable or the credential changed concurrently.");
        }
    }

    public async Task<IResult> SessionsAsync(HttpContext context, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var current = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var items = await db.Sessions.AsNoTracking()
            .Where(s => s.AccountId == id && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id).Take(100)
            .Select(s => new { s.Id, label = s.DeviceLabel, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, isCurrent = s.Id == current })
            .ToArrayAsync(ct);
        return Results.Ok(items);
    }

    public async Task<IResult> RevokeSessionAsync(Guid id, HttpContext context, CancellationToken ct)
    {
        var accountId = IdentityActions.ReadId(context);
        var now = clock.GetUtcNow();
        var currentSession = IdentityActions.ReadId(context, "session_id");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Sessions.Where(s => s.Id == id && s.AccountId == accountId && s.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);
        if (changed == 0)
            return Results.NotFound();

        await db.Sessions.Where(s => s.ParentId == id && s.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);
        access.Audit(accountId, "session.revoked", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (id == currentSession)
        {
            cookies.Clear(context, "elevation");
            if (IdentityActions.ReadId(context, "base_session_id") == id)
                cookies.Clear(context, "session");
        }
        return Results.NoContent();
    }

    public async Task<IResult> DevicesAsync(HttpContext context, CancellationToken ct)
    {
        var accountId = IdentityActions.ReadId(context);
        var current = IdentityActions.ReadId(context, "session_id");
        var currentDevice = await db.Sessions.Where(s => s.Id == current).Select(s => s.DeviceId).SingleAsync(ct);
        var items = await db.TrustedDevices.AsNoTracking()
            .Where(d => d.AccountId == accountId && d.RevokedAt == null)
            .OrderByDescending(d => d.CreatedAt).ThenBy(d => d.Id).Take(100)
            .Select(d => new { d.Id, d.Label, d.CreatedAt, isCurrent = d.Id == currentDevice })
            .ToArrayAsync(ct);
        return Results.Ok(items);
    }

    public async Task<IResult> EnrollDeviceAsync(EnrollDeviceInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.Device.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var id = IdentityActions.ReadId(context);
        var current = IdentityActions.ReadId(context, "session_id");
        var session = await db.Sessions.SingleAsync(s => s.Id == current, ct);
        if (!SessionLive(session))
            return Results.Unauthorized();
        if (session.DeviceId is Guid deviceId &&
            await db.TrustedDevices.AnyAsync(d => d.Id == deviceId && d.RevokedAt == null, ct))
            return Results.Problem(statusCode: 409, title: "This device is already trusted.");

        if (await db.Accounts.AnyAsync(a => a.Id == id && a.RequireTrustedHistory, ct))
            return Results.Problem(statusCode: 403, title: "Recover access using a transfer code from a trusted device.");
        return await AddDeviceAsync(context, session, id, input.Label.Trim(), ct);
    }

    public async Task<IResult> RevokeDeviceAsync(Guid id, HttpContext context, CancellationToken ct)
    {
        var account = IdentityActions.ReadId(context);
        var now = clock.GetUtcNow();
        var device = await db.TrustedDevices.SingleOrDefaultAsync(d => d.Id == id && d.AccountId == account &&
            d.RevokedAt == null, ct);
        if (device is null)
            return Results.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            device.RevokedAt = now;
            access.Audit(account, "device.revoked", IdentityActions.ReadId(context, "session_id"));
            await db.SaveChangesAsync(ct);
            await db.DeviceTransfers.Where(d => d.IssuerDeviceId == id && d.ConsumedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(d => d.ConsumedAt, now), ct);
            await db.RefreshTokens.Where(t => t.DeviceId == id && t.RevokedAt == null)
                .ExecuteUpdateAsync(update => update.SetProperty(t => t.RevokedAt, now), ct);
            await db.Sessions.Where(s => s.DeviceId == id && s.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.Version, Guid.NewGuid()), ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }

        if (cookies.Read(context, "device") is { Length: 43 } raw && IdentitySecrets.HashToken(raw) == device.TokenHash)
        {
            cookies.Clear(context, "device");
            cookies.Clear(context, "session");
        }
        return Results.NoContent();
    }

    public async Task<IResult> CreateTransferAsync(DurationInput input, HttpContext context, CancellationToken ct)
    {
        if (input.DurationMinutes is < 5 or > 30)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(input.DurationMinutes)] = ["Choose an expiry between 5 and 30 minutes."]
            });

        var accountId = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var deviceId = await db.Sessions.Where(s => s.Id == sessionId && s.RevokedAt == null && s.ExpiresAt > now)
            .Select(s => s.DeviceId).SingleOrDefaultAsync(ct);
        if (deviceId is not Guid device || !await db.TrustedDevices.AnyAsync(d => d.Id == device && d.RevokedAt == null, ct))
            return Results.Problem(statusCode: 403, title: "Start the transfer on a trusted device.");

        var raw = IdentitySecrets.NewToken();
        var expires = now.AddMinutes(input.DurationMinutes);
        db.DeviceTransfers.Add(new DeviceTransfer
        {
            AccountId = accountId, IssuerDeviceId = device, Hash = IdentitySecrets.HashToken(raw), CreatedAt = now, ExpiresAt = expires
        });
        access.Audit(accountId, "device.transfer-started", sessionId);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { token = raw, expiresAt = expires });
    }

    public async Task<IResult> RecoverDeviceAsync(TokenInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.Token.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var id = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var session = await db.Sessions.SingleAsync(s => s.Id == sessionId, ct);
        if (!SessionLive(session))
            return Results.Unauthorized();

        var hash = IdentitySecrets.HashToken(input.Token);
        var now = clock.GetUtcNow();
        var transfer = await db.DeviceTransfers.SingleOrDefaultAsync(d => d.Hash == hash && d.AccountId == id &&
            d.ConsumedAt == null && d.ExpiresAt > now &&
            db.TrustedDevices.Any(issuer => issuer.Id == d.IssuerDeviceId && issuer.RevokedAt == null), ct);
        if (transfer is null)
            return Results.Problem(statusCode: 400, title: "This transfer code is invalid or expired.");

        transfer.ConsumedAt = now;
        return await AddDeviceAsync(context, session, id, "Recovered browser", ct, transfer: true);
    }

    public async Task<IResult> SecurityAlertsAsync(HttpContext context, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var minimum = clock.GetUtcNow().AddDays(-30);
        var alerts = await db.SecurityEvents.AsNoTracking().Where(e => e.AccountId == id && e.OccurredAt > minimum &&
            (e.Kind == "session.new-device" || e.Kind == "credential.locked" || e.Kind == "password.reset" || e.Kind == "device.recovered"))
            .OrderByDescending(e => e.OccurredAt).ThenBy(e => e.Id).Take(50)
            .Select(e => new { e.Id, e.Kind, e.OccurredAt }).ToArrayAsync(ct);
        return Results.Ok(alerts);
    }

    public async Task<IResult> PrivacyAsync(HttpContext context, CancellationToken ct)
    {
        IdentityConsent? consent = null;
        if (context.User.FindFirst("mode")?.Value == "main")
        {
            var id = IdentityActions.ReadId(context);
            consent = await db.ConsentRecords.AsNoTracking()
                .Where(c => c.AccountId == id && c.Version == IdentityActions.ConsentVersion)
                .OrderByDescending(c => c.RecordedAt).ThenByDescending(c => c.Id)
                .FirstOrDefaultAsync(ct);
        }
        return Results.Ok(PrivacyView(consent?.AnalyticsAccepted == true, consent?.PresenceAnalyticsAccepted == true));
    }

    public async Task<IResult> UpdatePrivacyAsync(PrivacyInput input, HttpContext context, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var presence = input.PresenceAnalyticsAccepted ?? await db.ConsentRecords.AsNoTracking()
            .Where(c => c.AccountId == id && c.Version == IdentityActions.ConsentVersion)
            .OrderByDescending(c => c.RecordedAt).ThenByDescending(c => c.Id)
            .Select(c => c.PresenceAnalyticsAccepted).FirstOrDefaultAsync(ct);
        db.ConsentRecords.Add(new IdentityConsent
        {
            AccountId = id, Version = IdentityActions.ConsentVersion, AnalyticsAccepted = input.AnalyticsAccepted,
            PresenceAnalyticsAccepted = presence, RecordedAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(PrivacyView(input.AnalyticsAccepted, presence));
    }

    private async Task<IResult> AddDeviceAsync(HttpContext context, IdentitySession session, Guid account,
        string label, CancellationToken ct, bool transfer = false)
    {
        if (await db.TrustedDevices.CountAsync(d => d.AccountId == account && d.RevokedAt == null, ct) >= 25)
            return Results.Problem(statusCode: 409, title: "Revoke a trusted device before enrolling another.");
        var now = clock.GetUtcNow();
        var raw = IdentitySecrets.NewToken();
        var device = new TrustedDevice
        {
            AccountId = account, TokenHash = IdentitySecrets.HashToken(raw), Label = label, CreatedAt = now
        };
        db.TrustedDevices.Add(device);
        session.DeviceId = device.Id;
        session.DeviceLabel = device.Label;
        session.Version = Guid.NewGuid();
        access.Audit(account, transfer ? "device.recovered" : "device.enrolled", session.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict();
        }
        cookies.Write(context, "device", raw, now.AddDays(365));
        return Results.Ok(new { device.Id, device.Label, device.CreatedAt, isCurrent = true });
    }

    private bool SessionLive(IdentitySession session) =>
        session.RevokedAt is null && session.ExpiresAt > clock.GetUtcNow();

    private object ProfileView(IdentityAccount account) => new
    {
        account.Id, account.Username, account.DisplayName,
        fullName = secrets.Unprotect(account.FullNameCiphertext, $"profile-name/{account.Id}"),
        email = secrets.Unprotect(account.EmailCiphertext, $"profile-email/{account.Id}"),
        contactEmail = secrets.Unprotect(account.ContactEmailCiphertext, $"contact-email/{account.Id}"),
        contactPhone = secrets.Unprotect(account.ContactPhoneCiphertext, $"contact-phone/{account.Id}"),
        account.ContactSubmittedAt,
        account.Status, account.Discoverable, account.RequireTrustedHistory
    };

    private static object PrivacyView(bool accepted, bool presence) => new
    {
        version = IdentityActions.ConsentVersion,
        essential = true,
        analyticsAccepted = accepted,
        presenceAnalyticsAccepted = presence,
        chatReviewDisclosure = IdentityActions.ChatDisclosure
    };
}
