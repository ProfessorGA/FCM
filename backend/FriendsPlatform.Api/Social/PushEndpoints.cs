using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FriendsPlatform.Api.Community;
using FriendsPlatform.Api.Games;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using WebPush;

namespace FriendsPlatform.Api.Social;

internal static class PushEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var push = endpoints.MapGroup("/api/v1/notifications/push")
            .RequireAuthorization(FcmIdentityPolicies.Account).AddEndpointFilter<SocialWrite>();
        push.MapGet("/", Settings);
        push.MapPut("/categories", SaveSettings);
        push.MapPost("/subscriptions", Subscribe).RequireRateLimiting("social-write");
        push.MapPost("/unsubscribe", Unsubscribe);
        push.MapPost("/test", QueueTest).RequireAuthorization(FcmIdentityPolicies.Main).RequireRateLimiting("social-write");
        push.MapGet("/test/{id:guid}", TestStatus).RequireAuthorization(FcmIdentityPolicies.Main);
        endpoints.MapPost("/api/v1/notifications/push/confirm", Confirm).AllowAnonymous().RequireRateLimiting("social-write");
    }

    internal static void MapAdministration(IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/api/v1/admin/notifications/delivery", AdminDelivery).RequireAuthorization(FcmIdentityPolicies.Admin);

    private static async Task<IResult> Settings(ClaimsPrincipal user, SocialDbContext db, PushDelivery delivery, CancellationToken ct)
    {
        var preference = await db.PushPreferences.FindAsync([user.Identity()], ct);
        var account = preference?.Account ?? false;
        var support = preference?.Support ?? true;
        object categories = user.HasClaim("mode", "limited") ? new { Account = account, Support = support } :
            new PushCategories(preference?.Friends ?? true, preference?.Groups ?? true, preference?.Messages ?? false,
                support, preference?.Planner ?? false, preference?.Wallet ?? false, preference?.Challenges ?? false,
                account, preference?.GameInvites ?? false);
        return Results.Ok(new
        {
            PublicKey = delivery.PublicKey,
            SubscriptionCount = await db.PushSubscriptions.CountAsync(s => s.UserId == user.Identity(), ct),
            Categories = categories
        });
    }

    private static async Task<IResult> QueueTest(ClaimsPrincipal user, SocialDbContext db, PushDelivery push, CancellationToken ct)
    {
        if (push.PublicKey is null)
            return Results.Problem(statusCode: 503, title: "The operator has not configured Web Push.");
        var own = user.Identity();
        if (!await db.PushSubscriptions.AnyAsync(s => s.UserId == own, ct))
            return Results.Problem(statusCode: 409, title: "Enable browser notifications before sending a test.");

        var now = SocialModule.Now;
        if (await db.PushQueue.AnyAsync(p => p.UserId == own && p.Category == "test" && p.CreatedAt > now.AddMinutes(-1), ct))
            return Results.Problem(statusCode: 429, title: "Wait a minute before sending another test.");
        var job = new PushJob { UserId = own, Category = "test", CreatedAt = now, NextAttemptAt = now };
        db.PushQueue.Add(job);
        return Results.Accepted(value: new { job.Id, State = "queued" });
    }

    private static async Task<IResult> TestStatus(ClaimsPrincipal user, SocialDbContext db, Guid id, CancellationToken ct)
    {
        var job = await db.PushQueue.AsNoTracking().SingleOrDefaultAsync(
            p => p.Id == id && p.UserId == user.Identity() && p.Category == "test", ct);
        return job is null ? Results.NotFound() : Results.Ok(new
        {
            job.Id, State = State(job, SocialModule.Now), job.CreatedAt, job.ProviderAcceptedAt, job.ClientConfirmedAt
        });
    }

    private static async Task<IResult> Confirm(SocialDbContext db, PushReceipt input, CancellationToken ct)
    {
        if (input.Receipt is not { Length: 43 }) return Results.NotFound();
        var hash = IdentitySecrets.HashToken(input.Receipt);
        var now = SocialModule.Now;
        var changed = await db.PushQueue.Where(p => p.Id == input.Id && p.ConfirmationHash == hash &&
                p.ClientConfirmedAt == null && p.CreatedAt > now.AddHours(-24))
            .ExecuteUpdateAsync(update => update.SetProperty(p => p.ClientConfirmedAt, now), ct);
        return changed == 1 ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> AdminDelivery(SocialDbContext db, CancellationToken ct)
    {
        var now = SocialModule.Now;
        var recent = db.PushQueue.AsNoTracking().Where(p => p.CreatedAt > now.AddHours(-24));
        var counts = await recent.GroupBy(p => p.ClientConfirmedAt != null ? "client-confirmed" :
                p.ProviderAcceptedAt != null ? "provider-accepted" : p.Outcome ?? (p.SentAt != null ? "unclassified" : "queued"))
            .Select(group => new { State = group.Key, Count = group.Count() }).ToArrayAsync(ct);
        return Results.Ok(new { Since = now.AddHours(-24), Counts = counts });
    }

    private static string State(PushJob job, DateTimeOffset now) => job.ClientConfirmedAt != null ? "client-confirmed" :
        job.ProviderAcceptedAt != null ? "provider-accepted" : job.Outcome ?? (job.CreatedAt <= now.AddHours(-24) ? "failed" : "queued");

    private static async Task<IResult> SaveSettings(ClaimsPrincipal user, SocialDbContext db, PushCategories input, CancellationToken ct)
    {
        var id = user.Identity();
        var preference = await db.PushPreferences.FindAsync([id], ct);
        if (preference == null)
        {
            preference = new PushPreference { UserId = id };
            db.PushPreferences.Add(preference);
        }
        if (input.Account is bool account) preference.Account = account;
        if (input.Support is bool support) preference.Support = support;
        if (user.HasClaim("mode", "main"))
        {
            if (input.Friends is bool friends) preference.Friends = friends;
            if (input.Groups is bool groups) preference.Groups = groups;
            if (input.Messages is bool messages) preference.Messages = messages;
            if (input.Planner is bool planner) preference.Planner = planner;
            if (input.Wallet is bool wallet) preference.Wallet = wallet;
            if (input.Challenges is bool challenges) preference.Challenges = challenges;
            if (input.GameInvites is bool invites) preference.GameInvites = invites;
        }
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
    private sealed record PushCategories(bool? Friends, bool? Groups, bool? Messages, bool? Support, bool? Planner,
        bool? Wallet, bool? Challenges, bool? Account, bool? GameInvites);
    private sealed record EndpointInput(string? Endpoint);
    private sealed record PushReceipt(Guid Id, string? Receipt);
}

internal sealed class PushDelivery(IConfiguration configuration, IHttpClientFactory clients, OperationalMetrics metrics,
    ILogger<PushDelivery> log, FcmAccountPolicy accounts)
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

    internal async Task DispatchAsync(SocialDbContext db, IdentityDbContext identity, CommunityDbContext community, GamesDbContext games,
        SocialProtection protection, CancellationToken ct)
    {
        var vapid = Settings;
        if (vapid == null)
            return;
        var now = SocialModule.Now;
        var allowPending = accounts.AllowPendingAccess;
        var pending = await db.PushQueue.Where(p => p.SentAt == null && p.NextAttemptAt <= now && p.CreatedAt > now.AddHours(-24)
            && p.Attempts < 6).OrderBy(p => p.NextAttemptAt).Take(20).ToArrayAsync(ct);
        if (pending.Length == 0)
            return;

        using var http = clients.CreateClient("fcm-webpush");
        using var sender = new WebPushClient(http);
        foreach (var job in pending)
        {
            var leaseUntil = now.AddMinutes(3);
            if (await db.PushQueue.Where(p => p.Id == job.Id && p.SentAt == null && p.NextAttemptAt <= now)
                .ExecuteUpdateAsync(update => update.SetProperty(p => p.NextAttemptAt, leaseUntil), ct) != 1)
                continue;
            job.NextAttemptAt = leaseUntil;
            var preference = await db.PushPreferences.FindAsync([job.UserId], ct);
            var allowed = job.Category switch
            {
                "friends" => preference?.Friends != false,
                "groups" => preference?.Groups != false,
                "messages" => preference?.Messages == true,
                "support" => preference?.Support != false,
                "planner" or "plan-remind" => preference?.Planner == true,
                "wallet" => preference?.Wallet == true,
                "challenges" => preference?.Challenges == true,
                "account" => preference?.Account == true,
                "game-invite" => preference?.GameInvites == true,
                "test" => true,
                _ => false
            };
            if (allowed)
                allowed = await identity.Accounts.AsNoTracking().AnyAsync(a => a.Id == job.UserId && a.Mode == "main" &&
                    (a.Status == "approved" || allowPending && a.Status == "pending" ||
                     (job.Category == "support" || job.Category == "account") &&
                     (a.Status == "pending" || a.Status == "rejected" || a.Status == "reverification")), ct);
            if (allowed && job.ConversationId is Guid conversationId)
                allowed = await AuthorizedForMessagePush(db, job.UserId, conversationId, ct)
                    && await ChatEndpoints.UnreadMessages(db, job.UserId, now).AnyAsync(message => message.ConversationId == conversationId, ct);
            if (allowed && job.Category is ("planner" or "plan-remind"))
                allowed = job.PlannerEventId is Guid eventId &&
                    await PlannerEndpoints.CanReceivePush(community, job.UserId, eventId, job.Category == "plan-remind", now, ct);
            if (allowed && job.Category == "game-invite")
                allowed = job.GameInvitationId is Guid invitationId &&
                    await GameInvitationNotices.CanDeliverAsync(games, identity, db, invitationId, job.UserId, now, allowPending, ct);
            if (!allowed)
            {
                job.SentAt = now;
                job.Outcome = "skipped";
                continue;
            }
            var subscriptions = await db.PushSubscriptions.Where(s => s.UserId == job.UserId).Take(8).ToArrayAsync(ct);
            if (subscriptions.Length == 0)
            {
                job.SentAt = now;
                job.Outcome = "no-subscription";
                continue;
            }
            var receipt = IdentitySecrets.NewToken();
            job.ConfirmationHash = IdentitySecrets.HashToken(receipt);
            await db.SaveChangesAsync(ct);
            var destination = job.Category switch
            {
                "messages" when job.ConversationId is Guid chatId => $"/app/chats/{chatId:D}",
                "support" => "/account/support",
                "planner" or "plan-remind" when job.PlannerEventId is Guid planId => $"/app/planner?event={planId:D}",
                "wallet" => "/app/wallet",
                "challenges" => "/app/challenges",
                "account" => "/account/status",
                "game-invite" => "/app/invitations",
                _ => "/app/notifications"
            };
            var payload = JsonSerializer.Serialize(new
            {
                fcmReceipt = new { id = job.Id, receipt },
                fcmChatBadge = job.Category == "messages",
                notification = new
                {
                    title = "Friends Platform",
                    body = job.Category switch
                    {
                        "messages" => "You have a new chat message.",
                        "support" => "You have an update to a support ticket.",
                        "planner" => "You have a Planner update.",
                        "plan-remind" => "You have an upcoming plan.",
                        "wallet" => "You have a wallet update.",
                        "challenges" => "You have a challenge update.",
                        "account" => "Your account status has been updated.",
                        "game-invite" => "You have a game invitation.",
                        "test" => "Your FCM browser notification test arrived.",
                        _ => "You have a new notification."
                    },
                    tag = job.Category switch
                    {
                        "messages" when job.ConversationId is Guid chat => $"fcm-chat-{chat:N}",
                        "planner" or "plan-remind" when job.PlannerEventId is Guid plan => $"fcm-planner-{plan:N}",
                        _ => job.Id.ToString("N")
                    },
                    data = new
                    {
                        onActionClick = new
                        {
                            @default = new { operation = "navigateLastFocusedOrOpen", url = destination }
                        }
                    }
                }
            });

            var retry = false;
            var accepted = false;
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
                    accepted = true;
                    metrics.RecordDelivery("push-provider", job.CreatedAt, true);
                }
                catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound)
                {
                    metrics.RecordDelivery("push-provider", job.CreatedAt, false);
                    db.PushSubscriptions.Remove(subscription);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    metrics.RecordDelivery("push-provider", job.CreatedAt, false);
                    retry = true;
                    log.LogWarning("Browser notification delivery deferred ({ErrorType}).", ex.GetType().Name);
                }
            }

            if (accepted)
            {
                job.ProviderAcceptedAt = now;
                job.SentAt = now;
            }
            else if (retry && job.Attempts < 5)
            {
                job.Attempts++;
                job.NextAttemptAt = now.AddMinutes(Math.Pow(2, job.Attempts));
            }
            else
            {
                job.SentAt = now;
                job.Outcome = "failed";
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task<bool> AuthorizedForMessagePush(SocialDbContext db, Guid recipient, Guid conversationId,
        CancellationToken ct)
    {
        var room = await db.Conversations.AsNoTracking().SingleOrDefaultAsync(c => c.Id == conversationId, ct);
        if (room == null || room.ArchivedAt != null || !await db.ActiveMembers(conversationId).AnyAsync(m => m.UserId == recipient, ct))
            return false;
        return room.DirectLeftId is not Guid left || room.DirectRightId is not Guid right || !await db.Blocked(left, right, ct);
    }
}
