using Microsoft.AspNetCore.Identity;

namespace FriendsPlatform.Api.Identity;

internal sealed class PasskeyOrigin
{
    public PasskeyOrigin(IConfiguration config, IHostEnvironment environment)
    {
        if (!config.GetValue("Identity:Passkeys:Enabled", true))
            return;
        var configuredUrl = config["Identity:PublicUrl"];
        if (string.IsNullOrWhiteSpace(configuredUrl) && environment.IsDevelopment())
            configuredUrl = "http://localhost:4200";
        if (!Uri.TryCreate(configuredUrl, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
            string.IsNullOrEmpty(uri.IdnHost) || uri.HostNameType != UriHostNameType.Dns ||
            (uri.Scheme != "https" && !(environment.IsDevelopment() && uri.Scheme == "http" && uri.Host == "localhost")))
            return;

        var exactOrigin = uri.GetLeftPart(UriPartial.Authority);
        var allowedOrigins = config.GetSection("Frontend:Origins").Get<string[]>() ?? [];
        if (!allowedOrigins.Any(value => string.Equals(value.TrimEnd('/'), exactOrigin, StringComparison.Ordinal)) &&
            !(environment.IsDevelopment() && exactOrigin == "http://localhost:4200"))
            return;
        Origin = exactOrigin;
        Domain = uri.IdnHost;
    }

    public string? Origin { get; }
    public string? Domain { get; }
    public bool Enabled => Origin is not null;

    public bool Matches(HttpContext context) =>
        Enabled && context.Request.Headers.Origin is [var requestOrigin] &&
        string.Equals(requestOrigin, Origin, StringComparison.Ordinal);

    public ValueTask<bool> ValidateAsync(PasskeyOriginValidationContext context) => ValueTask.FromResult(
        !context.CrossOrigin && string.IsNullOrEmpty(context.TopOrigin) && Matches(context.HttpContext) &&
        string.Equals(context.Origin, Origin, StringComparison.Ordinal));
}
