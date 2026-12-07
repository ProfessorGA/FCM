using System.Net;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    [IdentityHttpFact(v2: true)]
    public async Task VerifiedApprovalChangesTheSameSessionAndRejectsPendingMainAndDemoAccess()
    {
        using var member = Browser();
        using var demo = Browser();
        using var admin = Browser();
        var username = "review" + Guid.NewGuid().ToString("N")[..12];
        var email = username + "@example.test";
        var password = IdentitySecrets.NewToken();
        var registration = await Request(member, "/auth/register", HttpMethod.Post,
            new { fullName = "Approval integration fixture", username, email, phone = "+1 202 555 0104", password, consentAccepted = true },
            HttpStatusCode.Created);
        Assert.True(registration.GetProperty("verificationRequired").GetBoolean());
        Assert.Equal("pickup", registration.GetProperty("delivery").GetString());
        var login = await Login(member, username, password);
        var userId = login.GetProperty("id").GetGuid();
        Assert.Equal("limited", login.GetProperty("mode").GetString());
        Assert.False((await Request(member, "/auth/account-status")).GetProperty("emailVerified").GetBoolean());
        await Request(member, "/conversations", expected: HttpStatusCode.Forbidden);
        await Request(member, "/games", expected: HttpStatusCode.Forbidden);
        await Request(member, "/notifications", expected: HttpStatusCode.Forbidden);
        const string push = "/notifications/push";
        var limitedPush = (await Request(member, push)).GetProperty("categories");
        Assert.Equal(new[] { "account", "support" }, limitedPush.EnumerateObject().Select(property => property.Name).Order());
        await Request(member, push + "/categories", HttpMethod.Put,
            new { account = true, support = false, friends = false, wallet = true, gameInvites = true }, HttpStatusCode.NoContent);
        await Request(member, push + "/test", HttpMethod.Post, expected: HttpStatusCode.Forbidden);
        await Request(member, "/presence", expected: HttpStatusCode.Forbidden);
        await Request(member, "/sessions", expected: HttpStatusCode.Forbidden);
        await Request(member, "/auth/demo", HttpMethod.Post,
            new { username = username + "demo", password, displayName = "Fixture Demo" }, HttpStatusCode.Forbidden);

        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using (var db = new IdentityDbContext(options))
        {
            var legacyDemo = new IdentityAccount { OwnerId = userId, Mode = "demo", Status = "approved",
                Username = username + "demo", NormalizedUsername = (username + "demo").ToUpperInvariant(), DisplayName = "Fixture Demo" };
            db.Accounts.Add(legacyDemo);
            var credential = await db.Credentials.SingleAsync(c => c.AccountId == userId);
            db.Credentials.Add(new IdentityCredential { AccountId = legacyDemo.Id, PasswordHash = credential.PasswordHash });
            await db.SaveChangesAsync();
        }

        await Login(demo, username + "demo", password, expected: HttpStatusCode.Forbidden);
        await Login(admin, TestSetting("ADMIN_USERNAME"), TestSetting("ADMIN_PASSWORD"), "/admin/login");
        await Request(admin, $"/admin/users/{userId}", HttpMethod.Patch,
            new { status = "approved", reason = "Reviewed fixture application" }, HttpStatusCode.Conflict);

        var verification = await PickupToken("verify", email);
        await Request(member, "/auth/verify", HttpMethod.Post, new { token = verification }, HttpStatusCode.NoContent);
        Assert.True((await Request(member, "/auth/account-status")).GetProperty("emailVerified").GetBoolean());
        Assert.Equal("limited", (await Request(member, "/auth/session")).GetProperty("mode").GetString());
        await Request(member, "/games", expected: HttpStatusCode.Forbidden);
        await Request(admin, $"/admin/users/{userId}", HttpMethod.Patch, new { status = "approved" }, HttpStatusCode.BadRequest);
        var review = await Request(admin, $"/admin/users/{userId}/contact-review");
        await Request(admin, $"/admin/users/{userId}", HttpMethod.Patch,
            new { status = "approved", reason = "Reviewed fixture application", reviewVersion = review.GetProperty("reviewVersion").GetGuid() });
        var approved = await Request(member, "/auth/session");
        Assert.Equal("main", approved.GetProperty("mode").GetString());
        Assert.Equal(login.GetProperty("sessionId").GetGuid(), approved.GetProperty("sessionId").GetGuid());
        var approvedPush = (await Request(member, push)).GetProperty("categories");
        Assert.True(approvedPush.GetProperty("account").GetBoolean());
        Assert.False(approvedPush.GetProperty("support").GetBoolean());
        Assert.True(approvedPush.GetProperty("friends").GetBoolean());
        Assert.False(approvedPush.GetProperty("wallet").GetBoolean());
        Assert.False(approvedPush.GetProperty("gameInvites").GetBoolean());
        await Request(member, "/games");
        Assert.Empty((await Request(member, "/presence")).EnumerateArray());
        await Login(demo, username + "demo", password);
        await Request(demo, "/games");
        await Request(demo, "/conversations", expected: HttpStatusCode.Forbidden);
        await Request(demo, push, expected: HttpStatusCode.Forbidden);

        const string rejectionReason = "Fixture decision for appeal verification";
        await Request(admin, $"/admin/users/{userId}", HttpMethod.Patch, new { status = "rejected", reason = rejectionReason });
        await Request(member, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await Request(demo, "/auth/session", expected: HttpStatusCode.Unauthorized);
        Assert.Equal("limited", (await Login(member, username, password)).GetProperty("mode").GetString());
        var rejected = await Request(member, "/auth/account-status");
        Assert.Equal(rejectionReason, rejected.GetProperty("decision").GetProperty("reason").GetString());
        await Request(member, "/games", expected: HttpStatusCode.Forbidden);
        var socialOptions = new DbContextOptionsBuilder<SocialDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var social = new SocialDbContext(socialOptions);
        Assert.Equal(2, await social.PushQueue.CountAsync(job => job.UserId == userId && job.Category == "account"));
    }

    [IdentityHttpFact(v2: true)]
    public async Task BrowserPushReceiptsOnlyConfirmTheMatchingDelivery()
    {
        using var guest = Browser();
        using var admin = Browser();
        var actor = await Login(admin, TestSetting("ADMIN_USERNAME"), TestSetting("ADMIN_PASSWORD"), "/admin/login");
        var accountId = actor.GetProperty("id").GetGuid();
        var receipt = IdentitySecrets.NewToken();
        var acceptedAt = DateTimeOffset.UtcNow;
        var job = new PushJob { UserId = accountId, Category = "test", CreatedAt = acceptedAt, NextAttemptAt = acceptedAt,
            SentAt = acceptedAt, ProviderAcceptedAt = acceptedAt, ConfirmationHash = IdentitySecrets.HashToken(receipt) };
        var options = new DbContextOptionsBuilder<SocialDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using (var db = new SocialDbContext(options))
        {
            db.PushQueue.Add(job);
            await db.SaveChangesAsync();
        }
        const string confirm = "/notifications/push/confirm";
        await Request(guest, confirm, HttpMethod.Post, new { job.Id, receipt = IdentitySecrets.NewToken() }, HttpStatusCode.NotFound);
        var reports = await Request(admin, "/admin/notifications/delivery");
        Assert.Contains(reports.GetProperty("counts").EnumerateArray(),
            row => row.GetProperty("state").GetString() == "provider-accepted");
        await Request(guest, confirm, HttpMethod.Post, new { job.Id, receipt }, HttpStatusCode.NoContent);
        await Request(guest, confirm, HttpMethod.Post, new { job.Id, receipt }, HttpStatusCode.NotFound);
        reports = await Request(admin, "/admin/notifications/delivery");
        Assert.Contains(reports.GetProperty("counts").EnumerateArray(),
            row => row.GetProperty("state").GetString() == "client-confirmed");
    }

    [IdentityHttpFact(v2: true)]
    public async Task RotatesTrustedMobileTokensAndRequiresExplicitLocationConsent()
    {
        var cookies = new CookieContainer();
        using var member = Browser(cookies);
        using var replay = Browser();
        using var admin = Browser();
        var username = "mobile" + Guid.NewGuid().ToString("N")[..12];
        var email = username + "@example.test";
        var password = IdentitySecrets.NewToken();
        await Request(member, "/auth/register", HttpMethod.Post,
            new { fullName = "Trusted mobile fixture", username, email, phone = "+1 202 555 0105", password, consentAccepted = true }, HttpStatusCode.Created);
        var login = await Login(member, username, password);
        var id = login.GetProperty("id").GetGuid();
        var verification = await PickupToken("verify", email);
        await Request(member, "/auth/verify", HttpMethod.Post, new { token = verification }, HttpStatusCode.NoContent);
        await Login(admin, TestSetting("ADMIN_USERNAME"), TestSetting("ADMIN_PASSWORD"), "/admin/login");
        var review = await Request(admin, $"/admin/users/{id}/contact-review");
        await Request(admin, $"/admin/users/{id}", HttpMethod.Patch, new { status = "approved", reason = "Fixture approval",
            reviewVersion = review.GetProperty("reviewVersion").GetGuid() });
        await Request(member, "/auth/trusted-mobile/enroll", HttpMethod.Post, expected: HttpStatusCode.Forbidden);
        await Request(member, "/devices/enroll", HttpMethod.Post, new { label = "Isolated fixture device" });

        const string location = "/users/me/sign-in-location";
        var initial = await Request(member, location);
        Assert.True(initial.GetProperty("enabled").GetBoolean());
        Assert.False(initial.GetProperty("consented").GetBoolean());
        var position = new { latitude = 12.34, longitude = 56.78, accuracy = 25.0 };
        await Request(member, location, HttpMethod.Post, position, HttpStatusCode.Conflict);
        await Request(member, location, HttpMethod.Put, new { enabled = true, consent = false }, HttpStatusCode.BadRequest);
        await Request(member, location, HttpMethod.Put, new { enabled = true, consent = true }, HttpStatusCode.NoContent);
        using var withoutLocation = Browser();
        await Request(withoutLocation, "/auth/login", HttpMethod.Post,
            new { username, password, durationMinutes = 15, shareLocation = false });
        var skipped = await Request(withoutLocation, location);
        Assert.True(skipped.GetProperty("consented").GetBoolean());
        Assert.False(skipped.GetProperty("canRecord").GetBoolean());
        await Request(withoutLocation, location, HttpMethod.Post, position, HttpStatusCode.Conflict);
        await Request(member, location, HttpMethod.Post, position, HttpStatusCode.NoContent);
        await Request(member, location, HttpMethod.Post, position, HttpStatusCode.Conflict);
        await Request(member, location, HttpMethod.Put, new { enabled = false, consent = false }, HttpStatusCode.NoContent);

        await Request(member, "/auth/trusted-mobile/enroll", HttpMethod.Post);
        var oldTokens = cookies.GetCookies(member.BaseAddress!).Cast<Cookie>()
            .Where(cookie => cookie.Name is "fcm.mobile" or "fcm.device").ToArray();
        Assert.Equal(2, oldTokens.Length);
        replay.DefaultRequestHeaders.TryAddWithoutValidation("Cookie",
            string.Join("; ", oldTokens.Select(cookie => $"{cookie.Name}={cookie.Value}")));
        var refreshed = await Request(member, "/auth/trusted-mobile/refresh", HttpMethod.Post);
        Assert.NotEqual(login.GetProperty("sessionId").GetGuid(), refreshed.GetProperty("sessionId").GetGuid());
        await Request(member, location, HttpMethod.Post, position, HttpStatusCode.Conflict);
        await Request(replay, "/auth/trusted-mobile/refresh", HttpMethod.Post, expected: HttpStatusCode.Unauthorized);
        await Request(member, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await Request(member, "/auth/trusted-mobile/refresh", HttpMethod.Post, expected: HttpStatusCode.Unauthorized);
    }
}
