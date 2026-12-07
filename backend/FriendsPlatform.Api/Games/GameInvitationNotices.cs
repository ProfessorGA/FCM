using FriendsPlatform.Api.Social;
using FriendsPlatform.Domain.Games;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Games;

internal static class GameInvitationNotices
{
    internal static async Task RecordAsync(SocialDbContext social, IdentityAccount recipient, GameInviteView invitation, CancellationToken ct)
    {
        if (await social.DeliveryEvents.AnyAsync(row => row.ReferenceId == invitation.Id && row.Kind == "GameInvitationReceived", ct))
            return;

        var now = SocialModule.Now;
        social.Enqueue(recipient.Id, "GameInvitationReceived", now, referenceId: invitation.Id);
        if (recipient.Mode != "main") return;
        social.Notifications.Add(new InboxNotification
        {
            UserId = recipient.Id, Kind = "game-invitation", ReferenceId = invitation.Id, CreatedAt = now
        });
        social.Enqueue(recipient.Id, "NotificationCreated", now);
        if (await social.PushPreferences.AnyAsync(preference => preference.UserId == recipient.Id && preference.GameInvites, ct))
            social.PushQueue.Add(new PushJob
            {
                UserId = recipient.Id, Category = "game-invite", GameInvitationId = invitation.Id, CreatedAt = now, NextAttemptAt = now
            });
    }

    internal static async Task<bool> CanDeliverAsync(GamesDbContext games, IdentityDbContext identity, SocialDbContext social,
        Guid invitationId, Guid recipient, DateTimeOffset now, bool allowPending, CancellationToken ct)
    {
        var invitation = await games.Invitations.AsNoTracking()
            .Where(row => row.Id == invitationId && row.ToCredentialId == recipient && row.Status == "pending" &&
                row.ExpiresAt > now && row.Room.Status == "lobby" && row.Room.Deadline > now &&
                row.Room.Participants.Any(seat => !seat.Forfeited && seat.CredentialId == row.FromCredentialId))
            .Select(row => new { row.FromCredentialId, row.Room.GameId, Players = row.Room.Participants.Count })
            .SingleOrDefaultAsync(ct);
        if (invitation is null || GameCatalog.Find(invitation.GameId) is not { } game || invitation.Players >= game.MaxPlayers)
            return false;
        var sender = await (
            from account in identity.Accounts.AsNoTracking()
            join owner in identity.Accounts.AsNoTracking() on account.OwnerId equals owner.Id
            where account.Id == invitation.FromCredentialId && owner.Mode == "main" &&
                (owner.Status == "approved" || allowPending && owner.Status == "pending") &&
                (account.Mode == "main" || account.Mode == "demo" && account.Status == "approved")
            select (Guid?)owner.Id).SingleOrDefaultAsync(ct);
        return sender is Guid ownerId && !await social.Blocked(ownerId, recipient, ct);
    }
}
