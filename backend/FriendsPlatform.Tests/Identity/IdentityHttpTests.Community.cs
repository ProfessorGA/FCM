using System.Net;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    [IdentityHttpFact(v2: true)]
    public async Task FriendsCanReadExploreAndRsvpButBlockedAndUninvitedAccountsCannot()
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new IdentityDbContext(options);
        using var author = Browser();
        using var friend = Browser();
        using var outsider = Browser();
        var password = IdentitySecrets.NewToken();
        var hashed = await new FcmPasswords().HashAsync(password, default);

        async Task<IdentityAccount> Member(HttpClient browser)
        {
            var username = "community" + Guid.NewGuid().ToString("N")[..12];
            var account = new IdentityAccount { Username = username, NormalizedUsername = username.ToUpperInvariant(),
                DisplayName = username, Mode = "main", Status = "approved", EmailVerifiedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow, Discoverable = true };
            account.OwnerId = account.Id;
            db.Accounts.Add(account);
            db.Credentials.Add(new IdentityCredential { AccountId = account.Id, PasswordHash = hashed });
            await db.SaveChangesAsync();
            await Login(browser, username, password);
            return account;
        }

        var creator = await Member(author);
        var reader = await Member(friend);
        var unrelated = await Member(outsider);
        var invitation = await Request(author, "/friends/requests", HttpMethod.Post, new { username = reader.Username }, HttpStatusCode.Created);
        await Request(friend, $"/friends/requests/{invitation.GetProperty("id").GetGuid()}", HttpMethod.Patch,
            new { action = "accept" }, HttpStatusCode.NoContent);
        var post = new { body = "Synthetic friends-only post", kind = "moment", audience = "friends", operationId = Guid.NewGuid() };
        var created = await Request(author, "/explore/posts", HttpMethod.Post, post, HttpStatusCode.Created);
        var postId = created.GetProperty("id").GetGuid();
        var retry = await Request(author, "/explore/posts", HttpMethod.Post, post);
        Assert.Equal(postId, retry.GetProperty("id").GetGuid());
        Assert.Empty((await Request(outsider, "/explore/posts")).GetProperty("items").EnumerateArray());
        await Request(outsider, $"/explore/posts/{postId}/comments", expected: HttpStatusCode.NotFound);
        await Request(friend, $"/explore/posts/{postId}/comments", HttpMethod.Post,
            new { body = "Synthetic friend reply", operationId = Guid.NewGuid() }, HttpStatusCode.Created);
        await Request(friend, $"/explore/posts/{postId}/save", HttpMethod.Put, new { saved = true }, HttpStatusCode.NoContent);
        Assert.Single((await Request(friend, "/explore/posts?saved=true")).GetProperty("items").EnumerateArray());

        var plan = new { title = "Synthetic lunch plan", details = "Fixture only", category = "lunch",
            startsAt = DateTimeOffset.UtcNow.AddDays(1), guests = new[] { reader.Id }, operationId = Guid.NewGuid() };
        await Request(author, "/planner/events", HttpMethod.Post, plan with { guests = new[] { unrelated.Id } }, HttpStatusCode.Conflict);
        var eventId = (await Request(author, "/planner/events", HttpMethod.Post, plan, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Request(outsider, $"/planner/events/{eventId}", expected: HttpStatusCode.NotFound);
        await Request(friend, $"/planner/events/{eventId}/rsvp", HttpMethod.Put, new { status = "going" }, HttpStatusCode.NoContent);
        var details = await Request(author, $"/planner/events/{eventId}");
        Assert.Contains(details.GetProperty("attendees").EnumerateArray(), row => row.GetProperty("status").GetString() == "going");
        var creatorExport = await Request(author, "/privacy/export");
        Assert.Equal(post.body, Assert.Single(creatorExport.GetProperty("explorePosts").EnumerateArray()).GetProperty("body").GetString());
        Assert.Equal(plan.title, Assert.Single(creatorExport.GetProperty("plannerEvents").EnumerateArray()).GetProperty("title").GetString());
        Assert.Empty(creatorExport.GetProperty("exploreComments").EnumerateArray());
        var readerExport = await Request(friend, "/privacy/export");
        Assert.Empty(readerExport.GetProperty("explorePosts").EnumerateArray());
        Assert.Empty(readerExport.GetProperty("plannerEvents").EnumerateArray());
        Assert.Equal("Synthetic friend reply", Assert.Single(readerExport.GetProperty("exploreComments").EnumerateArray()).GetProperty("body").GetString());
        Assert.Equal("going", Assert.Single(readerExport.GetProperty("plannerResponses").EnumerateArray()).GetProperty("status").GetString());
        await Request(author, $"/friends/blocks/{reader.Id}", HttpMethod.Post, expected: HttpStatusCode.NoContent);
        await Request(friend, $"/planner/events/{eventId}", expected: HttpStatusCode.NotFound);
        await Request(friend, $"/explore/posts/{postId}/comments", expected: HttpStatusCode.NotFound);
        Assert.Empty((await Request(friend, "/explore/posts?saved=true")).GetProperty("items").EnumerateArray());

        var suggestion = new { title = "Synthetic feature idea", details = "Plan next month's game night", operationId = Guid.NewGuid() };
        var itemId = (await Request(author, "/roadmap", HttpMethod.Post, suggestion, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(itemId, (await Request(author, "/roadmap", HttpMethod.Post, suggestion)).GetProperty("id").GetGuid());
        Assert.Empty((await Request(friend, "/roadmap")).GetProperty("items").EnumerateArray());
        await Request(friend, $"/roadmap/{itemId}/vote", HttpMethod.Put, new { vote = true }, HttpStatusCode.NotFound);

        var request = await Request(author, "/privacy/erasure-requests", HttpMethod.Post,
            new { confirmation = "ERASE" }, HttpStatusCode.Created);
        using var admin = Browser();
        await Login(admin, TestSetting("ADMIN_USERNAME"), TestSetting("ADMIN_PASSWORD"), "/admin/login");
        await Request(admin, "/super-admin/roadmap", expected: HttpStatusCode.Forbidden);
        await Request(admin, "/admin/elevate", HttpMethod.Post, new
        {
            username = TestSetting("SUPER_USERNAME"), password = TestSetting("SUPER_PASSWORD"),
            code = CurrentTotp(TestSetting("SUPER_TOTP"))
        });
        await Request(admin, $"/super-admin/roadmap/{itemId}", HttpMethod.Patch,
            new { status = "planned", reason = "Include this fixture on the roadmap" }, HttpStatusCode.NoContent);
        await Request(friend, $"/roadmap/{itemId}/vote", HttpMethod.Put, new { vote = true }, HttpStatusCode.NoContent);
        await Request(friend, $"/roadmap/{itemId}/vote", HttpMethod.Put, new { vote = true }, HttpStatusCode.NoContent);
        var listing = Assert.Single((await Request(friend, "/roadmap")).GetProperty("items").EnumerateArray());
        Assert.Equal(1, listing.GetProperty("votes").GetInt32());
        Assert.True(listing.GetProperty("voted").GetBoolean());
        await Request(admin, $"/super-admin/roadmap/{itemId}", HttpMethod.Patch,
            new { status = "released", reason = "Verify release timestamp in this fixture" }, HttpStatusCode.NoContent);
        var released = Assert.Single((await Request(friend, "/roadmap")).GetProperty("items").EnumerateArray());
        Assert.NotEmpty(released.GetProperty("releasedAt").GetString()!);
        var audit = await Request(admin, "/super-admin/settings/audit");
        Assert.True(audit.GetProperty("integrity").GetBoolean());
        Assert.Contains(audit.GetProperty("items").EnumerateArray(), row =>
            row.GetProperty("action").GetString() == "roadmap.released" && row.GetProperty("targetId").GetGuid() == itemId);
        await Request(admin, $"/super-admin/privacy/erasure-requests/{request.GetProperty("id").GetGuid()}/decision",
            HttpMethod.Post, new { action = "fulfill", reason = "Verify community erasure in an isolated fixture" }, HttpStatusCode.NoContent);
        var communityOptions = new DbContextOptionsBuilder<CommunityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var communityDb = new CommunityDbContext(communityOptions);
        Assert.False(await communityDb.Posts.AnyAsync(p => p.AuthorId == creator.Id));
        Assert.False(await communityDb.Comments.AnyAsync(c => c.PostId == postId));
        Assert.False(await communityDb.Saves.AnyAsync(s => s.PostId == postId));
        Assert.False(await communityDb.Events.AnyAsync(e => e.OwnerId == creator.Id));
        Assert.False(await communityDb.Guests.AnyAsync(g => g.EventId == eventId));
        Assert.False(await communityDb.Roadmap.AnyAsync(r => r.Id == itemId));
        Assert.False(await communityDb.RoadmapVotes.AnyAsync(v => v.ItemId == itemId));
        await Request(author, "/auth/session", expected: HttpStatusCode.Unauthorized);
    }
}
