using System.Security.Claims;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class FriendEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/users/search", Search);
        api.MapGet("/friends", List);
        api.MapPost("/friends/requests", Request);
        api.MapPatch("/friends/requests/{id:guid}", Resolve);
        api.MapDelete("/friends/{id:guid}", Remove);
        api.MapPost("/friends/blocks/{id:guid}", Block);
        api.MapDelete("/friends/blocks/{id:guid}", Unblock);
    }

    private static async Task<IResult> Search(
        ClaimsPrincipal user, IdentityDbContext identity, SocialDbContext db, string? q, CancellationToken ct)
    {
        var query = (q ?? "").Trim().ToUpperInvariant();
        if (query.Length is < 2 or > 40)
            return Results.Ok(Array.Empty<PersonDto>());

        var own = user.Identity();
        var blocked = await db.Blocks.Where(b => b.OwnerId == own || b.BlockedId == own)
            .Select(b => b.OwnerId == own ? b.BlockedId : b.OwnerId).ToArrayAsync(ct);
        var people = await identity.DiscoverableAccounts().AsNoTracking()
            .Where(a => a.Id != own && a.Discoverable && !blocked.Contains(a.Id) && a.NormalizedUsername.StartsWith(query))
            .OrderBy(a => a.NormalizedUsername).Take(20)
            .Select(a => new PersonDto(a.Id, a.Username, a.DisplayName)).ToArrayAsync(ct);
        return Results.Ok(people);
    }

    private static async Task<IResult> List(
        ClaimsPrincipal user, IdentityDbContext identity, SocialDbContext db, CancellationToken ct)
    {
        var own = user.Identity();
        var friends = await db.Friendships.AsNoTracking()
            .Where(r => r.LeftId == own || r.RightId == own).OrderByDescending(r => r.CreatedAt).Take(100)
            .Select(r => r.LeftId == own ? r.RightId : r.LeftId).ToArrayAsync(ct);
        var requests = await db.Requests.AsNoTracking()
            .Where(r => r.Status == "pending" && (r.FromId == own || r.ToId == own))
            .OrderByDescending(r => r.CreatedAt).Take(100).ToArrayAsync(ct);
        var blocked = await db.Blocks.AsNoTracking().Where(b => b.OwnerId == own).OrderByDescending(b => b.CreatedAt)
            .Take(100).Select(r => r.BlockedId).ToArrayAsync(ct);
        var ids = friends.Concat(blocked).Concat(requests.Select(r => r.FromId == own ? r.ToId : r.FromId)).Distinct().ToArray();
        var people = await People(identity, ids, ct);
        object? Describe(FriendRequest r)
        {
            var other = r.FromId == own ? r.ToId : r.FromId;
            return people.TryGetValue(other, out var person) ? new { r.Id, User = person, r.Status, r.CreatedAt } : null;
        }

        return Results.Ok(new
        {
            Friends = friends.Where(people.ContainsKey).Select(id => people[id]),
            Received = requests.Where(r => r.ToId == own).Select(Describe).Where(x => x != null),
            Sent = requests.Where(r => r.FromId == own).Select(Describe).Where(x => x != null),
            Blocked = blocked.Where(people.ContainsKey).Select(id => people[id])
        });
    }

    internal static Task<Dictionary<Guid, PersonDto>> People(IdentityDbContext identity, Guid[] ids, CancellationToken ct) =>
        identity.Accounts.AsNoTracking().Where(a => a.Mode == "main" && ids.Contains(a.Id))
            .Select(a => new PersonDto(a.Id, a.Username, a.DisplayName)).ToDictionaryAsync(a => a.Id, ct);

    private static async Task<IResult> Request(ClaimsPrincipal user, IdentityDbContext identity, SocialDbContext db,
        FriendRequestBody input, CancellationToken ct)
    {
        var username = (input.Username ?? "").Trim().ToUpperInvariant();
        if (username.Length is < 2 or > 40)
            return SocialModule.Invalid("Enter a username.");

        var own = user.Identity();
        var target = await identity.DiscoverableAccounts().Where(a => a.NormalizedUsername == username && a.Discoverable)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
        if (target is not Guid other || other == own || await db.Blocked(own, other, ct))
            return Results.NotFound();

        var (left, right) = SocialModule.Pair(own, other);
        if (await db.Friendships.FindAsync([left, right], ct) is not null
            || await db.Requests.AnyAsync(r => r.LeftId == left && r.RightId == right && r.Status == "pending", ct))
            return SocialModule.Conflict("A friendship or pending request already exists.");
        if (await db.Requests.CountAsync(r => r.FromId == own && r.Status == "pending", ct) >= 50)
            return SocialModule.Conflict("Resolve some of your pending requests before sending more.");

        var now = SocialModule.Now;
        var request = new FriendRequest { FromId = own, ToId = other, LeftId = left, RightId = right, CreatedAt = now };
        db.Requests.Add(request);
        db.Notify(other, "friend-request", request.Id, now);
        db.Enqueue(other, "NotificationCreated", now);
        db.Track(own, "friend-request-sent", now, peerId: other);
        return Results.Created($"/api/v1/friends/requests/{request.Id}", new { request.Id });
    }

    private static async Task<IResult> Resolve(
        ClaimsPrincipal user, SocialDbContext db, Guid id, FriendRequestAction input, CancellationToken ct)
    {
        var own = user.Identity();
        var request = await db.Requests.SingleOrDefaultAsync(r => r.Id == id
            && r.Status == "pending" && (r.FromId == own || r.ToId == own), ct);
        if (request is null)
            return Results.NotFound();

        var now = SocialModule.Now;
        switch (input.Action)
        {
            case "accept" when request.ToId == own && !await db.Blocked(request.FromId, own, ct):
                db.Friendships.Add(new Friendship { LeftId = request.LeftId, RightId = request.RightId, CreatedAt = now });
                request.Status = "accepted";
                db.Notify(request.FromId, "friend-accepted", id, now);
                break;
            case "reject" when request.ToId == own:
                request.Status = "rejected";
                break;
            case "cancel" when request.FromId == own:
                request.Status = "cancelled";
                break;
            default:
                return SocialModule.Invalid("This request cannot be updated with that action.");
        }

        request.ResolvedAt = now;
        var peer = request.FromId == own ? request.ToId : request.FromId;
        db.Track(own, "friend-request-" + request.Status, now, peerId: peer);
        db.Enqueue(peer, "NotificationCreated", now);
        return Results.NoContent();
    }

    private static async Task<IResult> Remove(ClaimsPrincipal user, SocialDbContext db, Guid id, CancellationToken ct)
    {
        var (left, right) = SocialModule.Pair(user.Identity(), id);
        var friendship = await db.Friendships.FindAsync([left, right], ct);
        if (friendship is not null)
        {
            db.Friendships.Remove(friendship);
            db.Track(user.Identity(), "friend-removed", SocialModule.Now, peerId: id);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> Block(
        ClaimsPrincipal user, IdentityDbContext identity, SocialDbContext db, Guid id, CancellationToken ct)
    {
        var own = user.Identity();
        if (own == id || !await identity.Accounts.AnyAsync(a => a.Mode == "main" && a.Id == id, ct))
            return Results.NotFound();
        if (await db.Blocks.FindAsync([own, id], ct) is not null)
            return Results.NoContent();

        var now = SocialModule.Now;
        db.Blocks.Add(new UserBlock { OwnerId = own, BlockedId = id, CreatedAt = now });
        db.Track(own, "account-blocked", now, peerId: id);
        var (left, right) = SocialModule.Pair(own, id);
        var friendship = await db.Friendships.FindAsync([left, right], ct);
        if (friendship is not null)
            db.Friendships.Remove(friendship);

        var invites = await db.Requests.Where(r => r.LeftId == left && r.RightId == right && r.Status == "pending").ToArrayAsync(ct);
        foreach (var invite in invites)
        {
            invite.Status = "cancelled";
            invite.ResolvedAt = now;
        }
        return Results.NoContent();
    }

    private static async Task<IResult> Unblock(ClaimsPrincipal user, SocialDbContext db, Guid id, CancellationToken ct)
    {
        var block = await db.Blocks.FindAsync([user.Identity(), id], ct);
        if (block is not null)
        {
            db.Blocks.Remove(block);
            db.Track(user.Identity(), "account-unblocked", SocialModule.Now, peerId: id);
        }
        return Results.NoContent();
    }

    private sealed record FriendRequestBody(string? Username);
    private sealed record FriendRequestAction(string? Action);
}
