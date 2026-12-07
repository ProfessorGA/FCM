using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FriendsPlatform.Api.Community;

internal static class CommunityModule
{
    internal static void AddFcmCommunity(this IServiceCollection services, string connection) =>
        services.AddDbContext<CommunityDbContext>(options => CommunityDbContext.Configure(options, connection))
            .AddHostedService<PlannerReminders>();

    internal static void MapFcmCommunity(this IEndpointRouteBuilder endpoints)
    {
        var main = endpoints.MapGroup("/api/v1")
            .RequireAuthorization(FcmIdentityPolicies.Main)
            .AddEndpointFilter<CommunityWrite>()
            .AddEndpointFilter(async (invocation, next) =>
            {
                var db = invocation.HttpContext.RequestServices.GetRequiredService<CommunityDbContext>();
                var user = invocation.HttpContext.User.Identity();
                if (!await ActivePeople(db).AnyAsync(person => person.Id == user, invocation.HttpContext.RequestAborted))
                    return Results.Forbid();
                return await next(invocation);
            });
        var explore = main.MapGroup("/explore").WithTags("Explore");
        ExploreEndpoints.Map(explore);
        ExploreMediaEndpoints.Map(explore, endpoints);
        PlannerEndpoints.Map(main.MapGroup("/planner").WithTags("Planner"));
        StudioEndpoints.Map(main.MapGroup("/studio").WithTags("Creative Studio"));
        RoadmapEndpoints.Map(main.MapGroup("/roadmap").WithTags("Roadmap"),
            endpoints.MapGroup("/api/v1/super-admin/roadmap").WithTags("Roadmap")
                .RequireAuthorization(FcmIdentityPolicies.Super)
                .RequireAuthorization(policy => policy.RequireClaim("permission", "settings.manage"))
                .AddEndpointFilter<CommunityWrite>());
    }

    internal static IQueryable<CommunityPerson> ActivePeople(CommunityDbContext db)
    {
        var allowPending = db.AllowPendingAccess;
        return db.People.AsNoTracking().Where(person => person.Mode == "main" &&
            (person.Status == "approved" || allowPending && person.Status == "pending"));
    }

    internal static IQueryable<CommunityPerson> UnblockedPeople(CommunityDbContext db, Guid viewer) =>
        ActivePeople(db).Where(person => !db.Blocks.Any(block =>
            block.OwnerId == viewer && block.BlockedId == person.Id ||
            block.BlockedId == viewer && block.OwnerId == person.Id));

    internal static IQueryable<CommunityPerson> Friends(CommunityDbContext db, Guid viewer) =>
        UnblockedPeople(db, viewer).Where(person => db.Friends.Any(friend =>
            friend.LeftId == viewer && friend.RightId == person.Id ||
            friend.RightId == viewer && friend.LeftId == person.Id));

    internal static Task CommitSocialRecords(CommunityDbContext db, Action<SocialDbContext> add, CancellationToken ct) =>
        CommitSocialRecords(db, social => { add(social); return Task.CompletedTask; }, ct);

    internal static async Task CommitSocialRecords(CommunityDbContext db, Func<SocialDbContext, Task> add, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<SocialDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options;
        await using var social = new SocialDbContext(options);
        var transaction = db.Database.CurrentTransaction ?? throw new InvalidOperationException("Community transaction missing.");
        await social.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
        await add(social);
        await social.SaveChangesAsync(ct);
    }
}

internal sealed class CommunityWrite(CommunityDbContext db, SocialWriteGate gate, SocialDelivery delivery, FcmSessionAccess sessions)
    : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            return await next(context);

        var ct = http.RequestAborted;
        await gate.Semaphore.WaitAsync(ct);
        try
        {
            if (!Guid.TryParse(http.User.FindFirstValue("session_id"), out var sessionId) ||
                !await sessions.IsActiveAsync(sessionId, ct))
                return Results.Unauthorized();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Serialize community writes with friendship and block changes, including across API replicas.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(171396208, 3)", ct);
            var result = await next(context);
            if ((result as IStatusCodeHttpResult)?.StatusCode is null or < 400)
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                delivery.Wake();
            }
            return result;
        }
        finally
        {
            gate.Semaphore.Release();
        }
    }
}
