using System.Net;
using System.Net.Http.Json;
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

        var poll = new { body = "Which game should we try?", kind = "poll", audience = "friends",
            operationId = Guid.NewGuid(), options = new[] { "Chess", "Draw and Guess" } };
        var pollId = (await Request(author, "/explore/posts", HttpMethod.Post, poll, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Request(author, "/explore/posts", HttpMethod.Post, poll with { options = new[] { "Chess", "chess" } }, HttpStatusCode.BadRequest);
        await Request(author, "/explore/posts", HttpMethod.Post, poll with { options = new[] { "Chess", "Sudoku" } }, HttpStatusCode.Conflict);
        async Task<System.Text.Json.JsonElement[]> Choices() =>
            (await Request(friend, "/explore/posts")).GetProperty("items").EnumerateArray()
                .Single(entry => entry.GetProperty("id").GetGuid() == pollId).GetProperty("poll").EnumerateArray().ToArray();
        var choices = await Choices();
        Assert.Equal("Chess", choices[0].GetProperty("label").GetString());
        var vote = new { optionId = choices[0].GetProperty("id").GetGuid() };
        await Request(outsider, $"/explore/posts/{pollId}/vote", HttpMethod.Put, vote, HttpStatusCode.NotFound);
        await Request(friend, $"/explore/posts/{pollId}/vote", HttpMethod.Put, new { optionId = Guid.NewGuid() }, HttpStatusCode.BadRequest);
        await Request(friend, $"/explore/posts/{pollId}/vote", HttpMethod.Put, vote, HttpStatusCode.NoContent);
        await Request(friend, $"/explore/posts/{pollId}/vote", HttpMethod.Put, vote, HttpStatusCode.NoContent);
        choices = await Choices();
        Assert.Equal(1, choices[0].GetProperty("votes").GetInt32());
        Assert.True(choices[0].GetProperty("selected").GetBoolean());
        await Request(friend, $"/explore/posts/{pollId}/vote", HttpMethod.Put,
            new { optionId = choices[1].GetProperty("id").GetGuid() }, HttpStatusCode.NoContent);
        choices = await Choices();
        Assert.Equal(0, choices[0].GetProperty("votes").GetInt32());
        Assert.True(choices[1].GetProperty("selected").GetBoolean());

        var storyId = (await Request(author, "/explore/posts", HttpMethod.Post,
            new { body = "Timed fixture story", kind = "story", audience = "friends", operationId = Guid.NewGuid() },
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var stories = (await Request(friend, "/explore/posts")).GetProperty("items").EnumerateArray();
        Assert.NotEmpty(stories.Single(entry => entry.GetProperty("id").GetGuid() == storyId).GetProperty("expiresAt").GetString()!);
        var communityOptions = new DbContextOptionsBuilder<CommunityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var communityDb = new CommunityDbContext(communityOptions);
        await communityDb.Posts.Where(entry => entry.Id == storyId)
            .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await Request(friend, $"/explore/posts/{storyId}/comments", expected: HttpStatusCode.NotFound);

        var possibleDates = new { title = "A date to decide", details = "Fixture only", category = "gaming",
            startsAt = DateTimeOffset.UtcNow.AddDays(2), otherDates = new[] { DateTimeOffset.UtcNow.AddDays(3) },
            guests = new[] { reader.Id }, operationId = Guid.NewGuid() };
        var datePoll = (await Request(author, "/planner/events", HttpMethod.Post, possibleDates, HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var pollDetails = await Request(friend, $"/planner/events/{datePoll}");
        Assert.True(pollDetails.GetProperty("event").GetProperty("awaitingDate").GetBoolean());
        var proposed = pollDetails.GetProperty("dateOptions").EnumerateArray().First().GetProperty("date").GetDateTimeOffset();
        await Request(friend, $"/planner/events/{datePoll}/rsvp", HttpMethod.Put, new { status = "going" }, HttpStatusCode.Conflict);
        await Request(outsider, $"/planner/events/{datePoll}/date-vote", HttpMethod.Put, new { date = proposed }, HttpStatusCode.NotFound);
        await Request(friend, $"/planner/events/{datePoll}/choose-date", HttpMethod.Post, new { date = proposed }, HttpStatusCode.NotFound);
        await Request(friend, $"/planner/events/{datePoll}/date-vote", HttpMethod.Put, new { date = proposed }, HttpStatusCode.NoContent);
        pollDetails = await Request(author, $"/planner/events/{datePoll}");
        Assert.Equal(1, pollDetails.GetProperty("dateOptions").EnumerateArray().First().GetProperty("votes").GetInt32());
        await Request(author, $"/planner/events/{datePoll}/choose-date", HttpMethod.Post, new { date = proposed }, HttpStatusCode.NoContent);
        var confirmed = (await Request(friend, $"/planner/events/{datePoll}")).GetProperty("event");
        Assert.False(confirmed.GetProperty("awaitingDate").GetBoolean());
        Assert.Equal(proposed, confirmed.GetProperty("startsAt").GetDateTimeOffset());
        await Request(author, "/planner/events", HttpMethod.Post, possibleDates);
        await Request(friend, $"/planner/events/{datePoll}/date-vote", HttpMethod.Put, new { date = proposed }, HttpStatusCode.Conflict);
        Assert.Contains((await Request(friend, "/notifications")).EnumerateArray(), entry =>
            entry.GetProperty("kind").GetString() == "planner-date-confirmed" && entry.GetProperty("referenceId").GetGuid() == datePoll);

        var spaceId = (await Request(author, "/explore/spaces", HttpMethod.Post,
            new { title = "Board game club", description = "Fixture space", operationId = Guid.NewGuid() },
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Contains((await Request(friend, "/explore/spaces")).EnumerateArray(), row => row.GetProperty("id").GetGuid() == spaceId);
        Assert.Empty((await Request(outsider, "/explore/spaces")).EnumerateArray());
        await Request(outsider, $"/explore/posts?space={spaceId}", expected: HttpStatusCode.NotFound);
        var spacePost = (await Request(friend, "/explore/posts", HttpMethod.Post,
            new { body = "In the fixture space", kind = "moment", audience = "friends", operationId = Guid.NewGuid(), spaceId },
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Contains((await Request(author, $"/explore/posts?space={spaceId}")).GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == spacePost);
        Assert.DoesNotContain((await Request(author, "/explore/posts")).GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == spacePost);

        var newBoard = new { title = "An isolated shared drawing", guestId = reader.Id, operationId = Guid.NewGuid() };
        var createdBoard = await Request(author, "/studio/boards", HttpMethod.Post, newBoard, HttpStatusCode.Created);
        var boardId = createdBoard.GetProperty("id").GetGuid();
        var boardPath = $"/studio/boards/{boardId:D}";
        Assert.Equal(boardId, (await Request(author, "/studio/boards", HttpMethod.Post, newBoard)).GetProperty("id").GetGuid());
        await Request(outsider, boardPath, expected: HttpStatusCode.NotFound);
        var ink = new { color = "#123456", width = 8, points = new[] { new { x = 100, y = 200 }, new { x = 300, y = 450 } } };
        var authorStroke = new[] { new { operationId = Guid.NewGuid(), ink } };
        Assert.True((await Request(friend, boardPath)).GetProperty("invited").GetBoolean());
        await Request(friend, boardPath + "/strokes", HttpMethod.Post, authorStroke, HttpStatusCode.Forbidden);
        await Request(friend, boardPath + "/join", HttpMethod.Post, expected: HttpStatusCode.NoContent);
        var guestStroke = new[] { new { operationId = Guid.NewGuid(), ink = ink with { color = "#654321" } } };
        await Task.WhenAll(Request(author, boardPath + "/strokes", HttpMethod.Post, authorStroke),
            Request(friend, boardPath + "/strokes", HttpMethod.Post, guestStroke));
        await Request(author, boardPath + "/strokes", HttpMethod.Post, authorStroke);
        var drawn = (await Request(friend, boardPath)).GetProperty("strokes").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2 }, drawn.Select(stroke => stroke.GetProperty("sequence").GetInt32()));
        Assert.Single((await Request(friend, boardPath + "?after=1")).GetProperty("strokes").EnumerateArray());
        var exportedDrawings = await Request(author, "/privacy/export");
        Assert.Single(exportedDrawings.GetProperty("studioStrokes").EnumerateArray());
        await Request(author, $"/friends/blocks/{reader.Id}", HttpMethod.Post, expected: HttpStatusCode.NoContent);
        await Request(friend, $"/planner/events/{eventId}", expected: HttpStatusCode.NotFound);
        await Request(friend, $"/explore/posts/{postId}/comments", expected: HttpStatusCode.NotFound);
        await Request(friend, $"/explore/posts?space={spaceId}", expected: HttpStatusCode.NotFound);
        await Request(friend, boardPath, expected: HttpStatusCode.NotFound);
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
        const string exportRoute = "/super-admin/users/export";
        var exportInput = new { q = creator.Username, status = "active" };
        await Request(admin, exportRoute, HttpMethod.Post, exportInput, HttpStatusCode.Forbidden);
        await Request(author, exportRoute, HttpMethod.Post, exportInput, HttpStatusCode.Forbidden);
        await Request(admin, "/admin/elevate", HttpMethod.Post, new
        {
            username = TestSetting("SUPER_USERNAME"), password = TestSetting("SUPER_PASSWORD"),
            code = CurrentTotp(TestSetting("SUPER_TOTP"))
        });
        const string exportedName = "=Fixture display";
        await db.Accounts.Where(account => account.Id == creator.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(account => account.DisplayName, exportedName));
        using var csvResponse = await admin.PostAsJsonAsync("/api/v1" + exportRoute, exportInput);
        Assert.Equal(HttpStatusCode.OK, csvResponse.StatusCode);
        Assert.Equal("text/csv", csvResponse.Content.Headers.ContentType?.MediaType);
        var csv = await csvResponse.Content.ReadAsStringAsync();
        Assert.Contains($"\"{creator.Username}\",\"'{exportedName}\",\"approved\"", csv);
        Assert.DoesNotContain(reader.Username, csv);
        Assert.DoesNotContain(unrelated.Username, csv);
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
        Assert.Contains(audit.GetProperty("items").EnumerateArray(), row => row.GetProperty("action").GetString() == "accounts.exported");
        await Request(admin, $"/super-admin/privacy/erasure-requests/{request.GetProperty("id").GetGuid()}/decision",
            HttpMethod.Post, new { action = "fulfill", reason = "Verify community erasure in an isolated fixture" }, HttpStatusCode.NoContent);
        Assert.False(await communityDb.Posts.AnyAsync(p => p.AuthorId == creator.Id));
        Assert.False(await communityDb.Comments.AnyAsync(c => c.PostId == postId));
        Assert.False(await communityDb.Saves.AnyAsync(s => s.PostId == postId));
        Assert.False(await communityDb.Events.AnyAsync(e => e.OwnerId == creator.Id));
        Assert.False(await communityDb.Guests.AnyAsync(g => g.EventId == eventId));
        Assert.False(await communityDb.Roadmap.AnyAsync(r => r.Id == itemId));
        Assert.False(await communityDb.RoadmapVotes.AnyAsync(v => v.ItemId == itemId));
        Assert.False(await communityDb.PollOptions.AnyAsync(option => option.PostId == pollId));
        Assert.False(await communityDb.PollVotes.AnyAsync(vote => vote.PostId == pollId));
        Assert.False(await communityDb.Spaces.AnyAsync(space => space.Id == spaceId));
        var retainedPost = await communityDb.Posts.AsNoTracking().SingleAsync(row => row.Id == spacePost);
        Assert.Null(retainedPost.SpaceId);
        Assert.Equal("private", retainedPost.Audience);
        var retainedBoard = await Request(friend, boardPath);
        Assert.Equal("Shared drawing", retainedBoard.GetProperty("title").GetString());
        Assert.Equal("#654321", Assert.Single(retainedBoard.GetProperty("strokes").EnumerateArray())
            .GetProperty("ink").GetProperty("color").GetString());
        await Request(author, "/auth/session", expected: HttpStatusCode.Unauthorized);
    }
}
