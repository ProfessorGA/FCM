using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Community;

public sealed class StudioBoard
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? OwnerId { get; set; }
    public Guid? GuestId { get; set; }
    public Guid OperationId { get; set; }
    public byte[] Title { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public int Sequence { get; set; }
}

public sealed class StudioStroke
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BoardId { get; set; }
    public Guid AuthorId { get; set; }
    public Guid OperationId { get; set; }
    public int Sequence { get; set; }
    public byte[] Ink { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

internal static class StudioModels
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<StudioBoard>(builder =>
        {
            builder.ToTable("studio_boards");
            builder.HasIndex(board => new { board.OwnerId, board.OperationId }).IsUnique();
            builder.HasIndex(board => new { board.OwnerId, board.ClosedAt });
            builder.HasIndex(board => new { board.GuestId, board.ClosedAt });
        });
        model.Entity<StudioStroke>(builder =>
        {
            builder.ToTable("studio_strokes");
            builder.HasOne<StudioBoard>().WithMany().HasForeignKey(stroke => stroke.BoardId);
            builder.HasIndex(stroke => new { stroke.BoardId, stroke.AuthorId, stroke.OperationId }).IsUnique();
            builder.HasIndex(stroke => new { stroke.BoardId, stroke.Sequence }).IsUnique();
            builder.HasIndex(stroke => stroke.AuthorId);
        });
    }
}
