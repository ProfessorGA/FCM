using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Infrastructure.Social;

public sealed class ChatUpload
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid OperationId { get; set; }
    public Guid QuoteVersion { get; set; }
    public string Kind { get; set; } = "";
    public int Bytes { get; set; }
    public byte[] Caption { get; set; } = [];
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ChatAttachment
{
    public Guid MessageId { get; set; }
    public Guid OwnerId { get; set; }
    public string ContentType { get; set; } = "";
    public int Bytes { get; set; }
    public byte[] Payload { get; set; } = [];
    public DateTimeOffset ExpiresAt { get; set; }
}

internal static class ChatMediaModels
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<ChatMessage>().Property(message => message.AttachmentKind).HasMaxLength(8);
        model.Entity<ChatUpload>(entry =>
        {
            entry.ToTable("chat_upload_reservations", table =>
                table.HasCheckConstraint("chat_upload_size", "\"Bytes\" BETWEEN 1 AND 10000000"));
            entry.HasIndex(upload => new { upload.ConversationId, upload.OwnerId, upload.OperationId }).IsUnique();
            entry.HasIndex(upload => upload.ExpiresAt);
            entry.HasIndex(upload => upload.OwnerId);
            entry.Property(upload => upload.Kind).HasMaxLength(8);
            entry.HasOne<Conversation>().WithMany().HasForeignKey(upload => upload.ConversationId);
        });
        model.Entity<ChatAttachment>(entry =>
        {
            entry.ToTable("chat_attachments", table =>
                table.HasCheckConstraint("chat_attachment_size", "\"Bytes\" BETWEEN 1 AND 10000000"));
            entry.HasKey(attachment => attachment.MessageId);
            entry.Property(attachment => attachment.MessageId).ValueGeneratedNever();
            entry.HasIndex(attachment => attachment.ExpiresAt);
            entry.HasIndex(attachment => attachment.OwnerId);
            entry.Property(attachment => attachment.ContentType).HasMaxLength(24);
            entry.HasOne<ChatMessage>().WithOne().HasForeignKey<ChatAttachment>(attachment => attachment.MessageId);
        });
    }
}
