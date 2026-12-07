using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace FriendsPlatform.Infrastructure.Social;

public sealed class SocialDbContext(DbContextOptions<SocialDbContext> options) : DbContext(options)
{
    public DbSet<FriendRequest> Requests => Set<FriendRequest>();
    public DbSet<Friendship> Friendships => Set<Friendship>();
    public DbSet<UserBlock> Blocks => Set<UserBlock>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> Members => Set<ConversationMember>();
    public DbSet<ChatMessage> Messages => Set<ChatMessage>();
    public DbSet<ChatUpload> ChatUploads => Set<ChatUpload>();
    public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();
    public DbSet<MessageEdit> MessageEdits => Set<MessageEdit>();
    public DbSet<MessageReaction> Reactions => Set<MessageReaction>();
    public DbSet<GroupInvitation> GroupInvitations => Set<GroupInvitation>();
    public DbSet<InboxNotification> Notifications => Set<InboxNotification>();
    public DbSet<BrowserPushSubscription> PushSubscriptions => Set<BrowserPushSubscription>();
    public DbSet<PushPreference> PushPreferences => Set<PushPreference>();
    public DbSet<PushJob> PushQueue => Set<PushJob>();
    public DbSet<DeliveryEvent> DeliveryEvents => Set<DeliveryEvent>();
    public DbSet<UserPreference> Preferences => Set<UserPreference>();
    public DbSet<GuestSession> Guests => Set<GuestSession>();
    public DbSet<GuestActivityEntry> GuestActivity => Set<GuestActivityEntry>();
    public DbSet<ActivityEntry> Activity => Set<ActivityEntry>();
    public DbSet<ActivityAggregate> Aggregates => Set<ActivityAggregate>();
    public DbSet<PresenceDay> ObservedPresence => Set<PresenceDay>();
    public DbSet<PresenceMonth> PresenceTotals => Set<PresenceMonth>();
    public DbSet<UserReport> Reports => Set<UserReport>();
    public DbSet<SupportTicket> SupportTickets => Set<SupportTicket>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();
    public DbSet<PrivacyErasureRequest> PrivacyRequests => Set<PrivacyErasureRequest>();
    public DbSet<PrivacyAuditEntry> PrivacyAudit => Set<PrivacyAuditEntry>();
    public DbSet<PlatformPolicy> PlatformPolicies => Set<PlatformPolicy>();
    public DbSet<PlatformAuditEntry> PlatformAudit => Set<PlatformAuditEntry>();
    public DbSet<ChatReviewAudit> ReviewAudits => Set<ChatReviewAudit>();
    public DbSet<EncryptedDataProtectionKey> DataProtectionKeys => Set<EncryptedDataProtectionKey>();
    public DbSet<MaintenanceRun> MaintenanceRuns => Set<MaintenanceRun>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, postgres => postgres.MigrationsHistoryTable("__SocialMigrations"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("social");
        SupportModels.Configure(model);
        ChatMediaModels.Configure(model);
        PresenceDays.Configure(model);
        model.Entity<FriendRequest>(e =>
        {
            e.ToTable("friend_requests");
            e.HasIndex(x => new { x.LeftId, x.RightId }).IsUnique().HasFilter("\"Status\" = 'pending'");
            e.HasIndex(x => new { x.ToId, x.Status, x.CreatedAt });
            e.HasIndex(x => new { x.FromId, x.Status, x.CreatedAt });
            e.Property(x => x.Status).HasMaxLength(12);
        });
        model.Entity<Friendship>(e =>
        {
            e.ToTable("friendships");
            e.HasKey(x => new { x.LeftId, x.RightId });
            e.HasIndex(x => x.RightId);
        });
        model.Entity<UserBlock>(e =>
        {
            e.ToTable("user_blocks");
            e.HasKey(x => new { x.OwnerId, x.BlockedId });
            e.HasIndex(x => x.BlockedId);
        });
        model.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.HasIndex(x => new { x.DirectLeftId, x.DirectRightId }).IsUnique();
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.Kind).HasMaxLength(12);
        });
        model.Entity<ConversationMember>(e =>
        {
            e.ToTable("conversation_members");
            e.HasKey(x => new { x.ConversationId, x.UserId });
            e.HasIndex(x => x.UserId);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId);
            e.Property(x => x.Role).HasMaxLength(12);
        });
        model.Entity<ChatMessage>(e =>
        {
            e.ToTable("messages");
            e.HasIndex(x => new { x.ConversationId, x.SenderId, x.ClientOperationId }).IsUnique();
            e.HasIndex(x => new { x.ConversationId, x.CreatedAt, x.Id });
            e.HasIndex(x => x.ExpiresAt);
            e.HasIndex(x => new { x.SenderId, x.CreatedAt, x.Id });
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId);
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.ReplyToId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<MessageEdit>(e =>
        {
            e.ToTable("message_edits");
            e.HasIndex(x => new { x.MessageId, x.CreatedAt });
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.MessageId);
        });
        model.Entity<MessageReaction>(e =>
        {
            e.ToTable("message_reactions");
            e.HasKey(x => new { x.MessageId, x.UserId, x.Emoji });
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.MessageId);
            e.Property(x => x.Emoji).HasMaxLength(16);
        });
        model.Entity<GroupInvitation>(e =>
        {
            e.ToTable("group_invitations");
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId);
            e.HasIndex(x => new { x.ConversationId, x.InvitedId }).IsUnique();
            e.HasIndex(x => new { x.InvitedId, x.ExpiresAt });
        });
        model.Entity<InboxNotification>(e =>
        {
            e.ToTable("notifications");
            e.HasIndex(x => new { x.UserId, x.CreatedAt, x.Id });
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.Kind).HasMaxLength(32);
        });
        model.Entity<BrowserPushSubscription>(e =>
        {
            e.ToTable("push_subscriptions");
            e.HasIndex(x => x.EndpointHash).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.EndpointHash).HasMaxLength(64);
        });
        model.Entity<PushPreference>(e =>
        {
            e.ToTable("notification_preferences");
            e.HasKey(x => x.UserId);
            e.Property(x => x.Support).HasDefaultValue(true);
        });
        model.Entity<PushJob>(e =>
        {
            e.ToTable("push_outbox");
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => new { x.SentAt, x.NextAttemptAt });
            e.HasIndex(x => new { x.UserId, x.Category, x.CreatedAt });
            e.HasIndex(x => x.GameInvitationId).IsUnique().HasFilter("\"GameInvitationId\" IS NOT NULL");
            e.Property(x => x.Category).HasMaxLength(12);
        });
        model.Entity<DeliveryEvent>(e =>
        {
            e.ToTable("delivery_outbox");
            e.HasKey(x => x.Sequence);
            e.Property(x => x.Sequence).UseIdentityAlwaysColumn();
            e.HasIndex(x => new { x.UserId, x.Sequence });
            e.HasIndex(x => x.ReferenceId).HasFilter("\"ReferenceId\" IS NOT NULL");
            e.HasIndex(x => new { x.DeliveredAt, x.NextAttemptAt });
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.Kind).HasMaxLength(32);
        });
        model.Entity<UserPreference>(e =>
        {
            e.ToTable("user_preferences");
            e.HasKey(x => x.UserId);
            e.Property(x => x.Theme).HasMaxLength(12);
            e.Property(x => x.TabTitle).HasMaxLength(40);
            e.Property(x => x.TabIcon).HasMaxLength(12);
        });
        model.Entity<GuestSession>(e =>
        {
            e.ToTable("guest_sessions");
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.Browser).HasMaxLength(12);
            e.Property(x => x.OperatingSystem).HasMaxLength(12);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
        });
        model.Entity<GuestActivityEntry>(e =>
        {
            e.ToTable("guest_activity_events");
            e.HasOne<GuestSession>().WithMany().HasForeignKey(x => x.GuestId);
            e.Property(x => x.Page).HasMaxLength(16);
            e.HasIndex(x => new { x.GuestId, x.CreatedAt });
        });
        model.Entity<ActivityEntry>(e =>
        {
            e.ToTable("activity_events");
            e.Property(x => x.Browser).HasMaxLength(12);
            e.Property(x => x.OperatingSystem).HasMaxLength(12);
            e.HasIndex(x => new { x.UserId, x.CreatedAt, x.Id });
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.Kind).HasMaxLength(32);
        });
        model.Entity<ActivityAggregate>(e =>
        {
            e.ToTable("monthly_aggregates");
            e.HasKey(x => new { x.Month, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(32);
        });
        model.Entity<UserReport>(e =>
        {
            e.ToTable("support_tickets");
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasIndex(x => x.ReporterId);
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Status).HasMaxLength(12);
        });
        model.Entity<PrivacyErasureRequest>(e =>
        {
            e.ToTable("privacy_erasure_requests");
            e.Property(x => x.Status).HasMaxLength(12);
            e.HasIndex(x => x.UserId).IsUnique().HasFilter("\"Status\" IN ('pending','held')");
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => new { x.CreatedAt, x.Id });
        });
        model.Entity<PrivacyAuditEntry>(e =>
        {
            e.ToTable("privacy_audit");
            e.HasKey(x => new { x.RequestId, x.Sequence });
            e.HasOne<PrivacyErasureRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Action).HasMaxLength(16);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.PreviousHash).HasMaxLength(64);
        });
        model.Entity<PlatformPolicy>(e =>
        {
            e.ToTable("platform_policy", table => table.HasCheckConstraint("CK_platform_policy_singleton", "\"Id\" = 1"));
            e.Property(x => x.Id).ValueGeneratedNever();
        });
        model.Entity<PlatformAuditEntry>(e =>
        {
            e.ToTable("platform_audit");
            e.HasKey(x => x.Sequence);
            e.Property(x => x.Sequence).ValueGeneratedNever();
            e.Property(x => x.Action).HasMaxLength(32);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.PreviousHash).HasMaxLength(64);
        });
        model.Entity<ChatReviewAudit>(e =>
        {
            e.ToTable("chat_review_audit");
            e.HasKey(x => x.Sequence);
            e.Property(x => x.Sequence).ValueGeneratedNever();
            e.HasIndex(x => new { x.ConversationId, x.CreatedAt });
        });
        model.Entity<MaintenanceRun>().ToTable("maintenance_runs");
        model.Entity<EncryptedDataProtectionKey>(e =>
        {
            e.ToTable("data_protection_keys");
            e.Property(x => x.Label).HasMaxLength(120);
        });
    }
}

internal sealed class SocialDesignFactory : IDesignTimeDbContextFactory<SocialDbContext>
{
    public SocialDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SocialDbContext>();
        SocialDbContext.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Platform")
            ?? "Host=localhost;Database=fcm;Username=fcm");
        return new SocialDbContext(options.Options);
    }
}

public sealed class FriendRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FromId { get; set; }
    public Guid ToId { get; set; }
    public Guid LeftId { get; set; }
    public Guid RightId { get; set; }
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class Friendship
{
    public Guid LeftId { get; set; }
    public Guid RightId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class UserBlock
{
    public Guid OwnerId { get; set; }
    public Guid BlockedId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Conversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "group";
    public string Title { get; set; } = "";
    public Guid? DirectLeftId { get; set; }
    public Guid? DirectRightId { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastMessageAt { get; set; }
    public int? RetentionHours { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

public sealed class ConversationMember
{
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "member";
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset? LeftAt { get; set; }
    public DateTimeOffset? ReadThrough { get; set; }
    public bool Pinned { get; set; }
}

public sealed class ChatMessage
{
    public string? AttachmentKind { get; set; }
    public DateTimeOffset? AttachmentExpiresAt { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public Guid SenderId { get; set; }
    public Guid ClientOperationId { get; set; }
    public Guid? ReplyToId { get; set; }
    public byte[] Body { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class MessageEdit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public byte[] PreviousBody { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class MessageReaction
{
    public Guid MessageId { get; set; }
    public Guid UserId { get; set; }
    public string Emoji { get; set; } = "";
}

public sealed class GroupInvitation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public Guid InvitedId { get; set; }
    public Guid InviterId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class InboxNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid ReferenceId { get; set; }
    public string Kind { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public sealed class DeliveryEvent
{
    public Guid? ReferenceId { get; set; }
    public long Sequence { get; set; }
    public Guid UserId { get; set; }
    public Guid? ConversationId { get; set; }
    public string Kind { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public int Attempts { get; set; }
}

public sealed class UserPreference
{
    public Guid UserId { get; set; }
    public string Theme { get; set; } = "dark";
    public string TabTitle { get; set; } = "";
    public string TabIcon { get; set; } = "default";
    public bool Compact { get; set; }
    public bool NotificationPreviews { get; set; }
}

public sealed class ActivityEntry
{
    public string? Browser { get; set; }
    public string? OperatingSystem { get; set; }
    public int DurationSeconds { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid? PeerId { get; set; }
    public Guid? ConversationId { get; set; }
    public string Kind { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ActivityAggregate
{
    public DateOnly Month { get; set; }
    public string Kind { get; set; } = "";
    public long EventCount { get; set; }
}

public sealed class UserReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReporterId { get; set; }
    public Guid? SubjectId { get; set; }
    public string Kind { get; set; } = "feedback";
    public string Status { get; set; } = "open";
    public byte[] Details { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class ChatReviewAudit
{
    public long Sequence { get; set; }
    public Guid ActorId { get; set; }
    public Guid SessionId { get; set; }
    public Guid ConversationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public byte[] Reason { get; set; } = [];
    public string PreviousHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public sealed class MaintenanceRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; }
    public int RemovedActivity { get; set; }
    public int ClearedMessages { get; set; }
}


public sealed class BrowserPushSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string EndpointHash { get; set; } = "";
    public byte[] Payload { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PushPreference
{
    public Guid UserId { get; set; }
    public bool Friends { get; set; } = true;
    public bool Groups { get; set; } = true;
    public bool Messages { get; set; }
    public bool Support { get; set; } = true;
    public bool Planner { get; set; }
    public bool Wallet { get; set; }
    public bool Challenges { get; set; }
    public bool Account { get; set; }
    public bool GameInvites { get; set; }
}

public sealed class PushJob
{
    public Guid? GameInvitationId { get; set; }
    public Guid? ConversationId { get; set; }
    public Guid? PlannerEventId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Category { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? ProviderAcceptedAt { get; set; }
    public DateTimeOffset? ClientConfirmedAt { get; set; }
    public string? ConfirmationHash { get; set; }
    public string? Outcome { get; set; }
    public int Attempts { get; set; }
}

public sealed class EncryptedDataProtectionKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Label { get; set; } = "";
    public byte[] Payload { get; set; } = [];
}

public sealed class GuestSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TokenHash { get; set; } = "";
    public string Browser { get; set; } = "";
    public string OperatingSystem { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class GuestActivityEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GuestId { get; set; }
    public string Page { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public int DurationSeconds { get; set; }
}

public sealed class PrivacyErasureRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PrivacyAuditEntry
{
    public Guid RequestId { get; set; }
    public int Sequence { get; set; }
    public Guid ActorId { get; set; }
    public Guid SessionId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public byte[] Reason { get; set; } = [];
    public string PreviousHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public sealed class PlatformPolicy
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    public int? DefaultGroupRetentionHours { get; set; }
    public bool GuestAnalyticsEnabled { get; set; } = true;
    public bool ChatUploadsPaused { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class PlatformAuditEntry
{
    public long Sequence { get; set; }
    public Guid ActorId { get; set; }
    public Guid SessionId { get; set; }
    public Guid? TargetId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public byte[] EncryptedDetail { get; set; } = [];
    public string PreviousHash { get; set; } = "";
    public string Hash { get; set; } = "";
}
