using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class OperationsEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var super = endpoints.MapGroup("/api/v1/super-admin").RequireAuthorization(FcmIdentityPolicies.Super)
            .WithTags("Platform administration");
        var groups = super.MapGroup("/groups")
            .RequireAuthorization(policy => policy.RequireClaim("permission", "groups.manage"));
        groups.MapGet("", Groups);
        groups.MapGet("/{id:guid}/members", Members);
        groups.MapPost("/{id:guid}/decision", GroupDecision).AddEndpointFilter<SocialWrite>();
        groups.MapPatch("/{id:guid}/members/{memberId:guid}", MembershipDecision).AddEndpointFilter<SocialWrite>();

        var settings = super.MapGroup("/settings")
            .RequireAuthorization(policy => policy.RequireClaim("permission", "settings.manage"));
        settings.MapGet("", Settings);
        settings.MapPut("", ChangeSettings).AddEndpointFilter<SocialWrite>();
        settings.MapGet("/audit", Audit);
    }

    private static async Task<IResult> Groups(SocialDbContext db, string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid group cursor.");
        var query = db.Conversations.AsNoTracking().Where(c => c.Kind == "group");
        if (!string.IsNullOrEmpty(before))
            query = query.Where(c => c.CreatedAt < timestamp || (c.CreatedAt == timestamp && c.Id.CompareTo(id) < 0));
        var scanned = await query.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(51)
            .Select(c => new
            {
                c.Id, c.Title, c.CreatedAt, c.ArchivedAt, c.RetentionHours,
                MemberCount = db.Members.Count(m => m.ConversationId == c.Id && m.LeftAt == null)
            }).ToArrayAsync(ct);
        var page = scanned.Take(50).ToArray();
        return Results.Ok(new
        {
            Items = page,
            NextCursor = scanned.Length > 50 ? SocialModule.Cursor(page[^1].CreatedAt, page[^1].Id) : null
        });
    }

    private static async Task<IResult> Members(SocialDbContext db, IdentityDbContext identity, Guid id, CancellationToken ct)
    {
        if (!await db.Conversations.AnyAsync(c => c.Id == id && c.Kind == "group", ct))
            return Results.NotFound();
        var members = await db.ActiveMembers(id).AsNoTracking().OrderBy(m => m.JoinedAt).Take(50).ToArrayAsync(ct);
        var people = await FriendEndpoints.People(identity, members.Select(m => m.UserId).ToArray(), ct);
        return Results.Ok(members.Where(m => people.ContainsKey(m.UserId))
            .Select(m => new { User = people[m.UserId], m.Role, m.JoinedAt }));
    }

    private static async Task<IResult> GroupDecision(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, GroupInput input, CancellationToken ct)
    {
        var reason = (input.Reason ?? "").Trim();
        if (!ValidReason(reason) || input.Action is not ("archive" or "restore" or "retention")
            || !ValidRetention(input.RetentionHours))
            return SocialModule.Invalid("Choose a group action, describe why, and use a retention value of 1–168 hours or saved.");
        var room = await db.Conversations.SingleOrDefaultAsync(c => c.Id == id && c.Kind == "group", ct);
        if (room == null)
            return Results.NotFound();

        var now = SocialModule.Now;
        switch (input.Action)
        {
            case "archive":
                if (room.ArchivedAt != null)
                    return SocialModule.Conflict("This group is already archived.");
                room.ArchivedAt = now;
                await db.GroupInvitations.Where(i => i.ConversationId == id).ExecuteDeleteAsync(ct);
                break;
            case "restore":
                if (room.ArchivedAt == null)
                    return SocialModule.Conflict("This group is active.");
                if (!await db.ActiveMembers(id).AnyAsync(m => m.Role == "owner", ct))
                    return SocialModule.Conflict("Restoring a group requires an active owner.");
                room.ArchivedAt = null;
                break;
            case "retention":
                room.RetentionHours = input.RetentionHours;
                break;
        }

        await NotifyMembers(db, id, now, ct);
        await Record(db, protection, actor, "group." + input.Action, id, reason, now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> MembershipDecision(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        Guid id, Guid memberId, MemberInput input, CancellationToken ct)
    {
        var reason = (input.Reason ?? "").Trim();
        if (!ValidReason(reason) || input.Action is not ("remove" or "owner" or "admin" or "moderator" or "member"))
            return SocialModule.Invalid("Choose an action and record a reason of 12–500 characters.");

        var room = await db.Conversations.SingleOrDefaultAsync(c => c.Id == id && c.Kind == "group", ct);
        if (room == null)
            return Results.NotFound();
        var members = await db.ActiveMembers(id).OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId).ToArrayAsync(ct);
        var target = Array.Find(members, m => m.UserId == memberId);
        var owner = Array.Find(members, m => m.Role == "owner");
        if (target == null)
            return Results.NotFound();
        if (target.Role == input.Action)
            return SocialModule.Conflict("This member already has that role.");
        if (target == owner && input.Action is not ("owner" or "remove"))
            return SocialModule.Conflict("Transfer ownership before changing the owner's role.");

        var now = SocialModule.Now;
        if (input.Action == "remove")
        {
            target.LeftAt = now;
            target.Pinned = false;
            target.ReadThrough = null;
            if (target == owner)
            {
                var successor = members.Where(m => m != target).OrderByDescending(m => m.Role == "admin")
                    .ThenByDescending(m => m.Role == "moderator").FirstOrDefault();
                if (successor != null)
                    successor.Role = "owner";
                else
                    room.ArchivedAt ??= now;
            }
            await db.GroupInvitations.Where(i => i.ConversationId == id && (i.InvitedId == memberId || i.InviterId == memberId
                || members.Length == 1)).ExecuteDeleteAsync(ct);
            db.Enqueue(target.UserId, "ConversationChanged", now);
        }
        else
        {
            if (input.Action == "owner" && owner != null)
                owner.Role = "admin";
            target.Role = input.Action;
        }

        foreach (var member in members.Where(m => m.LeftAt == null))
            db.Enqueue(member.UserId, "ConversationChanged", now, id);
        await Record(db, protection, actor, "group-member." + input.Action, id,
            $"Member {memberId:D}. {reason}", now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Settings(SocialDbContext db, ChatMediaPolicy media, CancellationToken ct)
    {
        var settings = await db.PlatformPolicies.AsNoTracking().SingleOrDefaultAsync(ct) ?? new PlatformPolicy();
        return Results.Ok(SettingsView(settings, media));
    }

    private static async Task<IResult> ChangeSettings(ClaimsPrincipal actor, SocialDbContext db, SocialProtection protection,
        ChatMediaPolicy media, SettingsInput input, CancellationToken ct)
    {
        var reason = (input.Reason ?? "").Trim();
        if (!ValidReason(reason) || !ValidRetention(input.DefaultGroupRetentionHours))
            return SocialModule.Invalid("Use a documented reason and a default of 1–168 hours or saved.");

        var settings = await db.PlatformPolicies.FindAsync([PlatformPolicy.SingletonId], ct);
        if (settings == null)
        {
            settings = new PlatformPolicy();
            db.PlatformPolicies.Add(settings);
        }
        var now = SocialModule.Now;
        settings.DefaultGroupRetentionHours = input.DefaultGroupRetentionHours;
        settings.GuestAnalyticsEnabled = input.GuestAnalyticsEnabled;
        if (input.ChatUploadsPaused is bool pause) settings.ChatUploadsPaused = pause;
        settings.UpdatedAt = now;
        await Record(db, protection, actor, "settings.updated", null,
            $"Group default: {input.DefaultGroupRetentionHours?.ToString() ?? "saved"}. Guest analytics: {input.GuestAnalyticsEnabled}. Chat uploads paused: {settings.ChatUploadsPaused}. {reason}", now, ct);
        return Results.Ok(SettingsView(settings, media));
    }

    private static object SettingsView(PlatformPolicy settings, ChatMediaPolicy media) => new
    {
        settings.DefaultGroupRetentionHours, settings.GuestAnalyticsEnabled, settings.ChatUploadsPaused,
        ChatUploadStorageConfigured = media.Enabled, settings.UpdatedAt
    };

    private static async Task<IResult> Audit(SocialDbContext db, SocialProtection protection, ActivityTimeline timeline,
        long? before, CancellationToken ct)
    {
        var query = db.PlatformAudit.AsNoTracking().AsQueryable();
        if (before is long cursor)
            query = query.Where(e => e.Sequence < cursor);
        var scanned = await query.OrderByDescending(e => e.Sequence).Take(51).ToArrayAsync(ct);
        var page = scanned.Take(50).ToArray();
        var names = await timeline.NamesAsync(page.Select(entry => entry.ActorId), Guid.Empty, elevated: true, ct);
        var integrity = scanned.Select((e, index) => e.Hash == protection.AuditHash(e)
            && (index + 1 < scanned.Length ? e.PreviousHash == scanned[index + 1].Hash : e.Sequence != 1 || e.PreviousHash.Length == 0)).All(x => x);
        return Results.Ok(new
        {
            Integrity = integrity,
            Items = page.Select(e => new { e.Sequence, e.Action, e.TargetId, e.ActorId, e.SessionId, e.CreatedAt,
                ActorName = names.GetValueOrDefault(e.ActorId), Reason = protection.Decrypt(e.EncryptedDetail, Guid.Empty), e.PreviousHash, e.Hash }),
            NextCursor = scanned.Length > 50 ? (long?)page[^1].Sequence : null
        });
    }

    internal static async Task<bool> GuestAnalyticsEnabled(SocialDbContext db, CancellationToken ct) =>
        await db.PlatformPolicies.AsNoTracking().Select(p => (bool?)p.GuestAnalyticsEnabled).SingleOrDefaultAsync(ct) ?? true;

    internal static bool ValidRetention(int? hours) => hours is null or (>= 1 and <= 168);

    private static bool ValidReason(string reason) => reason.Length is >= 12 and <= 500;

    private static async Task NotifyMembers(SocialDbContext db, Guid room, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var member in await db.ActiveMembers(room).Select(m => m.UserId).ToArrayAsync(ct))
            db.Enqueue(member, "ConversationChanged", now, room);
    }

    internal static async Task Record(SocialDbContext db, SocialProtection protection, ClaimsPrincipal actor, string action,
        Guid? target, string detail, DateTimeOffset now, CancellationToken ct)
    {
        var previous = await db.PlatformAudit.AsNoTracking().OrderByDescending(a => a.Sequence).FirstOrDefaultAsync(ct);
        var entry = new PlatformAuditEntry
        {
            Sequence = (previous?.Sequence ?? 0) + 1, ActorId = actor.Identity(),
            SessionId = Guid.Parse(actor.FindFirstValue("session_id")!), Action = action, TargetId = target,
            CreatedAt = now, PreviousHash = previous?.Hash ?? "", EncryptedDetail = protection.Encrypt(detail, Guid.Empty)
        };
        entry.Hash = protection.AuditHash(entry);
        db.PlatformAudit.Add(entry);
    }

    private sealed record GroupInput(string? Action, int? RetentionHours, string? Reason);
    private sealed record MemberInput(string? Action, string? Reason);
    private sealed record SettingsInput(int? DefaultGroupRetentionHours, bool GuestAnalyticsEnabled, string? Reason,
        bool? ChatUploadsPaused = null);
}
