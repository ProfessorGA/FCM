using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FriendsPlatform.Api.Social;

internal sealed record MediaUsage(long Stored, long Reserved, long Pending);

internal static class MediaStorage
{
    internal const long Headroom = 100_000_000;

    internal static Task<MediaUsage> Measure(DbContext db, Guid? owner, CancellationToken ct) =>
        db.Database.SqlQuery<MediaUsage>($"""
            SELECT COALESCE(SUM("Bytes") FILTER (WHERE NOT reserved), 0) AS "Stored",
                COALESCE(SUM("Bytes") FILTER (WHERE reserved), 0) AS "Reserved",
                COUNT(*) FILTER (WHERE reserved) AS "Pending"
            FROM (
                SELECT "OwnerId", "Bytes", false AS reserved FROM social.chat_attachments
                UNION ALL SELECT "OwnerId", "Bytes", false FROM community.explore_photos
                UNION ALL SELECT "OwnerId", "Bytes", true FROM social.chat_upload_reservations
                UNION ALL SELECT "OwnerId", "Bytes", true FROM community.explore_photo_reservations WHERE "CompletedAt" IS NULL
            ) media
            WHERE {owner}::uuid IS NULL OR "OwnerId" = {owner}::uuid
            """).SingleAsync(ct);

    internal static async Task<bool> HasCapacity(DbContext db, Guid owner, int bytes, ChatMediaPolicy policy, CancellationToken ct)
    {
        var total = await Measure(db, null, ct);
        if (total.Stored + total.Reserved + bytes > policy.GlobalLimit) return false;
        var owned = await Measure(db, owner, ct);
        if (owned.Stored + owned.Reserved + bytes > policy.AccountLimit) return false;
        try
        {
            var current = await db.Database.SqlQuery<long>($"""SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(ct);
            return current + total.Reserved + bytes + Headroom < policy.StorageBudget;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return false;
        }
    }

    internal static Task Cleanup(DbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM social.chat_upload_reservations WHERE "Id" IN (
                SELECT "Id" FROM social.chat_upload_reservations WHERE "ExpiresAt" <= {now} ORDER BY "ExpiresAt" LIMIT 80);
            DELETE FROM social.chat_attachments WHERE "MessageId" IN (
                SELECT "MessageId" FROM social.chat_attachments WHERE "ExpiresAt" <= {now} ORDER BY "ExpiresAt" LIMIT 80);
            DELETE FROM community.explore_photo_reservations WHERE "Id" IN (
                SELECT "Id" FROM community.explore_photo_reservations WHERE "CompletedAt" IS NULL AND "ExpiresAt" <= {now}
                ORDER BY "ExpiresAt" LIMIT 80);
            DELETE FROM community.explore_photos WHERE "PostId" IN (
                SELECT "PostId" FROM community.explore_photos WHERE "ExpiresAt" <= {now} ORDER BY "ExpiresAt" LIMIT 80);
            """, ct);

    internal static IResult StorageFull() => Results.Problem(statusCode: 409, title: "Attachment storage is full.");
}
