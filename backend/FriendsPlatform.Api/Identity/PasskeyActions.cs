using System.Text.Json;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

public sealed record PasskeyRegisterInput(string Label, string Password, string? Code);
public sealed record PasskeyCompleteInput(Guid ChallengeId, JsonElement Credential,
    SignInLocation? Location = null, bool ShareLocation = true);
public sealed record PasskeyRetireInput(string Password, string? Code);

internal sealed class PasskeyActions(
    IdentityDbContext db, IdentitySecrets secrets, PasskeyOrigin origin, FcmPasskeyStore store,
    IPasskeyHandler<IdentityAccount> handler, IdentityCookies cookies, IdentityMfaActions mfa,
    IdentityActions identity, FcmSessionAccess access, TimeProvider clock)
{
    private const string Registration = "register";
    private const string SignIn = "sign-in";
    internal const string BrowserCookie = "passkey-flow";
    private const int MaximumPasskeys = 10;

    public async Task<IResult> ListAsync(HttpContext context, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var items = await db.Passkeys.AsNoTracking().Where(key => key.AccountId == id && key.RetiredAt == null)
            .OrderByDescending(key => key.CreatedAt).ThenBy(key => key.Id).Take(MaximumPasskeys)
            .Select(key => new PasskeyView(key.Id, key.Label, key.CreatedAt, key.LastUsedAt)).ToArrayAsync(ct);
        return Results.Ok(new { enabled = origin.Enabled, items });
    }

    public async Task<IResult> BeginRegistrationAsync(PasskeyRegisterInput input, HttpContext context, CancellationToken ct)
    {
        if (!origin.Matches(context))
            return OriginUnavailable();
        if (IdentityValidation.PasskeyRegister.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var accountId = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId &&
            a.Mode == "main" && (a.Status == "pending" || a.Status == "approved"), ct);
        if (account is null)
            return Results.Unauthorized();
        if (await AtCapacityAsync(accountId, ct))
            return LimitReached();

        var (credential, failure) = await mfa.CheckPasskeyStepUpAsync(accountId, input.Password, input.Code, now, ct);
        if (failure is not null)
            return failure;
        if (!await access.IsActiveAsync(sessionId, ct))
            return Results.Unauthorized();

        store.RelyingPartyId = origin.Domain;
        var options = await handler.MakeCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = accountId.ToString("D"), Name = account.Username, DisplayName = account.DisplayName
        }, context);
        var challenge = new IdentityPasskeyChallenge
        {
            AccountId = accountId, SessionId = sessionId, CredentialVersion = credential!.Version,
            Label = input.Label.Trim(), Purpose = Registration, Origin = origin.Origin!, ExpiresAt = now.AddMinutes(3)
        };
        if (options.AttestationState is not { Length: > 0 } state)
            return OriginUnavailable();
        SaveChallenge(challenge, state);
        await PruneExpiredAsync(now, ct);
        if (!await SaveAsync(ct))
            return Results.Conflict();
        return Options(challenge, options.CreationOptionsJson);
    }

    public async Task<IResult> CompleteRegistrationAsync(PasskeyCompleteInput input, HttpContext context, CancellationToken ct)
    {
        if (!origin.Matches(context))
            return OriginUnavailable();
        if (!ValidResponse(input))
            return RegistrationFailed();

        var now = clock.GetUtcNow();
        var account = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var challenge = await TakeChallengeAsync(input.ChallengeId, Registration, now, account, sessionId, null, ct);
        if (challenge is null)
            return RegistrationFailed();

        store.RelyingPartyId = origin.Domain;
        var attestation = await handler.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = context, CredentialJson = input.Credential.GetRawText(), AttestationState = Unseal(challenge)
        });
        if (!attestation.Succeeded || attestation.Passkey is not { IsUserVerified: true } delivered ||
            attestation.UserEntity?.Id != account.ToString("D") || delivered.CredentialId.Length is < 1 or > 1023)
            return RegistrationFailed();

        var credential = await db.Credentials.FindAsync([account], ct);
        var status = await db.Accounts.FindAsync([account], ct);
        var session = await db.Sessions.FindAsync([sessionId], ct);
        if (credential is null || credential.Version != challenge.CredentialVersion ||
            status is not { Mode: "main", Status: "pending" or "approved" } ||
            session is null || session.RevokedAt is not null || session.ExpiresAt <= clock.GetUtcNow())
            return Results.Unauthorized();
        if (await AtCapacityAsync(account, ct))
            return LimitReached();

        var key = new IdentityPasskey
        {
            AccountId = account, RelyingPartyId = origin.Domain!,
            Label = challenge.Label!, CredentialId = delivered.CredentialId,
            CredentialHash = FcmPasskeyStore.GetCredentialHash(delivered.CredentialId),
            PublicKey = delivered.PublicKey, CreatedAt = now, SignCount = delivered.SignCount,
            Transports = delivered.Transports ?? [], IsUserVerified = delivered.IsUserVerified,
            IsBackupEligible = delivered.IsBackupEligible, IsBackedUp = delivered.IsBackedUp
        };
        credential.Version = Guid.NewGuid();
        status.Version = Guid.NewGuid();
        session.Version = Guid.NewGuid();
        db.Passkeys.Add(key);
        access.Audit(account, "passkey.registered", sessionId);
        if (!await SaveAsync(ct))
            return Results.Conflict();
        return Results.Ok(View(key));
    }

    public async Task<IResult> BeginSignInAsync(DurationInput input, HttpContext context, CancellationToken ct)
    {
        if (!origin.Matches(context))
            return OriginUnavailable();
        if (IdentityValidation.Duration.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());

        var options = await handler.MakeRequestOptionsAsync(null, context);
        var now = clock.GetUtcNow();
        var browserToken = IdentitySecrets.NewToken();
        var challenge = new IdentityPasskeyChallenge
        {
            Purpose = SignIn, Origin = origin.Origin!, ExpiresAt = now.AddMinutes(3),
            BrowserTokenHash = IdentitySecrets.HashToken(browserToken), DurationMinutes = input.DurationMinutes
        };
        if (options.AssertionState is not { Length: > 0 } state)
            return OriginUnavailable();
        SaveChallenge(challenge, state);
        await PruneExpiredAsync(now, ct);
        if (!await SaveAsync(ct))
            return Results.Conflict();

        cookies.Write(context, BrowserCookie, browserToken, challenge.ExpiresAt);
        return Options(challenge, options.RequestOptionsJson);
    }

    public async Task<IResult> CompleteSignInAsync(PasskeyCompleteInput input, HttpContext context, CancellationToken ct)
    {
        if (!origin.Matches(context))
            return OriginUnavailable();
        if (!ValidResponse(input) || cookies.Read(context, BrowserCookie) is not { Length: 43 } token)
            return Results.Unauthorized();

        var now = clock.GetUtcNow();
        var challenge = await TakeChallengeAsync(input.ChallengeId, SignIn, now, null, null,
            IdentitySecrets.HashToken(token), ct);
        if (challenge?.DurationMinutes is not int duration)
            return Results.Unauthorized();
        cookies.Clear(context, BrowserCookie);

        store.RelyingPartyId = origin.Domain;
        var assertion = await handler.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = context, CredentialJson = input.Credential.GetRawText(), AssertionState = Unseal(challenge)
        });
        if (!assertion.Succeeded || assertion.User is not { Mode: "main" } account ||
            assertion.Passkey is not { IsUserVerified: true } verified || store.VerifiedCandidate is not { } key ||
            key.AccountId != account.Id || !verified.CredentialId.AsSpan().SequenceEqual(key.CredentialId))
            return Results.Unauthorized();

        key.SignCount = verified.SignCount;
        key.IsBackedUp = verified.IsBackedUp;
        key.LastUsedAt = now;
        key.Version = Guid.NewGuid();
        return await identity.SignInWithPasskeyAsync(account, key, duration, context, now, ct, input.Location, input.ShareLocation);
    }

    public async Task<IResult> RetireAsync(Guid id, PasskeyRetireInput input, HttpContext context, CancellationToken ct)
    {
        if (IdentityValidation.PasskeyRetire.Validate(input) is { IsValid: false } errors)
            return Results.ValidationProblem(errors.ToDictionary());
        var account = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var key = await db.Passkeys.SingleOrDefaultAsync(key => key.Id == id && key.AccountId == account &&
            key.RetiredAt == null, ct);
        if (key is null)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        var (_, failure) = await mfa.CheckPasskeyStepUpAsync(account, input.Password, input.Code, now, ct);
        if (failure is not null)
            return failure;
        if (!await access.IsActiveAsync(sessionId, ct))
            return Results.Unauthorized();

        key.RetiredAt = now;
        key.Version = Guid.NewGuid();
        access.Audit(account, "passkey.retired", sessionId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await SaveAsync(ct))
            return Results.Conflict();
        await db.Sessions.Where(s => s.PasskeyId == id && s.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.RevokedAt, now)
                .SetProperty(s => s.Version, Guid.NewGuid()), ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private void SaveChallenge(IdentityPasskeyChallenge challenge, string state)
    {
        challenge.StateCiphertext = secrets.Protect(state, $"passkey-flow/{challenge.Id}");
        db.PasskeyChallenges.Add(challenge);
    }

    private string Unseal(IdentityPasskeyChallenge challenge) =>
        secrets.Unprotect(challenge.StateCiphertext, $"passkey-flow/{challenge.Id}")!;

    private async Task<IdentityPasskeyChallenge?> TakeChallengeAsync(Guid id, string purpose, DateTimeOffset now,
        Guid? account, Guid? session, string? browserHash, CancellationToken ct)
    {
        var pending = db.PasskeyChallenges.Where(c => c.Id == id && c.Purpose == purpose &&
            c.Origin == origin.Origin && c.ExpiresAt > now && c.ConsumedAt == null &&
            c.AccountId == account && c.SessionId == session && c.BrowserTokenHash == browserHash);
        var challenge = await pending.AsNoTracking().SingleOrDefaultAsync(ct);
        if (challenge?.StateCiphertext is null)
            return null;

        var consumed = await pending.ExecuteUpdateAsync(update => update.SetProperty(c => c.ConsumedAt, now)
            .SetProperty(c => c.StateCiphertext, (string?)null), ct);
        return consumed == 1 ? challenge : null;
    }

    private Task<int> PruneExpiredAsync(DateTimeOffset now, CancellationToken ct)
    {
        var expired = db.PasskeyChallenges.Where(c => c.ExpiresAt <= now)
            .OrderBy(c => c.ExpiresAt).Take(100).Select(c => c.Id);
        return db.PasskeyChallenges.Where(c => expired.Contains(c.Id)).ExecuteDeleteAsync(ct);
    }

    private async Task<bool> AtCapacityAsync(Guid accountId, CancellationToken ct) =>
        await db.Passkeys.CountAsync(k => k.AccountId == accountId && k.RetiredAt == null, ct) >= MaximumPasskeys;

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

    private static bool ValidResponse(PasskeyCompleteInput input) => input.ChallengeId != Guid.Empty &&
        input.Credential.ValueKind == JsonValueKind.Object && input.Credential.GetRawText().Length <= 32_768;

    private static IResult Options(IdentityPasskeyChallenge challenge, string options)
    {
        using var json = JsonDocument.Parse(options);
        return Results.Ok(new { challengeId = challenge.Id, publicKey = json.RootElement.Clone() });
    }

    private static PasskeyView View(IdentityPasskey key) => new(key.Id, key.Label, key.CreatedAt, key.LastUsedAt);
    private static IResult OriginUnavailable() => Results.Problem(statusCode: 503, title: "Passkeys are unavailable on this origin.");
    private static IResult LimitReached() => Results.Problem(statusCode: 409, title: "Retire a passkey before adding another.");
    private static IResult RegistrationFailed() => Results.Problem(statusCode: 400, title: "The passkey registration could not be verified.");

    private sealed record PasskeyView(Guid Id, string Label, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);
}
