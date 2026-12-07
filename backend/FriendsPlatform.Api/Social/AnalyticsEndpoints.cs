using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class AnalyticsEndpoints
{
    private static readonly HashSet<string> PublicPages = ["landing", "login", "register", "privacy", "help"];
    private static readonly HashSet<string> RegisteredPages = ["dashboard", "friends", "chat", "games", "settings", "explore",
        "planner", "studio", "wallet", "shop", "challenges", "invitations", "notifications", "support", "peace", "roadmap"];

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var guest = endpoints.MapGroup("/api/v1/analytics").AllowAnonymous()
            .RequireRateLimiting("guest-analytics").AddEndpointFilter<SocialWrite>().WithTags("Analytics");
        guest.MapGet("/guest-consent", async (HttpContext context, IHostEnvironment environment,
            SocialDbContext db, CancellationToken ct) =>
        {
            var consent = await ReadGuest(context, environment, db, ct);
            var enabled = await OperationsEndpoints.GuestAnalyticsEnabled(db, ct);
            return Results.Ok(new { Accepted = enabled && consent?.ExpiresAt > SocialModule.Now, Enabled = enabled });
        });
        guest.MapPost("/guest-consent", GuestConsent);
        guest.MapPost("/guest-events", GuestEvent);
        endpoints.MapPost("/api/v1/analytics/activity", RegisteredEvent)
            .RequireAuthorization(FcmIdentityPolicies.Main).RequireRateLimiting("social-write").AddEndpointFilter<SocialWrite>();
        endpoints.MapGet("/api/v1/admin/analytics", Overview).RequireAuthorization(FcmIdentityPolicies.Admin);
    }

    private static async Task<IResult> GuestConsent(HttpContext context, IHostEnvironment environment,
        SocialDbContext db, ConsentInput input, CancellationToken ct)
    {
        var name = CookieName(environment);
        var existing = await ReadGuest(context, environment, db, ct);
        if (!input.Accepted)
        {
            if (existing != null)
                db.Guests.Remove(existing);
            context.Response.Cookies.Delete(name, GuestCookie(context, environment));
            return Results.NoContent();
        }
        if (!await OperationsEndpoints.GuestAnalyticsEnabled(db, ct))
            return SocialModule.Conflict("Guest analytics is paused.");
        if (context.User.Identity?.IsAuthenticated == true || existing is { ExpiresAt: var end } && end > SocialModule.Now)
            return Results.NoContent();

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var (browser, os) = Classify(context.Request.Headers.UserAgent.ToString());
        db.Guests.Add(new GuestSession
        {
            TokenHash = Hash(token), Browser = browser, OperatingSystem = os, ExpiresAt = SocialModule.Now.AddDays(7)
        });
        var options = GuestCookie(context, environment);
        options.MaxAge = TimeSpan.FromDays(7);
        context.Response.Cookies.Append(name, token, options);
        return Results.NoContent();
    }

    private static async Task<IResult> GuestEvent(HttpContext context, IHostEnvironment environment,
        SocialDbContext db, AnalyticsInput input, CancellationToken ct)
    {
        if (input.Page is null || !PublicPages.Contains(input.Page) || input.DurationSeconds is < 0 or > 1800)
            return SocialModule.Invalid("Choose an eligible public area and a duration up to 30 minutes.");
        if (context.User.Identity?.IsAuthenticated == true)
            return Results.NoContent();
        var session = await ReadGuest(context, environment, db, ct);
        var now = SocialModule.Now;
        if (session == null || session.ExpiresAt <= now || !await OperationsEndpoints.GuestAnalyticsEnabled(db, ct))
            return Results.NoContent();
        if (await db.GuestActivity.CountAsync(g => g.GuestId == session.Id, ct) >= 40)
            return Results.NoContent();

        db.GuestActivity.Add(new GuestActivityEntry
        {
            GuestId = session.Id, Page = input.Page, CreatedAt = now, DurationSeconds = input.DurationSeconds ?? 0
        });
        return Results.NoContent();
    }

    private static async Task<IResult> RegisteredEvent(HttpContext context, ClaimsPrincipal user, IdentityDbContext identity,
        SocialDbContext db, AnalyticsInput input, CancellationToken ct)
    {
        if (input.Page is null || !RegisteredPages.Contains(input.Page) || input.DurationSeconds is < 0 or > 1800)
            return SocialModule.Invalid("Choose an eligible signed-in area and a duration up to 30 minutes.");
        var own = user.Identity();
        var accepted = await identity.ConsentRecords.Where(c => c.AccountId == own)
            .OrderByDescending(c => c.RecordedAt).Select(c => c.AnalyticsAccepted).FirstOrDefaultAsync(ct);
        if (!accepted)
            return Results.NoContent();

        var now = SocialModule.Now;
        if (await db.Activity.CountAsync(a => a.UserId == own && a.Browser != null && a.CreatedAt >= now.AddDays(-1), ct) >= 50)
            return Results.NoContent();
        var (browser, os) = Classify(context.Request.Headers.UserAgent.ToString());
        db.Activity.Add(new ActivityEntry
        {
            UserId = own, Kind = "page-" + input.Page, CreatedAt = now, DurationSeconds = input.DurationSeconds ?? 0,
            Browser = browser, OperatingSystem = os
        });
        return Results.NoContent();
    }

    private static async Task<IResult> Overview(SocialDbContext db, IdentityDbContext identity, CancellationToken ct)
    {
        var now = SocialModule.Now;
        var start = new DateTimeOffset(now.Date, TimeSpan.Zero);
        var devices = await db.Guests.AsNoTracking().Where(g => g.ExpiresAt > now)
            .GroupBy(g => new { g.Browser, g.OperatingSystem })
            .Select(g => new { g.Key.Browser, g.Key.OperatingSystem, Count = g.Count() })
            .Where(g => g.Count >= 3).OrderByDescending(g => g.Count).Take(20).ToArrayAsync(ct);
        var registeredDevices = await db.Activity.AsNoTracking().Where(a => a.CreatedAt >= now.AddDays(-30) && a.Browser != null)
            .GroupBy(a => new { a.Browser, a.OperatingSystem })
            .Select(g => new { g.Key.Browser, g.Key.OperatingSystem, Count = g.Select(a => a.UserId).Distinct().Count() })
            .Where(g => g.Count >= 3).OrderByDescending(g => g.Count).Take(20).ToArrayAsync(ct);
        var pages = await db.GuestActivity.AsNoTracking().Where(g => g.CreatedAt >= now.AddDays(-7))
            .GroupBy(g => g.Page).Select(g => new { Page = g.Key, Count = g.Count(), Seconds = g.Sum(x => (long)x.DurationSeconds) })
            .Where(g => g.Count >= 3).OrderByDescending(g => g.Count).ToArrayAsync(ct);
        var verified = await identity.Accounts.CountAsync(a => a.Mode == "main" && a.EmailVerifiedAt != null, ct);
        var registered = await identity.Accounts.CountAsync(a => a.Mode == "main", ct);
        var optedIn = await identity.ConsentRecords.GroupBy(c => c.AccountId)
            .Select(g => g.OrderByDescending(c => c.RecordedAt).First().AnalyticsAccepted).ToArrayAsync(ct);
        var since = DateOnly.FromDateTime(now.UtcDateTime.AddDays(-13));
        var observed = await db.Database.SqlQuery<ObservedDayTotal>($"""
            SELECT "Day", COUNT(*) AS "Accounts",
                SUM((SELECT COALESCE(SUM(EXTRACT(EPOCH FROM (upper(r) - lower(r)))), 0) FROM unnest("Connected") r))::bigint AS "ConnectedSeconds",
                SUM((SELECT COALESCE(SUM(EXTRACT(EPOCH FROM (upper(r) - lower(r)))), 0) FROM unnest("Active") r))::bigint AS "ActiveSeconds"
            FROM social.presence_days WHERE "Day" >= {since}
            GROUP BY "Day" HAVING COUNT(*) >= 3 ORDER BY "Day" DESC
            """).ToArrayAsync(ct);
        return Results.Ok(new
        {
            Devices = devices, RegisteredDevices = registeredDevices, PublicAreas = pages, Registered = registered, Verified = verified,
            Approved = await identity.Accounts.CountAsync(a => a.Mode == "main" && a.Status == "approved", ct),
            Pending = await identity.Accounts.CountAsync(a => a.Mode == "main" && a.Status == "pending", ct),
            OptionalAnalyticsAccounts = optedIn.Count(a => a), ObservedPresence = observed,
            ActiveAccountsToday = await identity.Sessions.Where(s => s.CreatedAt >= start)
                .Select(s => s.AccountId).Distinct().CountAsync(ct)
        });
    }

    private sealed record ObservedDayTotal(DateOnly Day, long Accounts, long ConnectedSeconds, long ActiveSeconds);

    private static string CookieName(IHostEnvironment environment) =>
        environment.IsDevelopment() ? "fcm.guest-consent" : "__Host-fcm.guest-consent";

    private static CookieOptions GuestCookie(HttpContext context, IHostEnvironment environment) =>
        new() { HttpOnly = true, Secure = !environment.IsDevelopment() || context.Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/" };

    private static Task<GuestSession?> ReadGuest(HttpContext context, IHostEnvironment environment, SocialDbContext db, CancellationToken ct)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName(environment), out var token) || token.Length != 43)
            return Task.FromResult<GuestSession?>(null);
        var hash = Hash(token);
        return db.Guests.SingleOrDefaultAsync(g => g.TokenHash == hash, ct);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static (string Browser, string OS) Classify(string userAgent)
    {
        var browser = userAgent.Contains("Edg", StringComparison.Ordinal) ? "Edge"
            : userAgent.Contains("Firefox", StringComparison.Ordinal) || userAgent.Contains("FxiOS", StringComparison.Ordinal) ? "Firefox"
            : userAgent.Contains("Chrome", StringComparison.Ordinal) || userAgent.Contains("CriOS", StringComparison.Ordinal) ? "Chrome"
            : userAgent.Contains("Safari", StringComparison.Ordinal) ? "Safari" : "Other";
        var os = userAgent.Contains("iPad", StringComparison.Ordinal) || userAgent.Contains("iPhone", StringComparison.Ordinal) ? "iOS"
            : userAgent.Contains("Android", StringComparison.Ordinal) ? "Android"
            : userAgent.Contains("Windows", StringComparison.Ordinal) ? "Windows"
            : userAgent.Contains("Macintosh", StringComparison.Ordinal) ? "macOS"
            : userAgent.Contains("Linux", StringComparison.Ordinal) ? "Linux" : "Other";
        return (browser, os);
    }

    private sealed record ConsentInput(bool Accepted);
    private sealed record AnalyticsInput(string? Page, int? DurationSeconds);
}
