using System.Security.Claims;
using FriendsPlatform.Domain.Games;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FriendsPlatform.Infrastructure.Games;

public sealed class GameDefinitionRow
{
    public Guid Id { get; set; }
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public int MinPlayers { get; set; }
    public int MaxPlayers { get; set; }
    public bool SupportsSolo { get; set; }
    public string Rules { get; set; } = "";
}

public sealed class GameRoom
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string GameId { get; set; } = "";
    public long Version { get; set; }
    public string Status { get; set; } = "lobby";
    public int HostSlot { get; set; }
    public bool Solo { get; set; }
    public int TurnSeconds { get; set; }
    public int GraceSeconds { get; set; }
    public int LobbyMinutes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? Deadline { get; set; }
    public Guid? RematchRoomId { get; set; }
    public List<GameParticipant> Participants { get; set; } = [];
    public GameSnapshot? Snapshot { get; set; }
    public GameResult? Result { get; set; }
}

public sealed class GameParticipant
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public int Slot { get; set; }
    public Guid? OwnerId { get; set; }
    public Guid? CredentialId { get; set; }
    public string Nickname { get; set; } = "";
    public bool Ready { get; set; }
    public bool Forfeited { get; set; }
    public int MissedTurns { get; set; }
    public DateTimeOffset? LastMissedAt { get; set; }
    public bool Bot => OwnerId is null;
}

public sealed class GameMove
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorCredentialId { get; set; }
    public int Slot { get; set; }
    public long Version { get; set; }
    public string Action { get; set; } = "";
    public int? Index { get; set; }
    public string? Text { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class GameSnapshot
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public long Version { get; set; }
    public string State { get; set; } = "";
}

public sealed class GameResult
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public int[] WinnerSlots { get; set; } = [];
    public int[] Scores { get; set; } = [];
    public DateTimeOffset CompletedAt { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class GameInvitation
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public GameRoom Room { get; set; } = null!;
    public Guid FromCredentialId { get; set; }
    public Guid ToCredentialId { get; set; }
    public string FromNickname { get; set; } = "";
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class GameResumeTicket
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public Guid ParticipantId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid IssuerCredentialId { get; set; }
    public string Digest { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}

public sealed class GameModerationAction
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public Guid AdminCredentialId { get; set; }
    public Guid AdminSessionId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class GameReactionSignal
{
    public Guid RoomId { get; set; }
    public int Slot { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
}

public sealed class GamesDbContext(DbContextOptions<GamesDbContext> options) : DbContext(options)
{
    public DbSet<GameDefinitionRow> Definitions => Set<GameDefinitionRow>();
    public DbSet<GameRoom> Rooms => Set<GameRoom>();
    public DbSet<GameParticipant> Participants => Set<GameParticipant>();
    public DbSet<GameMove> Moves => Set<GameMove>();
    public DbSet<GameSnapshot> Snapshots => Set<GameSnapshot>();
    public DbSet<GameResult> Results => Set<GameResult>();
    public DbSet<GameInvitation> Invitations => Set<GameInvitation>();
    public DbSet<GameResumeTicket> ResumeTickets => Set<GameResumeTicket>();
    public DbSet<GameModerationAction> ModerationActions => Set<GameModerationAction>();
    public DbSet<GameReactionSignal> ReactionSignals => Set<GameReactionSignal>();

    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, postgres => postgres.MigrationsHistoryTable("__GamesMigrations"));

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema("games");
        builder.Entity<GameDefinitionRow>(entity =>
        {
            entity.ToTable("game_definitions");
            entity.Property(row => row.Slug).HasMaxLength(36);
            entity.HasAlternateKey(row => row.Slug);
            entity.Property(row => row.Title).HasMaxLength(60);
            entity.Property(row => row.Rules).HasMaxLength(512);
            entity.HasData(GameCatalog.All.Select((game, index) => new GameDefinitionRow
            {
                Id = Guid.Parse($"537fc273-6c17-4f6d-8ca7-{index + 1:000000000000}"),
                Slug = game.Id, Title = game.Title, MinPlayers = game.MinPlayers, MaxPlayers = game.MaxPlayers,
                SupportsSolo = game.SupportsSolo, Rules = game.Rules
            }));
        });
        builder.Entity<GameRoom>(entity =>
        {
            entity.ToTable("game_rooms");
            entity.Property(row => row.Code).HasMaxLength(8);
            entity.Property(row => row.Status).HasMaxLength(12);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasIndex(row => row.Code).IsUnique();
            entity.HasIndex(row => row.RematchRoomId).IsUnique();
            entity.HasIndex(row => new { row.Status, row.Deadline });
            entity.HasIndex(row => new { row.UpdatedAt, row.Id });
            entity.HasOne<GameRoom>().WithMany().HasForeignKey(row => row.RematchRoomId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<GameDefinitionRow>().WithMany().HasForeignKey(row => row.GameId)
                .HasPrincipalKey(row => row.Slug).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<GameParticipant>(entity =>
        {
            entity.ToTable("game_participants");
            entity.Property(row => row.Nickname).HasMaxLength(80);
            entity.Ignore(row => row.Bot);
            entity.HasOne<GameRoom>().WithMany(row => row.Participants).HasForeignKey(row => row.RoomId);
            entity.HasIndex(row => new { row.RoomId, row.Slot }).IsUnique();
            entity.HasIndex(row => new { row.RoomId, row.OwnerId }).IsUnique();
            entity.HasIndex(row => row.CredentialId);
        });
        builder.Entity<GameMove>(entity =>
        {
            entity.ToTable("game_moves");
            entity.Property(row => row.Action).HasMaxLength(12);
            entity.Property(row => row.Text).HasMaxLength(32);
            entity.HasOne<GameRoom>().WithMany().HasForeignKey(row => row.RoomId);
            entity.HasIndex(row => new { row.RoomId, row.OperationId }).IsUnique();
            entity.HasIndex(row => new { row.RoomId, row.Version });
        });
        builder.Entity<GameSnapshot>(entity =>
        {
            entity.ToTable("game_snapshots");
            entity.Property(row => row.State).HasColumnType("jsonb");
            entity.HasOne<GameRoom>().WithOne(row => row.Snapshot).HasForeignKey<GameSnapshot>(row => row.RoomId);
        });
        builder.Entity<GameResult>(entity =>
        {
            entity.ToTable("game_results");
            entity.Property(row => row.Reason).HasMaxLength(20);
            entity.HasOne<GameRoom>().WithOne(row => row.Result).HasForeignKey<GameResult>(row => row.RoomId);
        });
        builder.Entity<GameReactionSignal>(entity =>
        {
            entity.ToTable("reaction_signals");
            entity.HasKey(row => new { row.RoomId, row.Slot });
            entity.HasOne<GameRoom>().WithMany().HasForeignKey(row => row.RoomId);
        });
        builder.Entity<GameInvitation>(entity =>
        {
            entity.ToTable("game_invitations");
            entity.Property(row => row.FromNickname).HasMaxLength(80);
            entity.Property(row => row.Status).HasMaxLength(12).IsConcurrencyToken();
            entity.HasOne(row => row.Room).WithMany().HasForeignKey(row => row.RoomId);
            entity.HasIndex(row => new { row.ToCredentialId, row.Status, row.ExpiresAt });
            entity.HasIndex(row => new { row.RoomId, row.ToCredentialId, row.Status });
        });
        builder.Entity<GameModerationAction>(entity =>
        {
            entity.ToTable("game_moderation_actions");
            entity.Property(row => row.Action).HasMaxLength(20);
            entity.HasIndex(row => new { row.RoomId, row.CreatedAt });
        });
        builder.Entity<GameResumeTicket>(entity =>
        {
            entity.ToTable("resume_tickets");
            entity.Property(row => row.Digest).HasMaxLength(64);
            entity.Property(row => row.ConsumedAt).IsConcurrencyToken();
            entity.HasIndex(row => row.Digest).IsUnique();
            entity.HasIndex(row => row.ExpiresAt);
            entity.HasOne<GameRoom>().WithMany().HasForeignKey(row => row.RoomId);
            entity.HasOne<GameParticipant>().WithMany().HasForeignKey(row => row.ParticipantId);
        });
    }
}

public sealed class GamesDesignFactory : IDesignTimeDbContextFactory<GamesDbContext>
{
    public GamesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<GamesDbContext>();
        GamesDbContext.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Platform")
            ?? "Host=localhost;Database=fcm;Username=fcm;Password=local-design-time");
        return new GamesDbContext(options.Options);
    }
}

public sealed record GameIdentity(Guid CredentialId, Guid OwnerId, string Mode, string Nickname);

public static class GamesAccess
{
    public static GameIdentity? Player(ClaimsPrincipal principal)
    {
        var mode = principal.FindFirstValue("mode");
        if (mode is not ("main" or "demo")
            || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out Guid credential)
            || !Guid.TryParse(principal.FindFirstValue("owner_id"), out Guid owner)) return null;
        var name = principal.FindFirstValue(ClaimTypes.Name) ?? "Player";
        return new(credential, owner, mode, name[..Math.Min(name.Length, 80)]);
    }

    public static async Task<bool> CanSubscribeAsync(GamesDbContext db, ClaimsPrincipal principal, Guid roomId, CancellationToken ct)
    {
        var player = Player(principal);
        return player is not null && await db.Participants.AnyAsync(
            row => row.RoomId == roomId && row.CredentialId == player.CredentialId && row.OwnerId == player.OwnerId && !row.Forfeited, ct);
    }

    public static IServiceCollection AddFcmGames(this IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Platform");
        services.AddDbContext<GamesDbContext>(options => GamesDbContext.Configure(options,
            connection ?? "Host=localhost;Database=fcm;Username=fcm;Password=local-development"));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<GameRoomService>();
        return services;
    }
}
