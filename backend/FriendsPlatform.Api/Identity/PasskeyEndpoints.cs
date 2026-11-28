using FriendsPlatform.Api.Realtime;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

namespace FriendsPlatform.Api.Identity;

internal static class PasskeyEndpoints
{
    public static void AddPasskeys(this IServiceCollection services)
    {
        services.AddSingleton<PasskeyOrigin>();
        services.AddScoped<FcmPasskeyStore>();
        services.AddIdentityCore<IdentityAccount>();
        services.AddScoped<IUserStore<IdentityAccount>>(provider => provider.GetRequiredService<FcmPasskeyStore>());
        services.AddScoped<IPasskeyHandler<IdentityAccount>, PasskeyHandler<IdentityAccount>>();
        services.AddOptions<IdentityPasskeyOptions>().Configure<PasskeyOrigin>((options, origin) =>
        {
            options.ServerDomain = origin.Domain;
            options.ValidateOrigin = origin.ValidateAsync;
            options.ChallengeSize = 32;
            options.AuthenticatorTimeout = TimeSpan.FromMinutes(2);
            options.UserVerificationRequirement = "required";
            options.ResidentKeyRequirement = "required";
            options.AttestationConveyancePreference = "none";
        });
        services.AddScoped<PasskeyActions>();
    }

    public static void MapPasskeys(this RouteGroupBuilder auth, string authRate, string restricted)
    {
        var passkeys = auth.MapGroup("/passkeys");
        var account = passkeys.MapGroup("").RequireAuthorization(FcmIdentityPolicies.Main);
        account.MapGet("", (HttpContext context, PasskeyActions actions, CancellationToken ct) =>
            actions.ListAsync(context, ct));
        account.MapPost("/register/options", (PasskeyRegisterInput input, HttpContext context, PasskeyActions actions, CancellationToken ct) =>
            actions.BeginRegistrationAsync(input, context, ct)).RequireRateLimiting(restricted);
        account.MapPost("/register/complete", (PasskeyCompleteInput input, HttpContext context, PasskeyActions actions, CancellationToken ct) =>
            actions.CompleteRegistrationAsync(input, context, ct)).RequireRateLimiting(authRate);
        account.MapPost("/{id:guid}/retire", (Guid id, PasskeyRetireInput input, HttpContext context, PasskeyActions actions, CancellationToken ct) =>
            actions.RetireAsync(id, input, context, ct)).RequireRateLimiting(restricted).RevalidateRealtimeSessions();
        passkeys.MapPost("/sign-in/options", (DurationInput input, HttpContext context, PasskeyActions actions, CancellationToken ct) =>
            actions.BeginSignInAsync(input, context, ct)).AllowAnonymous().RequireRateLimiting(authRate);
        passkeys.MapPost("/sign-in/complete", (PasskeyCompleteInput input, HttpContext context, PasskeyActions actions, CancellationToken ct) =>
            actions.CompleteSignInAsync(input, context, ct)).AllowAnonymous().RequireRateLimiting(authRate).RevalidateRealtimeSessions();
    }
}
