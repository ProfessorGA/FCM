using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    [IdentityHttpFact]
    public async Task ChangesAdminPasswordsWithoutWeakeningElevation()
    {
        Assert.True(new Uri(TestSetting("URL")).IsLoopback, "Use a disposable loopback API for this fixture.");
        using var browser = Browser();
        using var anotherBrowser = Browser();
        using var unrelatedBrowser = Browser();
        using var anonymous = Browser();
        var password = IdentitySecrets.NewToken();
        var newPassword = IdentitySecrets.NewToken();
        var superPassword = IdentitySecrets.NewToken();
        var newSuperPassword = IdentitySecrets.NewToken();
        var totp = FcmTotp.NewSecret();

        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(TestSetting("DB")).Options);
        var administrator = await SeedPasswordChangeAccount(db, "admin", password);
        var unrelated = await SeedPasswordChangeAccount(db, "admin", password);
        var super = await SeedPasswordChangeAccount(db, "super", superPassword, totp);
        var unrelatedSuper = await SeedPasswordChangeAccount(db, "super", IdentitySecrets.NewToken(), FcmTotp.NewSecret());

        await Request(anonymous, "/admin/password", HttpMethod.Post,
            new { currentPassword = password, newPassword }, HttpStatusCode.Unauthorized);
        var active = await Login(browser, administrator.Username, password, "/admin/login");
        var other = await Login(anotherBrowser, administrator.Username, password, "/admin/login");
        var separate = await Login(unrelatedBrowser, unrelated.Username, password, "/admin/login");
        var otherAdminSession = other.GetProperty("sessionId").GetGuid();
        var unrelatedSession = separate.GetProperty("sessionId").GetGuid();
        var normalChild = await SeedElevatedSession(db, super.Id, otherAdminSession, administrator.Id);

        await AssertPasswordChangeProblem(browser, IdentitySecrets.NewToken(), newPassword,
            "The current password is incorrect. Try again.");
        await AssertPasswordChangeProblem(browser, password, password,
            "Choose a new password that differs from your current password.");
        await Request(browser, "/admin/password", HttpMethod.Post,
            new { currentPassword = password, newPassword = "too-short" }, HttpStatusCode.BadRequest);
        await ChangePasswordAndCheckCookies(browser, password, newPassword);
        await Request(browser, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await Request(anotherBrowser, "/auth/session", expected: HttpStatusCode.Unauthorized);
        Assert.True(await WasRevoked(db, normalChild));
        Assert.Equal(unrelatedSession, (await Request(unrelatedBrowser, "/auth/session")).GetProperty("sessionId").GetGuid());
        await Login(browser, administrator.Username, password, "/admin/login", HttpStatusCode.Unauthorized);

        var parent = await Login(browser, administrator.Username, newPassword, "/admin/login");
        var sameAdminOtherSession = await Login(anotherBrowser, administrator.Username, newPassword, "/admin/login");
        Assert.Equal(GetPermissions(active), GetPermissions(parent));
        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var usedCode = CurrentTotp(totp, step);
        var elevated = await Request(browser, "/admin/elevate", HttpMethod.Post,
            new { username = super.Username, password = superPassword, code = usedCode });
        var beforeRotation = await db.Credentials.AsNoTracking().SingleAsync(c => c.AccountId == super.Id);
        var otherSuperSession = await SeedElevatedSession(db, super.Id, unrelatedSession, unrelated.Id);
        var anotherChildOfCurrentBase = await SeedElevatedSession(db, unrelatedSuper.Id,
            parent.GetProperty("sessionId").GetGuid(), administrator.Id);
        var unrelatedChild = await SeedElevatedSession(db, unrelatedSuper.Id, unrelatedSession, unrelated.Id);

        await AssertPasswordChangeProblem(browser, newPassword, newSuperPassword,
            "The current password is incorrect. Try again.");
        await ChangePasswordAndCheckCookies(browser, superPassword, newSuperPassword);
        await Request(browser, "/auth/session", expected: HttpStatusCode.Unauthorized);
        Assert.True(await WasRevoked(db, elevated.GetProperty("sessionId").GetGuid()));
        Assert.True(await WasRevoked(db, parent.GetProperty("sessionId").GetGuid()));
        Assert.True(await WasRevoked(db, otherSuperSession));
        Assert.True(await WasRevoked(db, anotherChildOfCurrentBase));
        Assert.False(await WasRevoked(db, unrelatedChild));
        Assert.Equal(unrelatedSession, (await Request(unrelatedBrowser, "/auth/session")).GetProperty("sessionId").GetGuid());
        Assert.Equal(sameAdminOtherSession.GetProperty("sessionId").GetGuid(),
            (await Request(anotherBrowser, "/auth/session")).GetProperty("sessionId").GetGuid());

        var afterRotation = await db.Credentials.AsNoTracking().SingleAsync(c => c.AccountId == super.Id);
        Assert.Equal(beforeRotation.TotpCiphertext, afterRotation.TotpCiphertext);
        Assert.Equal(step, beforeRotation.LastTotpStep);
        Assert.Equal(beforeRotation.LastTotpStep, afterRotation.LastTotpStep);
        Assert.Equal(0, afterRotation.FailedAttempts);
        Assert.Null(afterRotation.LockedUntil);
        var nextStep = Math.Max(step + 1, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        await Request(unrelatedBrowser, "/admin/elevate", HttpMethod.Post,
            new { username = super.Username, password = superPassword, code = CurrentTotp(totp, nextStep) },
            HttpStatusCode.Unauthorized);
        var elevatedAgain = await Request(unrelatedBrowser, "/admin/elevate", HttpMethod.Post,
            new { username = super.Username, password = newSuperPassword, code = CurrentTotp(totp, nextStep) });
        Assert.Equal("super", elevatedAgain.GetProperty("mode").GetString());
        Assert.Equal(GetPermissions(elevated).Order(), GetPermissions(elevatedAgain).Order());

        var changes = await db.SecurityEvents.AsNoTracking().Where(e => e.Kind == "admin.password-changed" &&
                (e.AccountId == administrator.Id || e.AccountId == super.Id))
            .Select(e => new { e.AccountId, e.ActorId, e.SessionId }).ToArrayAsync();
        Assert.Equal(2, changes.Length);
        Assert.All(changes, change => Assert.Equal(change.AccountId, change.ActorId));
        Assert.Contains(changes, change => change.SessionId == active.GetProperty("sessionId").GetGuid());
        Assert.Contains(changes, change => change.SessionId == elevated.GetProperty("sessionId").GetGuid());
    }

    private static async Task<IdentityAccount> SeedPasswordChangeAccount(IdentityDbContext db, string mode, string password,
        string? totp = null)
    {
        var account = new IdentityAccount
        {
            Mode = mode, Status = "approved", Username = $"{mode}{Guid.NewGuid():N}"[..22],
            CreatedAt = DateTimeOffset.UtcNow, Discoverable = false
        };
        account.OwnerId = account.Id;
        account.DisplayName = account.Username;
        account.NormalizedUsername = account.Username.ToUpperInvariant();
        string? ciphertext = null;
        if (totp is not null)
        {
            var host = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                DisableDefaults = true, EnvironmentName = Environments.Production
            });
            host.Configuration["Identity:DataKey"] = Environment.GetEnvironmentVariable("Identity__DataKey")
                ?? throw new InvalidOperationException("Set Identity__DataKey to the disposable identity fixture's key.");
            ciphertext = new IdentitySecrets(host.Configuration, host.Environment).Protect(totp, $"totp/{account.Id}");
        }

        db.Accounts.Add(account);
        db.Credentials.Add(new IdentityCredential
        {
            AccountId = account.Id, PasswordHash = await new FcmPasswords().HashAsync(password, CancellationToken.None),
            TotpCiphertext = ciphertext
        });
        db.RoleGrants.Add(new IdentityRoleGrant
        {
            AccountId = account.Id, RoleName = mode == "super" ? "super-admin" : "normal-admin"
        });
        await db.SaveChangesAsync();
        return account;
    }

    private static async Task<Guid> SeedElevatedSession(IdentityDbContext db, Guid accountId, Guid parentId, Guid requestedBy)
    {
        var now = DateTimeOffset.UtcNow;
        var session = new IdentitySession
        {
            AccountId = accountId, ParentId = parentId, TokenHash = IdentitySecrets.HashToken(IdentitySecrets.NewToken()),
            CreatedAt = now, LastSeenAt = now, ExpiresAt = now.AddMinutes(5)
        };
        db.Sessions.Add(session);
        db.Elevations.Add(new AdminElevation { SessionId = session.Id, RequestedBy = requestedBy, CreatedAt = now });
        await db.SaveChangesAsync();
        return session.Id;
    }

    private static Task<bool> WasRevoked(IdentityDbContext db, Guid sessionId) =>
        db.Sessions.AnyAsync(s => s.Id == sessionId && s.RevokedAt != null);

    private static async Task ChangePasswordAndCheckCookies(HttpClient browser, string currentPassword, string newPassword)
    {
        using var response = await browser.PostAsJsonAsync("admin/password", new { currentPassword, newPassword });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookies = response.Headers.GetValues("Set-Cookie");
        Assert.Contains(cookies, cookie => cookie.StartsWith("fcm.session=;", StringComparison.Ordinal));
        Assert.Contains(cookies, cookie => cookie.StartsWith("fcm.elevation=;", StringComparison.Ordinal));
    }

    private static async Task AssertPasswordChangeProblem(HttpClient browser, string currentPassword, string newPassword,
        string expectedTitle)
    {
        using var response = await browser.PostAsJsonAsync("admin/password", new { currentPassword, newPassword });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedTitle, problem.GetProperty("title").GetString());
    }
}
