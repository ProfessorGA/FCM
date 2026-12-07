using System.Security.Claims;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Api.Wallet;

public static class WalletEndpoints
{
    public static IServiceCollection AddFcmWallet(this IServiceCollection services, string connection)
    {
        services.AddDbContext<WalletDbContext>(options => WalletDbContext.Configure(options, connection));
        services.AddSingleton(sp => TimeZoneInfo.FindSystemTimeZoneById(
            sp.GetRequiredService<IConfiguration>()["Wallet:RewardTimeZone"] ?? "Asia/Kolkata"));
        services.AddScoped(sp => new WalletService(sp.GetRequiredService<WalletDbContext>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<TimeZoneInfo>(), sp.GetRequiredService<FcmAccountPolicy>().AllowPendingAccess));
        services.AddScoped(sp => new WalletPayments(sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<TimeZoneInfo>(), sp.GetRequiredService<IConfiguration>().GetValue("Wallet:ChargeFeatures", true),
            sp.GetRequiredService<FcmAccountPolicy>().AllowPendingAccess));
        return services;
    }

    public static void MapFcmWallet(this IEndpointRouteBuilder endpoints)
    {
        var player = endpoints.MapGroup("/api/v1/wallet").WithTags("Wallet")
            .RequireAuthorization(FcmIdentityPolicies.Player).AddEndpointFilter<WalletErrors>();
        var main = player.MapGroup("").RequireAuthorization(FcmIdentityPolicies.Main);
        player.MapGet("/", SummaryAsync);
        player.MapGet("/balance", async (ClaimsPrincipal actor, WalletDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(actor);
            var balance = await db.Wallets.AsNoTracking().Where(row => row.AccountId == owner)
                .Select(row => new { row.Balance, row.Unlimited }).SingleOrDefaultAsync(ct);
            return balance is null ? Results.NotFound() : Results.Ok(balance);
        });
        player.MapGet("/game-price", async (WalletService wallet, CancellationToken ct) =>
            Results.Ok(await wallet.QuoteAsync("game", null, ct)));
        player.MapPost("/open", async (ClaimsPrincipal actor, WalletService wallet, CancellationToken ct) =>
        {
            await wallet.RecordOpenAsync(Owner(actor), ct);
            return Results.NoContent();
        }).RequireRateLimiting("social-write");
        main.MapGet("/ledger", LedgerAsync);
        main.MapGet("/requests", RequestsAsync);
        main.MapPost("/claim", async (ClaimsPrincipal actor, WalletService wallet, SocialDelivery delivery, CancellationToken ct) =>
        {
            var result = await wallet.ClaimAsync(Owner(actor), ct);
            delivery.Wake();
            return Results.Ok(result);
        }).RequireRateLimiting("social-write");
        main.MapPost("/quote", async (QuoteInput input, WalletService wallet, CancellationToken ct) =>
            Results.Ok(await wallet.QuoteAsync(input.Feature ?? "", input.Text, ct))).RequireRateLimiting("social-write");
        main.MapPost("/transfers", async (ClaimsPrincipal actor, TransactionInput input, WalletService wallet,
            SocialDelivery delivery, CancellationToken ct) =>
        {
            var transfer = await wallet.SendAsync(Owner(actor), input.FriendId, input.Amount, input.OperationId, ct);
            delivery.Wake();
            return Results.Ok(new { transfer.Id, transfer.Amount, transfer.CreatedAt });
        }).RequireRateLimiting("social-write");
        main.MapPost("/requests", async (ClaimsPrincipal actor, TransactionInput input, WalletService wallet,
            SocialDelivery delivery, CancellationToken ct) =>
        {
            var request = await wallet.RequestAsync(Owner(actor), input.FriendId, input.Amount, input.OperationId, ct);
            delivery.Wake();
            return Results.Ok(new { request.Id, request.State, request.ExpiresAt });
        }).RequireRateLimiting("social-write");
        main.MapPost("/requests/{id:guid}/response", async (ClaimsPrincipal actor, Guid id, ResponseInput input,
            WalletService wallet, SocialDelivery delivery, CancellationToken ct) =>
        {
            var request = await wallet.RespondAsync(Owner(actor), id, input.Action ?? "", ct);
            delivery.Wake();
            return Results.Ok(new { request.Id, request.State });
        }).RequireRateLimiting("social-write");
        main.MapGet("/shop", async (ClaimsPrincipal actor, WalletService wallet, CancellationToken ct) =>
            Results.Ok(await wallet.ShopAsync(Owner(actor), ct)));
        main.MapPost("/shop/purchases", async (ClaimsPrincipal actor, PurchaseInput input, WalletService wallet,
            SocialDelivery delivery, CancellationToken ct) =>
        {
            var purchased = await wallet.PurchaseAsync(Owner(actor), input.ItemId, input.ExpectedCoins, input.OperationId, ct);
            delivery.Wake();
            return Results.Ok(purchased);
        }).RequireRateLimiting("social-write");
        main.MapGet("/shop/frame", async (ClaimsPrincipal actor, WalletService wallet, CancellationToken ct) =>
            Results.Ok(new { ItemId = await wallet.FrameAsync(Owner(actor), ct) }));
        main.MapPut("/shop/frame", async (ClaimsPrincipal actor, FrameInput input, WalletService wallet, CancellationToken ct) =>
            Results.Ok(new { ItemId = await wallet.EquipFrameAsync(Owner(actor), input.ItemId, ct) }))
            .RequireRateLimiting("social-write");
        main.MapGet("/challenges/today", async (ClaimsPrincipal actor, WalletService wallet, CancellationToken ct) =>
            Results.Ok(await wallet.DailyChallengeAsync(Owner(actor), ct)));
        main.MapGet("/challenges/progress", async (ClaimsPrincipal actor, string? period, WalletService wallet, CancellationToken ct) =>
            Results.Ok(await wallet.ChallengeProgressAsync(Owner(actor), period, ct)));
        main.MapPut("/challenges/leaderboard", async (ClaimsPrincipal actor, ChallengeRankingInput input,
            WalletService wallet, CancellationToken ct) =>
        {
            await wallet.SetChallengeRankingAsync(Owner(actor), input.Participating, ct);
            return Results.NoContent();
        }).RequireRateLimiting("social-write");
        main.MapPost("/challenges/attempts", async (ClaimsPrincipal actor, ChallengeInput input, WalletService wallet,
            SocialDelivery delivery, CancellationToken ct) =>
        {
            var receipt = await wallet.AttemptChallengeAsync(Owner(actor), input.Day, input.ChallengeId, input.Choice,
                input.OperationId, ct);
            if (receipt.Correct)
                delivery.Wake();
            return Results.Ok(receipt);
        }).RequireRateLimiting("social-write");
        var admin = endpoints.MapGroup("/api/v1/super-admin/wallet").WithTags("Wallet administration")
            .RequireAuthorization(FcmIdentityPolicies.Super).AddEndpointFilter<WalletErrors>();
        admin.MapGet("/analytics", async (WalletService wallet, CancellationToken ct) => Results.Ok(await wallet.AuditAsync(ct)));
        admin.MapGet("/prices", AdminPricesAsync);
        admin.MapPost("/prices", async (ClaimsPrincipal actor, PriceInput input, WalletService wallet, CancellationToken ct) =>
            Results.Ok(await wallet.SchedulePriceAsync(input.Feature ?? "", input.Coins, input.EffectiveAt,
                input.OperationId, actor.Identity(), input.Reason, ct))).RequireRateLimiting("social-write");
        admin.MapGet("/{id:guid}", AdminWalletAsync).RequireRateLimiting("social-write");
        admin.MapPost("/{id:guid}/adjust", async (ClaimsPrincipal actor, Guid id, AdjustInput input, WalletService wallet,
            SocialDelivery delivery, CancellationToken ct) =>
        {
            var entry = await wallet.AdjustAsync(id, actor.Identity(), input.OperationId, input.Delta, input.Unlimited, input.Reason, ct);
            delivery.Wake();
            return Results.Ok(entry);
        }).RequireRateLimiting("social-write");
        endpoints.MapPost("/api/v1/admin/users/{id:guid}/coins", async (Guid id, ClaimsPrincipal actor,
            GrantCoinsInput input, WalletService wallet, SocialDelivery delivery, CancellationToken ct) =>
        {
            if (input.Amount is <= 0 or > WalletRules.MaximumOperation)
                return SocialModule.Invalid("Enter a positive whole number of coins.");
            var entry = await wallet.AdjustAsync(id, actor.Identity(), input.OperationId, input.Amount, null, input.Reason, ct);
            delivery.Wake();
            return Results.Ok(new { entry.Id, entry.Delta, Balance = entry.AfterBalance });
        }).RequireAuthorization(FcmIdentityPolicies.Admin)
            .RequireAuthorization(builder => builder.RequireClaim("permission", IdentityBootstrap.CoinGrantPermission))
            .AddEndpointFilter<WalletErrors>().RequireRateLimiting("social-write").WithTags("Wallet administration");
    }

    private sealed record GrantCoinsInput(int Amount, Guid OperationId, string? Reason);

    private static async Task<IResult> AdminPricesAsync(WalletService wallet, WalletDbContext db, CancellationToken ct)
    {
        var current = new List<WalletQuote>(WalletRules.PricedFeatures.Count);
        foreach (var feature in WalletRules.PricedFeatures)
            current.Add(await wallet.QuoteAsync(feature, null, ct));
        var history = await db.Prices.AsNoTracking().OrderByDescending(p => p.EffectiveAt)
            .ThenByDescending(p => p.Id).Take(40).ToArrayAsync(ct);
        return Results.Ok(new { Current = current, History = history });
    }

    private static async Task<IResult> AdminWalletAsync(Guid id, string? before, HttpContext context, WalletDbContext db,
        IdentityDbContext identity, FcmSessionAccess access, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var lastId))
            return SocialModule.Invalid("Invalid wallet cursor.");
        var account = await identity.Accounts.AsNoTracking().Where(a => a.Id == id && a.Mode == "main" && a.Status != "erased")
            .Select(a => new { a.DisplayName, a.Username, a.Status }).SingleOrDefaultAsync(ct);
        if (account is null)
            return Results.NotFound();
        var wallet = await db.Wallets.AsNoTracking().Where(w => w.AccountId == id)
            .Select(w => new { w.Balance, w.Unlimited }).SingleOrDefaultAsync(ct);
        if (wallet is null)
            return Results.NotFound();
        var ledger = db.Entries.AsNoTracking().Where(e => e.AccountId == id);
        if (!string.IsNullOrEmpty(before))
            ledger = ledger.Where(e => e.CreatedAt < timestamp || (e.CreatedAt == timestamp && e.Id.CompareTo(lastId) < 0));
        var entries = await ledger.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(31).ToArrayAsync(ct);
        access.Audit(id, "wallet.ledger-viewed", IdentityActions.ReadId(context, "session_id"), context.User.Identity());
        await identity.SaveChangesAsync(ct);
        return Results.Ok(new
        {
            Account = account, Wallet = wallet, Items = entries.Take(30),
            NextCursor = entries.Length > 30 ? SocialModule.Cursor(entries[29].CreatedAt, entries[29].Id) : null,
        });
    }

    private static async Task<IResult> SummaryAsync(ClaimsPrincipal actor, WalletService wallet, CancellationToken ct)
    {
        var summary = await wallet.SummaryAsync(Owner(actor), ct);
        return actor.HasClaim("mode", "demo")
            ? Results.Ok(new { summary.Balance, summary.Unlimited })
            : Results.Ok(summary);
    }

    private static async Task<IResult> LedgerAsync(string? before, ClaimsPrincipal actor, WalletDbContext db, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var lastId))
            return SocialModule.Invalid("Invalid wallet cursor.");
        var owner = Owner(actor);
        var entries = db.Entries.AsNoTracking().Where(e => e.AccountId == owner);
        if (!string.IsNullOrEmpty(before))
            entries = entries.Where(e => e.CreatedAt < timestamp || (e.CreatedAt == timestamp && e.Id.CompareTo(lastId) < 0));
        var items = await entries.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(31)
            .Select(e => new { e.Id, e.Kind, e.Delta, e.BeforeBalance, e.AfterBalance, e.CreatedAt }).ToArrayAsync(ct);
        return Results.Ok(new
        {
            Items = items.Take(30),
            NextCursor = items.Length > 30 ? SocialModule.Cursor(items[29].CreatedAt, items[29].Id) : null
        });
    }

    private static async Task<IResult> RequestsAsync(string? before, ClaimsPrincipal actor, WalletDbContext db,
        IdentityDbContext identity, TimeProvider clock, CancellationToken ct)
    {
        if (!SocialModule.ParseCursor(before, out var timestamp, out var lastId))
            return SocialModule.Invalid("Invalid coin request cursor.");
        var owner = Owner(actor);
        var requests = db.Requests.AsNoTracking().Where(r => r.RequesterId == owner || r.PayerId == owner);
        if (!string.IsNullOrEmpty(before))
            requests = requests.Where(r => r.CreatedAt < timestamp || (r.CreatedAt == timestamp && r.Id.CompareTo(lastId) < 0));
        var items = await requests.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(31).ToArrayAsync(ct);
        var now = clock.GetUtcNow();
        var ids = items.Select(r => r.RequesterId == owner ? r.PayerId : r.RequesterId).Distinct().ToArray();
        var names = await identity.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id) && a.Status != "erased")
            .ToDictionaryAsync(a => a.Id, a => a.DisplayName, ct);
        return Results.Ok(new
        {
            Items = items.Take(30).Select(r => new
            {
                r.Id, r.Amount, r.CreatedAt, r.ExpiresAt, Incoming = r.PayerId == owner,
                Status = r.State == "pending" && r.ExpiresAt <= now ? "expired" : r.State,
                FriendName = names.GetValueOrDefault(r.PayerId == owner ? r.RequesterId : r.PayerId)
            }),
            NextCursor = items.Length > 30 ? SocialModule.Cursor(items[29].CreatedAt, items[29].Id) : null
        });
    }

    private static Guid Owner(ClaimsPrincipal actor) => Guid.Parse(actor.FindFirstValue("owner_id")!);

    private sealed record TransactionInput(Guid FriendId, int Amount, Guid OperationId);
    private sealed record ResponseInput(string? Action);
    private sealed record QuoteInput(string? Feature, string? Text);
    private sealed record AdjustInput(Guid OperationId, int Delta, bool? Unlimited, string? Reason);
    private sealed record PriceInput(string? Feature, int Coins, DateTimeOffset? EffectiveAt, Guid OperationId, string? Reason);
    private sealed record PurchaseInput(string? ItemId, int ExpectedCoins, Guid OperationId);
    private sealed record FrameInput(string? ItemId);
    private sealed record ChallengeInput(DateOnly Day, string? ChallengeId, int Choice, Guid OperationId);
    private sealed record ChallengeRankingInput(bool Participating);

    private sealed class WalletErrors : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            try { return await next(context); }
            catch (WalletProblem failure) { return Results.Problem(statusCode: failure.Status, title: failure.Message); }
        }
    }
}
