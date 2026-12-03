using System.Text.Json;
using FriendsPlatform.Infrastructure.Identity;

namespace FriendsPlatform.Api.Identity;

public sealed record SignInLocation(double Latitude, double Longitude, double Accuracy, DateTimeOffset? ObservedAt = null)
{
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    internal string? Protect(IdentitySecrets secrets, Guid sessionId) =>
        Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180 && double.IsFinite(Accuracy) && Accuracy > 0
            ? secrets.Protect(JsonSerializer.Serialize(this), Purpose(sessionId))
            : null;

    internal static SignInLocation? Read(IdentitySecrets secrets, Guid sessionId, string? ciphertext,
        DateTimeOffset createdAt, DateTimeOffset now) =>
        createdAt > now - Retention && secrets.Unprotect(ciphertext, Purpose(sessionId)) is { } value
            ? JsonSerializer.Deserialize<SignInLocation>(value)
            : null;

    private static string Purpose(Guid sessionId) => $"sign-in-location/{sessionId}";
}
