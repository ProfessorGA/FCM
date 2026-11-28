using System.Collections.Concurrent;
using System.Diagnostics;

namespace FriendsPlatform.Api.Social;

internal sealed class OperationalMetrics
{
    private static readonly HashSet<string> KnownAreas =
        ["auth", "users", "friends", "conversations", "messages", "groups", "games", "rooms",
         "notifications", "devices", "sessions", "preferences", "privacy", "activity", "analytics",
         "admin", "super-admin", "support", "health"];
    private readonly ConcurrentDictionary<string, SampleWindow> requests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SampleWindow> delivery = new(StringComparer.Ordinal);

    internal static IApplicationBuilder UseOperationalMetrics(IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/api/v1", out var remaining))
            {
                await next(context);
                return;
            }
            var area = remaining.Value?.TrimStart('/').Split('/', 2)[0] ?? "";
            if (!KnownAreas.Contains(area))
                area = "other";

            var clock = Stopwatch.GetTimestamp();
            var status = 500;
            try
            {
                await next(context);
                status = context.Response.StatusCode;
            }
            finally
            {
                var metrics = context.RequestServices.GetRequiredService<OperationalMetrics>();
                metrics.requests.GetOrAdd(area, _ => new SampleWindow()).Record(Stopwatch.GetElapsedTime(clock).TotalMilliseconds, status);
            }
        });

    internal void RecordDelivery(string channel, DateTimeOffset queuedAt, bool succeeded)
    {
        var elapsed = Math.Max(0, (DateTimeOffset.UtcNow - queuedAt).TotalMilliseconds);
        delivery.GetOrAdd(channel, _ => new SampleWindow()).Record(elapsed, succeeded ? 200 : 503);
    }

    internal MetricView[] Requests() => Snapshot(requests);
    internal MetricView[] Deliveries() => Snapshot(delivery);

    private static MetricView[] Snapshot(ConcurrentDictionary<string, SampleWindow> windows) =>
        windows.OrderBy(window => window.Key, StringComparer.Ordinal)
            .Select(window => window.Value.Read(window.Key)).ToArray();

    internal sealed record MetricView(string Area, long Count, long ClientErrors, long ServerErrors,
        int RecentSamples, double P50Milliseconds, double P95Milliseconds);

    private sealed class SampleWindow
    {
        private readonly Lock gate = new();
        private readonly double[] recent = new double[256];
        private long count;
        private long clientErrors;
        private long serverErrors;

        internal void Record(double elapsed, int status)
        {
            lock (gate)
            {
                recent[count % recent.Length] = elapsed;
                count++;
                if (status is >= 400 and < 500)
                    clientErrors++;
                if (status >= 500)
                    serverErrors++;
            }
        }

        internal MetricView Read(string area)
        {
            lock (gate)
            {
                var values = recent.Take((int)Math.Min(count, recent.Length)).Order().ToArray();
                return new MetricView(area, count, clientErrors, serverErrors, values.Length,
                    Percentile(values, 0.50), Percentile(values, 0.95));
            }
        }

        private static double Percentile(double[] ordered, double fraction) =>
            ordered.Length == 0 ? 0 : Math.Round(ordered[(int)Math.Ceiling(fraction * ordered.Length) - 1], 2);
    }
}
