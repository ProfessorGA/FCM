using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Social;

public sealed class SupportTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid ClientOperationId { get; set; }
    public byte[] Subject { get; set; } = [];
    public string Category { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "open";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? FirstResponseAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DateTimeOffset? StaffUpdatedAt { get; set; }
    public DateTimeOffset? OwnerViewedAt { get; set; }
    public int? FeedbackRating { get; set; }
    public byte[]? FeedbackComment { get; set; }
    public DateTimeOffset? FeedbackAt { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class SupportMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TicketId { get; set; }
    public Guid AuthorId { get; set; }
    public Guid ClientOperationId { get; set; }
    public bool FromStaff { get; set; }
    public byte[] Body { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

internal static class SupportModels
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<SupportTicket>(entry =>
        {
            entry.ToTable("support_threads", table =>
            {
                table.HasCheckConstraint("CK_support_threads_status", "\"Status\" IN ('open', 'waiting-for-user', 'resolved')");
                table.HasCheckConstraint("CK_support_threads_feedback_rating", "\"FeedbackRating\" BETWEEN 1 AND 5");
            });
            entry.HasIndex(ticket => new { ticket.OwnerId, ticket.ClientOperationId }).IsUnique();
            entry.HasIndex(ticket => new { ticket.OwnerId, ticket.UpdatedAt, ticket.Id });
            entry.HasIndex(ticket => new { ticket.OwnerId, ticket.CreatedAt });
            entry.HasIndex(ticket => new { ticket.UpdatedAt, ticket.Id });
            entry.HasIndex(ticket => new { ticket.Status, ticket.UpdatedAt, ticket.Id });
            entry.HasIndex(ticket => ticket.CreatedAt);
            entry.Property(ticket => ticket.Category).HasMaxLength(12);
            entry.Property(ticket => ticket.Priority).HasMaxLength(8);
            entry.Property(ticket => ticket.Status).HasMaxLength(20);
            entry.Property(ticket => ticket.Version).IsConcurrencyToken();
        });
        model.Entity<SupportMessage>(entry =>
        {
            entry.ToTable("support_messages");
            entry.HasOne<SupportTicket>().WithMany().HasForeignKey(message => message.TicketId);
            entry.HasIndex(message => new { message.TicketId, message.AuthorId, message.ClientOperationId }).IsUnique();
            entry.HasIndex(message => new { message.TicketId, message.CreatedAt, message.Id });
        });
    }
}
