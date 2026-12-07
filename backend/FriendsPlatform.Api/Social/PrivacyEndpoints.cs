using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FriendsPlatform.Api.Social;

internal static class PrivacyEndpoints
{
    internal const string InvalidateSessions = "fcm-erasure-revoke-sessions";

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var user = endpoints.MapGroup("/api/v1/privacy").RequireAuthorization(FcmIdentityPolicies.Main)
            .WithTags("Data rights");
        user.MapGet("/export", Export).RequireAuthorization(FcmIdentityPolicies.Conversations).RequireRateLimiting("social-write");
        user.MapGet("/erasure-requests", OwnRequests);
        user.MapPost("/erasure-requests", Request).RequireRateLimiting("social-write").AddEndpointFilter<SocialWrite>();
        user.MapDelete("/erasure-requests/{id:guid}", Cancel).AddEndpointFilter<SocialWrite>();

        var manage = endpoints.MapGroup("/api/v1/super-admin/privacy/erasure-requests")
            .RequireAuthorization(FcmIdentityPolicies.Super)
            .RequireAuthorization(policy => policy.RequireClaim("permission", "privacy.manage")).WithTags("Data rights");
        manage.MapGet("", ReviewQueue);
        manage.MapPost("/{id:guid}/decision", Decide).RequireRateLimiting("social-write").AddEndpointFilter<SocialWrite>();
        manage.MapGet("/{id:guid}/audit", Audit);
    }

    private static async Task<IResult> Export(ClaimsPrincipal user, string? before,
        IdentityDbContext identity, SocialDbContext db, GamesDbContext games, WalletDbContext walletDb, CommunityDbContext community,
        IdentitySecrets secrets, SocialProtection protection, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var cursorId))
            return SocialModule.Invalid("Invalid export cursor.");

        var own = user.Identity();
        var now = SocialModule.Now;
        var messages = db.Messages.AsNoTracking().Where(m => m.SenderId == own && m.DeletedAt == null
            && (m.ExpiresAt == null || m.ExpiresAt > now));
        if (!string.IsNullOrEmpty(before))
            messages = messages.Where(m => m.CreatedAt < timestamp || (m.CreatedAt == timestamp && m.Id.CompareTo(cursorId) < 0));

        const int limit = 100;
        var scanned = await messages.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(limit + 1).ToArrayAsync(ct);
        var items = scanned.Take(limit).Select(m => new
        {
            m.Id, m.ConversationId, m.ReplyToId, m.CreatedAt, m.EditedAt, m.ExpiresAt,
            Body = protection.Decrypt(m.Body, m.Id)
        }).ToArray();
        var next = scanned.Length > limit ? SocialModule.Cursor(scanned[limit - 1].CreatedAt, scanned[limit - 1].Id) : null;
        if (!string.IsNullOrEmpty(before))
            return Results.Ok(new { GeneratedAt = now, Messages = items, NextCursor = next });

        var profiles = await identity.Accounts.AsNoTracking().Where(a => a.OwnerId == own)
            .OrderBy(a => a.Mode).ToArrayAsync(ct);
        if (profiles.All(a => a.Id != own || a.Status == "erased"))
            return Results.NotFound();

        var profile = profiles.Select(a => new
        {
            a.Id, a.Username, a.DisplayName, a.Mode, a.Status, a.Discoverable, a.RequireTrustedHistory,
            a.EmailVerifiedAt, a.CreatedAt,
            FullName = secrets.Unprotect(a.FullNameCiphertext, $"profile-name/{a.Id}"),
            Email = secrets.Unprotect(a.EmailCiphertext, $"profile-email/{a.Id}"),
            ContactEmail = secrets.Unprotect(a.ContactEmailCiphertext, $"contact-email/{a.Id}"),
            ContactPhone = secrets.Unprotect(a.ContactPhoneCiphertext, $"contact-phone/{a.Id}"),
            a.ContactSubmittedAt
        });
        var credentialIds = profiles.Select(a => a.Id).ToArray();
        var preferences = await db.Preferences.AsNoTracking().Where(p => p.UserId == own)
            .Select(p => new { p.Theme, p.TabTitle, p.TabIcon, p.Compact, p.NotificationPreviews }).SingleOrDefaultAsync(ct);
        var consent = await identity.ConsentRecords.AsNoTracking().Where(c => c.AccountId == own)
            .OrderByDescending(c => c.RecordedAt).Take(limit)
            .Select(c => new { c.RecordedAt, c.Version, c.AnalyticsAccepted, c.PresenceAnalyticsAccepted }).ToArrayAsync(ct);
        var sessions = await identity.Sessions.AsNoTracking().Where(s => credentialIds.Contains(s.AccountId))
            .OrderByDescending(s => s.CreatedAt).Take(limit)
            .Select(s => new { s.Id, s.AccountId, s.DeviceLabel, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.RevokedAt,
                s.SignInLocationCiphertext }).ToArrayAsync(ct);
        var devices = await identity.TrustedDevices.AsNoTracking().Where(d => d.AccountId == own)
            .OrderByDescending(d => d.CreatedAt).Take(limit)
            .Select(d => new { d.Label, d.CreatedAt, d.RevokedAt }).ToArrayAsync(ct);
        var activity = await db.Activity.AsNoTracking().Where(a => a.UserId == own)
            .OrderByDescending(a => a.CreatedAt).Take(limit)
            .Select(a => new { a.Kind, a.CreatedAt, a.DurationSeconds }).ToArrayAsync(ct);
        var gamesPlayed = await (from participant in games.Participants.AsNoTracking()
            join room in games.Rooms on participant.RoomId equals room.Id
            where participant.OwnerId == own
            orderby room.UpdatedAt descending
            select new { room.Id, room.GameId, room.Status, room.CreatedAt, participant.Slot, participant.Nickname })
            .Take(limit).ToArrayAsync(ct);
        var support = (await db.Reports.AsNoTracking().Where(r => r.ReporterId == own)
            .OrderByDescending(r => r.CreatedAt).Take(limit).ToArrayAsync(ct))
            .Select(r => new { r.Id, r.Kind, r.Status, r.CreatedAt, Details = protection.Decrypt(r.Details, r.Id) });
        var tickets = await db.SupportTickets.AsNoTracking().Where(t => t.OwnerId == own)
            .OrderByDescending(t => t.UpdatedAt).ThenByDescending(t => t.Id).Take(limit).ToArrayAsync(ct);
        var ticketIds = tickets.Select(ticket => ticket.Id).ToArray();
        var ticketMessages = await db.SupportMessages.AsNoTracking().Where(m => ticketIds.Contains(m.TicketId))
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(limit).ToArrayAsync(ct);
        var wallet = await walletDb.Wallets.AsNoTracking().Where(w => w.AccountId == own)
            .Select(w => new { w.Balance, w.Unlimited }).SingleOrDefaultAsync(ct);
        var walletLedger = await walletDb.Entries.AsNoTracking().Where(e => e.AccountId == own)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(limit)
            .Select(e => new { e.Id, e.Kind, e.Delta, e.BeforeBalance, e.AfterBalance, e.CreatedAt,
                e.BeforeUnlimited, e.AfterUnlimited }).ToArrayAsync(ct);
        var dailyClaims = await walletDb.Claims.AsNoTracking().Where(c => c.AccountId == own)
            .OrderByDescending(c => c.Day).Take(limit)
            .Select(c => new { c.Day, c.Level, c.Amount, c.ClaimedAt }).ToArrayAsync(ct);
        var cosmeticPurchases = await walletDb.Purchases.AsNoTracking().Where(p => p.AccountId == own)
            .OrderByDescending(p => p.PurchasedAt).ThenBy(p => p.ItemId).Take(limit)
            .Select(p => new { p.ItemId, p.Coins, p.Equipped, p.PurchasedAt }).ToArrayAsync(ct);
        var challengeAttempts = await walletDb.ChallengeAttempts.AsNoTracking().Where(a => a.AccountId == own)
            .OrderByDescending(a => a.Day).ThenByDescending(a => a.Number).Take(limit)
            .Select(a => new { a.Day, a.Number, a.ChallengeId, a.Choice, a.Correct, a.Coins, a.Experience, a.AttemptedAt })
            .ToArrayAsync(ct);
        var experience = await walletDb.ExperienceEvents.AsNoTracking().Where(e => e.AccountId == own)
            .OrderByDescending(e => e.Day).Take(limit).Select(e => new { e.Day, e.Points }).ToArrayAsync(ct);
        var challengeRankingJoinedAt = await walletDb.ChallengeRankingPreferences.AsNoTracking().Where(p => p.AccountId == own)
            .Select(p => (DateTimeOffset?)p.JoinedAt).SingleOrDefaultAsync(ct);
        var studioBoards = await community.StudioBoards.AsNoTracking().Where(board => board.ClosedAt == null &&
                (board.OwnerId == own || board.GuestId == own)).OrderByDescending(board => board.UpdatedAt)
            .Take(limit).ToArrayAsync(ct);
        var studioStrokes = await community.StudioStrokes.AsNoTracking().Where(stroke => stroke.AuthorId == own)
            .OrderByDescending(stroke => stroke.CreatedAt).ThenByDescending(stroke => stroke.Sequence).Take(limit).ToArrayAsync(ct);
        var posts = await community.Posts.AsNoTracking().Where(p => p.AuthorId == own)
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(limit).ToArrayAsync(ct);
        var comments = await community.Comments.AsNoTracking().Where(c => c.AuthorId == own)
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(limit).ToArrayAsync(ct);
        var reactions = await community.Reactions.AsNoTracking().Where(r => r.UserId == own)
            .OrderBy(r => r.PostId).Take(limit).Select(r => new { r.PostId, r.Kind }).ToArrayAsync(ct);
        var savedPosts = await community.Saves.AsNoTracking().Where(s => s.UserId == own)
            .OrderBy(s => s.PostId).Take(limit).Select(s => s.PostId).ToArrayAsync(ct);
        var ownPollIds = posts.Where(post => post.Kind == "poll").Select(post => post.Id).ToArray();
        var pollOptions = await community.PollOptions.AsNoTracking().Where(option => ownPollIds.Contains(option.PostId))
            .OrderBy(option => option.PostId).ThenBy(option => option.Order).ToArrayAsync(ct);
        var pollVotes = await community.PollVotes.AsNoTracking().Where(vote => vote.UserId == own).OrderBy(vote => vote.PostId)
            .Take(limit).Select(vote => new { vote.PostId, vote.OptionId }).ToArrayAsync(ct);
        var spaces = await community.Spaces.AsNoTracking().Where(space => space.OwnerId == own)
            .OrderByDescending(space => space.CreatedAt).ThenByDescending(space => space.Id).Take(limit).ToArrayAsync(ct);
        var plans = await community.Events.AsNoTracking().Where(e => e.OwnerId == own)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(limit).ToArrayAsync(ct);
        var responses = await community.Guests.AsNoTracking().Where(g => g.UserId == own)
            .OrderByDescending(g => g.RespondedAt).ThenBy(g => g.EventId).Take(limit)
            .Select(g => new { g.EventId, g.Status, g.RespondedAt }).ToArrayAsync(ct);
        var dateVotes = await community.PlannerDateVotes.AsNoTracking().Where(vote => vote.UserId == own)
            .OrderBy(vote => vote.EventId).Take(limit).Select(vote => new { vote.EventId, vote.Date }).ToArrayAsync(ct);
        var suggestions = await community.Roadmap.AsNoTracking().Where(r => r.AuthorId == own)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(limit).ToArrayAsync(ct);
        var roadmapVotes = await community.RoadmapVotes.AsNoTracking().Where(r => r.UserId == own)
            .OrderBy(r => r.ItemId).Take(limit).Select(r => r.ItemId).ToArrayAsync(ct);
        var since = DateOnly.FromDateTime(now.UtcDateTime.AddDays(-29));
        var observed = await db.ObservedPresence.AsNoTracking().Where(day => day.UserId == own && day.Day >= since)
            .OrderByDescending(day => day.Day).ToArrayAsync(ct);

        return Results.Ok(new
        {
            GeneratedAt = now, Profile = profile, Preferences = preferences, Consent = consent,
            Sessions = sessions.Select(s => new { s.AccountId, s.DeviceLabel, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.RevokedAt,
                Location = SignInLocation.Read(secrets, s.Id, s.SignInLocationCiphertext, s.CreatedAt, now) }),
            Devices = devices, Activity = activity, Games = gamesPlayed, Support = support,
            SupportTickets = tickets.Select(ticket => new
            {
                ticket.Id, ticket.Category, ticket.Priority, ticket.Status, ticket.CreatedAt, ticket.UpdatedAt, ticket.ResolvedAt,
                Subject = protection.Decrypt(ticket.Subject, ticket.Id), ticket.FeedbackRating, ticket.FeedbackAt,
                FeedbackComment = ticket.FeedbackComment is { } comment ? protection.Decrypt(comment, ticket.Id) : null
            }),
            SupportMessages = ticketMessages.Select(message => new
            {
                message.Id, message.TicketId, message.FromStaff, message.CreatedAt,
                Body = protection.Decrypt(message.Body, message.Id)
            }),
            Wallet = wallet, WalletLedger = walletLedger, DailyCoinClaims = dailyClaims,
            CosmeticPurchases = cosmeticPurchases, ChallengeAttempts = challengeAttempts, Experience = experience, ChallengeRankingJoinedAt = challengeRankingJoinedAt,
            StudioBoards = studioBoards.Select(board => new { board.Id, board.CreatedAt, board.UpdatedAt, board.AcceptedAt,
                Title = protection.Decrypt(board.Title, board.Id) }),
            StudioStrokes = studioStrokes.Select(stroke => new { stroke.BoardId, stroke.Sequence, stroke.CreatedAt,
                Ink = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(protection.Decrypt(stroke.Ink, stroke.Id)) }),
            ExplorePosts = posts.Select(p => new { p.Id, p.Kind, p.Audience, p.CreatedAt, p.PhotoExpiresAt, Body = protection.Decrypt(p.Body, p.Id) }),
            ExploreComments = comments.Select(c => new { c.Id, c.PostId, c.CreatedAt, Body = protection.Decrypt(c.Body, c.Id) }),
            ExploreReactions = reactions, SavedExplorePostIds = savedPosts,
            ExplorePollOptions = pollOptions.Select(option => new { option.PostId, option.Id, Label = protection.Decrypt(option.Label, option.Id) }),
            ExplorePollVotes = pollVotes,
            ExploreSpaces = spaces.Select(space => new { space.Id, space.CreatedAt, space.ArchivedAt,
                Title = protection.Decrypt(space.Title, space.Id), Description = protection.Decrypt(space.Description, space.Id) }),
            PlannerEvents = plans.Select(p => new { p.Id, p.Category, p.CreatedAt, p.StartsAt, p.CancelledAt, p.ProposedDates, p.DateDecidedAt,
                Title = protection.Decrypt(p.Title, p.Id), Details = protection.Decrypt(p.Details, p.Id) }),
            PlannerResponses = responses, PlannerDateVotes = dateVotes,
            RoadmapSuggestions = suggestions.Select(r => new { r.Id, r.Status, r.CreatedAt, r.ReleasedAt,
                Title = protection.Decrypt(r.Title, r.Id), Details = protection.Decrypt(r.Details, r.Id) }),
            RoadmapVoteIds = roadmapVotes,
            ObservedPresence = observed.Select(day => new { day.Day, day.ConnectedSeconds, day.ActiveSeconds }),
            Messages = items, NextCursor = next,
            MetadataCategoryLimit = limit
        });
    }

    private static async Task<IResult> OwnRequests(ClaimsPrincipal user, SocialDbContext db, CancellationToken ct) =>
        Results.Ok(await db.PrivacyRequests.AsNoTracking().Where(r => r.UserId == user.Identity())
            .OrderByDescending(r => r.CreatedAt).Take(20)
            .Select(r => new RequestView(r.Id, r.Status, r.CreatedAt, r.UpdatedAt)).ToArrayAsync(ct));

    private static async Task<IResult> Request(ClaimsPrincipal user, SocialDbContext db, SocialProtection protection,
        ErasureInput input, CancellationToken ct)
    {
        if (input.Confirmation != "ERASE")
            return SocialModule.Invalid("Type ERASE to confirm the account erasure request.");
        var own = user.Identity();
        if (await db.PrivacyRequests.AnyAsync(r => r.UserId == own && (r.Status == "pending" || r.Status == "held"), ct))
            return SocialModule.Conflict("There is already an open request.");
        var now = SocialModule.Now;
        var request = new PrivacyErasureRequest { UserId = own, CreatedAt = now, UpdatedAt = now };
        db.PrivacyRequests.Add(request);
        await AppendAudit(db, protection, request, user, "requested", "Confirmed by the account holder.", now, ct);
        return Results.Created("/api/v1/privacy/erasure-requests", new RequestView(request.Id, request.Status, now, now));
    }

    private static async Task<IResult> Cancel(ClaimsPrincipal user, SocialDbContext db, SocialProtection protection,
        Guid id, CancellationToken ct)
    {
        var request = await db.PrivacyRequests.SingleOrDefaultAsync(r => r.Id == id && r.UserId == user.Identity(), ct);
        if (request == null)
            return Results.NotFound();
        if (request.Status != "pending")
            return SocialModule.Conflict("Only a pending request can be withdrawn.");
        var now = SocialModule.Now;
        request.Status = "cancelled";
        request.UpdatedAt = now;
        await AppendAudit(db, protection, request, user, "cancelled", "Withdrawn by the account holder.", now, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReviewQueue(IdentityDbContext identity, SocialDbContext db, string? before, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var cursorId))
            return SocialModule.Invalid("Invalid request cursor.");
        var query = db.PrivacyRequests.AsNoTracking().AsQueryable();
        if (!string.IsNullOrEmpty(before))
            query = query.Where(r => r.CreatedAt < timestamp || (r.CreatedAt == timestamp && r.Id.CompareTo(cursorId) < 0));
        var scanned = await query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(51).ToArrayAsync(ct);
        var page = scanned.Take(50).ToArray();
        var users = await FriendEndpoints.People(identity, page.Select(r => r.UserId).Distinct().ToArray(), ct);
        return Results.Ok(new
        {
            Items = page.Select(r => new { r.Id, r.UserId, Username = users.GetValueOrDefault(r.UserId)?.Username ?? "",
                r.Status, r.CreatedAt, r.UpdatedAt }),
            NextCursor = scanned.Length > 50 ? SocialModule.Cursor(page[^1].CreatedAt, page[^1].Id) : null
        });
    }

    private static async Task<IResult> Decide(HttpContext http, SocialDbContext db, SocialProtection protection,
        IdentityDbContext identity, GamesDbContext games, CommunityDbContext community, IdentitySecrets secrets,
        Guid id, DecisionInput input, CancellationToken ct)
    {
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length is < 12 or > 500 || input.Action is not ("hold" or "release" or "fulfill" or "decline"))
            return SocialModule.Invalid("Choose an action and record a reason of 12–500 characters.");
        var request = await db.PrivacyRequests.FindAsync([id], ct);
        if (request == null)
            return Results.NotFound();

        var next = (request.Status, input.Action) switch
        {
            ("pending", "hold") => "held",
            ("held", "release") => "pending",
            ("pending", "decline") => "declined",
            ("pending", "fulfill") => "fulfilled",
            _ => null
        };
        if (next == null)
            return SocialModule.Conflict("This request cannot move to that status.");
        var now = SocialModule.Now;
        if (next == "fulfilled")
        {
            await Erase(request.UserId, identity, db, games, community, secrets, now, ct);
            http.Items[InvalidateSessions] = true;
        }
        request.Status = next;
        request.UpdatedAt = now;
        await AppendAudit(db, protection, request, http.User, input.Action, reason, now, ct);
        return Results.NoContent();
    }

    private static async Task Erase(Guid owner, IdentityDbContext identity, SocialDbContext db, GamesDbContext games,
        CommunityDbContext community, IdentitySecrets secrets, DateTimeOffset now, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Account data changes require a shared database transaction.");
        var connection = db.Database.GetDbConnection();
        identity.Database.SetDbConnection(connection);
        games.Database.SetDbConnection(connection);
        community.Database.SetDbConnection(connection);
        await identity.Database.UseTransactionAsync(transaction, ct);
        await games.Database.UseTransactionAsync(transaction, ct);
        await community.Database.UseTransactionAsync(transaction, ct);

        var accounts = await identity.Accounts.Where(a => a.OwnerId == owner && (a.Mode == "main" || a.Mode == "demo"))
            .OrderBy(a => a.Id).ToArrayAsync(ct);
        var ids = accounts.Select(a => a.Id).ToArray();
        var emailLookups = accounts.Where(a => a.EmailLookup != null).Select(a => a.EmailLookup!).ToHashSet();
        var unsent = await identity.Mail.Where(m => m.CompletedAt == null && m.RecipientCiphertext != null).ToArrayAsync(ct);
        foreach (var mail in unsent)
        {
            var address = secrets.Unprotect(mail.RecipientCiphertext, $"mail-address/{mail.Id}");
            if (address == null || !emailLookups.Contains(secrets.EmailLookup(address)))
                continue;
            mail.RecipientCiphertext = null;
            mail.BodyCiphertext = null;
            mail.CompletedAt = now;
            mail.Version = Guid.NewGuid();
        }
        foreach (var account in accounts)
        {
            account.Status = "erased";
            account.StatusBeforeSuspension = null;
            account.SuspendedUntil = null;
            account.DisplayName = "Former member";
            account.Username = "deleted_" + account.Id.ToString("N")[..22];
            account.NormalizedUsername = account.Username.ToUpperInvariant();
            account.FullNameCiphertext = null;
            account.EmailCiphertext = null;
            account.EmailLookup = null;
            account.EmailVerifiedAt = null;
            account.ContactEmailCiphertext = null;
            account.ContactPhoneCiphertext = null;
            account.ContactSubmittedAt = null;
            account.Discoverable = false;
            account.RequireTrustedHistory = false;
            account.Version = Guid.NewGuid();
        }
        await identity.SaveChangesAsync(ct);
        await identity.Sessions.Where(s => ids.Contains(s.AccountId))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.RevokedAt, a => a.RevokedAt ?? now)
                .SetProperty(a => a.DeviceLabel, "Former device").SetProperty(a => a.DeviceId, (Guid?)null)
                .SetProperty(a => a.SignInLocationCiphertext, (string?)null), ct);
        await identity.DeviceTransfers.Where(d => ids.Contains(d.AccountId)).ExecuteDeleteAsync(ct);
        await identity.TrustedDevices.Where(d => ids.Contains(d.AccountId)).ExecuteDeleteAsync(ct);
        await identity.PasskeyChallenges.Where(c => c.AccountId != null && ids.Contains(c.AccountId.Value)).ExecuteDeleteAsync(ct);
        await identity.Passkeys.Where(p => ids.Contains(p.AccountId)).ExecuteDeleteAsync(ct);
        await identity.RecoveryCodes.Where(r => ids.Contains(r.AccountId)).ExecuteDeleteAsync(ct);
        await identity.MfaCredentials.Where(m => ids.Contains(m.AccountId)).ExecuteDeleteAsync(ct);
        await identity.Credentials.Where(c => ids.Contains(c.AccountId)).ExecuteDeleteAsync(ct);
        await identity.VerificationTokens.Where(t => ids.Contains(t.AccountId)).ExecuteDeleteAsync(ct);
        await identity.ResetTokens.Where(t => ids.Contains(t.AccountId)).ExecuteDeleteAsync(ct);
        await identity.PasswordRecoveryRequests.Where(row => row.AccountId != null && ids.Contains(row.AccountId.Value))
            .ExecuteDeleteAsync(ct);
        await identity.ConsentRecords.Where(c => ids.Contains(c.AccountId)).ExecuteDeleteAsync(ct);
        await identity.SecurityEvents.Where(e => ids.Contains(e.AccountId))
            .ExecuteUpdateAsync(e => e.SetProperty(a => a.DetailCiphertext, (string?)null), ct);

        var authored = db.Messages.Where(m => m.SenderId == owner).Select(m => m.Id);
        var affected = await db.Messages.Where(m => m.SenderId == owner && m.DeletedAt == null)
            .Select(m => m.ConversationId).Distinct().ToArrayAsync(ct);
        await db.MessageEdits.Where(e => authored.Contains(e.MessageId)).ExecuteDeleteAsync(ct);
        await db.ChatUploads.Where(u => u.OwnerId == owner).ExecuteDeleteAsync(ct);
        await db.ChatAttachments.Where(a => a.OwnerId == owner).ExecuteDeleteAsync(ct);
        await db.Reactions.Where(r => r.UserId == owner || authored.Contains(r.MessageId)).ExecuteDeleteAsync(ct);
        await db.Messages.Where(m => m.SenderId == owner)
            .ExecuteUpdateAsync(m => m.SetProperty(a => a.Body, Array.Empty<byte>())
                .SetProperty(a => a.DeletedAt, a => a.DeletedAt ?? now), ct);
        await db.Friendships.Where(f => f.LeftId == owner || f.RightId == owner).ExecuteDeleteAsync(ct);
        await db.Requests.Where(r => r.LeftId == owner || r.RightId == owner).ExecuteDeleteAsync(ct);
        await db.Blocks.Where(b => b.OwnerId == owner || b.BlockedId == owner).ExecuteDeleteAsync(ct);
        await db.GroupInvitations.Where(i => i.InviterId == owner || i.InvitedId == owner).ExecuteDeleteAsync(ct);
        await db.Preferences.Where(p => p.UserId == owner).ExecuteDeleteAsync(ct);
        await db.PushPreferences.Where(p => p.UserId == owner).ExecuteDeleteAsync(ct);
        await db.PushSubscriptions.Where(p => p.UserId == owner).ExecuteDeleteAsync(ct);
        await db.PushQueue.Where(p => p.UserId == owner).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.UserId == owner).ExecuteDeleteAsync(ct);
        await db.SupportTickets.Where(ticket => ticket.OwnerId == owner).ExecuteDeleteAsync(ct);
        await db.DeliveryEvents.Where(e => e.UserId == owner).ExecuteDeleteAsync(ct);
        await db.Activity.Where(a => a.UserId == owner).ExecuteDeleteAsync(ct);
        await db.ObservedPresence.Where(day => day.UserId == owner).ExecuteDeleteAsync(ct);
        await db.Reports.Where(r => r.ReporterId == owner)
            .ExecuteUpdateAsync(r => r.SetProperty(a => a.Details, Array.Empty<byte>()), ct);

        var groups = await db.Members.Where(m => m.UserId == owner && m.LeftAt == null && m.Role == "owner")
            .Select(m => m.ConversationId).ToArrayAsync(ct);
        foreach (var group in groups)
        {
            var successor = await db.ActiveMembers(group).Where(m => m.UserId != owner)
                .OrderByDescending(m => m.Role == "admin").ThenByDescending(m => m.Role == "moderator")
                .ThenBy(m => m.JoinedAt).ThenBy(m => m.UserId).FirstOrDefaultAsync(ct);
            if (successor == null)
            {
                await db.GroupInvitations.Where(i => i.ConversationId == group).ExecuteDeleteAsync(ct);
                var conversation = await db.Conversations.FindAsync([group], ct);
                if (conversation != null)
                    conversation.ArchivedAt ??= now;
            }
            else
                successor.Role = "owner";
        }
        await db.Members.Where(m => m.UserId == owner && m.LeftAt == null)
            .ExecuteUpdateAsync(m => m.SetProperty(a => a.LeftAt, now).SetProperty(a => a.Pinned, false)
                .SetProperty(a => a.ReadThrough, (DateTimeOffset?)null), ct);

        var recipients = await db.Members.Where(m => m.LeftAt == null && affected.Contains(m.ConversationId))
            .Select(m => m.UserId).Distinct().ToArrayAsync(ct);
        foreach (var recipient in recipients)
            db.Enqueue(recipient, "ConversationChanged", now);

        await games.Participants.Where(p => p.OwnerId == owner)
            .ExecuteUpdateAsync(p => p.SetProperty(a => a.Nickname, "Former player"), ct);
        await games.ResumeTickets.Where(t => t.OwnerId == owner).ExecuteDeleteAsync(ct);
        await games.Invitations.Where(i => ids.Contains(i.FromCredentialId) || ids.Contains(i.ToCredentialId)).ExecuteDeleteAsync(ct);
        await community.Comments.Where(c => c.AuthorId == owner).ExecuteDeleteAsync(ct);
        await community.Reactions.Where(r => r.UserId == owner).ExecuteDeleteAsync(ct);
        await community.Saves.Where(s => s.UserId == owner).ExecuteDeleteAsync(ct);
        await community.PollVotes.Where(v => v.UserId == owner).ExecuteDeleteAsync(ct);
        await community.Guests.Where(g => g.UserId == owner).ExecuteDeleteAsync(ct);
        await community.Posts.Where(p => p.AuthorId == owner).ExecuteDeleteAsync(ct);
        await community.PhotoUploads.Where(upload => upload.OwnerId == owner).ExecuteDeleteAsync(ct);
        await community.StudioStrokes.Where(stroke => stroke.AuthorId == owner).ExecuteDeleteAsync(ct);
        await community.StudioBoards.Where(board => board.ClosedAt != null && (board.OwnerId == owner || board.GuestId == owner) ||
            board.OwnerId == owner && (board.GuestId == null || board.AcceptedAt == null) || board.GuestId == owner && board.OwnerId == null)
            .ExecuteDeleteAsync(ct);
        await community.StudioBoards.Where(board => board.OwnerId == owner)
            .ExecuteUpdateAsync(update => update.SetProperty(board => board.OwnerId, (Guid?)null)
                .SetProperty(board => board.Title, Array.Empty<byte>()), ct);
        await community.StudioBoards.Where(board => board.GuestId == owner)
            .ExecuteUpdateAsync(update => update.SetProperty(board => board.GuestId, (Guid?)null), ct);
        var ownedSpaces = community.Spaces.Where(space => space.OwnerId == owner).Select(space => space.Id);
        await community.Posts.Where(post => post.SpaceId != null && ownedSpaces.Contains(post.SpaceId.Value))
            .ExecuteUpdateAsync(update => update.SetProperty(post => post.SpaceId, (Guid?)null)
                .SetProperty(post => post.Audience, "private").SetProperty(post => post.InitialAudience, "private"), ct);
        await community.Spaces.Where(space => space.OwnerId == owner).ExecuteDeleteAsync(ct);
        await community.Events.Where(e => e.OwnerId == owner).ExecuteDeleteAsync(ct);
        await community.RoadmapVotes.Where(v => v.UserId == owner).ExecuteDeleteAsync(ct);
        await community.Roadmap.Where(r => r.AuthorId == owner).ExecuteDeleteAsync(ct);
    }

    private static async Task AppendAudit(SocialDbContext db, SocialProtection protection, PrivacyErasureRequest request,
        ClaimsPrincipal actor, string action, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var prior = await db.PrivacyAudit.AsNoTracking().Where(e => e.RequestId == request.Id)
            .OrderByDescending(e => e.Sequence).FirstOrDefaultAsync(ct);
        var entry = new PrivacyAuditEntry
        {
            RequestId = request.Id, Sequence = (prior?.Sequence ?? 0) + 1, Action = action,
            ActorId = actor.Identity(), SessionId = Guid.Parse(actor.FindFirstValue("session_id")!),
            CreatedAt = now, PreviousHash = prior?.Hash ?? "", Reason = protection.Encrypt(reason, request.Id)
        };
        entry.Hash = protection.AuditHash(entry);
        db.PrivacyAudit.Add(entry);
    }

    private static async Task<IResult> Audit(SocialDbContext db, SocialProtection protection, Guid id, CancellationToken ct)
    {
        if (!await db.PrivacyRequests.AnyAsync(r => r.Id == id, ct))
            return Results.NotFound();
        var entries = await db.PrivacyAudit.AsNoTracking().Where(e => e.RequestId == id)
            .OrderByDescending(e => e.Sequence).Take(101).ToArrayAsync(ct);
        return Results.Ok(new
        {
            Integrity = entries.Select((e, i) => e.Hash == protection.AuditHash(e)
                && (i + 1 < entries.Length ? e.PreviousHash == entries[i + 1].Hash : e.Sequence != 1 || e.PreviousHash.Length == 0)).All(x => x),
            Items = entries.Take(100).Select(e => new
            {
                e.Sequence, e.Action, e.ActorId, e.SessionId, e.CreatedAt,
                Reason = protection.Decrypt(e.Reason, e.RequestId), e.PreviousHash, e.Hash
            })
        });
    }

    private sealed record ErasureInput(string? Confirmation);
    private sealed record DecisionInput(string? Action, string? Reason);
    private sealed record RequestView(Guid Id, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
}
