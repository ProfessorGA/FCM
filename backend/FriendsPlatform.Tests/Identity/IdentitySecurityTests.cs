using System.Security.Cryptography;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace FriendsPlatform.Tests.Identity;

public sealed class IdentitySecurityTests
{
    [Fact]
    public async Task Argon2idPasswordsUseDistinctSaltsAndRejectInvalidPasswords()
    {
        var hasher = new FcmPasswords();
        var password = IdentitySecrets.NewToken();
        var first = await hasher.HashAsync(password, CancellationToken.None);
        var second = await hasher.HashAsync(password, CancellationToken.None);

        Assert.StartsWith("argon2id$", first);
        Assert.NotEqual(first, second);
        Assert.DoesNotContain(password, first);
        Assert.True(await hasher.VerifyAsync(password, first, CancellationToken.None));
        Assert.False(await hasher.VerifyAsync(password + "x", first, CancellationToken.None));
        Assert.False(await hasher.VerifyAsync(password, null, CancellationToken.None));
    }

    [Fact]
    public void TotpChecksTimeWindowAndRejectsReplay()
    {
        // Base32 form of the public SHA-1 secret from the RFC 6238 Appendix B test vectors.
        const string rfcVector = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        var recordedTime = DateTimeOffset.FromUnixTimeSeconds(59);

        Assert.Equal(1, FcmTotp.Verify(rfcVector, "287082", null, recordedTime));
        Assert.Null(FcmTotp.Verify(rfcVector, "287082", 1, recordedTime));
        Assert.Null(FcmTotp.Verify(rfcVector, "287082", null, recordedTime.AddMinutes(5)));
    }

    [Fact]
    public void ProtectedIdentityFieldsSurviveRestartAndCannotChangePurpose()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:DataKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        }).Build();
        var first = new IdentitySecrets(config, new TestEnvironment());
        var restarted = new IdentitySecrets(config, new TestEnvironment());
        var encrypted = first.Protect("value", "profile-name/test");

        Assert.NotEqual(encrypted, first.Protect("value", "profile-name/test"));
        Assert.Equal("value", restarted.Unprotect(encrypted, "profile-name/test"));
        Assert.ThrowsAny<CryptographicException>(() => restarted.Unprotect(encrypted, "profile-email/test"));
        Assert.Equal(first.EmailLookup("Alice@example.test"), restarted.EmailLookup("alice@example.test"));
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "FCM identity tests";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
