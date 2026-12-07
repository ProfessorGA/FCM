using System.Security.Claims;
using FluentValidation;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class ChatEndpoints
{
    private static readonly string[] AllowedEmoji = ["👍", "❤️", "😂", "😮", "😢", "🎉", "🔥", "🙌", "👀", "✅"];

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/conversations", List);
        api.MapGet("/conversations/unread", Unread);
        api.MapGet("/conversations/events", Events);
        api.MapPost("/conversations/direct", CreateDirect);
        api.MapGet("/conversations/{id:guid}/messages", History);
        api.MapPost("/conversations/{id:guid}/messages", Send).RequireRateLimiting("social-write");
        api.MapPost("/conversations/{id:guid}/read", Read);
        api.MapPut("/conversations/{id:guid}/preferences", Pin);
        api.MapPatch("/messages/{id:guid}", Edit);
        api.MapDelete("/messages/{id:guid}", Delete);
        api.MapPost("/messages/{id:guid}/reactions", React);
        api.MapPost("/groups", CreateGroup);
        api.MapPost("/groups/{id:guid}/invitations", Invite);
        api.MapGet("/groups/invitations", Invitations);
        api.MapPost("/groups/invitations/{id:guid}", ResolveInvitation);
        api.MapGet("/groups/{id:guid}/members", Members);
        api.MapDelete("/groups/{id:guid}/members/{memberId:guid}", LeaveOrRemove);
        api.MapPatch("/groups/{id:guid}/members/{memberId:guid}", SetRole);
        api.MapPut("/conversations/{id:guid}/retention", SetRetention);
    }

    private static async Task<IResult> List(
        ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity, SocialProtection protection, CancellationToken ct)
    {
        var own = user.Identity();
        var now = SocialModule.Now;
        var memberships = await (from member in db.Members.AsNoTracking()
            join room in db.Conversations.AsNoTracking() on member.ConversationId equals room.Id
            where member.UserId == own && member.LeftAt == null
            orderby member.Pinned descending, room.LastMessageAt descending, room.Id
            select new { member, room }).Take(100).ToArrayAsync(ct);

        var peers = memberships.Where(x => x.room.Kind == "direct")
            .Select(x => DirectPeer(x.room, own)).Distinct().ToArray();
        var people = await FriendEndpoints.People(identity, peers, ct);
        var membershipIds = memberships.Select(x => x.room.Id).ToArray();
        var previewRows = await db.Messages.AsNoTracking()
            .Where(m => membershipIds.Contains(m.ConversationId) && m.DeletedAt == null && (m.ExpiresAt == null || m.ExpiresAt > now))
            .GroupBy(m => m.ConversationId).Select(g => g.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).First())
            .ToDictionaryAsync(m => m.ConversationId, ct);
        var unread = await UnreadMessages(db, own, now).Where(m => membershipIds.Contains(m.ConversationId))
            .GroupBy(m => m.ConversationId).Select(group => new { Id = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Id, row => row.Count, ct);

        return Results.Ok(memberships.Select(x =>
        {
            var room = x.room;
            var title = room.Kind == "direct"
                ? people.GetValueOrDefault(DirectPeer(room, own))?.DisplayName ?? "Direct chat"
                : room.Title;
            var last = previewRows.GetValueOrDefault(room.Id);
            var preview = last is not null && last.CreatedAt >= x.member.JoinedAt
                ? last.Body.Length == 28 && last.AttachmentKind is { } kind
                    ? kind switch { "photo" => "Photo", "audio" => "Voice recording", _ => "Video" }
                    : protection.Decrypt(last.Body, last.Id)
                : null;
            return new
            {
                room.Id, Title = title, room.Kind, PeerId = room.Kind == "direct" ? (Guid?)DirectPeer(room, own) : null,
                IsPinned = x.member.Pinned, UnreadCount = unread.GetValueOrDefault(room.Id),
                LastMessageAt = preview == null ? (DateTimeOffset?)null : last?.CreatedAt, LastMessage = preview,
                room.RetentionHours, room.ArchivedAt, x.member.Role
            };
        }));
    }

    internal static IQueryable<ChatMessage> UnreadMessages(SocialDbContext db, Guid userId, DateTimeOffset now) =>
        from member in db.Members.AsNoTracking()
        join message in db.Messages.AsNoTracking() on member.ConversationId equals message.ConversationId
        where member.UserId == userId && member.LeftAt == null && message.SenderId != userId
            && message.DeletedAt == null && (message.ExpiresAt == null || message.ExpiresAt > now)
            && message.CreatedAt >= member.JoinedAt && (member.ReadThrough == null || message.CreatedAt > member.ReadThrough)
        select message;

    private static async Task<IResult> Unread(ClaimsPrincipal user, SocialDbContext db, Guid? conversationId, Guid? messageId,
        bool? includeExpiry, CancellationToken ct)
    {
        var now = SocialModule.Now;
        var unread = UnreadMessages(db, user.Identity(), now);
        var totals = await (from message in unread
            join room in db.Conversations.AsNoTracking() on message.ConversationId equals room.Id
            group message by room.Kind into chats
            select new
            {
                Kind = chats.Key,
                Count = chats.Count(),
                NextExpiry = chats.Min(message => message.ExpiresAt),
                InConversation = chats.Count(message => message.ConversationId == conversationId),
                MatchesMessage = chats.Count(message => message.Id == messageId)
            }).ToArrayAsync(ct);
        var nextExpiry = totals.Min(row => row.NextExpiry);
        var result = new Dictionary<string, object>
        {
            ["total"] = totals.Sum(row => row.Count),
            ["direct"] = totals.FirstOrDefault(row => row.Kind == "direct")?.Count ?? 0,
            ["group"] = totals.FirstOrDefault(row => row.Kind == "group")?.Count ?? 0
        };
        if (conversationId.HasValue) result["conversationUnread"] = totals.Sum(row => row.InConversation);
        if (messageId.HasValue) result["messageUnread"] = totals.Any(row => row.MatchesMessage > 0);
        if (includeExpiry == true && nextExpiry is DateTimeOffset expires)
            result["refreshInSeconds"] = Math.Ceiling((expires - now).TotalSeconds);
        return Results.Ok(result);
    }

    private static async Task<IResult> CreateDirect(
        ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity, DirectBody input, CancellationToken ct)
    {
        var own = user.Identity();
        if (own == input.UserId || await db.Blocked(own, input.UserId, ct)
            || !await identity.DiscoverableAccounts().AnyAsync(a => a.Id == input.UserId, ct))
            return Results.NotFound();
        var (left, right) = SocialModule.Pair(own, input.UserId);
        if (await db.Friendships.FindAsync([left, right], ct) == null)
            return Results.Problem("Add each other as friends to start a direct chat.", statusCode: 403);
        var existing = await db.Conversations.AsNoTracking()
            .Where(r => r.DirectLeftId == left && r.DirectRightId == right).Select(r => (Guid?)r.Id).SingleOrDefaultAsync(ct);
        if (existing is Guid id)
            return Results.Ok(new { Id = id });
        var now = SocialModule.Now;
        var room = new Conversation
        {
            Kind = "direct", DirectLeftId = left, DirectRightId = right, CreatedBy = own,
            CreatedAt = now, LastMessageAt = now
        };
        db.Conversations.Add(room);
        db.Members.AddRange(Member(room.Id, own, "member", now), Member(room.Id, input.UserId, "member", now));
        db.Enqueue(input.UserId, "ConversationChanged", now, room.Id);
        return Results.Created($"/api/v1/conversations/{room.Id}", new { room.Id });
    }

    private static async Task<IResult> History(
        ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity, SocialProtection protection,
        Guid id, string? before, string? q, CancellationToken ct)
    {
        var member = await db.ActiveMembers(id).AsNoTracking().SingleOrDefaultAsync(a => a.UserId == user.Identity(), ct);
        return member is null
            ? Results.NotFound()
            : await HistoryPage(db, identity, protection, id, user.Identity(), member.JoinedAt, before, q, ct, member);
    }

    internal static async Task<IResult> HistoryPage(
        SocialDbContext db, IdentityDbContext identity, SocialProtection protection, Guid id, Guid viewer,
        DateTimeOffset joined, string? before, string? q, CancellationToken ct, ConversationMember? member = null)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var messageId) || q?.Length > 100)
            return SocialModule.Invalid("Invalid cursor or search term.");
        var now = SocialModule.Now;
        var query = db.Messages.AsNoTracking().Where(m =>
            m.ConversationId == id && m.CreatedAt >= joined && (m.ExpiresAt == null || m.ExpiresAt > now));
        if (!string.IsNullOrEmpty(before))
            query = query.Where(m => m.CreatedAt < timestamp || (m.CreatedAt == timestamp && m.Id.CompareTo(messageId) < 0));
        var term = (q ?? "").Trim();
        var limit = term.Length == 0 ? 40 : 200;
        var scanned = await query.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(limit + 1).ToArrayAsync(ct);
        var window = scanned.Take(limit).ToArray();
        var rows = term.Length == 0 ? window : window
            .Where(m => m.DeletedAt == null && protection.Decrypt(m.Body, m.Id).Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var items = await FormatMessages(rows, viewer, db, identity, protection, ct, member);
        return Results.Ok(new
        {
            Items = items,
            NextCursor = scanned.Length > limit ? SocialModule.Cursor(window[^1].CreatedAt, window[^1].Id) : null
        });
    }

    private static async Task<IResult> Send(
        ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity, SocialProtection protection,
        WalletPayments payments, Guid id, MessageInput input, CancellationToken ct)
    {
        var validation = await MessageValidation.Instance.ValidateAsync(input, ct);
        if (!validation.IsValid)
            return Results.ValidationProblem(validation.ToDictionary());
        var own = user.Identity();
        var member = await db.ActiveMembers(id).SingleOrDefaultAsync(m => m.UserId == own, ct);
        var room = await db.Conversations.FindAsync([id], ct);
        if (member == null || room == null)
            return Results.NotFound();
        var existing = await db.Messages.SingleOrDefaultAsync(m => m.ConversationId == id
            && m.SenderId == own && m.ClientOperationId == input.ClientOperationId, ct);
        if (existing != null)
        {
            if (existing.CreatedAt < member.JoinedAt)
                return SocialModule.Conflict("This operation predates your current membership.");
            var original = await FormatMessages([existing], own, db, identity, protection, ct);
            return Results.Ok(original[0]);
        }
        if (room.Kind == "direct" && await db.Blocked(own, DirectPeer(room, own), ct))
            return Results.Problem("This conversation is currently read only.", statusCode: 403);

        if (room.ArchivedAt != null)
            return SocialModule.Conflict("This group is archived.");
        var now = SocialModule.Now;
        if (input.ReplyToId is Guid reply && !await db.Messages.AnyAsync(m => m.Id == reply && m.ConversationId == id
            && m.CreatedAt >= member.JoinedAt && m.DeletedAt == null && (m.ExpiresAt == null || m.ExpiresAt > now), ct))
            return SocialModule.Invalid("The selected message is unavailable.");
        var message = new ChatMessage
        {
            SenderId = own, ConversationId = id, ClientOperationId = input.ClientOperationId, ReplyToId = input.ReplyToId,
            CreatedAt = now, ExpiresAt = room.RetentionHours is int retention ? now.AddHours(retention) : null
        };
        var body = input.Body!.Trim();
        try
        {
            await payments.ChargeMessageAsync(db, own, message.Id, body, input.QuoteVersion, ct);
        }
        catch (WalletProblem failure)
        {
            return Results.Problem(statusCode: failure.Status, title: failure.Message);
        }
        message.Body = protection.Encrypt(body, message.Id);
        db.Messages.Add(message);
        room.LastMessageAt = now;
        db.Track(own, "chat-message-sent", now, conversationId: id);
        await Broadcast(db, id, "MessageCreated", now, ct, message.Id, own);
        await QueueChatPush(db, id, own, now, ct);
        var people = await FriendEndpoints.People(identity, [own], ct);
        return Results.Created($"/api/v1/conversations/{id}/messages", Format(message, people, [], own, false, false, protection));
    }

    private static async Task<IResult> Edit(
        ClaimsPrincipal user, SocialDbContext db, SocialProtection protection, WalletPayments payments,
        Guid id, EditInput input, CancellationToken ct)
    {
        var body = (input.Body ?? "").Trim();
        if (body.Length is 0 or > 4000)
            return SocialModule.Invalid("Write between 1 and 4,000 characters.");
        var own = user.Identity();
        var message = await MutableMessage(db, id, own, ct);
        if (message == null || message.SenderId != own || message.DeletedAt != null)
            return Results.NotFound();
        var room = await db.Conversations.FindAsync([message.ConversationId], ct);
        if (room?.ArchivedAt != null)
            return SocialModule.Conflict("This group is archived.");
        if (room?.Kind == "direct" && await db.Blocked(own, DirectPeer(room, own), ct))
            return Results.Problem("This conversation is currently read only.", statusCode: 403);
        var now = SocialModule.Now;
        var previous = protection.Decrypt(message.Body, id);
        if (previous == body)
            return Results.NoContent();
        var edit = new MessageEdit { MessageId = id, CreatedAt = now };
        try
        {
            await payments.ChargeEditAsync(db, own, id, edit.Id, body, previous, input.QuoteVersion, ct);
        }
        catch (WalletProblem failure)
        {
            return Results.Problem(statusCode: failure.Status, title: failure.Message);
        }
        edit.PreviousBody = protection.Encrypt(previous, edit.Id);
        db.MessageEdits.Add(edit);
        message.Body = protection.Encrypt(body, id);
        message.EditedAt = now;
        db.Track(own, "chat-message-edited", now, conversationId: message.ConversationId);
        await Broadcast(db, message.ConversationId, "MessageUpdated", now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Delete(ClaimsPrincipal user, SocialDbContext db, Guid id, CancellationToken ct)
    {
        var own = user.Identity();
        var message = await MutableMessage(db, id, own, ct);
        if (message is null)
            return Results.NotFound();
        var mayModerate = await db.ActiveMembers(message.ConversationId)
            .AnyAsync(m => m.UserId == own && (m.Role == "owner" || m.Role == "admin" || m.Role == "moderator"), ct);
        if (message.SenderId != own && !mayModerate)
            return Results.NotFound();
        if (message.DeletedAt == null)
        {
            var now = SocialModule.Now;
            message.Body = [];
            message.DeletedAt = now;
            db.Track(own, "chat-message-deleted", now, conversationId: message.ConversationId);
            await db.ChatAttachments.Where(data => data.MessageId == id).ExecuteDeleteAsync(ct);
            await db.MessageEdits.Where(e => e.MessageId == id).ExecuteDeleteAsync(ct);
            await db.Reactions.Where(r => r.MessageId == id).ExecuteDeleteAsync(ct);
            await Broadcast(db, message.ConversationId, "MessageDeleted", now, ct);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> React(
        ClaimsPrincipal user, SocialDbContext db, Guid id, ReactionInput input, CancellationToken ct)
    {
        if (input.Emoji == null || !AllowedEmoji.Contains(input.Emoji))
            return SocialModule.Invalid("Choose an available reaction.");
        var own = user.Identity();
        var message = await MutableMessage(db, id, own, ct);
        if (message == null || message.DeletedAt != null)
            return Results.NotFound();
        var room = await db.Conversations.FindAsync([message.ConversationId], ct);
        if (room?.ArchivedAt != null)
            return SocialModule.Conflict("This group is archived.");
        if (room?.Kind == "direct" && await db.Blocked(own, DirectPeer(room, own), ct))
            return Results.Problem("This conversation is currently read only.", statusCode: 403);

        var reaction = await db.Reactions.FindAsync([id, own, input.Emoji], ct);
        if (reaction == null)
            db.Reactions.Add(new MessageReaction { MessageId = id, UserId = own, Emoji = input.Emoji });
        else
            db.Reactions.Remove(reaction);
        await Broadcast(db, message.ConversationId, "ReactionChanged", SocialModule.Now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Read(ClaimsPrincipal user, SocialDbContext db, Guid id, ReadInput? input, CancellationToken ct)
    {
        var own = user.Identity();
        var member = await db.ActiveMembers(id).SingleOrDefaultAsync(m => m.UserId == own, ct);
        if (member == null)
            return Results.NotFound();
        var visible = db.Messages.Where(m => m.ConversationId == id && m.CreatedAt >= member.JoinedAt);
        DateTimeOffset? visibleThrough;
        if (input?.ThroughMessageId is Guid through)
        {
            visibleThrough = await visible.Where(m => m.Id == through).Select(m => (DateTimeOffset?)m.CreatedAt).SingleOrDefaultAsync(ct);
            if (visibleThrough == null) return Results.NotFound();
        }
        else
            visibleThrough = await visible.MaxAsync(m => (DateTimeOffset?)m.CreatedAt, ct);
        if (visibleThrough != null && (member.ReadThrough == null || visibleThrough > member.ReadThrough))
        {
            member.ReadThrough = visibleThrough;
            await Broadcast(db, id, "ReadReceiptUpdated", SocialModule.Now, ct);
        }
        return Results.NoContent();
    }

    private static async Task<IResult> Pin(ClaimsPrincipal user, SocialDbContext db, Guid id, PinInput input, CancellationToken ct)
    {
        var member = await db.ActiveMembers(id).SingleOrDefaultAsync(m => m.UserId == user.Identity(), ct);
        if (member == null)
            return Results.NotFound();
        member.Pinned = input.Pinned;
        return Results.NoContent();
    }

    private static async Task<IResult> Events(ClaimsPrincipal user, SocialDbContext db, long? after, CancellationToken ct)
    {
        if (after < 0)
            return SocialModule.Invalid("Invalid event cursor.");
        var own = user.Identity();
        var events = await db.DeliveryEvents.AsNoTracking()
            .Where(e => e.UserId == own && e.Sequence > (after ?? 0)).OrderBy(e => e.Sequence).Take(101).ToArrayAsync(ct);
        var scanned = events.Take(100).ToArray();
        var refs = scanned.Where(e => e.ConversationId != null).Select(e => e.ConversationId!.Value).Distinct().ToArray();
        var permitted = (await db.Members.AsNoTracking().Where(m => m.UserId == own && m.LeftAt == null
            && refs.Contains(m.ConversationId)).Select(m => m.ConversationId).ToArrayAsync(ct)).ToHashSet();

        return Results.Ok(new
        {
            Items = scanned.Where(e => e.ConversationId == null || permitted.Contains(e.ConversationId.Value))
                .Select(e => new { e.Sequence, e.Kind, e.ConversationId, e.CreatedAt, Version = 1 }),
            NextCursor = scanned.LastOrDefault()?.Sequence ?? after ?? 0,
            HasMore = events.Length > 100
        });
    }

    private static Task<ChatMessage?> MutableMessage(SocialDbContext db, Guid id, Guid user, CancellationToken ct)
    {
        var now = SocialModule.Now;
        return (from m in db.Messages
            join member in db.Members on m.ConversationId equals member.ConversationId
            where m.Id == id && member.UserId == user && member.LeftAt == null && m.CreatedAt >= member.JoinedAt
                && (m.ExpiresAt == null || m.ExpiresAt > now)
            select m).SingleOrDefaultAsync(ct);
    }

    internal static Guid DirectPeer(Conversation room, Guid own) =>
        (room.DirectLeftId == own ? room.DirectRightId : room.DirectLeftId) ?? Guid.Empty;

    internal static async Task Broadcast(SocialDbContext db, Guid conversation, string kind, DateTimeOffset now, CancellationToken ct,
        Guid? referenceId = null, Guid? senderId = null)
    {
        foreach (var member in await db.ActiveMembers(conversation).Select(m => m.UserId).ToArrayAsync(ct))
            db.Enqueue(member, kind, now, conversation, member == senderId ? null : referenceId);
    }

    internal static async Task QueueChatPush(SocialDbContext db, Guid conversation, Guid sender, DateTimeOffset now, CancellationToken ct)
    {
        var recent = now.AddMinutes(-1);
        var recipients = await (from member in db.ActiveMembers(conversation)
            join preference in db.PushPreferences on member.UserId equals preference.UserId
            where member.UserId != sender && preference.Messages
                && db.PushSubscriptions.Any(p => p.UserId == member.UserId)
                && !db.PushQueue.Any(p => p.UserId == member.UserId && p.Category == "messages" && p.CreatedAt > recent)
            select member.UserId).ToArrayAsync(ct);
        foreach (var recipient in recipients)
            db.PushQueue.Add(new PushJob { UserId = recipient, Category = "messages", ConversationId = conversation,
                CreatedAt = now, NextAttemptAt = now });
    }

    private static async Task<MessageDto[]> FormatMessages(
        ChatMessage[] rows, Guid viewer, SocialDbContext db, IdentityDbContext identity, SocialProtection protection,
        CancellationToken ct, ConversationMember? member = null)
    {
        if (rows.Length == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToArray();
        var users = await FriendEndpoints.People(identity, rows.Select(r => r.SenderId).Distinct().ToArray(), ct);
        var reactions = (await db.Reactions.AsNoTracking().Where(r => ids.Contains(r.MessageId)).ToArrayAsync(ct))
            .ToLookup(r => r.MessageId);
        var readThrough = await db.ActiveMembers(rows[0].ConversationId).Where(m => m.UserId != viewer)
            .MaxAsync(m => m.ReadThrough, ct);
        return rows.Select(r => Format(r, users, reactions[r.Id], viewer,
            r.SenderId == viewer && r.CreatedAt <= readThrough,
            member != null && r.SenderId != viewer && r.DeletedAt == null &&
                (member.ReadThrough == null || r.CreatedAt > member.ReadThrough), protection)).ToArray();
    }

    private static MessageDto Format(ChatMessage row, IReadOnlyDictionary<Guid, PersonDto> people,
        IEnumerable<MessageReaction> reactions, Guid viewer, bool read, bool unread, SocialProtection protection) =>
        new(row.Id, row.ConversationId, row.SenderId, people.GetValueOrDefault(row.SenderId)?.DisplayName ?? "Member",
            row.DeletedAt != null || row.ExpiresAt <= SocialModule.Now ? "" : protection.Decrypt(row.Body, row.Id), row.CreatedAt,
            row.EditedAt, row.DeletedAt, row.ReplyToId, row.ClientOperationId,
            reactions.GroupBy(r => r.Emoji).Select(g => new ReactionDto(g.Key, g.Count(), g.Any(r => r.UserId == viewer))).ToArray(), read, unread,
            row.AttachmentKind, row.AttachmentExpiresAt);

    private static ConversationMember Member(Guid room, Guid user, string role, DateTimeOffset now) =>
        new() { ConversationId = room, UserId = user, Role = role, JoinedAt = now };

    private static async Task<IResult> CreateGroup(
        ClaimsPrincipal user, SocialDbContext db, GroupInput input, CancellationToken ct)
    {
        var own = user.Identity();
        var title = (input.Title ?? "").Trim();
        var invited = (input.MemberIds ?? []).Distinct().Where(i => i != own).ToArray();
        if (title.Length is < 2 or > 80 || invited.Length > 20 || !OperationsEndpoints.ValidRetention(input.RetentionHours))
            return SocialModule.Invalid("Use a 2–80 character name, up to 20 friends, and an expiry of 1–168 hours.");
        if (await db.ActiveGroupsOwned(own, ct) >= 30)
            return SocialModule.Conflict("You already own 30 groups.");
        foreach (var id in invited)
        {
            var (left, right) = SocialModule.Pair(own, id);
            if (await db.Friendships.FindAsync([left, right], ct) is null)
                return SocialModule.Invalid("Group invitations can be sent to friends.");
        }
        var now = SocialModule.Now;
        var retention = input.UseSystemDefault
            ? await db.PlatformPolicies.AsNoTracking().Select(p => p.DefaultGroupRetentionHours).SingleOrDefaultAsync(ct)
            : input.RetentionHours;
        var room = new Conversation
        {
            Title = title, Kind = "group", CreatedBy = own, CreatedAt = now, LastMessageAt = now, RetentionHours = retention
        };
        db.Conversations.Add(room);
        db.Members.Add(Member(room.Id, own, "owner", now));
        foreach (var id in invited)
            AddGroupInvite(db, room.Id, own, id, now);
        db.Track(own, "group-created", now, conversationId: room.Id);
        return Results.Created($"/api/v1/groups/{room.Id}", new { room.Id });
    }

    private static Task<int> ActiveGroupsOwned(this SocialDbContext db, Guid user, CancellationToken ct) =>
        db.Members.CountAsync(m => m.UserId == user && m.Role == "owner" && m.LeftAt == null, ct);

    private static async Task<IResult> Invite(ClaimsPrincipal user, SocialDbContext db, Guid id, DirectBody input, CancellationToken ct)
    {
        var own = user.Identity();
        if (!await db.ActiveMembers(id).AnyAsync(m => m.UserId == own && (m.Role == "owner" || m.Role == "admin"), ct))
            return Results.NotFound();
        if (await db.Conversations.AnyAsync(c => c.Id == id && c.ArchivedAt != null, ct))
            return SocialModule.Conflict("This group is archived.");
        var (left, right) = SocialModule.Pair(own, input.UserId);
        if (input.UserId == own || await db.Friendships.FindAsync([left, right], ct) is null)
            return SocialModule.Invalid("Group invitations can be sent to friends.");
        var now = SocialModule.Now;
        if (await db.ActiveMembers(id).AnyAsync(m => m.UserId == input.UserId, ct))
            return Results.NoContent();
        var existing = await db.GroupInvitations.SingleOrDefaultAsync(i => i.ConversationId == id && i.InvitedId == input.UserId, ct);
        if (existing == null)
            AddGroupInvite(db, id, own, input.UserId, now);
        else if (existing.ExpiresAt <= now)
        {
            existing.ExpiresAt = now.AddDays(7);
            existing.InviterId = own;
            db.Notify(input.UserId, "group-invitation", existing.Id, now);
            db.Enqueue(input.UserId, "NotificationCreated", now);
        }
        return Results.NoContent();
    }

    private static void AddGroupInvite(SocialDbContext db, Guid room, Guid sender, Guid recipient, DateTimeOffset now)
    {
        var invite = new GroupInvitation { ConversationId = room, InviterId = sender, InvitedId = recipient, ExpiresAt = now.AddDays(7) };
        db.GroupInvitations.Add(invite);
        db.Notify(recipient, "group-invitation", invite.Id, now);
        db.Enqueue(recipient, "NotificationCreated", now);
    }

    private static async Task<IResult> Invitations(ClaimsPrincipal user, SocialDbContext db, CancellationToken ct)
    {
        var own = user.Identity();
        var now = SocialModule.Now;
        return Results.Ok(await (from invite in db.GroupInvitations.AsNoTracking()
            join room in db.Conversations on invite.ConversationId equals room.Id
            where invite.InvitedId == own && invite.ExpiresAt > now
            orderby invite.ExpiresAt descending
            select new { invite.Id, invite.ConversationId, room.Title, invite.ExpiresAt }).Take(50).ToArrayAsync(ct));
    }

    private static async Task<IResult> ResolveInvitation(ClaimsPrincipal user, SocialDbContext db, Guid id, InviteInput input, CancellationToken ct)
    {
        var own = user.Identity();
        var now = SocialModule.Now;
        var invite = await db.GroupInvitations.SingleOrDefaultAsync(i => i.Id == id && i.InvitedId == own && i.ExpiresAt > now, ct);
        if (invite == null)
            return Results.NotFound();
        if (input.Accept)
        {
            if (await db.ActiveMembers(invite.ConversationId).CountAsync(ct) >= 50)
                return SocialModule.Conflict("This group already has 50 members.");
            if (await db.Blocked(own, invite.InviterId, ct))
                return Results.NotFound();
            var current = await db.Members.FindAsync([invite.ConversationId, own], ct);
            if (current == null)
                db.Members.Add(Member(invite.ConversationId, own, "member", now));
            else
            {
                current.JoinedAt = now;
                current.LeftAt = null;
                current.ReadThrough = null;
                current.Role = "member";
            }
        }
        db.GroupInvitations.Remove(invite);
        db.Enqueue(own, "ConversationChanged", now, input.Accept ? invite.ConversationId : null);
        return Results.NoContent();
    }

    private static async Task<IResult> Members(ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity, Guid id, CancellationToken ct)
    {
        var members = await db.ActiveMembers(id).AsNoTracking().OrderBy(m => m.JoinedAt).Take(50).ToArrayAsync(ct);
        if (!members.Any(m => m.UserId == user.Identity()))
            return Results.NotFound();
        var people = await FriendEndpoints.People(identity, members.Select(m => m.UserId).ToArray(), ct);
        return Results.Ok(members.Where(m => people.ContainsKey(m.UserId)).Select(m => new
        {
            User = people[m.UserId], m.Role, m.JoinedAt
        }));
    }

    private static async Task<IResult> LeaveOrRemove(ClaimsPrincipal user, SocialDbContext db, Guid id, Guid memberId, CancellationToken ct)
    {
        var own = user.Identity();
        var list = await db.ActiveMembers(id).OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId).ToListAsync(ct);
        var caller = list.Find(m => m.UserId == own);
        var target = list.Find(m => m.UserId == memberId);
        var room = await db.Conversations.FindAsync([id], ct);
        if (room?.Kind != "group" || caller == null || target == null)
            return Results.NotFound();
        if (own != memberId && caller.Role != "owner" && !(caller.Role == "admin" && target.Role is "member" or "moderator"))
            return Results.Problem(statusCode: 403);
        var now = SocialModule.Now;
        if (target.Role == "owner")
        {
            var successor = list.Where(m => m.UserId != memberId)
                .OrderByDescending(m => m.Role == "admin").ThenByDescending(m => m.Role == "moderator").FirstOrDefault();
            if (successor == null)
                await db.GroupInvitations.Where(i => i.ConversationId == id).ExecuteDeleteAsync(ct);
            else
                successor.Role = "owner";
        }
        target.LeftAt = now;
        db.Enqueue(target.UserId, "ConversationChanged", now);
        foreach (var remaining in list.Where(m => m.UserId != memberId))
            db.Enqueue(remaining.UserId, "ConversationChanged", now, id);
        return Results.NoContent();
    }

    private static async Task<IResult> SetRole(ClaimsPrincipal user, SocialDbContext db, Guid id, Guid memberId, RoleInput input, CancellationToken ct)
    {
        var own = user.Identity();
        if (own == memberId || input.Role is not ("admin" or "moderator" or "member"))
            return SocialModule.Invalid("Choose a role for another group member.");
        if (!await db.ActiveMembers(id).AnyAsync(m => m.UserId == own && m.Role == "owner", ct))
            return Results.NotFound();
        var target = await db.ActiveMembers(id).SingleOrDefaultAsync(m => m.UserId == memberId, ct);
        if (target == null)
            return Results.NotFound();
        target.Role = input.Role;
        await Broadcast(db, id, "ConversationChanged", SocialModule.Now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetRetention(ClaimsPrincipal user, SocialDbContext db, Guid id, RetentionInput input, CancellationToken ct)
    {
        if (!OperationsEndpoints.ValidRetention(input.RetentionHours))
            return SocialModule.Invalid("Choose a retention window from 1 to 168 hours or select saved.");
        var own = user.Identity();
        var room = await db.Conversations.FindAsync([id], ct);
        var member = await db.ActiveMembers(id).SingleOrDefaultAsync(m => m.UserId == own, ct);
        if (room == null || member == null)
            return Results.NotFound();
        if (room.ArchivedAt != null)
            return SocialModule.Conflict("This group is archived.");
        if (room.Kind == "group" ? member.Role != "owner" : room.CreatedBy != own)
            return Results.Problem(statusCode: 403);
        room.RetentionHours = input.RetentionHours;
        await Broadcast(db, id, "ConversationChanged", SocialModule.Now, ct);
        return Results.NoContent();
    }

    private sealed record DirectBody(Guid UserId);
    private sealed record GroupInput(string? Title, Guid[]? MemberIds, int? RetentionHours, bool UseSystemDefault);
    private sealed record MessageInput(string? Body, Guid ClientOperationId, Guid? ReplyToId, Guid? QuoteVersion = null);
    private sealed record EditInput(string? Body, Guid? QuoteVersion = null);
    private sealed record ReactionInput(string? Emoji);
    private sealed record PinInput(bool Pinned);
    private sealed record ReadInput(Guid? ThroughMessageId);
    private sealed record InviteInput(bool Accept);
    private sealed record RoleInput(string? Role);
    private sealed record RetentionInput(int? RetentionHours);

    private sealed class MessageValidation : AbstractValidator<MessageInput>
    {
        public static MessageValidation Instance { get; } = new();
        private MessageValidation()
        {
            RuleFor(x => x.ClientOperationId).NotEmpty();
            RuleFor(x => x.Body).NotEmpty().MaximumLength(4000);
        }
    }

    private sealed record ReactionDto(string Emoji, int Count, bool Mine);
    private sealed record MessageDto(Guid Id, Guid ConversationId, Guid SenderId, string SenderName, string Body,
        DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, DateTimeOffset? DeletedAt, Guid? ReplyToId,
        Guid ClientOperationId, ReactionDto[] Reactions, bool IsRead, bool IsUnread, string? AttachmentKind, DateTimeOffset? AttachmentExpiresAt);
}
