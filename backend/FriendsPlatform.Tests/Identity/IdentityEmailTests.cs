using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;

namespace FriendsPlatform.Tests.Identity;

public sealed class IdentityEmailTests
{
    [Fact]
    public async Task BrevoUsesTheVerifiedMailboxAndASingleIdempotentRecipient()
    {
        var options = Options("Brevo", "sender@example.test");
        Assert.True(options.Available);
        Assert.True(options.IsBrevo);
        Assert.Equal(100, options.RollingDayCap);
        Assert.Equal(3_000, options.RollingMonthCap);

        var id = Guid.NewGuid();
        using var request = options.CreateProviderRequest(id, "friend@example.test", "Verify FCM email", "Test content");
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("smtp/email", request.RequestUri?.ToString());
        Assert.Equal("fixture-key", Assert.Single(request.Headers.GetValues("api-key")));
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var root = payload.RootElement;
        Assert.Equal("sender@example.test", root.GetProperty("sender").GetProperty("email").GetString());
        Assert.Equal("friend@example.test", Assert.Single(root.GetProperty("to").EnumerateArray()).GetProperty("email").GetString());
        Assert.Equal(id, root.GetProperty("headers").GetProperty("idempotencyKey").GetGuid());
        Assert.Equal("Test content", root.GetProperty("textContent").GetString());

        using var duplicate = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { code = "duplicate_parameter" })
        };
        Assert.True(await options.AlreadyAccepted(duplicate, CancellationToken.None));
        using var rejected = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { code = "invalid_parameter" })
        };
        Assert.False(await options.AlreadyAccepted(rejected, CancellationToken.None));
    }

    [Theory]
    [InlineData("Brevo", "not-a-mailbox", "fixture-key", "https://example.test")]
    [InlineData("Brevo", "sender@example.test", "", "https://example.test")]
    [InlineData("Brevo", "sender@example.test", "fixture-key", "http://example.test")]
    [InlineData("Disabled", "sender@example.test", "fixture-key", "https://example.test")]
    public void UnavailableProviderCannotEnableProductionSignup(string mode, string from, string key, string url) =>
        Assert.False(Options(mode, from, key, url).Available);

    [Fact]
    public void ResendPreservesItsProviderContract()
    {
        var options = Options("Resend", "FCM <sender@example.test>");
        Assert.True(options.Available);
        using var request = options.CreateProviderRequest(Guid.Empty, "friend@example.test", "Test subject", "Test content");
        Assert.Equal("emails", request.RequestUri?.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.StartsWith("fcm-identity/", Assert.Single(request.Headers.GetValues("Idempotency-Key")));
    }

    private static FcmEmailOptions Options(string mode, string from, string key = "fixture-key", string url = "https://example.test") =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Email:Mode"] = mode, ["Identity:Email:From"] = from, ["Identity:Email:ApiKey"] = key,
            ["Identity:PublicUrl"] = url, ["Identity:Email:DailyCap"] = "999", ["Identity:Email:MonthlyCap"] = "99999"
        }).Build(), new HostingEnvironment { EnvironmentName = "Production" });
}
