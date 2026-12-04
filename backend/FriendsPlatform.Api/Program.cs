using System.Net;
using System.Threading.RateLimiting;
using FriendsPlatform.Api.Community;
using FriendsPlatform.Api.Games;
using FriendsPlatform.Api.Identity;
using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Api.Social;
using FriendsPlatform.Api.Wallet;
using FriendsPlatform.Infrastructure.Games;
using FriendsPlatform.Infrastructure.Community;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using FriendsPlatform.Infrastructure.Wallet;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var isDevelopment = builder.Environment.IsDevelopment();
var originalConnection = builder.Configuration.GetConnectionString("Platform");
if (!isDevelopment && string.IsNullOrWhiteSpace(originalConnection))
    throw new InvalidOperationException("ConnectionStrings__Platform is required.");

var connection = new NpgsqlConnectionStringBuilder(originalConnection
    ?? "Host=127.0.0.1;Port=5432;Database=fcm;Username=fcm;Password=local-development")
{
    MaxPoolSize = 16,
    Timeout = 8,
    CommandTimeout = 15,
    ConnectionIdleLifetime = 90,
    MinPoolSize = 0
};
if (!isDevelopment && connection.SslMode != SslMode.VerifyFull)
    throw new InvalidOperationException("The production PostgreSQL connection requires SSL Mode=VerifyFull.");

builder.Configuration["ConnectionStrings:Platform"] = connection.ConnectionString;
var configuredOrigins = builder.Configuration.GetSection("Frontend:Origins").Get<string[]>() ?? [];
var origins = (isDevelopment ? configuredOrigins.Concat(["http://localhost:4200", "http://127.0.0.1:4200"]) : configuredOrigins)
    .Select(origin => origin.TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
if (origins.Length == 0 || origins.Any(origin =>
    !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
    (!isDevelopment && uri.Scheme != "https") || uri.GetLeftPart(UriPartial.Authority) != origin))
    throw new InvalidOperationException("Set Frontend__Origins__0 to the exact Angular origin.");

builder.Services.AddExceptionHandler<ApiFailures>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
builder.Services.AddFcmIdentity(builder.Configuration);
builder.Services.AddFcmGames(builder.Configuration);
builder.Services.AddScoped<GameSignals>();
builder.Services.AddSocial(connection.ConnectionString);
builder.Services.AddFcmCommunity(connection.ConnectionString);
builder.Services.AddFcmWallet(connection.ConnectionString);
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 8_192;
    options.MaximumParallelInvocationsPerClient = 1;
    options.AddFilter<RealtimeSessionFilter>();
});
builder.Services.AddFcmRealtime();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("guest-analytics", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("social-write", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 50, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardLimit = 1;
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
    foreach (var configured in builder.Configuration.GetSection("Ingress:TrustedProxies").Get<string[]>() ?? [])
        options.KnownProxies.Add(IPAddress.Parse(configured));
});
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);

var app = builder.Build();
app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (!request.Path.StartsWithSegments("/api") && !request.Path.StartsWithSegments("/hubs"))
    {
        await next(context);
        return;
    }

    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    var origin = request.Headers.Origin.ToString();
    var mutation = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
        && !HttpMethods.IsOptions(request.Method);
    var allowsOrigin = origins.Contains(origin, StringComparer.OrdinalIgnoreCase);
    var isWebSocketUpgrade = request.Headers.Upgrade.ToString().Equals("websocket", StringComparison.OrdinalIgnoreCase);
    if ((mutation || isWebSocketUpgrade || origin.Length != 0) && !allowsOrigin)
    {
        await Results.Problem("Origin is not allowed.", statusCode: 403).ExecuteAsync(context);
        return;
    }
    await next(context);
});
OperationalMetrics.UseOperationalMetrics(app);
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        if (!context.Response.HasStarted)
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
    }
});
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/", () => Results.Ok(new { Name = "Friends Platform", Api = "/api/v1" }));
app.MapGet("/api/v1/health", () => Results.Ok(new { Status = "up" })).WithTags("Health");
app.MapGet("/api/v1/health/ready", async (SocialDbContext social, CancellationToken ct) =>
    await social.Database.CanConnectAsync(ct) ? Results.Ok(new { Status = "ready" })
        : Results.Problem("Database is unavailable.", statusCode: 503)).WithTags("Health");
app.MapOpenApi("/api/v1/openapi/{documentName}.json");
app.MapFcmIdentity();
app.MapSocial();
app.MapFcmCommunity();
AnalyticsEndpoints.Map(app);
app.MapFcmGames();
app.MapFcmWallet();
PresencePeers.Map(app);
PushEndpoints.MapAdministration(app);
app.MapHub<RealtimeHub>("/hubs/realtime", options => options.CloseOnAuthenticationExpiration = true)
    .RequireAuthorization(policy => policy.RequireClaim("mode", "main", "demo", "admin", "super"));

var migrateOnly = args.Contains("--migrate", StringComparer.Ordinal);
var maintenanceOnly = args.Contains("--maintenance", StringComparer.Ordinal);
if (migrateOnly || app.Configuration.GetValue<bool>("Database:Migrate"))
{
    await app.Services.InitializeFcmIdentityAsync();
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<SocialDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<CommunityDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<GamesDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.MigrateAsync();
}
if (maintenanceOnly)
{
    await using var scope = app.Services.CreateAsyncScope();
    await SocialMaintenance.Run(scope.ServiceProvider, CancellationToken.None);
    await using var plannerScope = app.Services.CreateAsyncScope();
    await PlannerReminders.Deliver(plannerScope.ServiceProvider, CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<GameRoomService>().MaintainAsync(CancellationToken.None);
    return;
}
if (!migrateOnly)
    await app.RunAsync();

public partial class Program;
