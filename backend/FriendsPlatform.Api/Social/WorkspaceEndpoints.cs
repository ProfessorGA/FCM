using System.Security.Claims;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class WorkspaceEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/notifications", Notifications);
        api.MapPost("/notifications/{id:guid}/read", ReadNotification);
        api.MapGet("/activity", Activity);
        api.MapGet("/preferences", Preferences);
        api.MapPut("/preferences", SetPreferences);
        api.MapPost("/friends/reports/{userId:guid}", Report).RequireRateLimiting("social-write");
        api.MapPost("/support", Feedback).RequireRateLimiting("social-write");
    }

    private static async Task<IResult> Notifications(ClaimsPrincipal user, SocialDbContext db, string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid notification cursor.");
        var own = user.Identity();
        var query = db.Notifications.AsNoTracking().Where(n => n.UserId == own);
        if (before != null)
            query = query.Where(n => n.CreatedAt < timestamp || (n.CreatedAt == timestamp && n.Id.CompareTo(id) < 0));
        return Results.Ok(await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Select(n => new { n.Id, n.Kind, n.ReferenceId, n.CreatedAt, n.ReadAt }).Take(50).ToArrayAsync(ct));
    }

    private static async Task<IResult> ReadNotification(ClaimsPrincipal user, SocialDbContext db, Guid id, CancellationToken ct)
    {
        var notification = await db.Notifications.FirstOrDefaultAsync(n => n.Id == id && n.UserId == user.Identity(), ct);
        if (notification == null)
            return Results.NotFound();
        notification.ReadAt ??= SocialModule.Now;
        return Results.NoContent();
    }

    private static async Task<IResult> Activity(ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity,
        string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid activity cursor.");
        var own = user.Identity();
        var social = db.Activity.AsNoTracking().Where(a => a.UserId == own);
        var security = identity.SecurityEvents.AsNoTracking().Where(a => a.AccountId == own);
        if (!string.IsNullOrEmpty(before))
        {
            social = social.Where(a => a.CreatedAt < timestamp || (a.CreatedAt == timestamp && a.Id.CompareTo(id) < 0));
            security = security.Where(a => a.OccurredAt < timestamp || (a.OccurredAt == timestamp && a.Id.CompareTo(id) < 0));
        }
        var events = await social.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Select(a => new ActivityDto(a.Id, a.Kind, a.CreatedAt)).Take(50).ToArrayAsync(ct);
        var sessions = await security.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id)
            .Select(a => new ActivityDto(a.Id, a.Kind, a.OccurredAt)).Take(50).ToArrayAsync(ct);
        return Results.Ok(events.Concat(sessions).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Take(50));
    }

    private static async Task<IResult> Preferences(ClaimsPrincipal user, SocialDbContext db, CancellationToken ct)
    {
        var id = user.Identity();
        var preferences = await db.Preferences.FindAsync([id], ct) ?? new UserPreference { UserId = id };
        return Results.Ok(Format(preferences));
    }

    private static async Task<IResult> SetPreferences(ClaimsPrincipal user, SocialDbContext db, PreferenceInput input, CancellationToken ct)
    {
        var title = (input.TabTitle ?? "").Trim();
        var icon = input.TabIcon ?? "default";
        if (title.Length > 40 || title.Any(char.IsControl) || icon is not ("default" or "star" or "heart" or "gamepad" or "moon" or "" or "circle" or "sparkle")
            || input.Theme is not ("light" or "dark" or "system"))
            return SocialModule.Invalid("Choose a color theme and icon and use a tab title up to 40 characters.");
        var id = user.Identity();
        var preferences = await db.Preferences.FindAsync([id], ct);
        if (preferences == null)
        {
            preferences = new UserPreference { UserId = id };
            db.Preferences.Add(preferences);
        }
        preferences.Theme = input.Theme;
        preferences.TabTitle = title;
        preferences.TabIcon = icon;
        preferences.Compact = input.Compact;
        preferences.NotificationPreviews = input.NotificationPreviews;
        return Results.Ok(Format(preferences));
    }

    private static PreferenceInput Format(UserPreference p) =>
        new(p.Theme, p.TabTitle, p.TabIcon, p.Compact, p.NotificationPreviews);

    private static async Task<IResult> Report(ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity,
        SocialProtection protection, Guid userId, SupportInput input, CancellationToken ct)
    {
        if (userId == user.Identity() || !await identity.Accounts.AnyAsync(a => a.Id == userId && a.Mode == "main", ct))
            return Results.NotFound();
        return await CreateSupport(user.Identity(), db, protection, userId, "user-report", input, ct);
    }

    private static Task<IResult> Feedback(ClaimsPrincipal user, SocialDbContext db, SocialProtection protection,
        SupportInput input, CancellationToken ct) => CreateSupport(user.Identity(), db, protection, null, "feedback", input, ct);

    private static async Task<IResult> CreateSupport(Guid user, SocialDbContext db, SocialProtection protection,
        Guid? subject, string kind, SupportInput input, CancellationToken ct)
    {
        var details = (input.Details ?? "").Trim();
        if (details.Length is < 10 or > 2000)
            return SocialModule.Invalid("Write between 10 and 2,000 characters.");
        var now = SocialModule.Now;
        if (await db.Reports.CountAsync(r => r.ReporterId == user && r.CreatedAt >= now.AddDays(-1), ct) >= 10)
            return Results.Problem("Try again tomorrow.", statusCode: 429);
        var report = new UserReport { ReporterId = user, SubjectId = subject, Kind = kind, CreatedAt = now };
        report.Details = protection.Encrypt(details, report.Id);
        db.Reports.Add(report);
        return Results.Created("/api/v1/support", new { report.Id });
    }

    private sealed record PreferenceInput(string? Theme, string? TabTitle, string? TabIcon, bool Compact, bool NotificationPreviews);
    private sealed record SupportInput(string? Details);
    private sealed record ActivityDto(Guid Id, string Kind, DateTimeOffset CreatedAt);
}
