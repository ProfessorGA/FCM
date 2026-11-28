using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FriendsPlatform.Infrastructure.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace FriendsPlatform.Tests.Identity;

public sealed partial class IdentityHttpTests
{
    private static async Task VerifyPasskeysAsync(HttpClient main, Guid accountId, string password, string[] recovery)
    {
        var initial = await Request(main, "/auth/passkeys");
        Assert.True(initial.GetProperty("enabled").GetBoolean());
        Assert.Empty(initial.GetProperty("items").EnumerateArray());

        const string label = "Integration authenticator";
        await Request(main, "/auth/passkeys/register/options", HttpMethod.Post, new { label, password },
            (HttpStatusCode)428);
        var enrollment = await Request(main, "/auth/passkeys/register/options", HttpMethod.Post,
            new { label, password, code = recovery[2] });
        var createOptions = enrollment.GetProperty("publicKey");
        Assert.Equal("localhost", createOptions.GetProperty("rp").GetProperty("id").GetString());
        var selection = createOptions.GetProperty("authenticatorSelection");
        Assert.Equal("required", selection.GetProperty("residentKey").GetString());
        Assert.Equal("required", selection.GetProperty("userVerification").GetString());

        using var authenticator = new TestAuthenticator(createOptions);
        var registration = new
        {
            challengeId = enrollment.GetProperty("challengeId").GetGuid(),
            credential = authenticator.Attestation(createOptions)
        };
        var registered = await Request(main, "/auth/passkeys/register/complete", HttpMethod.Post, registration);
        var keyId = registered.GetProperty("id").GetGuid();
        Assert.Equal(label, registered.GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, registered.GetProperty("lastUsedAt").ValueKind);
        await Request(main, "/auth/passkeys/register/complete", HttpMethod.Post, registration, HttpStatusCode.BadRequest);

        using var signin = Browser();
        using var differentBrowser = Browser();
        var wrongOrigin = await Request(signin, "/auth/passkeys/sign-in/options", HttpMethod.Post,
            new { durationMinutes = 30 });
        var rejected = new
        {
            challengeId = wrongOrigin.GetProperty("challengeId").GetGuid(),
            credential = authenticator.Assertion(wrongOrigin.GetProperty("publicKey"), "https://unrelated.example.test")
        };
        await Request(signin, "/auth/passkeys/sign-in/complete", HttpMethod.Post, rejected, HttpStatusCode.Unauthorized);
        await Request(signin, "/auth/session", expected: HttpStatusCode.Unauthorized);

        var options = await Request(signin, "/auth/passkeys/sign-in/options", HttpMethod.Post,
            new { durationMinutes = 30 });
        var assertion = new
        {
            challengeId = options.GetProperty("challengeId").GetGuid(),
            credential = authenticator.Assertion(options.GetProperty("publicKey"), Origin)
        };
        await Request(differentBrowser, "/auth/passkeys/sign-in/complete", HttpMethod.Post, assertion,
            HttpStatusCode.Unauthorized);
        var session = await Request(signin, "/auth/passkeys/sign-in/complete", HttpMethod.Post, assertion);
        Assert.Equal(accountId, session.GetProperty("id").GetGuid());
        Assert.Equal("main", session.GetProperty("mode").GetString());
        var current = await Request(signin, "/auth/session");
        var activeSessionId = session.GetProperty("sessionId").GetGuid();
        Assert.NotEqual(accountId, activeSessionId);
        Assert.Equal(activeSessionId, current.GetProperty("sessionId").GetGuid());
        Assert.InRange(session.GetProperty("expiresAt").GetDateTimeOffset() -
            session.GetProperty("serverTime").GetDateTimeOffset(), TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(30));
        await Request(signin, "/auth/passkeys/sign-in/complete", HttpMethod.Post, assertion, HttpStatusCode.Unauthorized);
        var keys = await Request(main, "/auth/passkeys");
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(keys.GetProperty("items").EnumerateArray()).GetProperty("lastUsedAt").ValueKind);

        await Request(main, $"/auth/passkeys/{keyId}/retire", HttpMethod.Post, new { password, code = recovery[3] },
            HttpStatusCode.NoContent);
        await Request(signin, "/auth/session", expected: HttpStatusCode.Unauthorized);
        var afterRetirement = await Request(signin, "/auth/passkeys/sign-in/options", HttpMethod.Post,
            new { durationMinutes = 30 });
        await Request(signin, "/auth/passkeys/sign-in/complete", HttpMethod.Post, new
        {
            challengeId = afterRetirement.GetProperty("challengeId").GetGuid(),
            credential = authenticator.Assertion(afterRetirement.GetProperty("publicKey"), Origin)
        }, HttpStatusCode.Unauthorized);
        var mfa = await Request(main, "/auth/mfa");
        Assert.True(mfa.GetProperty("enabled").GetBoolean());
    }

    private static async Task SeedPrivacyPasskeysAsync(HttpClient browser, string password)
    {
        var enrollment = await Request(browser, "/auth/passkeys/register/options", HttpMethod.Post,
            new { label = "Erasure credential fixture", password });
        var options = enrollment.GetProperty("publicKey");
        using var authenticator = new TestAuthenticator(options);
        await Request(browser, "/auth/passkeys/register/complete", HttpMethod.Post, new
        {
            challengeId = enrollment.GetProperty("challengeId").GetGuid(),
            credential = authenticator.Attestation(options)
        });
        await Request(browser, "/auth/passkeys/register/options", HttpMethod.Post,
            new { label = "Outstanding registration fixture", password });
    }

    private static async Task AssertPrivacyPasskeysRemovedAsync(Guid accountId)
    {
        var options = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(TestSetting("DB")).Options;
        await using var db = new IdentityDbContext(options);
        Assert.False(await db.Passkeys.AnyAsync(key => key.AccountId == accountId));
        Assert.False(await db.PasskeyChallenges.AnyAsync(challenge => challenge.AccountId == accountId));
    }

    private sealed class TestAuthenticator(JsonElement options) : IDisposable
    {
        private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] credentialId = RandomNumberGenerator.GetBytes(32);
        private readonly string userHandle = options.GetProperty("user").GetProperty("id").GetString()!;
        private readonly string domain = options.GetProperty("rp").GetProperty("id").GetString()!;
        private uint signCount;

        public object Attestation(JsonElement options)
        {
            var clientData = ClientData("webauthn.create", options, Origin);
            var publicKey = key.ExportParameters(false).Q;
            var cose = new CborWriter();
            cose.WriteStartMap(5);
            cose.WriteInt32(1);
            cose.WriteInt32(2);
            cose.WriteInt32(3);
            cose.WriteInt32(-7);
            cose.WriteInt32(-1);
            cose.WriteInt32(1);
            cose.WriteInt32(-2);
            cose.WriteByteString(publicKey.X!);
            cose.WriteInt32(-3);
            cose.WriteByteString(publicKey.Y!);
            cose.WriteEndMap();
            Span<byte> length = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)credentialId.Length);
            byte[] authenticatorData =
            [
                ..Header(domain, 0x45, 0), ..new byte[16], ..length, ..credentialId, ..cose.Encode()
            ];
            var envelope = new CborWriter();
            envelope.WriteStartMap(3);
            envelope.WriteTextString("fmt");
            envelope.WriteTextString("none");
            envelope.WriteTextString("attStmt");
            envelope.WriteStartMap(0);
            envelope.WriteEndMap();
            envelope.WriteTextString("authData");
            envelope.WriteByteString(authenticatorData);
            envelope.WriteEndMap();
            return Credential(new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                attestationObject = WebEncoders.Base64UrlEncode(envelope.Encode()),
                transports = new[] { "internal" }
            });
        }

        public object Assertion(JsonElement options, string browserOrigin)
        {
            var clientData = ClientData("webauthn.get", options, browserOrigin);
            var data = Header(domain, 0x05, ++signCount);
            byte[] signed = [..data, ..SHA256.HashData(clientData)];
            var signature = key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return Credential(new
            {
                clientDataJSON = WebEncoders.Base64UrlEncode(clientData),
                authenticatorData = WebEncoders.Base64UrlEncode(data),
                signature = WebEncoders.Base64UrlEncode(signature),
                userHandle
            });
        }

        private object Credential(object response)
        {
            var id = WebEncoders.Base64UrlEncode(credentialId);
            return new { id, rawId = id, type = "public-key", response, clientExtensionResults = new { } };
        }

        private static byte[] Header(string domain, byte flags, uint counter)
        {
            var data = new byte[37];
            SHA256.HashData(Encoding.UTF8.GetBytes(domain), data.AsSpan(0, 32));
            data[32] = flags;
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(33), counter);
            return data;
        }

        private static byte[] ClientData(string type, JsonElement options, string browserOrigin) =>
            JsonSerializer.SerializeToUtf8Bytes(new
            {
                type, challenge = options.GetProperty("challenge").GetString(), origin = browserOrigin, crossOrigin = false
            });

        public void Dispose() => key.Dispose();
    }
}
