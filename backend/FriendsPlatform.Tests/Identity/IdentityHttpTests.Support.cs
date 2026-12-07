using System.Net;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    [IdentityHttpFact(v2: true)]
    public async Task LimitedAccountsCanOpenAndFollowAuditedSupportTicketsForFree()
    {
        using var requester = Browser();
        using var other = Browser();
        using var staff = Browser();
        var username = "support" + Guid.NewGuid().ToString("N")[..12];
        var otherUsername = "other" + Guid.NewGuid().ToString("N")[..12];
        var password = IdentitySecrets.NewToken();
        var email = username + "@example.test";
        await Register(requester, username, email, password);
        await Register(other, otherUsername, otherUsername + "@example.test", password);
        var login = await Login(requester, username, password);
        Assert.Equal("limited", login.GetProperty("mode").GetString());
        var ownerId = login.GetProperty("id").GetGuid();
        var otherId = (await Login(other, otherUsername, password)).GetProperty("id").GetGuid();

        const string ticketPath = "/support/tickets";
        const string subject = "Question about my application";
        const string body = "Please check the details on my application.";
        var operationId = Guid.NewGuid();
        var create = new { subject, body, category = "account", priority = "normal", clientOperationId = operationId };
        var created = await Request(requester, ticketPath, HttpMethod.Post, create, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var path = $"{ticketPath}/{id}";
        Assert.Equal(id, (await Request(requester, ticketPath, HttpMethod.Post, create)).GetProperty("id").GetGuid());
        await Request(requester, ticketPath, HttpMethod.Post,
            new { subject, body = "A different request", category = "account", priority = "normal", clientOperationId = operationId },
            HttpStatusCode.Conflict);
        await Request(other, path, expected: HttpStatusCode.NotFound);
        await Request(other, $"{path}/messages", HttpMethod.Post,
            new { body, clientOperationId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        Assert.Empty((await Request(other, ticketPath)).GetProperty("items").EnumerateArray());

        await Login(staff, TestSetting("ADMIN_USERNAME"), TestSetting("ADMIN_PASSWORD"), "/admin/login");
        var queue = await Request(staff, "/admin/tickets?status=open&category=account");
        var row = Assert.Single(queue.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row.GetProperty("subject").ValueKind);
        var staffPath = $"/super-admin/tickets/{id}";
        await Request(staff, $"{staffPath}/read", HttpMethod.Post, new { }, HttpStatusCode.Forbidden);
        await Request(staff, "/admin/elevate", HttpMethod.Post, new
        {
            username = TestSetting("SUPER_USERNAME"), password = TestSetting("SUPER_PASSWORD"),
            code = CurrentTotp(TestSetting("SUPER_TOTP"))
        });
        var thread = await Request(staff, $"{staffPath}/read", HttpMethod.Post, new { });
        Assert.Equal(ownerId, thread.GetProperty("ownerId").GetGuid());
        Assert.Equal(body, Assert.Single(thread.GetProperty("messages").EnumerateArray()).GetProperty("body").GetString());

        var reply = new { body = "We can help with your application.", clientOperationId = Guid.NewGuid() };
        var sent = await Request(staff, $"{staffPath}/messages", HttpMethod.Post, reply, HttpStatusCode.Created);
        Assert.Equal(sent.GetProperty("id").GetGuid(),
            (await Request(staff, $"{staffPath}/messages", HttpMethod.Post, reply)).GetProperty("id").GetGuid());
        var ownerThread = await Request(requester, path);
        Assert.Equal(2, ownerThread.GetProperty("messages").GetArrayLength());
        Assert.True(ownerThread.GetProperty("ticket").GetProperty("unread").GetBoolean());
        var version = ownerThread.GetProperty("ticket").GetProperty("version").GetGuid();
        await Request(requester, $"{path}/mark-read", HttpMethod.Post, new { version }, HttpStatusCode.NoContent);
        Assert.False((await Request(requester, path)).GetProperty("ticket").GetProperty("unread").GetBoolean());
        await Request(staff, $"{staffPath}/resolve", HttpMethod.Post,
            new { version, reason = "The applicant received the requested next steps." }, HttpStatusCode.NoContent);
        var resolved = (await Request(requester, path)).GetProperty("ticket");
        Assert.Equal("resolved", resolved.GetProperty("status").GetString());
        version = resolved.GetProperty("version").GetGuid();
        await Request(requester, $"{path}/feedback", HttpMethod.Post,
            new { version, rating = 5, comment = "Clear explanation." }, HttpStatusCode.NoContent);
        var feedback = await Request(requester, path);
        Assert.Equal(5, feedback.GetProperty("feedback").GetProperty("rating").GetInt32());
        version = feedback.GetProperty("ticket").GetProperty("version").GetGuid();
        var metrics = await Request(staff, "/admin/tickets/metrics");
        Assert.True(metrics.GetProperty("meanResponseMinutes").GetDouble() >= 0);
        Assert.True(metrics.GetProperty("meanRating").GetDouble() > 0);
        await Request(requester, $"{path}/reopen", HttpMethod.Post, new { version }, HttpStatusCode.NoContent);
        Assert.Equal("open", (await Request(requester, path)).GetProperty("ticket").GetProperty("status").GetString());

        var options = new DbContextOptionsBuilder<SocialDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new SocialDbContext(options);
        var audits = await db.PlatformAudit.Where(entry => entry.TargetId == id)
            .OrderBy(entry => entry.Sequence).Select(entry => entry.Action).ToArrayAsync();
        Assert.Equal(new[] { "support.thread-read", "support.replied", "support.resolved" }, audits);
        Assert.Equal(2, await db.Notifications.CountAsync(notification => notification.ReferenceId == id));
        Assert.NotEqual(body, System.Text.Encoding.UTF8.GetString(
            (await db.SupportMessages.SingleAsync(message => message.TicketId == id && !message.FromStaff)).Body));

        var token = await PickupToken("verify", email);
        await Request(requester, "/auth/verify", HttpMethod.Post, new { token }, HttpStatusCode.NoContent);
        var review = await Request(staff, $"/admin/users/{ownerId}/contact-review");
        await Request(staff, $"/admin/users/{ownerId}", HttpMethod.Patch,
            new { status = "approved", reason = "Verified fixture application.", reviewVersion = review.GetProperty("reviewVersion").GetGuid() });
        var export = await Request(requester, "/privacy/export");
        Assert.Equal(subject, Assert.Single(export.GetProperty("supportTickets").EnumerateArray()).GetProperty("subject").GetString());
        Assert.Equal(2, export.GetProperty("supportMessages").GetArrayLength());
        Assert.Contains((await Request(requester, "/notifications")).EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "account-approved");

        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation
        {
            CreatedBy = ownerId, Kind = "direct", DirectLeftId = ownerId, DirectRightId = otherId,
            CreatedAt = now, LastMessageAt = now
        };
        db.Conversations.Add(conversation);
        db.Members.AddRange(
            new ConversationMember { ConversationId = conversation.Id, UserId = ownerId, Role = "member", JoinedAt = now },
            new ConversationMember { ConversationId = conversation.Id, UserId = otherId, Role = "member", JoinedAt = now });
        await db.SaveChangesAsync();
        var records = $"/super-admin/users/{ownerId}/investigation";
        var chats = (await Request(staff, records + "?tab=direct")).GetProperty("items");
        Assert.Equal($"{username} & {otherUsername}", Assert.Single(chats.EnumerateArray()).GetProperty("title").GetString());

        await Request(staff, $"/admin/users/{ownerId}", HttpMethod.Patch,
            new { status = "rejected", reason = "Fixture appeal check." });
        Assert.Equal("limited", (await Login(requester, username, password)).GetProperty("mode").GetString());
        await Request(requester, path);
        await Request(requester, "/notifications", expected: HttpStatusCode.Forbidden);
        Assert.True(await db.Notifications.AnyAsync(item => item.UserId == ownerId && item.Kind == "account-rejected"));

        await Request(staff, $"/admin/users/{ownerId}", HttpMethod.Patch,
            new { status = "archived", reason = "Fixture archive checks." });
        await Request(requester, path, expected: HttpStatusCode.Unauthorized);
        await Login(requester, username, password, expected: HttpStatusCode.Forbidden);
        Assert.Empty((await Request(staff, $"/admin/users?q={username}&status=active")).GetProperty("items").EnumerateArray());
        var archived = (await Request(staff, $"/admin/users?q={username}&status=archived")).GetProperty("items");
        Assert.Equal("archived", Assert.Single(archived.EnumerateArray()).GetProperty("status").GetString());
        var auditEvents = (await Request(staff, records + "?tab=audit")).GetProperty("items");
        Assert.Contains(auditEvents.EnumerateArray(), item => item.GetProperty("kind").GetString() == "account.archived"
            && item.GetProperty("reason").GetString() == "Fixture archive checks.");

        await Request(staff, $"/admin/users/{ownerId}", HttpMethod.Patch,
            new { status = "restore", reason = "Restore the isolated fixture to review." });
        Assert.Equal("limited", (await Login(requester, username, password)).GetProperty("mode").GetString());
        await Request(requester, path);
        await Request(staff, $"/admin/users/{ownerId}/revoke-sessions", HttpMethod.Post, new { }, HttpStatusCode.BadRequest);
        await Request(staff, $"/admin/users/{ownerId}/revoke-sessions", HttpMethod.Post,
            new { reason = "Test recorded session revocation." }, HttpStatusCode.NoContent);
        await Request(requester, path, expected: HttpStatusCode.Unauthorized);
    }

    private static Task<System.Text.Json.JsonElement> Register(HttpClient browser, string username, string email, string password) =>
        Request(browser, "/auth/register", HttpMethod.Post,
            new { username, email, phone = "+1 202 555 0106", password, fullName = "Support fixture", consentAccepted = true }, HttpStatusCode.Created);
}
