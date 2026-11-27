using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using WebPush;

namespace FriendsPlatform.Api.Social;

internal static class PushEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/notifications/push", Settings);
        api.MapPut("/notifications/push/categories", SaveSettings);
        api.MapPost("/notifications/push/subscriptions", Subscribe).RequireRateLimiting("social-write");
        api.MapPost("/notifications/push/unsubscribe", Unsubscribe);
    }

    private static async Task<IResult> Settings(ClaimsPrincipal user, SocialDbContext db, PushDelivery delivery, CancellationToken ct)
    {
        var preference = await db.PushPreferences.FindAsync([user.Identity()], ct);
        return Results.Ok(new
        {
            PublicKey = delivery.PublicKey,
            Categories = new PushCategories(preference?.Friends ?? true, preference?.Groups ?? true)
        });
    }

    private static async Task<IResult> SaveSettings(ClaimsPrincipal user, SocialDbContext db, PushCategories input, CancellationToken ct)
    {
        var id = user.Identity();
        var preference = await db.PushPreferences.FindAsync([id], ct);
        if (preference == null)
        {
            preference = new PushPreference { UserId = id };
            db.PushPreferences.Add(preference);
        }
        preference.Friends = input.Friends;
        preference.Groups = input.Groups;
        return Results.NoContent();
    }

    private static async Task<IResult> Subscribe(ClaimsPrincipal user, SocialDbContext db, PushDelivery delivery,
        SocialProtection protection, PushInput input, CancellationToken ct)
    {
        if (delivery.PublicKey == null)
            return Results.Problem("Browser notifications are unavailable.", statusCode: 503);
        if (!PushDelivery.ValidEndpoint(input.Endpoint) || input.Keys == null
            || !ValidKey(input.Keys.P256dh, 65) || !ValidKey(input.Keys.Auth, 16))
            return SocialModule.Invalid("The browser subscription could not be registered.");

        var own = user.Identity();
        var hash = EndpointHash(input.Endpoint!);
        var subscription = await db.PushSubscriptions.SingleOrDefaultAsync(r => r.EndpointHash == hash, ct);
        if (subscription != null && subscription.UserId != own)
            return SocialModule.Conflict("Unsubscribe this browser from its previous account first.");
        if (subscription == null)
        {
            if (await db.PushSubscriptions.CountAsync(r => r.UserId == own, ct) >= 8)
                return SocialModule.Conflict("This account has eight browser subscriptions.");
            subscription = new BrowserPushSubscription { UserId = own, EndpointHash = hash };
            db.PushSubscriptions.Add(subscription);
        }
        subscription.Payload = protection.Encrypt(JsonSerializer.Serialize(input), subscription.Id);
        subscription.UpdatedAt = SocialModule.Now;
        return Results.NoContent();
    }

    private static async Task<IResult> Unsubscribe(ClaimsPrincipal user, SocialDbContext db, EndpointInput input, CancellationToken ct)
    {
        if (!PushDelivery.ValidEndpoint(input.Endpoint))
            return Results.NoContent();
        var hash = EndpointHash(input.Endpoint!);
        var subscription = await db.PushSubscriptions.SingleOrDefaultAsync(
            s => s.UserId == user.Identity() && s.EndpointHash == hash, ct);
        if (subscription != null)
            db.PushSubscriptions.Remove(subscription);
        return Results.NoContent();
    }

    private static string EndpointHash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool ValidKey(string? value, int length)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 100)
            return false;
        try
        {
            return WebEncoders.Base64UrlDecode(value).Length == length;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal sealed record PushKeys(string? P256dh, string? Auth);
    internal sealed record PushInput(string? Endpoint, PushKeys? Keys);
    private sealed record PushCategories(bool Friends, bool Groups);
    private sealed record EndpointInput(string? Endpoint);
}

internal sealed class PushDelivery(IConfiguration configuration, IHttpClientFactory clients, ILogger<PushDelivery> log)
{
    private VapidDetails? Settings
    {
        get
        {
            var subject = configuration["Push:Subject"];
            var publicKey = configuration["Push:PublicKey"];
            var privateKey = configuration["Push:PrivateKey"];
            return string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(publicKey) || string.IsNullOrWhiteSpace(privateKey)
                ? null : new VapidDetails(subject, publicKey, privateKey);
        }
    }

    internal string? PublicKey => Settings?.PublicKey;

    internal static bool ValidEndpoint(string? input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 2048 || !Uri.TryCreate(input, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;
        var host = uri.IdnHost.ToLowerInvariant();
        return host is "fcm.googleapis.com" or "updates.push.services.mozilla.com" or "web.push.apple.com"
            || host.EndsWith(".push.apple.com", StringComparison.Ordinal)
            || host.EndsWith(".notify.windows.com", StringComparison.Ordinal);
    }

    internal async Task DispatchAsync(SocialDbContext db, SocialProtection protection, CancellationToken ct)
    {
        var vapid = Settings;
        if (vapid == null)
            return;
        var now = SocialModule.Now;
        var pending = await db.PushQueue.Where(p => p.SentAt == null && p.NextAttemptAt <= now && p.CreatedAt > now.AddHours(-24)
            && p.Attempts < 6).OrderBy(p => p.NextAttemptAt).Take(20).ToArrayAsync(ct);
        if (pending.Length == 0)
            return;

        using var http = clients.CreateClient("fcm-webpush");
        using var sender = new WebPushClient(http);
        foreach (var job in pending)
        {
            var preference = await db.PushPreferences.FindAsync([job.UserId], ct);
            var allowed = job.Category == "friends" ? preference?.Friends != false : preference?.Groups != false;
            if (!allowed)
            {
                job.SentAt = now;
                continue;
            }
            var subscriptions = await db.PushSubscriptions.Where(s => s.UserId == job.UserId).Take(8).ToArrayAsync(ct);
            var payload = JsonSerializer.Serialize(new
            {
                notification = new
                {
                    title = "Friends Platform",
                    body = "You have a new notification.",
                    tag = job.Id.ToString("N"),
                    data = new
                    {
                        onActionClick = new
                        {
                            @default = new { operation = "navigateLastFocusedOrOpen", url = "/app/notifications" }
                        }
                    }
                }
            });

            var retry = false;
            foreach (var subscription in subscriptions)
            {
                try
                {
                    var input = JsonSerializer.Deserialize<PushEndpoints.PushInput>(protection.Decrypt(subscription.Payload, subscription.Id));
                    if (input?.Keys == null || !ValidEndpoint(input.Endpoint))
                        continue;
                    var target = new PushSubscription(input.Endpoint!, input.Keys.P256dh!, input.Keys.Auth!);
                    await sender.SendNotificationAsync(target, payload,
                        new Dictionary<string, object> { ["vapidDetails"] = vapid, ["TTL"] = 600 }, ct);
                }
                catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
                {
                    db.PushSubscriptions.Remove(subscription);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    retry = true;
                    log.LogWarning("Browser notification delivery deferred ({ErrorType}).", ex.GetType().Name);
                }
            }

            if (retry)
            {
                job.Attempts++;
                job.NextAttemptAt = now.AddMinutes(Math.Pow(2, job.Attempts));
            }
            else
                job.SentAt = now;
        }
        await db.SaveChangesAsync(ct);
    }
}
