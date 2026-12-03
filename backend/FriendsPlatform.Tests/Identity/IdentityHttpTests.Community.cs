using System.Net;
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

        await Member(author);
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
        await Request(author, $"/friends/blocks/{reader.Id}", HttpMethod.Post, expected: HttpStatusCode.NoContent);
        await Request(friend, $"/planner/events/{eventId}", expected: HttpStatusCode.NotFound);
        await Request(friend, $"/explore/posts/{postId}/comments", expected: HttpStatusCode.NotFound);
        Assert.Empty((await Request(friend, "/explore/posts?saved=true")).GetProperty("items").EnumerateArray());
    }
}
