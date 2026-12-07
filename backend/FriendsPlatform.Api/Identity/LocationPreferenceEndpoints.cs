using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Identity;

internal static class LocationPreferenceEndpoints
{
    internal static void Map(RouteGroupBuilder users)
    {
        users.MapGet("/sign-in-location", ReadAsync);
        users.MapPut("/sign-in-location", SaveAsync).RequireRateLimiting("social-write");
        users.MapPost("/sign-in-location", RecordAsync).RequireRateLimiting("social-write");
    }

    private sealed record PreferenceInput(bool Enabled, bool Consent);

    private static async Task<IResult> ReadAsync(HttpContext context, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var minimum = clock.GetUtcNow().AddMinutes(-5);
        var preference = await db.Accounts.AsNoTracking().Where(a => a.Id == id).Select(a => new
        {
            Enabled = a.ShareSignInLocation,
            Consented = a.SignInLocationConsentAt != null,
            CanRecord = db.Sessions.Any(s => s.Id == sessionId && !s.SkipLocationSharing &&
                s.CreatedAt >= minimum && s.SignInLocationCiphertext == null)
        }).SingleAsync(ct);
        return Results.Ok(preference);
    }

    private static async Task<IResult> SaveAsync(PreferenceInput input, HttpContext context, IdentityDbContext db,
        FcmSessionAccess access, TimeProvider clock, CancellationToken ct)
    {
        if (input.Enabled && !input.Consent)
            return Results.Problem(statusCode: 400, title: "Explicit consent is required before sharing a sign-in location.");
        var id = IdentityActions.ReadId(context);
        var account = await db.Accounts.SingleAsync(a => a.Id == id, ct);
        if (account.ShareSignInLocation == input.Enabled && (account.SignInLocationConsentAt != null) == input.Enabled)
            return Results.NoContent();
        account.ShareSignInLocation = input.Enabled;
        account.SignInLocationConsentAt = input.Enabled ? clock.GetUtcNow() : null;
        account.Version = Guid.NewGuid();
        access.Audit(id, input.Enabled ? "location.consent-granted" : "location.consent-revoked",
            IdentityActions.ReadId(context, "session_id"));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        return Results.NoContent();
    }

    private static async Task<IResult> RecordAsync(SignInLocation input, HttpContext context, IdentityDbContext db,
        IdentitySecrets secrets, TimeProvider clock, CancellationToken ct)
    {
        var id = IdentityActions.ReadId(context);
        var sessionId = IdentityActions.ReadId(context, "session_id");
        var now = clock.GetUtcNow();
        var protectedLocation = (input with { ObservedAt = now }).Protect(secrets, sessionId);
        if (protectedLocation is null)
            return Results.Problem(statusCode: 400, title: "The browser reported invalid coordinates.");
        var minimum = now.AddMinutes(-5);
        var changed = await db.Sessions.Where(s => s.Id == sessionId && s.AccountId == id &&
                s.CreatedAt >= minimum && s.ExpiresAt > now && s.RevokedAt == null &&
                !s.SkipLocationSharing && s.SignInLocationCiphertext == null &&
                db.Accounts.Any(a => a.Id == id && a.ShareSignInLocation && a.SignInLocationConsentAt != null))
            .ExecuteUpdateAsync(update => update.SetProperty(s => s.SignInLocationCiphertext, protectedLocation), ct);
        return changed == 1 ? Results.NoContent() :
            Results.Problem(statusCode: 409, title: "Location cannot be added to this sign-in.");
    }
}
