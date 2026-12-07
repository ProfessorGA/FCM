using System.Globalization;
using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Social;

internal static class SocialModule
{
    internal static IServiceCollection AddSocial(this IServiceCollection services, string connection)
    {
        services.AddDbContext<SocialDbContext>(options => SocialDbContext.Configure(options, connection));
        services.AddSingleton<SocialProtection>();
        services.AddSingleton<OperationalMetrics>();
        services.AddSingleton<DatabaseKeyRepository>();
        services.AddDataProtection().SetApplicationName("FriendsPlatform");
        services.AddOptions<KeyManagementOptions>().Configure<DatabaseKeyRepository>((options, repository) =>
            options.XmlRepository = repository);
        services.AddSingleton<SocialDelivery>();
        services.AddSingleton<SocialWriteGate>();
        services.AddSingleton<ChatMediaPolicy>();
        services.AddScoped<ActivityTimeline>();
        services.AddSingleton<PushDelivery>();
        services.AddHttpClient("fcm-webpush", client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHostedService(sp => sp.GetRequiredService<SocialDelivery>());
        return services;
    }

    internal static IEndpointRouteBuilder MapSocial(this IEndpointRouteBuilder endpoints)
    {
        var main = endpoints.MapGroup("/api/v1")
            .RequireAuthorization(FcmIdentityPolicies.Main)
            .AddEndpointFilter<SocialWrite>();
        FriendEndpoints.Map(main);
        var chat = main.MapGroup("").RequireAuthorization(FcmIdentityPolicies.Conversations);
        ChatEndpoints.Map(chat);
        ChatMediaEndpoints.Map(chat, endpoints);
        WorkspaceEndpoints.Map(main);
        PushEndpoints.Map(endpoints);
        SocialAdminEndpoints.Map(endpoints);
        SupportEndpoints.Map(endpoints);
        PrivacyEndpoints.Map(endpoints);
        OperationsEndpoints.Map(endpoints);
        return endpoints;
    }

    internal static Guid Identity(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    internal static DateTimeOffset Now => DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    internal static (Guid Left, Guid Right) Pair(Guid first, Guid second) =>
        first.CompareTo(second) < 0 ? (first, second) : (second, first);

    internal static IQueryable<ConversationMember> ActiveMembers(this SocialDbContext db, Guid conversationId) =>
        db.Members.Where(m => m.ConversationId == conversationId && m.LeftAt == null);

    internal static async Task<bool> Blocked(this SocialDbContext db, Guid first, Guid second, CancellationToken ct) =>
        await db.Blocks.AnyAsync(b => (b.OwnerId == first && b.BlockedId == second)
            || (b.OwnerId == second && b.BlockedId == first), ct);

    internal static IResult Invalid(string detail) => Results.Problem(detail, statusCode: 400);
    internal static IResult Conflict(string detail) => Results.Problem(detail, statusCode: 409);

    internal static string Cursor(DateTimeOffset timestamp, Guid id) =>
        string.Create(CultureInfo.InvariantCulture, $"{timestamp.UtcTicks:x}-{id:N}");

    internal static bool ParseCursor(string? value, out DateTimeOffset timestamp, out Guid id)
    {
        timestamp = DateTimeOffset.MaxValue;
        id = Guid.Empty;
        if (string.IsNullOrEmpty(value))
            return true;
        if (value.Length is < 34 or > 50)
            return false;
        var separator = value.IndexOf('-');
        if (separator < 1 || !long.TryParse(value.AsSpan(0, separator), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var ticks) || ticks < 0 || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(value.AsSpan(separator + 1), "N", out id))
            return false;

        timestamp = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    internal static IQueryable<IdentityAccount> DiscoverableAccounts(this IdentityDbContext db) =>
        db.Accounts.Where(a => a.Mode == "main"
            && (a.Status == "approved" || a.Status == "pending"));

    internal static void Enqueue(this SocialDbContext db, Guid userId, string kind, DateTimeOffset now,
        Guid? conversationId = null, Guid? referenceId = null) =>
        db.DeliveryEvents.Add(new DeliveryEvent
        {
            UserId = userId,
            ConversationId = conversationId,
            ReferenceId = referenceId,
            Kind = kind,
            CreatedAt = now,
            NextAttemptAt = now
        });

    internal static void Notify(this SocialDbContext db, Guid userId, string kind, Guid referenceId, DateTimeOffset now)
    {
        db.Notifications.Add(new InboxNotification
        {
            UserId = userId,
            Kind = kind,
            ReferenceId = referenceId,
            CreatedAt = now
        });

        db.PushQueue.Add(new PushJob
        {
            UserId = userId,
            Category = kind == "group-invitation" ? "groups" : "friends",
            CreatedAt = now,
            NextAttemptAt = now
        });
    }

    internal static void Track(this SocialDbContext db, Guid userId, string kind, DateTimeOffset now,
        Guid? peerId = null, Guid? conversationId = null) =>
        db.Activity.Add(new ActivityEntry { UserId = userId, Kind = kind, CreatedAt = now, PeerId = peerId, ConversationId = conversationId });

    internal static async Task<long> LockWritesAsync(SocialDbContext db, CancellationToken ct) =>
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(171396208, 3)", ct);
}

internal sealed class SocialWriteGate : IDisposable
{
    internal SemaphoreSlim Semaphore { get; } = new(1, 1);

    public void Dispose() => Semaphore.Dispose();
}

internal sealed class SocialWrite(
    SocialDbContext db, SocialDelivery delivery, SocialWriteGate gate,
    FcmSessionAccess sessions, RealtimeAudience realtime, ILogger<SocialWrite> log) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
            return await next(context);

        var ct = context.HttpContext.RequestAborted;
        // Keep transactions waiting for the database write lock out of the shared pool.
        await gate.Semaphore.WaitAsync(ct);
        try
        {
            var caller = context.HttpContext.User;
            if (Guid.TryParse(caller.FindFirstValue("session_id"), out var sessionId)
                && !await sessions.IsActiveAsync(sessionId, ct))
                return Results.Unauthorized();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await SocialModule.LockWritesAsync(db, ct);
            var result = await next(context);
            var status = (result as IStatusCodeHttpResult)?.StatusCode;
            if (status is null or < 400)
            {
                var activityOwners = db.ChangeTracker.Entries<ActivityEntry>()
                    .Where(e => e.State == EntityState.Added).Select(e => e.Entity.UserId).Distinct().ToArray();
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                delivery.Wake();
                try
                {
                    using var inspection = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    if (context.HttpContext.Items.ContainsKey(PrivacyEndpoints.InvalidateSessions))
                        await realtime.RevalidateAsync(inspection.Token);
                    foreach (var owner in activityOwners)
                        await realtime.SendActivityAsync(owner, inspection.Token);
                }
                catch (Exception error)
                {
                    log.LogWarning("Post-commit realtime verification was deferred ({ErrorType}).", error.GetType().Name);
                }
            }
            return result;
        }
        finally
        {
            gate.Semaphore.Release();
        }
    }
}

public sealed record PersonDto(Guid Id, string Username, string DisplayName);
