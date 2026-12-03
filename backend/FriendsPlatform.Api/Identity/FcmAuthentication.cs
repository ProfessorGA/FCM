using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace FriendsPlatform.Api.Identity;

public static class FcmIdentityPolicies
{
    public const string Main = "FCM.Main";
    public const string Conversations = "FCM.Conversations";
    public const string Player = "FCM.Player";
    public const string Account = "FCM.Account";
    public const string Admin = "FCM.Admin";
    public const string Super = "FCM.Super";
}

public sealed class IdentityCookies(IHostEnvironment environment)
{
    private string Name(HttpContext context, string suffix) =>
        Secure(context) ? $"__Host-fcm.{suffix}" : $"fcm.{suffix}";

    private bool Secure(HttpContext context) => !environment.IsDevelopment() || context.Request.IsHttps;

    public string? Read(HttpContext context, string suffix) => context.Request.Cookies[Name(context, suffix)];

    public void Write(HttpContext context, string suffix, string value, DateTimeOffset expires)
    {
        var settings = Options(context);
        settings.Expires = expires;
        context.Response.Cookies.Append(Name(context, suffix), value, settings);
    }

    public void Clear(HttpContext context, string suffix) =>
        context.Response.Cookies.Delete(Name(context, suffix), Options(context));

    private CookieOptions Options(HttpContext context) => new()
    {
        HttpOnly = true, Secure = Secure(context), SameSite = SameSiteMode.Lax, Path = "/", IsEssential = true
    };
}

public sealed class FcmAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    FcmSessionAccess access,
    IdentityCookies cookies,
    FcmAccountPolicy accountPolicy)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "FCM-Session";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = cookies.Read(Context, "session");
        if (token is null)
            return AuthenticateResult.NoResult();

        var current = await access.ByTokenAsync(token, Context.RequestAborted);
        if (current is null || current.Session.ParentId is not null || current.Account.Mode == "super")
            return AuthenticateResult.Fail("The sign-in session has expired.");
        var baseSession = current.Session.Id;
        var expiry = current.Session.ExpiresAt;

        if (current.Account.Mode == "admin" && cookies.Read(Context, "elevation") is { } elevationToken)
        {
            var elevated = await access.ByTokenAsync(elevationToken, Context.RequestAborted);
            if (elevated?.Session.ParentId == baseSession && elevated.Account.Mode == "super")
            {
                current = elevated;
                if (current.Session.ExpiresAt < expiry)
                    expiry = current.Session.ExpiresAt;
            }
        }

        var permissions = current.Account.Mode is "admin" or "super"
            ? await access.PermissionsAsync(current.Account.Id, Context.RequestAborted)
            : [];
        var mode = accountPolicy.SessionMode(current.Account);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, current.Account.Id.ToString()),
            new(ClaimTypes.Name, current.Account.DisplayName),
            new("owner_id", current.Account.OwnerId.ToString()),
            new("mode", mode),
            new("session_id", current.Session.Id.ToString()),
            new("base_session_id", baseSession.ToString()),
            new("username", current.Account.Username),
            new("status", current.Account.Status),
            new("session_expires_at", expiry.ToString("O", CultureInfo.InvariantCulture))
        };
        if (mode == "main" && (!current.Account.RequireTrustedHistory ||
            await access.HasTrustedDeviceAsync(current.Session.Id, cookies.Read(Context, "device"), Context.RequestAborted)))
            claims.Add(new Claim("chat_access", "true"));
        await access.TouchAsync(current.Session.Id, current.Session.LastSeenAt, Context.RequestAborted);
        claims.AddRange(permissions.Select(permission => new Claim("permission", permission)));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(user, new AuthenticationProperties { ExpiresUtc = expiry }, SchemeName));
    }
}
