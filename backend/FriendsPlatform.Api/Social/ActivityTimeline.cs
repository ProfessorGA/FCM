using FriendsPlatform.Domain.Games;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal sealed class ActivityTimeline(SocialDbContext social, IdentityDbContext identity, GamesDbContext games,
    WalletDbContext wallet, IdentitySecrets secrets)
{
    private const int PageSize = 50;

    internal async Task<object[]> ReadAsync(Guid owner, DateTimeOffset at, Guid before, bool elevated, CancellationToken ct)
    {
        var socialRows = await social.Activity.AsNoTracking()
            .Where(row => row.UserId == owner && (row.CreatedAt < at || row.CreatedAt == at && row.Id.CompareTo(before) < 0))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(PageSize)
            .Select(row => new Entry(row.Id, row.Kind, row.CreatedAt, null, row.PeerId, row.ConversationId, null, null))
            .ToArrayAsync(ct);
        var securityRows = await identity.SecurityEvents.AsNoTracking()
            .Where(row => row.AccountId == owner && (row.OccurredAt < at || row.OccurredAt == at && row.Id.CompareTo(before) < 0))
            .OrderByDescending(row => row.OccurredAt).ThenByDescending(row => row.Id).Take(PageSize)
            .Select(row => new Entry(row.Id, row.Kind, row.OccurredAt, row.ActorId, null, null, null, null))
            .ToArrayAsync(ct);
        var gameRows = await (from result in games.Results.AsNoTracking()
                join room in games.Rooms.AsNoTracking() on result.RoomId equals room.Id
                where room.Participants.Any(player => player.OwnerId == owner && player.CredentialId != null) &&
                    (result.CompletedAt < at || result.CompletedAt == at && result.Id.CompareTo(before) < 0)
                orderby result.CompletedAt descending, result.Id descending
                select new Entry(result.Id, "game-finished", result.CompletedAt, null, null, null, room.GameId, null))
            .Take(PageSize).ToArrayAsync(ct);
        var walletRows = await wallet.Entries.AsNoTracking().Where(row => row.AccountId == owner &&
                (row.Kind == "daily-reward" || row.Kind == "joining-bonus" || row.Kind == "admin-adjustment"
                 || row.Kind == "transfer-in" || row.Kind == "transfer-out" || row.Kind == "challenge-reward"
                 || row.Kind == "shop-purchase" || row.Kind == "game-entry") &&
                (row.CreatedAt < at || row.CreatedAt == at && row.Id.CompareTo(before) < 0))
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(PageSize)
            .Select(row => new Entry(row.Id, row.Kind, row.CreatedAt, row.ActorId, null, null, null, row.Delta))
            .ToArrayAsync(ct);
        var page = socialRows.Concat(securityRows).Concat(gameRows).Concat(walletRows)
            .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id).Take(PageSize).ToArray();
        var conversationIds = page.Select(row => row.ConversationId).OfType<Guid>().Distinct().ToArray();
        var conversations = await social.Conversations.AsNoTracking().Where(room => conversationIds.Contains(room.Id))
            .ToDictionaryAsync(room => room.Id, ct);
        var people = page.SelectMany(row => new[] { row.ActorId, row.PeerId }).OfType<Guid>().Append(owner)
            .Concat(conversations.Values.SelectMany(room => new[] { room.DirectLeftId, room.DirectRightId }).OfType<Guid>());
        var names = await NamesAsync(people, owner, elevated, ct);
        return page.Select<Entry, object>(row =>
        {
            var peer = row.PeerId;
            string? roomTitle = null;
            if (row.ConversationId is Guid roomId && conversations.TryGetValue(roomId, out var room))
            {
                if (room.Kind == "direct") peer = room.DirectLeftId == owner ? room.DirectRightId : room.DirectLeftId;
                else roomTitle = room.Title;
            }
            return new
            {
                row.Id, row.Kind, Title = Label(row.Kind), row.CreatedAt, AccountName = names.GetValueOrDefault(owner),
                ActorName = row.ActorId is Guid actor ? names.GetValueOrDefault(actor) : null,
                ContextName = row.GameId is { } game ? GameCatalog.Find(game)?.Title ?? game :
                    peer is Guid person ? names.GetValueOrDefault(person) : roomTitle,
                row.Amount
            };
        }).ToArray();
    }

    internal async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> accounts, Guid self, bool elevated, CancellationToken ct)
    {
        var ids = accounts.Distinct().ToArray();
        var people = await identity.Accounts.AsNoTracking().Where(account => ids.Contains(account.Id) && account.Status != "erased")
            .ToArrayAsync(ct);
        return people.ToDictionary(account => account.Id, account => Name(account, elevated || account.Id == self));
    }

    internal string Name(IdentityAccount account, bool fullName = true)
    {
        var saved = fullName && account.Status != "erased"
            ? secrets.Unprotect(account.FullNameCiphertext, $"profile-name/{account.Id}") : null;
        return string.IsNullOrWhiteSpace(saved) ? account.DisplayName : saved;
    }

    internal static string Label(string kind) => kind switch
    {
        "chat-message-sent" => "Sent a message",
        "chat-message-edited" => "Edited a message",
        "chat-message-deleted" => "Deleted a message",
        "chat-photo-sent" => "Sent a photo",
        "chat-audio-sent" => "Sent an audio attachment",
        "chat-video-sent" => "Sent a video",
        "friend-request-sent" => "Sent a friend request",
        "friend-request-accepted" => "Accepted a friend request",
        "friend-request-rejected" => "Declined a friend request",
        "friend-request-cancelled" => "Canceled a friend request",
        "friend-removed" => "Removed a friend",
        "group-created" => "Created a group",
        "account-blocked" => "Blocked a member",
        "account-unblocked" => "Unblocked a member",
        "account.approved" => "Approved by an Admin",
        "account.rejected" => "Rejected by an Admin",
        "account.suspended" => "Suspended by an Admin",
        "account.archived" => "Archived by an Admin",
        "account.restored" => "Restored by an Admin",
        "account.created" => "Registered an account",
        "account.contact-submitted" => "Submitted contact details",
        "session.started" or "session.new-device" => "Signed in",
        "session.logged-out" => "Signed out",
        "password.reset" => "Reset the account password",
        "password.changed" => "Changed the account password",
        "password.temporary-issued" => "Admin issued a temporary password",
        "password.temporary-used" => "Replaced the password using a temporary password",
        "passkey.signed-in" => "Signed in with a passkey",
        "mobile.refreshed" => "Refreshed a trusted mobile session",
        "game-finished" => "Finished a game",
        "joining-bonus" => "Received the joining bonus",
        "daily-reward" => "Claimed a daily reward",
        "admin-adjustment" => "Admin adjusted the wallet",
        "transfer-in" => "Received coins",
        "transfer-out" => "Sent coins",
        "challenge-reward" => "Earned a challenge reward",
        "shop-purchase" => "Bought a cosmetic item",
        "game-entry" => "Paid game entry coins",
        "page-dashboard" => "Opened Home",
        "page-chat" => "Opened Chats",
        "page-studio" => "Opened Creative Studio",
        "page-peace" => "Opened Peace Zone",
        "page-roadmap" => "Opened What’s Next",
        _ when kind.StartsWith("page-", StringComparison.Ordinal) => "Opened " + kind[5..],
        _ => kind.Replace('-', ' ').Replace('.', ' ')
    };

    private sealed record Entry(Guid Id, string Kind, DateTimeOffset CreatedAt, Guid? ActorId, Guid? PeerId,
        Guid? ConversationId, string? GameId, long? Amount);
}
