using System.Net;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    private static async Task VerifyPrivacyRightsAsync(HttpClient admin, HttpClient remaining)
    {
        using var requester = Browser();
        var username = "erase" + Guid.NewGuid().ToString("N")[..12];
        var email = $"{username}@example.test";
        var password = Infrastructure.Identity.IdentitySecrets.NewToken();
        await Request(requester, "/auth/register", HttpMethod.Post,
            new { fullName = "Erasure fixture", username, email, password, consentAccepted = true },
            HttpStatusCode.Accepted);
        var token = await PickupToken("verify", email);
        await Request(requester, "/auth/verify", HttpMethod.Post, new { token }, HttpStatusCode.NoContent);
        var signedIn = await Login(requester, username, password);
        var owner = signedIn.GetProperty("id").GetGuid();
        await SeedPrivacyPasskeysAsync(requester, password);

        await Request(remaining, "/friends/requests", HttpMethod.Post, new { username }, HttpStatusCode.Created);
        var requests = await Request(requester, "/friends");
        var inbound = Assert.Single(requests.GetProperty("received").EnumerateArray()).GetProperty("id").GetGuid();
        await Request(requester, $"/friends/requests/{inbound}", HttpMethod.Patch, new { action = "accept" }, HttpStatusCode.NoContent);
        var room = await Request(remaining, "/conversations/direct", HttpMethod.Post,
            new { userId = owner }, HttpStatusCode.Created);
        var conversation = room.GetProperty("id").GetGuid();
        var route = $"/conversations/{conversation}/messages";
        var own = await Request(requester, route, HttpMethod.Post,
            new { body = "Only the requester authored this fixture.", clientOperationId = Guid.NewGuid() }, HttpStatusCode.Created);
        var ownMessage = own.GetProperty("id").GetGuid();
        var kept = await Request(remaining, route, HttpMethod.Post,
            new { body = "Conversation partner message stays.", clientOperationId = Guid.NewGuid() }, HttpStatusCode.Created);
        var keptMessage = kept.GetProperty("id").GetGuid();

        await Request(admin, "/super-admin/settings", HttpMethod.Put,
            new { defaultGroupRetentionHours = 24, guestAnalyticsEnabled = false, reason = "Verify the default policy without real analytics." });
        using (var guest = Browser())
        {
            var consent = await Request(guest, "/analytics/guest-consent");
            Assert.False(consent.GetProperty("enabled").GetBoolean());
            await Request(guest, "/analytics/guest-consent", HttpMethod.Post, new { accepted = true }, HttpStatusCode.Conflict);
        }
        var createdGroup = await Request(remaining, "/groups", HttpMethod.Post,
            new { title = "Operations fixture group", memberIds = new[] { owner }, useSystemDefault = true }, HttpStatusCode.Created);
        var groupId = createdGroup.GetProperty("id").GetGuid();
        var groupDecision = $"/super-admin/groups/{groupId}/decision";
        var groupHistory = $"/conversations/{groupId}/messages";
        var listing = await Request(admin, "/super-admin/groups");
        Assert.Contains(listing.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == groupId && item.GetProperty("retentionHours").GetInt32() == 24);
        var invite = Assert.Single((await Request(requester, "/groups/invitations")).EnumerateArray()).GetProperty("id").GetGuid();
        await Request(requester, $"/groups/invitations/{invite}", HttpMethod.Post, new { accept = true }, HttpStatusCode.NoContent);
        const string opsReason = "Exercise authorized group operations in a fixture.";
        await Request(admin, $"/super-admin/groups/{groupId}/members/{owner}", HttpMethod.Patch,
            new { action = "owner", reason = opsReason }, HttpStatusCode.NoContent);
        await Request(admin, groupDecision, HttpMethod.Post, new { action = "archive", reason = opsReason }, HttpStatusCode.NoContent);
        await Request(requester, groupHistory, HttpMethod.Post,
            new { body = "Archived groups reject new messages.", clientOperationId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Request(admin, groupDecision, HttpMethod.Post, new { action = "restore", reason = opsReason }, HttpStatusCode.NoContent);
        await Request(admin, groupDecision, HttpMethod.Post,
            new { action = "retention", retentionHours = 72, reason = opsReason }, HttpStatusCode.NoContent);
        await Request(remaining, groupHistory, HttpMethod.Post,
            new { body = "Group members can write after restore.", clientOperationId = Guid.NewGuid() }, HttpStatusCode.Created);
        var platformAudit = await Request(admin, "/super-admin/settings/audit");
        Assert.True(platformAudit.GetProperty("integrity").GetBoolean());
        Assert.Contains(platformAudit.GetProperty("items").EnumerateArray(), item => item.GetProperty("action").GetString() == "group.archive");

        await Request(requester, "/privacy", HttpMethod.Put, new { analyticsAccepted = true });
        await Request(requester, "/analytics/activity", HttpMethod.Post, new { page = "dashboard", durationSeconds = 10 }, HttpStatusCode.NoContent);
        var analytics = await Request(admin, "/admin/analytics");
        Assert.True(analytics.GetProperty("verified").GetInt32() > 0);
        Assert.True(analytics.TryGetProperty("registeredDevices", out _));
        var health = await Request(admin, "/admin/health");
        Assert.True(health.GetProperty("databaseBytes").GetInt64() > 0);
        Assert.Contains(health.GetProperty("api").EnumerateArray(), metric => metric.GetProperty("area").GetString() == "conversations");
        await Request(requester, "/notifications/push/categories", HttpMethod.Put,
            new { friends = true, groups = false, messages = true }, HttpStatusCode.NoContent);
        var push = await Request(requester, "/notifications/push");
        Assert.True(push.GetProperty("categories").GetProperty("messages").GetBoolean());
        Assert.False(push.GetProperty("categories").GetProperty("groups").GetBoolean());

        var export = await Request(requester, "/privacy/export");
        Assert.Equal(email, Assert.Single(export.GetProperty("profile").EnumerateArray()).GetProperty("email").GetString());
        var exportMessage = Assert.Single(export.GetProperty("messages").EnumerateArray());
        Assert.Equal(ownMessage, exportMessage.GetProperty("id").GetGuid());
        Assert.DoesNotContain("Conversation partner message stays.", export.GetRawText());
        Assert.DoesNotContain("TokenHash", export.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var created = await Request(requester, "/privacy/erasure-requests", HttpMethod.Post,
            new { confirmation = "ERASE" }, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var decision = $"/super-admin/privacy/erasure-requests/{id}/decision";
        var reviewReason = "Synthetic fixture with no real personal information.";
        await Request(admin, decision, HttpMethod.Post, new { action = "hold", reason = reviewReason }, HttpStatusCode.NoContent);
        await Request(admin, decision, HttpMethod.Post, new { action = "fulfill", reason = reviewReason }, HttpStatusCode.Conflict);
        await Request(requester, $"/privacy/erasure-requests/{id}", HttpMethod.Delete, expected: HttpStatusCode.Conflict);
        await Request(admin, decision, HttpMethod.Post, new { action = "release", reason = reviewReason }, HttpStatusCode.NoContent);
        await Request(admin, decision, HttpMethod.Post, new { action = "fulfill", reason = reviewReason }, HttpStatusCode.NoContent);
        await AssertPrivacyPasskeysRemovedAsync(owner);

        await Request(requester, "/auth/session", expected: HttpStatusCode.Unauthorized);
        await Login(requester, username, password, expected: HttpStatusCode.Unauthorized);
        await Request(admin, $"/admin/users/{owner}", HttpMethod.Patch,
            new { status = "approved" }, HttpStatusCode.NotFound);
        var history = await Request(remaining, route);
        var items = history.GetProperty("items").EnumerateArray().ToDictionary(m => m.GetProperty("id").GetGuid());
        Assert.Equal("", items[ownMessage].GetProperty("body").GetString());
        Assert.Equal("Former member", items[ownMessage].GetProperty("senderName").GetString());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, items[ownMessage].GetProperty("deletedAt").ValueKind);
        Assert.Equal("Conversation partner message stays.", items[keptMessage].GetProperty("body").GetString());

        var groupMembers = await Request(admin, $"/super-admin/groups/{groupId}/members");
        Assert.Equal("owner", Assert.Single(groupMembers.EnumerateArray()).GetProperty("role").GetString());
        await Request(admin, "/super-admin/settings", HttpMethod.Put,
            new { defaultGroupRetentionHours = (int?)null, guestAnalyticsEnabled = true, reason = "Restore the fixture system's default policy." });

        var audit = await Request(admin, $"/super-admin/privacy/erasure-requests/{id}/audit");
        Assert.True(audit.GetProperty("integrity").GetBoolean());
        Assert.Equal(new[] { "fulfill", "release", "hold", "requested" },
            audit.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("action").GetString()).ToArray());
    }
}
