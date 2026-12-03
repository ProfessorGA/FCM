using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;

namespace FriendsPlatform.Infrastructure.Social;

public sealed class PresenceDay
{
    public Guid UserId { get; set; }
    public DateOnly Day { get; set; }
    public NpgsqlRange<DateTime>[] Connected { get; set; } = [];
    public NpgsqlRange<DateTime>[] Active { get; set; } = [];

    public long ConnectedSeconds => Seconds(Connected);
    public long ActiveSeconds => Seconds(Active);

    private static long Seconds(NpgsqlRange<DateTime>[] ranges) =>
        ranges.Sum(range => range.UpperBound.Ticks - range.LowerBound.Ticks) / TimeSpan.TicksPerSecond;
}

public sealed class PresenceMonth
{
    public DateOnly Month { get; set; }
    public long ConnectedSeconds { get; set; }
    public long ActiveSeconds { get; set; }
    public long SampledAccountDays { get; set; }
}

internal static class PresenceDays
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<PresenceDay>(entry =>
        {
            entry.ToTable("presence_days");
            entry.HasKey(day => new { day.UserId, day.Day });
            entry.HasIndex(day => day.Day);
            entry.Property(day => day.Connected).HasColumnType("tstzmultirange");
            entry.Property(day => day.Active).HasColumnType("tstzmultirange");
        });
        model.Entity<PresenceMonth>(entry =>
        {
            entry.ToTable("presence_months");
            entry.HasKey(month => month.Month);
        });
    }
}
