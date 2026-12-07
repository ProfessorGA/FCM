using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Api.Social;
using System.Threading.RateLimiting;
using FriendsPlatform.Infrastructure.Identity;
using FriendsPlatform.Infrastructure.Social;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FriendsPlatform.Api.Identity;

public static class FcmIdentityEndpoints
{
    private const string AuthRate = "FCM.IdentityAuth";
    private const string Restricted = "FCM.IdentityRestricted";

    public static IServiceCollection AddFcmIdentity(this IServiceCollection services, IConfiguration config)
    {
        var connection = config.GetConnectionString("Platform");
        services.AddDbContext<IdentityDbContext>(options => options.UseNpgsql(connection,
            postgres => postgres.MigrationsHistoryTable("__IdentityMigrations")));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<FcmAccountPolicy>();
        services.AddSingleton<IdentitySecrets>();
        services.AddSingleton<FcmPasswords>();
        services.AddSingleton<FcmEmailOptions>();
        services.AddSingleton<IdentityCookies>();
        services.AddSingleton<IdentityMailSignal>();
        services.AddScoped<FcmSessionAccess>();
        services.AddScoped<IdentityEmail>();
        services.AddScoped<IdentityActions>();
        services.AddScoped<MemberPasswords>();
        services.AddScoped<PasswordRecovery>();
        services.AddScoped<PersistentSessions>();
        services.AddPasskeys();
        services.AddScoped<IdentityMfaActions>();
        services.AddScoped<IdentityAccountActions>();
        services.AddScoped<IdentityAdminActions>();
        services.AddScoped<IdentityAdminDirectory>();
        services.AddHostedService<IdentityEmailWorker>();
        services.AddHttpClient("fcm-resend", client =>
        {
            client.BaseAddress = new Uri("https://api.resend.com/");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient("fcm-brevo", client =>
        {
            client.BaseAddress = new Uri("https://api.brevo.com/v3/");
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        services.AddAuthentication(FcmAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, FcmAuthenticationHandler>(FcmAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorizationBuilder()
            .AddPolicy(FcmIdentityPolicies.Main, policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "main"))
            .AddPolicy(FcmIdentityPolicies.Account, policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "main", "limited"))
            .AddPolicy(FcmIdentityPolicies.Conversations, policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "main").RequireClaim("chat_access", "true"))
            .AddPolicy(FcmIdentityPolicies.Player, policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "main", "demo"))
            .AddPolicy(FcmIdentityPolicies.Admin, policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "admin", "super"))
            .AddPolicy(FcmIdentityPolicies.Super, policy => policy.RequireAuthenticatedUser().RequireClaim("mode", "super"));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(AuthRate, context => Limit(context, 12, TimeSpan.FromMinutes(1)));
            options.AddPolicy(Restricted, context => Limit(context, 6, TimeSpan.FromMinutes(10)));
        });
        return services;
    }

    private static RateLimitPartition<string> Limit(HttpContext context, int permitLimit, TimeSpan window)
    {
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter($"{route}/{address}", _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                AutoReplenishment = true,
                QueueLimit = 0
            });
    }

    public static IEndpointRouteBuilder MapFcmIdentity(this IEndpointRouteBuilder endpoints)
    {
        _ = endpoints.ServiceProvider.GetRequiredService<IdentitySecrets>();
        var api = endpoints.MapGroup("/api/v1");
        PasswordRecovery.Map(api, AuthRate, Restricted);
        var auth = api.MapGroup("/auth").WithTags("Identity");
        auth.MapPasskeys(AuthRate, Restricted);
        auth.MapPost("/register", (RegisterInput input, IdentityActions identity, CancellationToken ct) =>
            identity.RegisterAsync(input, ct)).AllowAnonymous().RequireRateLimiting(Restricted);
        auth.MapPost("/verify", (TokenInput input, IdentityActions identity, CancellationToken ct) =>
            identity.VerifyAsync(input, ct)).AllowAnonymous().RequireRateLimiting(AuthRate);
        auth.MapGet("/account-status", (HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.AccountStatusAsync(context, ct)).RequireAuthorization(FcmIdentityPolicies.Account);
        auth.MapPost("/verification-email", (EmailInput input, HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.SetVerificationEmailAsync(input, context, ct)).RequireAuthorization(FcmIdentityPolicies.Account)
            .RequireRateLimiting(Restricted);
        auth.MapPost("/resend-verification", (EmailInput input, IdentityActions identity, CancellationToken ct) =>
            identity.ResendVerificationAsync(input, ct)).AllowAnonymous().RequireRateLimiting(Restricted);
        auth.MapPost("/login", (LoginInput input, HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.LoginAsync(input, context, admin: false, ct)).RevalidateRealtimeSessions().AllowAnonymous().RequireRateLimiting(AuthRate);
        auth.MapPost("/forgot", (EmailInput input, IdentityActions identity, CancellationToken ct) =>
            identity.ForgotAsync(input, ct)).AllowAnonymous().RequireRateLimiting(Restricted);
        auth.MapPost("/reset", (ResetInput input, MemberPasswords passwords, CancellationToken ct) =>
            passwords.ResetWithEmailAsync(input, ct)).RevalidateRealtimeSessions().AllowAnonymous().RequireRateLimiting(Restricted);
        auth.MapGet("/session", IdentityActions.Session).RequireAuthorization();
        auth.MapGet("/trusted-mobile", (HttpContext context, PersistentSessions mobile, CancellationToken ct) =>
            mobile.StatusAsync(context, ct)).RequireAuthorization(FcmIdentityPolicies.Main);
        auth.MapPost("/trusted-mobile/enroll", (HttpContext context, PersistentSessions mobile, CancellationToken ct) =>
            mobile.EnrollAsync(context, ct)).RequireAuthorization(FcmIdentityPolicies.Main).RequireRateLimiting(Restricted)
            .RevalidateRealtimeSessions();
        auth.MapPost("/trusted-mobile/refresh", (HttpContext context, PersistentSessions mobile, CancellationToken ct) =>
            mobile.RefreshAsync(context, ct)).AllowAnonymous().RequireRateLimiting(AuthRate).RevalidateRealtimeSessions();
        auth.MapPost("/logout", (HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.LogoutAsync(context, ct)).RevalidateRealtimeSessions().AllowAnonymous();
        auth.MapPost("/extend", (DurationInput input, HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.ExtendAsync(input, context, ct)).RequireAuthorization(policy => policy.RequireClaim("mode", "main", "demo", "admin"));
        auth.MapPost("/demo", (DemoInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.DemoAsync(input, context, ct)).RevalidateRealtimeSessions().RequireAuthorization(FcmIdentityPolicies.Main).RequireRateLimiting(Restricted);

        var mfa = auth.MapGroup("/mfa").RequireAuthorization(FcmIdentityPolicies.Main);
        mfa.MapGet("", (HttpContext context, IdentityMfaActions actions, CancellationToken ct) =>
            actions.StatusAsync(context, ct));
        mfa.MapPost("/setup", (MfaSetupInput input, HttpContext context, IdentityMfaActions actions, CancellationToken ct) =>
            actions.SetupAsync(input, context, ct)).RequireRateLimiting(Restricted);
        mfa.MapPost("/confirm", (MfaConfirmInput input, HttpContext context, IdentityMfaActions actions, CancellationToken ct) =>
            actions.ConfirmAsync(input, context, ct)).RevalidateRealtimeSessions().RequireRateLimiting(Restricted);
        mfa.MapPost("/disable", (MfaConfirmInput input, HttpContext context, IdentityMfaActions actions, CancellationToken ct) =>
            actions.DisableAsync(input, context, ct)).RevalidateRealtimeSessions().RequireRateLimiting(Restricted);

        var users = api.MapGroup("/users/me").RequireAuthorization(FcmIdentityPolicies.Main).WithTags("Account");
        LocationPreferenceEndpoints.Map(users);
        users.MapGet("", (HttpContext context, IdentityAccountActions accounts, CancellationToken ct) => accounts.ProfileAsync(context, ct));
        users.MapPatch("", (ProfileInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.UpdateProfileAsync(input, context, ct));
        users.MapPut("/contact-review", (ContactReviewInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.SubmitContactReviewAsync(input, context, ct)).RequireRateLimiting(Restricted);

        var sessions = api.MapGroup("/sessions").RequireAuthorization(policy => policy.RequireClaim("mode", "main", "demo", "admin", "super"))
            .WithTags("Sessions");
        sessions.MapGet("", (HttpContext context, IdentityAccountActions accounts, CancellationToken ct) => accounts.SessionsAsync(context, ct));
        sessions.MapDelete("/{id:guid}", (Guid id, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.RevokeSessionAsync(id, context, ct)).RevalidateRealtimeSessions();

        var devices = api.MapGroup("/devices").RequireAuthorization(FcmIdentityPolicies.Main).WithTags("Devices");
        devices.MapGet("", (HttpContext context, IdentityAccountActions accounts, CancellationToken ct) => accounts.DevicesAsync(context, ct));
        devices.MapPost("/enroll", (EnrollDeviceInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.EnrollDeviceAsync(input, context, ct)).RequireRateLimiting(AuthRate);
        devices.MapDelete("/{id:guid}", (Guid id, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.RevokeDeviceAsync(id, context, ct)).RevalidateRealtimeSessions();
        devices.MapPost("/transfer", (DurationInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.CreateTransferAsync(input, context, ct)).RequireRateLimiting(AuthRate);
        devices.MapPost("/recover", (TokenInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.RecoverDeviceAsync(input, context, ct)).RequireRateLimiting(AuthRate);
        devices.MapGet("/alerts", (HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.SecurityAlertsAsync(context, ct));

        var privacy = api.MapGroup("/privacy").WithTags("Privacy");
        privacy.MapGet("", (HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.PrivacyAsync(context, ct)).AllowAnonymous();
        privacy.MapPut("", (PrivacyInput input, HttpContext context, IdentityAccountActions accounts, CancellationToken ct) =>
            accounts.UpdatePrivacyAsync(input, context, ct)).RequireAuthorization(FcmIdentityPolicies.Main);

        var admin = api.MapGroup("/admin").WithTags("Administration");
        admin.MapPost("/login", (LoginInput input, HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.LoginAsync(input, context, admin: true, ct)).RevalidateRealtimeSessions().AllowAnonymous().RequireRateLimiting(AuthRate);
        admin.MapPost("/password", (PasswordChangeInput input, HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.ChangeAdminPasswordAsync(input, context, ct)).RequireAuthorization(FcmIdentityPolicies.Admin)
            .RequireRateLimiting(Restricted).RevalidateRealtimeSessions();
        admin.MapPost("/elevate", (ElevationInput input, HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.ElevateAsync(input, context, ct)).RequireAuthorization(policy => policy.RequireClaim("mode", "admin"))
            .RequireRateLimiting(AuthRate);
        admin.MapGet("/users", (Guid? after, string? q, string? status, HttpContext context, IdentityAdminActions actions, CancellationToken ct) =>
            actions.ListAsync(after, q, status, context, ct))
            .RequireAuthorization(FcmIdentityPolicies.Admin);
        api.MapPost("/super-admin/users/export", (AccountDirectoryExport input, HttpContext context, IdentityAdminActions actions,
            SocialDbContext social, SocialProtection protection, CancellationToken ct) =>
            actions.ExportDirectoryAsync(input, context, social, protection, ct))
            .RequireAuthorization(FcmIdentityPolicies.Super).AddEndpointFilter<SocialWrite>().RequireRateLimiting("social-write")
            .WithTags("Super Admin");
        admin.MapGet("/users/{id:guid}/contact-review", (Guid id, HttpContext context, IdentityAdminActions actions, CancellationToken ct) =>
            actions.ContactReviewAsync(id, context, ct)).RequireAuthorization(FcmIdentityPolicies.Admin);
        admin.MapPatch("/users/{id:guid}", (Guid id, AdminDecisionInput input, HttpContext context,
            IdentityAdminActions actions, CancellationToken ct) => actions.UpdateAsync(id, input, context, ct)).RevalidateRealtimeSessions()
            .RequireAuthorization(FcmIdentityPolicies.Admin);
        admin.MapPost("/users/{id:guid}/revoke-sessions", (Guid id, AdminRevokeInput? input, HttpContext context,
            IdentityAdminActions actions, CancellationToken ct) => actions.RevokeAsync(id, input, context, ct)).RevalidateRealtimeSessions()
            .RequireAuthorization(FcmIdentityPolicies.Admin);
        api.MapPost("/super-admin/exit", (HttpContext context, IdentityActions identity, CancellationToken ct) =>
            identity.ExitElevationAsync(context, ct)).RevalidateRealtimeSessions().RequireAuthorization(FcmIdentityPolicies.Super).WithTags("Super Admin");
        var adminDirectory = api.MapGroup("/super-admin/admins").RequireAuthorization(FcmIdentityPolicies.Super)
            .RequireAuthorization(policy => policy.RequireClaim("permission", "admin.manage"))
            .WithTags("Super Admin");
        adminDirectory.MapGet("", (Guid? after, IdentityAdminDirectory directory, CancellationToken ct) =>
            directory.ListAsync(after, ct));
        adminDirectory.MapPost("", (AdminProvisionInput input, HttpContext context,
            IdentityAdminDirectory directory, CancellationToken ct) => directory.ProvisionAsync(input, context, ct))
            .RequireRateLimiting(Restricted);
        adminDirectory.MapPatch("/{id:guid}", (Guid id, AdminEditInput input, HttpContext context,
            IdentityAdminDirectory directory, CancellationToken ct) => directory.EditAsync(id, input, context, ct)).RevalidateRealtimeSessions()
            .RequireRateLimiting(Restricted);

        return endpoints;
    }
}
