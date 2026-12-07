using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Domain.Games;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Api.Social;

internal static class SocialAdminEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/v1/admin").RequireAuthorization(FcmIdentityPolicies.Admin);
        admin.MapGet("/overview", Overview);
        admin.MapGet("/support", Support);
        admin.MapGet("/health", Health);
        var elevated = endpoints.MapGroup("/api/v1/super-admin").RequireAuthorization(FcmIdentityPolicies.Super);
        elevated.MapPost("/conversations/{id:guid}/review", Review).AddEndpointFilter<SocialWrite>();
        elevated.MapGet("/users/{id:guid}/investigation", Investigate);
        elevated.MapGet("/audit", Audit);
        elevated.MapGet("/support/{id:guid}", SupportDetails);
        elevated.MapPatch("/support/{id:guid}", ResolveSupport).AddEndpointFilter<SocialWrite>();
    }

    private static async Task<IResult> Overview(IdentityDbContext identity, SocialDbContext db, PresenceTracker presence, CancellationToken ct)
    {
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        var active = await identity.Sessions.Where(s => s.CreatedAt >= today &&
                identity.Accounts.Any(a => a.Id == s.AccountId && a.Mode == "main"))
            .Select(s => s.AccountId).Distinct().CountAsync(ct);
        var live = presence.Counts();
        return Results.Ok(new
        {
            Users = await identity.Accounts.CountAsync(a => a.Mode == "main", ct),
            Pending = await identity.Accounts.CountAsync(a => a.Mode == "main" && a.Status == "pending", ct),
            Conversations = await db.Conversations.CountAsync(ct),
            MessageCount = await db.Messages.CountAsync(ct),
            OpenReports = await db.Reports.CountAsync(r => r.Status == "open", ct),
            ActiveToday = active, Presence = new { live.Active, live.Idle, live.Background }
        });
    }

    private static async Task<IResult> Health(SocialDbContext db, OperationalMetrics metrics, IConfiguration configuration, ChatMediaPolicy media,
        CancellationToken ct)
    {
        var accessible = await db.Database.CanConnectAsync(ct);
        long? size = null;
        if (accessible)
        {
            try
            {
                size = await db.Database.SqlQuery<long>($"""SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(ct);
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                // Managed PostgreSQL may deny database size estimation.
            }
        }

        var now = SocialModule.Now;
        var usage = accessible ? await MediaStorage.Measure(db, null, ct) : null;
        var uploads = accessible && await ChatMediaEndpoints.UploadsEnabled(media, db, ct);
        return Results.Ok(new
        {
            Database = accessible ? "reachable" : "unavailable",
            DatabaseBytes = size,
            StorageBudgetBytes = configuration.GetValue<long?>("Database:StorageBudgetBytes"),
            Attachments = new
            {
                Enabled = uploads, StoredBytes = usage?.Stored, ReservedBytes = usage?.Reserved, LimitBytes = media.GlobalLimit,
                CapacityWarning = media.Enabled && (usage is null || size is null || usage.Stored + usage.Reserved >= media.GlobalLimit * 4 / 5 ||
                    size + usage.Reserved + MediaStorage.Headroom >= media.StorageBudget)
            },
            PendingDeliveryEvents = accessible ? await db.DeliveryEvents.CountAsync(e => e.DeliveredAt == null, ct) : (int?)null,
            PendingPush = accessible ? await db.PushQueue.CountAsync(p => p.SentAt == null && p.CreatedAt > now.AddDays(-1), ct) : (int?)null,
            MostRecentMaintenance = accessible ? await db.MaintenanceRuns.MaxAsync(r => (DateTimeOffset?)r.CreatedAt, ct) : null,
            Api = metrics.Requests(),
            Delivery = metrics.Deliveries()
        });
    }

    private static async Task<IResult> Support(SocialDbContext db, string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var id))
            return SocialModule.Invalid("Invalid support cursor.");
        var query = db.Reports.AsNoTracking().AsQueryable();
        if (!string.IsNullOrEmpty(before))
            query = query.Where(r => r.CreatedAt < timestamp || (r.CreatedAt == timestamp && r.Id.CompareTo(id) < 0));
        return Results.Ok(await query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(50)
            .Select(r => new { r.Id, r.Kind, r.Status, r.CreatedAt }).ToArrayAsync(ct));
    }

    private static async Task<IResult> SupportDetails(ClaimsPrincipal actor, FcmSessionAccess access,
        IdentityDbContext identity, SocialDbContext db, SocialProtection protection, Guid id, CancellationToken ct)
    {
        var report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (report == null)
            return Results.NotFound();
        access.Audit(report.ReporterId, "support.review",
            Guid.Parse(actor.FindFirstValue("session_id")!), actor.Identity());
        await identity.SaveChangesAsync(ct);
        return Results.Ok(new
        {
            report.Id, report.Kind, report.Status, report.CreatedAt, report.SubjectId, report.ReporterId,
            Details = protection.Decrypt(report.Details, report.Id)
        });
    }

    private static async Task<IResult> ResolveSupport(ClaimsPrincipal user, SocialDbContext db,
        Guid id, ResolveInput input, CancellationToken ct)
    {
        if (input.Status is not ("open" or "resolved"))
            return SocialModule.Invalid("Choose open or resolved.");
        var report = await db.Reports.FindAsync([id], ct);
        if (report == null)
            return Results.NotFound();
        report.Status = input.Status;
        report.ResolvedBy = user.Identity();
        report.ResolvedAt = SocialModule.Now;
        return Results.NoContent();
    }

    private static async Task<IResult> Review(
        ClaimsPrincipal user, SocialDbContext db, IdentityDbContext identity, SocialProtection protection,
        Guid id, ReviewInput input, CancellationToken ct)
    {
        if (!user.HasClaim("permission", "chat.review") || !Guid.TryParse(user.FindFirstValue("session_id"), out var session))
            return Results.Problem(statusCode: 403);
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length is < 12 or > 500)
            return SocialModule.Invalid("Record a review reason of 12–500 characters.");
        if (!await db.Conversations.AnyAsync(c => c.Id == id, ct))
            return Results.NotFound();

        var previous = await db.ReviewAudits.AsNoTracking().OrderByDescending(a => a.Sequence).FirstOrDefaultAsync(ct);
        var sequence = (previous?.Sequence ?? 0) + 1;
        var entry = new ChatReviewAudit
        {
            Sequence = sequence, ActorId = user.Identity(), SessionId = session, ConversationId = id,
            CreatedAt = SocialModule.Now, Reason = protection.Encrypt(reason, Guid.Empty), PreviousHash = previous?.Hash ?? ""
        };
        entry.Hash = protection.AuditHash(entry);
        db.ReviewAudits.Add(entry);
        return await ChatEndpoints.HistoryPage(db, identity, protection, id, user.Identity(), DateTimeOffset.MinValue, input.Before, null, ct);
    }

    private static async Task<IResult> Audit(SocialDbContext db, SocialProtection protection, ActivityTimeline timeline,
        long? before, CancellationToken ct)
    {
        var query = db.ReviewAudits.AsNoTracking().AsQueryable();
        if (before is long cursor)
            query = query.Where(a => a.Sequence < cursor);
        var entries = await query.OrderByDescending(a => a.Sequence).Take(51).ToArrayAsync(ct);
        var page = entries.Take(50).ToArray();
        var names = await timeline.NamesAsync(page.Select(entry => entry.ActorId), Guid.Empty, elevated: true, ct);
        var integrity = entries.Select((entry, index) => entry.Hash == protection.AuditHash(entry)
            && (index + 1 == entries.Length || entry.PreviousHash == entries[index + 1].Hash)).All(x => x);
        return Results.Ok(new
        {
            Integrity = integrity,
            Items = page.Select(a => new { a.Sequence, a.ActorId, a.SessionId, a.ConversationId, a.CreatedAt,
                ActorName = names.GetValueOrDefault(a.ActorId), Reason = protection.Decrypt(a.Reason, Guid.Empty), a.PreviousHash, a.Hash }),
            NextCursor = entries.Length > 50 ? (long?)page[^1].Sequence : null
        });
    }

    private static async Task<IResult> Investigate(ClaimsPrincipal actor, FcmSessionAccess access, IdentitySecrets secrets,
        IdentityDbContext identity, SocialDbContext db, GamesDbContext games, WalletDbContext wallet,
        TimeProvider clock, FcmAccountPolicy policy, ActivityTimeline timeline,
        Guid id, string? tab, CancellationToken ct)
    {
        var target = await identity.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Mode == "main", ct);
        if (target == null)
            return Results.NotFound();
        var now = clock.GetUtcNow();
        target.RestoreExpiredSuspension(now);
        var user = new { target.Id, target.Username, target.DisplayName, target.Status,
            target.CreatedAt, target.ContactSubmittedAt, target.EmailVerifiedAt, target.SuspendedUntil,
            RequiresVerifiedEmail = policy.RequireApproval, RegisteredName = timeline.Name(target) };
        var selected = tab ?? "overview";
        object items;
        object? profile = null;
        object? observedPresence = null;
        switch (selected)
        {
            case "overview":
                var contact = target.Status == "erased" ? null : IdentityAdminActions.ReadContact(target, secrets);
                var lastSignIn = await identity.Sessions.Where(s => s.AccountId == id)
                    .MaxAsync(s => (DateTimeOffset?)s.CreatedAt, ct);
                profile = new { FullName = contact?.FullName, Email = contact?.Email, Phone = contact?.Phone, LastSignIn = lastSignIn };
                items = Array.Empty<object>();
                break;
            case "sessions":
            case "location":
                var sessionQuery = identity.Sessions.AsNoTracking().Where(s => s.AccountId == id);
                if (selected == "location")
                    sessionQuery = sessionQuery.Where(s => s.SignInLocationCiphertext != null && s.CreatedAt > now - SignInLocation.Retention);
                var sessions = await sessionQuery
                    .OrderByDescending(s => s.CreatedAt).Take(50)
                    .Select(s => new { s.Id, s.DeviceLabel, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.RevokedAt,
                        s.SignInLocationCiphertext }).ToArrayAsync(ct);
                var sessionIds = sessions.Select(s => s.Id).ToArray();
                var logoutSessions = (await identity.SecurityEvents.AsNoTracking()
                    .Where(e => e.Kind == "session.logged-out" && e.SessionId != null && sessionIds.Contains(e.SessionId.Value))
                    .Select(e => e.SessionId!.Value).Distinct().ToArrayAsync(ct)).ToHashSet();
                var sessionViews = sessions.Select(s => new { s.Id, s.DeviceLabel, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.RevokedAt,
                    EndedAt = s.RevokedAt is { } revoked && revoked < s.ExpiresAt ? revoked : s.ExpiresAt <= now ? s.ExpiresAt : (DateTimeOffset?)null,
                    EndReason = s.RevokedAt is { } ended && ended < s.ExpiresAt ? (logoutSessions.Contains(s.Id) ? "Signed out" : "Unknown")
                        : s.ExpiresAt <= now ? "Expired" : null,
                    Status = s.RevokedAt is { } stop && stop < s.ExpiresAt ? "ended" : s.ExpiresAt <= now ? "expired" : "active",
                    SessionSeconds = Math.Max(0, (long)(new[] { now, s.ExpiresAt, s.RevokedAt ?? now }.Min() - s.CreatedAt).TotalSeconds),
                    Location = target.Status == "erased" ? null : SignInLocation.Read(secrets, s.Id, s.SignInLocationCiphertext, s.CreatedAt, now) });
                items = selected == "location" ? sessionViews.Where(x => x.Location is not null) : sessionViews;
                break;
            case "chats":
            case "direct":
            case "groups":
                items = await ConversationRecords(identity, db, id, selected, ct);
                break;
            case "devices":
                items = await identity.TrustedDevices.AsNoTracking().Where(device => device.AccountId == id)
                    .OrderByDescending(device => device.CreatedAt).ThenByDescending(device => device.Id).Take(50)
                    .Select(device => new
                    {
                        device.Id, Title = device.Label, device.CreatedAt, device.RevokedAt,
                        Status = device.RevokedAt == null ? "trusted" : "revoked"
                    }).ToArrayAsync(ct);
                break;
            case "rewards":
                items = await wallet.Entries.AsNoTracking().Where(entry => entry.AccountId == id &&
                        (entry.Kind == "joining-bonus" || entry.Kind == "daily-reward"))
                    .OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id).Take(50)
                    .Select(entry => new { entry.Id, entry.Kind, entry.CreatedAt, Amount = entry.Delta }).ToArrayAsync(ct);
                break;
            case "activity":
                items = await timeline.ReadAsync(id, DateTimeOffset.MaxValue, Guid.Empty, elevated: true, ct);
                var since = DateOnly.FromDateTime(now.UtcDateTime.AddDays(-29));
                observedPresence = (await db.ObservedPresence.AsNoTracking().Where(day => day.UserId == id && day.Day >= since)
                    .OrderByDescending(day => day.Day).ToArrayAsync(ct))
                    .Select(day => new { day.Day, day.ConnectedSeconds, day.ActiveSeconds });
                break;
            case "security":
                var security = await identity.SecurityEvents.AsNoTracking().Where(s => s.AccountId == id).OrderByDescending(s => s.OccurredAt).Take(50)
                    .Select(s => new { s.Id, s.Kind, CreatedAt = s.OccurredAt }).ToArrayAsync(ct);
                items = security.Select(s => new { s.Id, s.Kind, s.CreatedAt, Title = ActivityTimeline.Label(s.Kind) });
                break;
            case "audit":
                var events = await identity.SecurityEvents.AsNoTracking().Where(e => e.AccountId == id &&
                        (e.Kind.StartsWith("investigation.") || e.Kind.StartsWith("account.") || e.Kind == "sessions.revoked-by-admin"))
                    .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Take(50)
                    .Select(e => new { e.Id, e.ActorId, e.Kind, e.DetailCiphertext, CreatedAt = e.OccurredAt }).ToArrayAsync(ct);
                var names = await timeline.NamesAsync(events.Select(e => e.ActorId).OfType<Guid>(), id, elevated: true, ct);
                items = events.Select(e => new { e.Id, e.ActorId, e.Kind, e.CreatedAt, Title = ActivityTimeline.Label(e.Kind),
                    ActorName = e.ActorId is Guid actorId ? names.GetValueOrDefault(actorId) : null,
                    Reason = e.Kind is "account.approved" or "account.rejected" or "account.reverification" or "account.pending"
                        or "account.suspended" or "account.archived" or "account.restored" or "sessions.revoked-by-admin"
                        ? secrets.Unprotect(e.DetailCiphertext, $"admin-decision/{e.Id}") : null });
                break;
            case "reports":
                items = await db.Reports.AsNoTracking().Where(r => r.ReporterId == id || r.SubjectId == id)
                    .OrderByDescending(r => r.CreatedAt).Take(50)
                    .Select(r => new { r.Id, r.Kind, r.CreatedAt, r.Status }).ToArrayAsync(ct);
                break;
            case "games":
                var rooms = await (from player in games.Participants.AsNoTracking()
                    join room in games.Rooms on player.RoomId equals room.Id
                    where player.OwnerId == target.OwnerId
                    orderby room.UpdatedAt descending
                    select new { room.Id, room.GameId, room.Status, room.UpdatedAt, player.Nickname }).Take(50).ToArrayAsync(ct);
                items = rooms.Select(r => new { r.Id, r.Status, r.UpdatedAt, r.Nickname, Title = GameCatalog.Find(r.GameId)?.Title ?? r.GameId });
                break;
            default:
                return SocialModule.Invalid("Choose an investigation tab.");
        }
        access.Audit(target.Id, "investigation." + selected,
            Guid.Parse(actor.FindFirstValue("session_id")!), actor.Identity());
        await identity.SaveChangesAsync(ct);
        return Results.Ok(new { User = user, Tab = selected, Profile = profile, Items = items, ObservedPresence = observedPresence });
    }

    private static async Task<object> ConversationRecords(IdentityDbContext identity, SocialDbContext db,
        Guid userId, string tab, CancellationToken ct)
    {
        var roomKind = tab == "groups" ? "group" : "direct";
        var rooms = await (from member in db.Members.AsNoTracking()
            join room in db.Conversations.AsNoTracking() on member.ConversationId equals room.Id
            where member.UserId == userId && (tab == "chats" || room.Kind == roomKind)
            orderby room.LastMessageAt descending, room.Id descending
            select new { room.Id, room.Title, room.Kind, room.LastMessageAt, room.ArchivedAt,
                room.DirectLeftId, room.DirectRightId, member.LeftAt }).Take(50).ToArrayAsync(ct);
        var participants = rooms.Where(r => r.Kind == "direct")
            .SelectMany(r => new[] { r.DirectLeftId, r.DirectRightId }).OfType<Guid>().Distinct().ToArray();
        var names = await identity.Accounts.AsNoTracking().Where(a => participants.Contains(a.Id))
            .Select(a => new { a.Id, Name = a.Status == "erased" ? "Erased account" : a.DisplayName })
            .ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        string Name(Guid? id) => id is Guid value && names.TryGetValue(value, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name : "Unknown participant";

        return rooms.Select(room => new
        {
            room.Id, room.Kind, room.LastMessageAt,
            Title = room.Kind == "direct" ? $"{Name(room.DirectLeftId)} & {Name(room.DirectRightId)}" : room.Title,
            Status = room.ArchivedAt != null ? "archived" : room.LeftAt != null ? "left" : "member"
        });
    }

    private sealed record ReviewInput(string? Reason, string? Before);
    private sealed record ResolveInput(string? Status);
}
