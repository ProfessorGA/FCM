using FriendsPlatform.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FriendsPlatform.Infrastructure.Community;

public sealed class CommunityDbContext(DbContextOptions<CommunityDbContext> options, FcmAccountPolicy? accounts = null) : DbContext(options)
{
    public bool AllowPendingAccess => accounts?.AllowPendingAccess == true;

    public DbSet<CommunityPost> Posts => Set<CommunityPost>();
    public DbSet<ExplorePhoto> Photos => Set<ExplorePhoto>();
    public DbSet<ExplorePhotoUpload> PhotoUploads => Set<ExplorePhotoUpload>();
    public DbSet<InterestSpace> Spaces => Set<InterestSpace>();
    public DbSet<CommunityComment> Comments => Set<CommunityComment>();
    public DbSet<CommunityReaction> Reactions => Set<CommunityReaction>();
    public DbSet<CommunitySave> Saves => Set<CommunitySave>();
    public DbSet<ExplorePollOption> PollOptions => Set<ExplorePollOption>();
    public DbSet<ExplorePollVote> PollVotes => Set<ExplorePollVote>();
    public DbSet<PlannerEvent> Events => Set<PlannerEvent>();
    public DbSet<PlannerGuest> Guests => Set<PlannerGuest>();
    public DbSet<PlannerDateVote> PlannerDateVotes => Set<PlannerDateVote>();
    public DbSet<RoadmapItem> Roadmap => Set<RoadmapItem>();
    public DbSet<RoadmapVote> RoadmapVotes => Set<RoadmapVote>();
    public DbSet<StudioBoard> StudioBoards => Set<StudioBoard>();
    public DbSet<StudioStroke> StudioStrokes => Set<StudioStroke>();
    public DbSet<CommunityPerson> People => Set<CommunityPerson>();
    public DbSet<CommunityFriend> Friends => Set<CommunityFriend>();
    public DbSet<CommunityBlock> Blocks => Set<CommunityBlock>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, postgres => postgres.MigrationsHistoryTable("__CommunityMigrations"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("community");
        ExploreMediaModels.Configure(model);
        StudioModels.Configure(model);
        model.Entity<CommunityPerson>(entry =>
        {
            entry.ToTable("users", "public", table => table.ExcludeFromMigrations());
            entry.HasKey(person => person.Id);
        });
        model.Entity<CommunityFriend>(entry =>
        {
            entry.ToTable("friendships", "social", table => table.ExcludeFromMigrations());
            entry.HasKey(friend => new { friend.LeftId, friend.RightId });
        });
        model.Entity<CommunityBlock>(entry =>
        {
            entry.ToTable("user_blocks", "social", table => table.ExcludeFromMigrations());
            entry.HasKey(block => new { block.OwnerId, block.BlockedId });
        });
        model.Entity<CommunityPost>(entry =>
        {
            entry.ToTable("posts");
            entry.HasIndex(post => new { post.AuthorId, post.OperationId }).IsUnique();
            entry.HasIndex(post => new { post.CreatedAt, post.Id });
            entry.HasIndex(post => new { post.AuthorId, post.CreatedAt, post.Id });
            entry.HasIndex(post => post.ExpiresAt).HasFilter("\"ExpiresAt\" IS NOT NULL");
            entry.HasIndex(post => new { post.SpaceId, post.CreatedAt, post.Id });
            entry.HasOne<InterestSpace>().WithMany().HasForeignKey(post => post.SpaceId).OnDelete(DeleteBehavior.Restrict);
            entry.Property(post => post.Kind).HasMaxLength(12);
            entry.Property(post => post.Audience).HasMaxLength(12);
            entry.Property(post => post.InitialAudience).HasMaxLength(12);
        });
        model.Entity<InterestSpace>(entry =>
        {
            entry.ToTable("interest_spaces");
            entry.HasIndex(space => new { space.OwnerId, space.OperationId }).IsUnique();
            entry.HasIndex(space => new { space.OwnerId, space.CreatedAt });
        });
        model.Entity<CommunityComment>(entry =>
        {
            entry.ToTable("comments");
            entry.HasOne<CommunityPost>().WithMany().HasForeignKey(comment => comment.PostId);
            entry.HasIndex(comment => new { comment.PostId, comment.AuthorId, comment.OperationId }).IsUnique();
            entry.HasIndex(comment => new { comment.PostId, comment.CreatedAt, comment.Id });
            entry.HasIndex(comment => comment.AuthorId);
        });
        model.Entity<CommunityReaction>(entry =>
        {
            entry.ToTable("reactions");
            entry.HasOne<CommunityPost>().WithMany().HasForeignKey(reaction => reaction.PostId);
            entry.HasKey(reaction => new { reaction.PostId, reaction.UserId });
            entry.HasIndex(reaction => reaction.UserId);
            entry.Property(reaction => reaction.Kind).HasMaxLength(12);
        });
        model.Entity<CommunitySave>(entry =>
        {
            entry.ToTable("saves");
            entry.HasOne<CommunityPost>().WithMany().HasForeignKey(save => save.PostId);
            entry.HasKey(save => new { save.PostId, save.UserId });
            entry.HasIndex(save => save.UserId);
        });
        model.Entity<ExplorePollOption>(entry =>
        {
            entry.ToTable("poll_options");
            entry.HasIndex(option => new { option.PostId, option.Order }).IsUnique();
            entry.HasOne<CommunityPost>().WithMany().HasForeignKey(option => option.PostId);
        });
        model.Entity<ExplorePollVote>(entry =>
        {
            entry.ToTable("poll_votes");
            entry.HasKey(vote => new { vote.PostId, vote.UserId });
            entry.HasIndex(vote => vote.UserId);
            entry.HasOne<ExplorePollOption>().WithMany().HasForeignKey(vote => vote.OptionId);
        });
        model.Entity<PlannerEvent>(entry =>
        {
            entry.ToTable("planner_events");
            entry.HasIndex(plan => new { plan.OwnerId, plan.OperationId }).IsUnique();
            entry.HasIndex(plan => new { plan.StartsAt, plan.Id });
            entry.HasIndex(plan => new { plan.OwnerId, plan.StartsAt });
            entry.HasIndex(plan => plan.ReminderAt).HasFilter("\"ReminderAt\" IS NOT NULL AND \"ReminderSentAt\" IS NULL");
            entry.Property(plan => plan.Category).HasMaxLength(12);
        });
        model.Entity<PlannerGuest>(entry =>
        {
            entry.ToTable("planner_rsvps");
            entry.HasOne<PlannerEvent>().WithMany().HasForeignKey(guest => guest.EventId);
            entry.HasKey(guest => new { guest.EventId, guest.UserId });
            entry.HasIndex(guest => guest.UserId);
            entry.Property(guest => guest.Status).HasMaxLength(12);
        });
        model.Entity<PlannerDateVote>(entry =>
        {
            entry.ToTable("planner_date_votes");
            entry.HasKey(vote => new { vote.EventId, vote.UserId });
            entry.HasIndex(vote => vote.UserId);
            entry.HasOne<PlannerGuest>().WithMany().HasForeignKey(vote => new { vote.EventId, vote.UserId });
        });
        model.Entity<RoadmapItem>(entry =>
        {
            entry.ToTable("roadmap_items");
            entry.Property(item => item.Status).HasMaxLength(16);
            entry.HasIndex(item => new { item.CreatedAt, item.Id });
            entry.HasIndex(item => new { item.AuthorId, item.OperationId }).IsUnique();
        });
        model.Entity<RoadmapVote>(entry =>
        {
            entry.ToTable("roadmap_votes");
            entry.HasKey(vote => new { vote.ItemId, vote.UserId });
            entry.HasIndex(vote => vote.UserId);
            entry.HasOne<RoadmapItem>().WithMany().HasForeignKey(vote => vote.ItemId);
        });
    }
}

public sealed class CommunityDbContextFactory : IDesignTimeDbContextFactory<CommunityDbContext>
{
    public CommunityDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CommunityDbContext>();
        CommunityDbContext.Configure(options, "Host=127.0.0.1;Database=fcm_design;Username=fcm");
        return new(options.Options);
    }
}

public sealed class CommunityPost
{
    public DateTimeOffset? PhotoExpiresAt { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorId { get; set; }
    public Guid OperationId { get; set; }
    public Guid? SpaceId { get; set; }
    public string Kind { get; set; } = "";
    public string Audience { get; set; } = "";
    public string InitialAudience { get; set; } = "";
    public byte[] Body { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class InterestSpace
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid OperationId { get; set; }
    public byte[] Title { get; set; } = [];
    public byte[] Description { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

public sealed class CommunityComment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PostId { get; set; }
    public Guid AuthorId { get; set; }
    public Guid OperationId { get; set; }
    public byte[] Body { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CommunityReaction
{
    public Guid PostId { get; set; }
    public Guid UserId { get; set; }
    public string Kind { get; set; } = "";
}

public sealed class CommunitySave
{
    public Guid PostId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class ExplorePollOption
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PostId { get; set; }
    public int Order { get; set; }
    public byte[] Label { get; set; } = [];
}

public sealed class ExplorePollVote
{
    public Guid PostId { get; set; }
    public Guid UserId { get; set; }
    public Guid OptionId { get; set; }
}

public sealed class PlannerEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public Guid OperationId { get; set; }
    public byte[] Title { get; set; } = [];
    public byte[] Details { get; set; } = [];
    public string Category { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? InitialStartsAt { get; set; }
    public DateTimeOffset[] ProposedDates { get; set; } = [];
    public DateTimeOffset? DateDecidedAt { get; set; }
    public int? ReminderMinutes { get; set; }
    public DateTimeOffset? ReminderAt { get; set; }
    public DateTimeOffset? ReminderSentAt { get; set; }
}

public sealed class PlannerGuest
{
    public Guid EventId { get; set; }
    public Guid UserId { get; set; }
    public string Status { get; set; } = "invited";
    public DateTimeOffset? RespondedAt { get; set; }
}

public sealed class PlannerDateVote
{
    public Guid EventId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset Date { get; set; }
}

public sealed class CommunityPerson
{
    public Guid Id { get; set; }
    public string Mode { get; set; } = "";
    public string Status { get; set; } = "";
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
}

public sealed class CommunityFriend
{
    public Guid LeftId { get; set; }
    public Guid RightId { get; set; }
}

public sealed class CommunityBlock
{
    public Guid OwnerId { get; set; }
    public Guid BlockedId { get; set; }
}

public sealed class RoadmapItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorId { get; set; }
    public Guid OperationId { get; set; }
    public string Status { get; set; } = "submitted";
    public byte[] Title { get; set; } = [];
    public byte[] Details { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
}

public sealed class RoadmapVote
{
    public Guid ItemId { get; set; }
    public Guid UserId { get; set; }
}
