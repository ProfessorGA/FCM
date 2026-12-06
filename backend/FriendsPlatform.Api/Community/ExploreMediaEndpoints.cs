using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Community;

internal static class ExploreMediaEndpoints
{
    private const string Kind = "photo";
    private static readonly object Prepared = new();

    internal static void Map(RouteGroupBuilder explore, IEndpointRouteBuilder app)
    {
        explore.MapGet("/photos", (ChatMediaPolicy policy) => Results.Ok(new { policy.Enabled, policy.RetentionHours }));
        explore.MapMethods("/posts/{id:guid}/photo", ["GET", "HEAD"], Content);
        explore.MapPost("/photo-uploads", Reserve).RequireRateLimiting("social-write");
        explore.MapDelete("/photo-uploads/{id:guid}", Cancel).RequireRateLimiting("social-write");
        app.MapPut("/api/v1/explore/photo-uploads/{id:guid}", Commit).WithTags("Explore")
            .RequireAuthorization(FcmIdentityPolicies.Main).RequireRateLimiting("social-write")
            .AddEndpointFilter<Prepare>().AddEndpointFilter<CommunityWrite>();
    }

    private static async Task<IResult> Reserve(PhotoInput input, ClaimsPrincipal actor, CommunityDbContext db, ChatMediaPolicy policy,
        SocialProtection protection, WalletService wallet, CancellationToken ct)
    {
        if (!policy.Enabled) return Unavailable();
        var caption = input.Caption?.Trim() ?? "";
        if (input.OperationId == Guid.Empty || input.QuoteVersion == Guid.Empty || input.Audience is not ("friends" or "private") ||
            input.Bytes < 1 || input.Bytes > ChatMediaPolicy.Limit(Kind) || caption.Length is < 1 or > 3000)
            return SocialModule.Invalid("Choose a photo, audience, and caption of 1–3,000 characters.");
        var owner = actor.Identity();
        var now = SocialModule.Now;
        if (input.SpaceId is Guid space && !await ExploreEndpoints.VisibleSpaces(db, owner).AnyAsync(room => room.Id == space, ct))
            return Results.NotFound();
        var existing = await db.Posts.AsNoTracking().SingleOrDefaultAsync(post => post.AuthorId == owner && post.OperationId == input.OperationId, ct);
        if (existing is not null)
            return existing.Kind == Kind && existing.SpaceId == input.SpaceId && existing.InitialAudience == input.Audience &&
                protection.Decrypt(existing.Body, existing.Id) == caption
                ? Results.Ok(new { UploadId = existing.Id, Committed = true })
                : SocialModule.Conflict("This request ID was used for a different post.");

        var upload = await db.PhotoUploads.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerId == owner && row.OperationId == input.OperationId, ct);
        if (upload?.CompletedAt != null)
            return SocialModule.Conflict("This photo upload was already published.");
        if (upload?.ExpiresAt > now)
            return upload.SpaceId == input.SpaceId && upload.Audience == input.Audience && upload.Bytes == input.Bytes &&
                upload.QuoteVersion == input.QuoteVersion && protection.Decrypt(upload.Caption, upload.Id) == caption
                ? Results.Ok(new { UploadId = upload.Id, Committed = false })
                : SocialModule.Conflict("This request ID was used for a different photo.");
        if (!await ExploreEndpoints.CanPublish(db, owner, now.AddDays(-1), ct))
            return Results.Problem("You can publish twenty posts per day.", statusCode: 429);
        var quote = await wallet.QuoteAsync(Kind, null, ct);
        if (quote.Version != input.QuoteVersion)
            return SocialModule.Conflict("The price changed. Review the updated quote and try again.");
        await MediaStorage.Cleanup(db, now, ct);
        if (upload is not null)
            await db.PhotoUploads.Where(row => row.Id == upload.Id && row.CompletedAt == null).ExecuteDeleteAsync(ct);
        if ((await MediaStorage.Measure(db, owner, ct)).Pending >= 4)
            return SocialModule.Conflict("Finish or cancel your pending uploads first.");
        if (!await MediaStorage.HasCapacity(db, owner, input.Bytes, policy, ct)) return MediaStorage.StorageFull();
        var reservation = new ExplorePhotoUpload
        {
            OwnerId = owner, OperationId = input.OperationId, QuoteVersion = input.QuoteVersion, SpaceId = input.SpaceId,
            Audience = input.Audience, Bytes = input.Bytes, ExpiresAt = now.AddMinutes(5)
        };
        reservation.Caption = protection.Encrypt(caption, reservation.Id);
        db.PhotoUploads.Add(reservation);
        return Results.Ok(new { UploadId = reservation.Id, Committed = false });
    }

    private static async Task<IResult> Cancel(Guid id, ClaimsPrincipal actor, CommunityDbContext db, CancellationToken ct)
    {
        await db.PhotoUploads.Where(upload => upload.Id == id && upload.OwnerId == actor.Identity() && upload.CompletedAt == null)
            .ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Commit(Guid id, HttpContext http, CommunityDbContext db, SocialProtection protection,
        WalletPayments payments, ChatMediaPolicy policy, CancellationToken ct)
    {
        var owner = http.User.Identity();
        if (!await CommunityModule.ApprovedPeople(db).AnyAsync(person => person.Id == owner, ct)) return Results.Forbid();
        var upload = await db.PhotoUploads.SingleOrDefaultAsync(row => row.Id == id && row.OwnerId == owner, ct);
        if (upload is null) return Results.NotFound();
        if (upload.CompletedAt != null)
            return await ExploreEndpoints.VisiblePosts(db, owner).AnyAsync(post => post.Id == id, ct)
                ? Results.Ok(new { Id = id }) : Results.NotFound();
        var now = SocialModule.Now;
        if (upload.ExpiresAt <= now || !http.Items.TryGetValue(Prepared, out var prepared) || prepared is not ValidatedMedia media)
            return Results.NotFound();
        if (upload.SpaceId is Guid space && !await ExploreEndpoints.VisibleSpaces(db, owner).AnyAsync(room => room.Id == space, ct))
            return Results.NotFound();
        if (!await ExploreEndpoints.CanPublish(db, owner, now.AddDays(-1), ct))
            return Results.Problem("You can publish twenty posts per day.", statusCode: 429);
        if (media.Bytes.Length > upload.Bytes && !await MediaStorage.HasCapacity(db, owner, media.Bytes.Length - upload.Bytes, policy, ct))
            return MediaStorage.StorageFull();
        try { await payments.ChargeAttachmentAsync(db, owner, id, Kind, upload.QuoteVersion, ct); }
        catch (WalletProblem error) { return Results.Problem(statusCode: error.Status, title: error.Message); }

        var expires = now.AddHours(policy.RetentionHours);
        db.Posts.Add(new CommunityPost
        {
            Id = id, AuthorId = owner, Kind = Kind, Audience = upload.Audience, InitialAudience = upload.Audience,
            OperationId = upload.OperationId, SpaceId = upload.SpaceId, Body = upload.Caption, CreatedAt = now, PhotoExpiresAt = expires
        });
        db.Photos.Add(new ExplorePhoto
        {
            PostId = id, OwnerId = owner, Bytes = media.Bytes.Length, Payload = protection.EncryptBytes(media.Bytes, id), ExpiresAt = expires
        });
        upload.CompletedAt = now;
        upload.Caption = [];
        return Results.Ok(new { Id = id });
    }

    private static async Task<IResult> Content(Guid id, ClaimsPrincipal actor, HttpContext http, CommunityDbContext db,
        SocialProtection protection, CancellationToken ct)
    {
        var now = SocialModule.Now;
        var viewer = actor.Identity();
        var visible = ExploreEndpoints.VisiblePosts(db, viewer);
        var payload = await db.Photos.AsNoTracking().Where(photo => photo.PostId == id && photo.ExpiresAt > now &&
                visible.Any(post => post.Id == id))
            .Select(photo => photo.Payload).SingleOrDefaultAsync(ct);
        if (payload is null) return Results.NotFound();
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return Results.File(protection.DecryptBytes(payload, id), "image/jpeg");
    }

    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Photo sharing is unavailable.");
    private sealed record PhotoInput(Guid OperationId, Guid QuoteVersion, Guid? SpaceId, string? Caption, string? Audience, int Bytes);

    private sealed class Prepare(ChatMediaPolicy policy, CommunityDbContext db) : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
        {
            if (!policy.Enabled) return Unavailable();
            var http = invocation.HttpContext;
            var ct = http.RequestAborted;
            var owner = http.User.Identity();
            var id = invocation.GetArgument<Guid>(0);
            var now = SocialModule.Now;
            var pending = await db.PhotoUploads.AsNoTracking().Where(upload => upload.Id == id && upload.OwnerId == owner &&
                upload.CompletedAt == null && upload.ExpiresAt > now).Select(upload => (int?)upload.Bytes).SingleOrDefaultAsync(ct);
            if (pending is not int bytes) return await next(invocation);
            if (http.Request.ContentLength is long length && length != bytes)
                return SocialModule.Invalid("The photo size differs from its reservation.");
            if (!policy.TryEnter()) return Results.Problem(statusCode: 429, title: "Another attachment is being processed. Try again shortly.");
            try
            {
                http.Items[Prepared] = await ChatMediaValidation.ReadAsync(policy, Kind, bytes, http.Request.Body, ct);
                return await next(invocation);
            }
            catch (Exception failure) when (failure is MediaInputException or JsonException or EndOfStreamException)
            {
                return SocialModule.Invalid(failure is MediaInputException ? failure.Message : "The photo could not be read.");
            }
            catch (Exception failure) when (!ct.IsCancellationRequested && failure is OperationCanceledException or Win32Exception)
            {
                return Unavailable();
            }
            finally { policy.Exit(); }
        }
    }
}
