using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    private const string Origin = "http://localhost:4200";

    [IdentityHttpFact]
    public async Task ReviewsARegisteredAccountAndIsolatesDemoAndAdministrativeSessions()
    {
        using var main = Browser();
        using var second = Browser();
        using var demo = Browser();
        using var admin = Browser();
        using var newAdmin = Browser();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var username = "main" + suffix;
        var demoUsername = "demo" + suffix;
        var email = $"{username}@example.test";
        var password = IdentitySecrets.NewToken();
        var replacement = IdentitySecrets.NewToken();
        var contact = new { email = $"manual-{email}", phone = "+1 202 555 0109" };

        await Request(main, "/auth/register", HttpMethod.Post,
            new { fullName = "Integration account", username, password, consentAccepted = true }, HttpStatusCode.BadRequest);
        var registration = new
        {
            fullName = "Integration account", username, password, consentAccepted = true, contact.email, contact.phone
        };
        var registered = await Request(main, "/auth/register", HttpMethod.Post, registration, HttpStatusCode.Created);
        Assert.Equal("pending", registered.GetProperty("status").GetString());
        await Request(main, "/auth/register", HttpMethod.Post, registration, HttpStatusCode.Conflict);

        var account = await Login(main, username, password);
        var accountId = account.GetProperty("id").GetGuid();
        Assert.Equal("main", account.GetProperty("mode").GetString());
        Assert.Equal("pending", account.GetProperty("status").GetString());
        var profile = await Request(main, "/users/me");
        Assert.Equal(contact.email, profile.GetProperty("contactEmail").GetString());
        Assert.Equal(contact.phone, profile.GetProperty("contactPhone").GetString());
        Assert.Null(profile.GetProperty("email").GetString());
        await Request(main, "/admin/password", HttpMethod.Post,
            new { currentPassword = password, newPassword = replacement }, HttpStatusCode.Forbidden);
        var extended = await Request(main, "/auth/extend", HttpMethod.Post, new { durationMinutes = 15 });
        Assert.True(extended.GetProperty("expiresAt").GetDateTimeOffset() > account.GetProperty("expiresAt").GetDateTimeOffset());

        await Request(main, "/auth/demo", HttpMethod.Post, new { username = demoUsername, password, displayName = "Integration Demo" });
        var gameGuest = await Login(demo, demoUsername, password);
        Assert.Equal("demo", gameGuest.GetProperty("mode").GetString());
        Assert.Equal(gameGuest.GetProperty("id").GetGuid(), gameGuest.GetProperty("ownerId").GetGuid());
        Assert.NotEqual(accountId, gameGuest.GetProperty("id").GetGuid());
        await Request(demo, "/users/me", expected: HttpStatusCode.Forbidden);
        await Request(demo, "/auth/passkeys", expected: HttpStatusCode.Forbidden);
        await Request(demo, "/admin/password", HttpMethod.Post,
            new { currentPassword = password, newPassword = replacement }, HttpStatusCode.Forbidden);
        await Request(demo, "/conversations", expected: HttpStatusCode.Forbidden);
        await Request(demo, "/notifications", expected: HttpStatusCode.Forbidden);

        await Request(main, "/privacy", HttpMethod.Put, new { analyticsAccepted = true });
        var demoPrivacy = await Request(demo, "/privacy");
        Assert.False(demoPrivacy.GetProperty("analyticsAccepted").GetBoolean());

        var trusted = await Request(main, "/devices/enroll", HttpMethod.Post, new { label = "Known browser" });
        await Request(main, "/users/me", HttpMethod.Patch, new
        {
            fullName = "Integration account", displayName = "Integration account", discoverable = false, requireTrustedHistory = true
        });
        await Login(second, username, password);
        await Request(second, "/conversations", expected: HttpStatusCode.Forbidden);
        await Request(second, "/privacy/export", expected: HttpStatusCode.Forbidden);
        await Request(second, "/devices/enroll", HttpMethod.Post,
            new { label = "New browser" }, HttpStatusCode.Forbidden);
        var transfer = await Request(main, "/devices/transfer", HttpMethod.Post, new { durationMinutes = 10 });
        var transferToken = transfer.GetProperty("token").GetString();
        await Request(second, "/devices/recover", HttpMethod.Post, new { token = transferToken });
        await Request(second, "/devices/recover", HttpMethod.Post, new { token = transferToken }, HttpStatusCode.BadRequest);
        await Request(second, "/conversations");
        var group = await Request(second, "/groups", HttpMethod.Post,
            new { title = $"Private test {suffix}" }, HttpStatusCode.Created);
        var conversationId = group.GetProperty("id").GetGuid();
        const string privateText = "Private chat test fixture";
        await Request(second, $"/conversations/{conversationId}/messages", HttpMethod.Post,
            new { body = privateText, clientOperationId = Guid.NewGuid() }, HttpStatusCode.Created);
        await Request(main, $"/devices/{trusted.GetProperty("id").GetGuid()}", HttpMethod.Delete, expected: HttpStatusCode.NoContent);
        await Request(main, "/auth/session", expected: HttpStatusCode.Unauthorized);

        var basic = await Login(admin, TestSetting("ADMIN_USERNAME"), TestSetting("ADMIN_PASSWORD"), "/admin/login");
        Assert.Equal("admin", basic.GetProperty("mode").GetString());
        Assert.DoesNotContain("chat.review", GetPermissions(basic));
        Assert.DoesNotContain("users.suspend", GetPermissions(basic));
        Assert.DoesNotContain("sessions.revoke", GetPermissions(basic));
        await Request(admin, "/super-admin/admins", expected: HttpStatusCode.Forbidden);
        var reason = new { reason = "Audit integration review" };
        await Request(admin, $"/super-admin/conversations/{conversationId}/review", HttpMethod.Post, reason, HttpStatusCode.Forbidden);
        var found = await Request(admin, $"/admin/users?q={username.ToUpperInvariant()}");
        var foundRow = Assert.Single(found.GetProperty("items").EnumerateArray());
        Assert.Equal(accountId, foundRow.GetProperty("id").GetGuid());
        var nextPage = await Request(admin, $"/admin/users?q={username}&after={accountId}");
        Assert.Empty(nextPage.GetProperty("items").EnumerateArray());
        await Request(admin, $"/admin/users/{accountId}", HttpMethod.Patch, new { status = "suspended" }, HttpStatusCode.Forbidden);
        await Request(admin, $"/admin/users/{accountId}/revoke-sessions", HttpMethod.Post, new { }, HttpStatusCode.Forbidden);
        await Request(second, $"/admin/users/{accountId}/contact-review", expected: HttpStatusCode.Forbidden);
        var reviewRoute = $"/admin/users/{accountId}/contact-review";
        var contactReview = await Request(admin, reviewRoute);
        Assert.Equal(contact.email, contactReview.GetProperty("email").GetString());
        Assert.Equal(contact.phone, contactReview.GetProperty("phone").GetString());
        var firstReviewVersion = contactReview.GetProperty("reviewVersion").GetGuid();
        var replacementContact = new { contact.email, phone = "+1 202 555 0110" };
        await Request(second, "/users/me/contact-review", HttpMethod.Put, replacementContact);
        await Request(admin, $"/admin/users/{accountId}", HttpMethod.Patch,
            new { status = "approved", reviewVersion = firstReviewVersion }, HttpStatusCode.Conflict);
        contactReview = await Request(admin, reviewRoute);
        await Request(admin, $"/admin/users/{accountId}", HttpMethod.Patch,
            new { status = "approved", reason = "Reviewed in test", reviewVersion = contactReview.GetProperty("reviewVersion").GetGuid() });
        var approved = await Request(second, "/auth/session");
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        var elevated = await Request(admin, "/admin/elevate", HttpMethod.Post, new
        {
            username = TestSetting("SUPER_USERNAME"), password = TestSetting("SUPER_PASSWORD"),
            code = CurrentTotp(TestSetting("SUPER_TOTP"))
        });
        Assert.Equal("super", elevated.GetProperty("mode").GetString());
        Assert.Contains("chat.review", GetPermissions(elevated));
        Assert.Contains("admin.manage", GetPermissions(elevated));
        var review = await Request(admin, $"/super-admin/conversations/{conversationId}/review", HttpMethod.Post, reason);
        Assert.Contains(review.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("body").GetString() == privateText);
        await Request(admin, $"/super-admin/conversations/{conversationId}/review", HttpMethod.Post, reason);
        var audit = await Request(admin, "/super-admin/audit");
        Assert.True(audit.GetProperty("integrity").GetBoolean());
        var reviewRows = audit.GetProperty("items").EnumerateArray().Where(row =>
            row.GetProperty("conversationId").GetGuid() == conversationId).ToArray();
        Assert.Equal(2, reviewRows.Length);
        Assert.Equal(reviewRows[1].GetProperty("hash").GetString(), reviewRows[0].GetProperty("previousHash").GetString());
        Assert.All(reviewRows, row => Assert.Equal(reason.reason, row.GetProperty("reason").GetString()));

        var adminUsername = $"operator{suffix}";
        var adminPassword = IdentitySecrets.NewToken();
        var provisioned = await Request(admin, "/super-admin/admins", HttpMethod.Post,
            new { username = adminUsername, password = adminPassword, maySuspend = true, mayRevokeSessions = false });
        var operatorId = provisioned.GetProperty("id").GetGuid();
        Assert.False(provisioned.TryGetProperty("password", out _));
        var directory = await Request(admin, "/super-admin/admins");
        Assert.Contains(directory.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == operatorId);
        var operatorSession = await Login(newAdmin, adminUsername, adminPassword, "/admin/login");
        Assert.Contains("users.suspend", GetPermissions(operatorSession));
        Assert.DoesNotContain("chat.review", GetPermissions(operatorSession));
        await Request(newAdmin, "/super-admin/admins", expected: HttpStatusCode.Forbidden);
        var coins = $"/admin/users/{accountId}/coins";
        var grant = new { amount = 25, operationId = Guid.NewGuid(), reason = "Fixture coin grant" };
        await Request(newAdmin, coins, HttpMethod.Post, grant, HttpStatusCode.Forbidden);
        await Request(admin, $"/super-admin/admins/{operatorId}", HttpMethod.Patch,
            new { maySuspend = false, mayRevokeSessions = true, mayGrantCoins = true });
        await Request(newAdmin, "/auth/session", expected: HttpStatusCode.Unauthorized);
        operatorSession = await Login(newAdmin, adminUsername, adminPassword, "/admin/login");
        Assert.Contains("sessions.revoke", GetPermissions(operatorSession));
        Assert.Contains("wallet.grant", GetPermissions(operatorSession));
        Assert.DoesNotContain("users.suspend", GetPermissions(operatorSession));
        Assert.DoesNotContain("chat.review", GetPermissions(operatorSession));
        var balance = (await Request(second, "/wallet/balance")).GetProperty("balance").GetInt64();
        await Request(newAdmin, coins, HttpMethod.Post, new { grant.operationId, grant.reason, amount = -25 }, HttpStatusCode.BadRequest);
        var applied = await Request(newAdmin, coins, HttpMethod.Post, grant);
        var retry = await Request(newAdmin, coins, HttpMethod.Post, grant);
        Assert.Equal(applied.GetProperty("id").GetGuid(), retry.GetProperty("id").GetGuid());
        Assert.Equal(balance + grant.amount, (await Request(second, "/wallet/balance")).GetProperty("balance").GetInt64());
        await AssertAdminChangeAudited(operatorId, elevated.GetProperty("id").GetGuid());
        await VerifyPrivacyRightsAsync(admin, second);
        var suspendedAfter = DateTimeOffset.UtcNow.AddHours(24).AddSeconds(-1);
        var suspended = await Request(admin, $"/admin/users/{accountId}", HttpMethod.Patch, new { status = "suspended" });
        Assert.Equal("suspended", suspended.GetProperty("status").GetString());
        Assert.InRange(suspended.GetProperty("suspendedUntil").GetDateTimeOffset(),
            suspendedAfter, DateTimeOffset.UtcNow.AddHours(24).AddSeconds(1));
        await Request(second, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await ExpireSuspension(accountId);
        var afterSuspension = await Login(second, username, password);
        Assert.Equal("approved", afterSuspension.GetProperty("status").GetString());
        var restored = await Request(admin, "/super-admin/exit", HttpMethod.Post, new { });
        Assert.Equal(basic.GetProperty("id").GetGuid(), restored.GetProperty("id").GetGuid());
        Assert.DoesNotContain("chat.review", GetPermissions(restored));
        await Request(admin, "/auth/logout", HttpMethod.Post, new { }, HttpStatusCode.NoContent);
        await Request(admin, "/auth/session", expected: HttpStatusCode.Unauthorized);

        await SetLegacyEmailAsync(accountId, email);
        var resend = await Request(main, "/auth/resend-verification", HttpMethod.Post, new { email }, HttpStatusCode.Accepted);
        var unknown = await Request(main, "/auth/resend-verification", HttpMethod.Post,
            new { email = $"unknown-{email}" }, HttpStatusCode.Accepted);
        Assert.Equal("pickup", resend.GetProperty("delivery").GetString());
        Assert.Equal(resend.GetRawText(), unknown.GetRawText());
        var verify = await PickupToken("verify", email);
        await Request(main, "/auth/verify", HttpMethod.Post, new { token = verify }, HttpStatusCode.NoContent);
        await Request(main, "/auth/verify", HttpMethod.Post, new { token = verify }, HttpStatusCode.BadRequest);
        var forgot = await Request(main, "/auth/forgot", HttpMethod.Post, new { email }, HttpStatusCode.Accepted);
        Assert.Equal("pickup", forgot.GetProperty("delivery").GetString());
        var reset = await PickupToken("reset-password", email);
        await Request(main, "/auth/reset", HttpMethod.Post, new { token = reset, password = replacement }, HttpStatusCode.NoContent);
        await Request(main, "/auth/reset", HttpMethod.Post, new { token = reset, password = password }, HttpStatusCode.BadRequest);
        await Request(second, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await Request(second, "/auth/extend", HttpMethod.Post, new { durationMinutes = 15 }, HttpStatusCode.Unauthorized);
        await Login(main, username, password, expected: HttpStatusCode.Unauthorized);
        await Login(main, username, replacement);

        var setup = await Request(main, "/auth/mfa/setup", HttpMethod.Post, new { password = replacement });
        var secret = setup.GetProperty("secret").GetString()!;
        var configured = await Request(main, "/auth/mfa/confirm", HttpMethod.Post,
            new { password = replacement, code = CurrentTotp(secret) });
        Assert.True(configured.GetProperty("enabled").GetBoolean());
        var recovery = configured.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(8, recovery.Length);
        await VerifyPasskeysAsync(main, accountId, replacement, recovery);
        await Request(main, "/auth/logout", HttpMethod.Post, new { }, HttpStatusCode.NoContent);
        await Login(main, username, replacement, expected: (HttpStatusCode)428);
        await Request(main, "/auth/login", HttpMethod.Post, new
        {
            username, password = replacement, durationMinutes = 15, code = recovery[0]
        });
        await Request(second, "/auth/login", HttpMethod.Post, new
        {
            username, password = replacement, durationMinutes = 15, code = recovery[0]
        }, HttpStatusCode.Unauthorized);
        var disabled = await Request(main, "/auth/mfa/disable", HttpMethod.Post,
            new { password = replacement, code = recovery[1] });
        Assert.False(disabled.GetProperty("enabled").GetBoolean());

        await ExpireSession(accountId);
        await Request(main, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await Request(main, "/auth/extend", HttpMethod.Post, new { durationMinutes = 15 }, HttpStatusCode.Unauthorized);
    }

    private static async Task SetLegacyEmailAsync(Guid accountId, string email)
    {
        var settings = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var secrets = new IdentitySecrets(settings, new HostingEnvironment { EnvironmentName = "Development" });
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new IdentityDbContext(options);
        var account = await db.Accounts.SingleAsync(account => account.Id == accountId);
        Assert.Null(account.EmailVerifiedAt);
        Assert.Null(account.EmailLookup);
        Assert.Null(account.EmailCiphertext);
        account.EmailLookup = secrets.EmailLookup(email);
        account.EmailCiphertext = secrets.Protect(email, $"profile-email/{accountId}");
        account.Version = Guid.NewGuid();
        await db.SaveChangesAsync();
    }

    private static async Task ExpireSuspension(Guid accountId)
    {
        // Simulate elapsed time only in the isolated PostgreSQL fixture.
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new IdentityDbContext(options);
        var expiry = DateTimeOffset.UtcNow.AddSeconds(-1);
        var updated = await db.Accounts.Where(account => account.Id == accountId && account.Status == "suspended")
            .ExecuteUpdateAsync(update => update.SetProperty(account => account.SuspendedUntil, expiry));
        Assert.Equal(1, updated);
    }

    private static async Task ExpireSession(Guid accountId)
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new IdentityDbContext(options);
        var expiry = DateTimeOffset.UtcNow.AddSeconds(-1);
        var updated = await db.Sessions.Where(session => session.AccountId == accountId && session.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(session => session.ExpiresAt, expiry));
        Assert.Equal(1, updated);
    }

    private static async Task AssertAdminChangeAudited(Guid subject, Guid actor)
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new IdentityDbContext(options);
        var events = await db.SecurityEvents.Where(e => e.AccountId == subject && e.ActorId == actor)
            .Select(e => e.Kind).ToArrayAsync();
        Assert.Contains("admin.provisioned", events);
        Assert.Contains("admin.permissions-changed", events);
    }

    private static HttpClient Browser(CookieContainer? cookies = null)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies ?? new CookieContainer() })
        {
            BaseAddress = new Uri(TestSetting("URL").TrimEnd('/') + "/api/v1/"),
            Timeout = TimeSpan.FromSeconds(12)
        };
        client.DefaultRequestHeaders.Add("Origin", Origin);
        return client;
    }

    private static async Task<JsonElement> Request(HttpClient client, string path, HttpMethod? method = null,
        object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path.TrimStart('/'));
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        Assert.True(response.StatusCode == expected, $"{path}: expected {(int)expected}, received {(int)response.StatusCode}.");
        var data = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode || data.Length == 0)
            return default;
        using var document = JsonDocument.Parse(data);
        return document.RootElement.Clone();
    }

    private static Task<JsonElement> Login(HttpClient client, string username, string password,
        string path = "/auth/login", HttpStatusCode expected = HttpStatusCode.OK) =>
        Request(client, path, HttpMethod.Post, new { username, password, durationMinutes = 15 }, expected);

    private static async Task<string> PickupToken(string route, string email)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var directory = TestSetting("MAIL");
        while (!timeout.IsCancellationRequested)
        {
            foreach (var file in Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.eml") : [])
            {
                var content = await File.ReadAllTextAsync(file, timeout.Token);
                var match = EmailToken().Match(content);
                if (content.StartsWith($"To: {email}\r\n", StringComparison.Ordinal) &&
                    match.Success && match.Groups["route"].Value == route)
                    return match.Groups["token"].Value;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
        throw new InvalidOperationException("Expected email pickup message was unavailable.");
    }

    private static IEnumerable<string?> GetPermissions(JsonElement session) =>
        session.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString());

    private static string CurrentTotp(string secret, long? timeStep = null)
    {
        var key = FcmTotp.DecodeSecret(secret);
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, timeStep ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var digest = HMACSHA1.HashData(key, counter);
        var offset = digest[^1] & 15;
        var digits = (BinaryPrimitives.ReadInt32BigEndian(digest.AsSpan(offset, 4)) & int.MaxValue) % 1_000_000;
        return digits.ToString("D6", CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("/(?<route>verify|reset-password)\\?token=(?<token>[A-Za-z0-9_-]{43})")]
    private static partial Regex EmailToken();

    private static string TestSetting(string name) =>
        Environment.GetEnvironmentVariable($"FCM_TEST_IDENTITY_{name}") ?? throw new InvalidOperationException("Identity test is not configured.");
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class IdentityHttpFactAttribute : FactAttribute
{
    public IdentityHttpFactAttribute(bool v2 = false)
    {
        string[] required = ["URL", "MAIL", "DB", "ADMIN_USERNAME", "ADMIN_PASSWORD", "SUPER_USERNAME", "SUPER_PASSWORD", "SUPER_TOTP"];
        if (required.Any(name => string.IsNullOrEmpty(Environment.GetEnvironmentVariable($"FCM_TEST_IDENTITY_{name}"))))
            Skip = "Run against an isolated FCM test server with database, local pickup mail and both administrator fixtures configured.";
        else if (v2 != string.Equals(Environment.GetEnvironmentVariable("FCM_TEST_V2_APPROVAL"), "true", StringComparison.OrdinalIgnoreCase))
            Skip = v2 ? "Run with the V2 email and approval gate enabled." : "Run with the V1 compatibility gate setting.";
    }
}
