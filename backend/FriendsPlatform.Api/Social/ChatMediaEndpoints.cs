using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class ChatMediaEndpoints
{
    private static readonly object PreparedKey = new();

    internal static void Map(RouteGroupBuilder chat, IEndpointRouteBuilder app)
    {
        chat.MapGet("/chat/attachments", async (ChatMediaPolicy policy, SocialDbContext db, CancellationToken ct) =>
            Results.Ok(new { Enabled = await UploadsEnabled(policy, db, ct), policy.RetentionHours }));
        chat.MapPost("/conversations/{id:guid}/attachments", Reserve).RequireRateLimiting("social-write");
        chat.MapDelete("/conversations/{id:guid}/attachments/{uploadId:guid}", Cancel).RequireRateLimiting("social-write");
        chat.MapMethods("/chat/attachments/{id:guid}/content", ["GET", "HEAD"], Content);
        app.MapPut("/api/v1/conversations/{id:guid}/attachments/{uploadId:guid}", Commit)
            .RequireAuthorization(FcmIdentityPolicies.Conversations).RequireRateLimiting("social-write")
            .AddEndpointFilter<Prepare>().AddEndpointFilter<SocialWrite>();
    }

    private static async Task<IResult> Reserve(Guid id, UploadInput input, ClaimsPrincipal user, ChatMediaPolicy policy,
        SocialDbContext db, SocialProtection protection, WalletService wallet, CancellationToken ct)
    {
        var caption = input.Caption?.Trim() ?? "";
        if (input.QuoteVersion == Guid.Empty || input.OperationId == Guid.Empty || caption.Length > 4000 ||
            ChatMediaPolicy.Limit(input.Kind) == 0 || input.Bytes < 1 || input.Bytes > ChatMediaPolicy.Limit(input.Kind))
            return SocialModule.Invalid("Choose a valid attachment size and price quote.");
        var owner = user.Identity();
        var room = await WritableRoom(db, id, owner, ct);
        if (room is null) return Results.NotFound();
        var previous = await db.Messages.AsNoTracking().SingleOrDefaultAsync(message => message.ConversationId == id &&
            message.SenderId == owner && message.ClientOperationId == input.OperationId, ct);
        if (previous is not null)
            return previous.AttachmentKind == input.Kind ? Results.Ok(new { UploadId = previous.Id, Committed = true }) :
                SocialModule.Conflict("This operation ID belongs to a different message.");
        if (!await UploadsEnabled(policy, db, ct)) return Unavailable();

        var now = SocialModule.Now;
        var pending = await db.ChatUploads.SingleOrDefaultAsync(upload => upload.ConversationId == id && upload.OwnerId == owner &&
            upload.OperationId == input.OperationId, ct);
        if (pending?.ExpiresAt > now)
            return pending.Kind == input.Kind && pending.Bytes == input.Bytes && pending.QuoteVersion == input.QuoteVersion &&
                protection.Decrypt(pending.Caption, pending.Id) == caption
                ? Reservation(pending.Id) : SocialModule.Conflict("This operation ID belongs to a different upload.");

        var price = await wallet.QuoteAsync(input.Kind!, null, ct);
        if (price.Version != input.QuoteVersion)
            return SocialModule.Conflict("The price changed. Review the updated quote and try again.");
        await MediaStorage.Cleanup(db, now, ct);
        if ((await MediaStorage.Measure(db, owner, ct)).Pending >= 4)
            return SocialModule.Conflict("Finish or cancel your pending uploads first.");
        if (!await MediaStorage.HasCapacity(db, owner, input.Bytes, policy, ct))
            return MediaStorage.StorageFull();

        var reservation = new ChatUpload
        {
            OwnerId = owner, ConversationId = id, OperationId = input.OperationId, Kind = input.Kind!,
            Bytes = input.Bytes, QuoteVersion = input.QuoteVersion, ExpiresAt = now.AddMinutes(5)
        };
        reservation.Caption = protection.Encrypt(caption, reservation.Id);
        db.ChatUploads.Add(reservation);
        return Reservation(reservation.Id);
    }

    private static async Task<IResult> Cancel(Guid id, Guid uploadId, ClaimsPrincipal user, SocialDbContext db, CancellationToken ct)
    {
        await db.ChatUploads.Where(upload => upload.Id == uploadId && upload.ConversationId == id && upload.OwnerId == user.Identity())
            .ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Commit(Guid id, Guid uploadId, HttpContext http, ChatMediaPolicy policy, SocialDbContext db,
        SocialProtection protection, WalletPayments payments, CancellationToken ct)
    {
        var owner = http.User.Identity();
        var room = await WritableRoom(db, id, owner, ct);
        if (room is null) return Results.NotFound();
        var existing = await db.Messages.AnyAsync(message => message.Id == uploadId &&
            message.SenderId == owner && message.ConversationId == id && message.AttachmentKind != null, ct);
        if (existing) return Results.Ok(new { Id = uploadId });
        if (!await UploadsEnabled(policy, db, ct)) return Unavailable();

        var now = SocialModule.Now;
        var reservation = await db.ChatUploads.SingleOrDefaultAsync(upload => upload.Id == uploadId &&
            upload.ConversationId == id && upload.OwnerId == owner && upload.ExpiresAt > now, ct);
        if (reservation is null || !http.Items.TryGetValue(PreparedKey, out var value) || value is not ValidatedMedia media)
            return Results.NotFound();
        if (await db.Messages.AnyAsync(message => message.ConversationId == id && message.SenderId == owner &&
            message.ClientOperationId == reservation.OperationId, ct))
            return SocialModule.Conflict("This operation ID belongs to a different message.");
        if (media.Bytes.Length > reservation.Bytes &&
            !await MediaStorage.HasCapacity(db, owner, media.Bytes.Length - reservation.Bytes, policy, ct))
            return MediaStorage.StorageFull();
        try
        {
            await payments.ChargeAttachmentAsync(db, owner, reservation.Id, reservation.Kind, reservation.QuoteVersion, ct);
        }
        catch (WalletProblem failure)
        {
            return Results.Problem(statusCode: failure.Status, title: failure.Message);
        }

        var expires = now.AddHours(Math.Min(policy.RetentionHours, room.RetentionHours ?? int.MaxValue));
        db.Messages.Add(new ChatMessage
        {
            Id = reservation.Id, ConversationId = id, SenderId = owner, ClientOperationId = reservation.OperationId,
            Body = reservation.Caption, CreatedAt = now, ExpiresAt = room.RetentionHours is int retention ? now.AddHours(retention) : null,
            AttachmentKind = reservation.Kind, AttachmentExpiresAt = expires
        });
        db.ChatAttachments.Add(new ChatAttachment
        {
            MessageId = reservation.Id, OwnerId = owner, ExpiresAt = expires, ContentType = media.ContentType,
            Bytes = media.Bytes.Length, Payload = protection.EncryptBytes(media.Bytes, reservation.Id)
        });
        db.ChatUploads.Remove(reservation);
        db.Track(owner, "chat-" + reservation.Kind + "-sent", now, conversationId: id);
        room.LastMessageAt = now;
        await ChatEndpoints.Broadcast(db, id, "MessageCreated", now, ct, reservation.Id, owner);
        await ChatEndpoints.QueueChatPush(db, id, owner, now, ct);
        return Results.Ok(new { Id = uploadId });
    }

    private static async Task<IResult> Content(Guid id, ClaimsPrincipal user, SocialProtection protection, HttpContext http,
        SocialDbContext db, CancellationToken ct)
    {
        var viewer = user.Identity();
        var now = SocialModule.Now;
        var item = await (from data in db.ChatAttachments.AsNoTracking()
            join message in db.Messages.AsNoTracking() on data.MessageId equals message.Id
            join member in db.Members.AsNoTracking() on message.ConversationId equals member.ConversationId
            where data.MessageId == id && data.ExpiresAt > now && member.UserId == viewer && member.LeftAt == null &&
                message.CreatedAt >= member.JoinedAt && message.DeletedAt == null &&
                (message.ExpiresAt == null || message.ExpiresAt > now) &&
                !db.Blocks.Any(block => block.OwnerId == viewer && block.BlockedId == message.SenderId ||
                    block.BlockedId == viewer && block.OwnerId == message.SenderId)
            select data).SingleOrDefaultAsync(ct);
        if (item is null) return Results.NotFound();
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return Results.File(protection.DecryptBytes(item.Payload, id), item.ContentType, enableRangeProcessing: true);
    }

    private static async Task<Conversation?> WritableRoom(SocialDbContext db, Guid id, Guid owner, CancellationToken ct)
    {
        if (!await db.ActiveMembers(id).AnyAsync(member => member.UserId == owner, ct)) return null;
        var room = await db.Conversations.FindAsync([id], ct);
        if (room is null || room.ArchivedAt != null) return null;
        return room.Kind == "direct" && await db.Blocked(owner, ChatEndpoints.DirectPeer(room, owner), ct) ? null : room;
    }

    private static IResult Reservation(Guid id) => Results.Ok(new { UploadId = id, Committed = false });

    internal static async Task<bool> UploadsEnabled(ChatMediaPolicy policy, SocialDbContext db, CancellationToken ct) =>
        policy.Enabled && !await db.PlatformPolicies.AsNoTracking().AnyAsync(settings => settings.ChatUploadsPaused, ct);
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Attachments are unavailable.");
    private sealed record UploadInput(string? Kind, int Bytes, Guid OperationId, Guid QuoteVersion, string? Caption);

    private sealed class Prepare(ChatMediaPolicy policy, SocialDbContext db) : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
        {
            if (!await UploadsEnabled(policy, db, invocation.HttpContext.RequestAborted)) return Unavailable();
            var http = invocation.HttpContext;
            var ct = http.RequestAborted;
            var owner = http.User.Identity();
            var id = invocation.GetArgument<Guid>(0);
            var uploadId = invocation.GetArgument<Guid>(1);
            if (await WritableRoom(db, id, owner, ct) is null)
                return Results.NotFound();
            var now = SocialModule.Now;
            var reservation = await db.ChatUploads.AsNoTracking().Where(upload => upload.Id == uploadId &&
                upload.OwnerId == owner && upload.ConversationId == id && upload.ExpiresAt > now)
                .Select(upload => new { upload.Kind, upload.Bytes }).SingleOrDefaultAsync(ct);
            if (reservation is null)
                return await next(invocation);
            if (http.Request.ContentLength is long length && length != reservation.Bytes)
                return SocialModule.Invalid("The attachment size differs from its reservation.");
            if (!policy.TryEnter())
                return Results.Problem(statusCode: 429, title: "Another attachment is being processed. Try again shortly.");
            try
            {
                http.Items[PreparedKey] = await ChatMediaValidation.ReadAsync(policy, reservation.Kind, reservation.Bytes, http.Request.Body, ct);
                db.ChangeTracker.Clear();
                return await next(invocation);
            }
            catch (Exception failure) when (failure is MediaInputException or JsonException or EndOfStreamException)
            {
                return SocialModule.Invalid(failure is MediaInputException ? failure.Message : "The attachment could not be read.");
            }
            catch (Exception failure) when (!ct.IsCancellationRequested && failure is OperationCanceledException or Win32Exception)
            {
                return Unavailable();
            }
            finally
            {
                policy.Exit();
            }
        }
    }
}
