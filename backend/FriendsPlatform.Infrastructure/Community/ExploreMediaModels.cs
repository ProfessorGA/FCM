using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Community;

public sealed class ExplorePhoto
{
    public Guid PostId { get; set; }
    public Guid OwnerId { get; set; }
    public int Bytes { get; set; }
    public byte[] Payload { get; set; } = [];
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ExplorePhotoUpload
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid OperationId { get; set; }
    public Guid QuoteVersion { get; set; }
    public Guid? SpaceId { get; set; }
    public int Bytes { get; set; }
    public string Audience { get; set; } = "";
    public byte[] Caption { get; set; } = [];
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

internal static class ExploreMediaModels
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<ExplorePhoto>(entry =>
        {
            entry.ToTable("explore_photos", table => table.HasCheckConstraint("explore_photo_size", "\"Bytes\" BETWEEN 1 AND 1000000"));
            entry.HasKey(photo => photo.PostId);
            entry.Property(photo => photo.PostId).ValueGeneratedNever();
            entry.HasOne<CommunityPost>().WithOne().HasForeignKey<ExplorePhoto>(photo => photo.PostId);
            entry.HasIndex(photo => photo.OwnerId);
            entry.HasIndex(photo => photo.ExpiresAt);
        });
        model.Entity<ExplorePhotoUpload>(entry =>
        {
            entry.ToTable("explore_photo_reservations", table => table.HasCheckConstraint("explore_photo_upload_size", "\"Bytes\" BETWEEN 1 AND 1000000"));
            entry.Property(upload => upload.Audience).HasMaxLength(12);
            entry.HasIndex(upload => new { upload.OwnerId, upload.OperationId }).IsUnique();
            entry.HasIndex(upload => upload.ExpiresAt);
        });
    }
}
