using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace FriendsPlatform.Infrastructure.Identity;

public sealed class IdentitySecrets
{
    private readonly byte[] encryptionKey;
    private readonly byte[] lookupKey;

    public IdentitySecrets(IConfiguration config, IHostEnvironment environment)
    {
        var encoded = config["Identity:DataKey"];
        if (string.IsNullOrWhiteSpace(encoded) && !environment.IsDevelopment())
            throw new InvalidOperationException("Set Identity__DataKey to a base64-encoded, random 32-byte key.");
        var key = string.IsNullOrWhiteSpace(encoded) ? RandomNumberGenerator.GetBytes(32) : Convert.FromBase64String(encoded);
        if (key.Length != 32)
            throw new InvalidOperationException("Identity__DataKey must decode to 32 bytes.");
        encryptionKey = HMACSHA256.HashData(key, "fcm-identity-encryption-v1"u8);
        lookupKey = HMACSHA256.HashData(key, "fcm-identity-email-lookup-v1"u8);
        CryptographicOperations.ZeroMemory(key);
    }

    public string Protect(string value, string purpose)
    {
        var plaintext = Encoding.UTF8.GetBytes(value);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var protectedData = new byte[nonce.Length + 16 + plaintext.Length];
        nonce.CopyTo(protectedData, 0);
        using var cipher = new AesGcm(encryptionKey, 16);
        cipher.Encrypt(nonce, plaintext, protectedData.AsSpan(28), protectedData.AsSpan(12, 16), Encoding.UTF8.GetBytes(purpose));
        CryptographicOperations.ZeroMemory(plaintext);
        return Convert.ToBase64String(protectedData);
    }

    public string? Unprotect(string? value, string purpose)
    {
        if (value is null)
            return null;
        var protectedData = Convert.FromBase64String(value);
        if (protectedData.Length < 28)
            throw new CryptographicException("Invalid protected identity value.");
        var plaintext = new byte[protectedData.Length - 28];
        try
        {
            using var cipher = new AesGcm(encryptionKey, 16);
            cipher.Decrypt(protectedData.AsSpan(0, 12), protectedData.AsSpan(28), protectedData.AsSpan(12, 16),
                plaintext, Encoding.UTF8.GetBytes(purpose));
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public string EmailLookup(string email) =>
        Convert.ToHexString(HMACSHA256.HashData(lookupKey, Encoding.UTF8.GetBytes(email.Trim().ToUpperInvariant())));

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public sealed class FcmPasswords
{
    private const int Memory = 19 * 1024;
    private const int Iterations = 2;
    private const int Parallelism = 1;
    private const string Prefix = "argon2id$v=19$m=19456,t=2,p=1";
    private readonly SemaphoreSlim gate = new(4);

    public async Task<string> HashAsync(string password, CancellationToken cancellationToken)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = await DeriveAsync(password, salt, cancellationToken);
        return $"{Prefix}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public async Task<bool> VerifyAsync(string password, string? encoded, CancellationToken cancellationToken)
    {
        var parts = encoded?.Split('$');
        var real = parts is { Length: 5 } &&
            string.Join('$', parts.AsSpan(0, 3).ToArray()).Equals(Prefix, StringComparison.Ordinal);
        var salt = real ? Convert.FromBase64String(parts![3]) : new byte[16];
        var expected = real ? Convert.FromBase64String(parts![4]) : new byte[32];
        var hash = await DeriveAsync(password, salt, cancellationToken);
        return CryptographicOperations.FixedTimeEquals(hash, expected) && real;
    }

    private async Task<byte[]> DeriveAsync(string password, byte[] salt, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        var material = Encoding.UTF8.GetBytes(password);
        try
        {
            using var algorithm = new Argon2id(material)
            {
                Salt = salt,
                DegreeOfParallelism = Parallelism,
                MemorySize = Memory,
                Iterations = Iterations
            };
            return await algorithm.GetBytesAsync(32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(material);
            gate.Release();
        }
    }
}

public static class FcmTotp
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string NewSecret()
    {
        Span<byte> material = stackalloc byte[20];
        Span<char> encoded = stackalloc char[32];
        RandomNumberGenerator.Fill(material);
        var bits = 0;
        var buffer = 0;
        var index = 0;
        foreach (var octet in material)
        {
            buffer = (buffer << 8) | octet;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                encoded[index++] = Alphabet[(buffer >> bits) & 31];
            }
            buffer &= (1 << bits) - 1;
        }
        CryptographicOperations.ZeroMemory(material);
        return new string(encoded);
    }

    public static byte[] DecodeSecret(string value)
    {
        var output = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var character in value.Trim().TrimEnd('=').ToUpperInvariant())
        {
            var digit = Alphabet.IndexOf(character);
            if (digit < 0)
                throw new FormatException("The TOTP secret must be Base32.");
            buffer = (buffer << 5) | digit;
            bits += 5;
            if (bits < 8)
                continue;
            bits -= 8;
            output.Add((byte)(buffer >> bits));
            buffer &= (1 << bits) - 1;
        }

        if (output.Count < 20 || output.Count > 64)
            throw new FormatException("The TOTP secret must decode to 20–64 bytes.");
        return [.. output];
    }

    public static long? Verify(string secret, string code, long? previousStep, DateTimeOffset now)
    {
        var key = DecodeSecret(secret);
        var provided = Encoding.ASCII.GetBytes(code);
        var stepNow = now.ToUnixTimeSeconds() / 30;
        Span<byte> counter = stackalloc byte[8];
        Span<byte> digest = stackalloc byte[20];
        try
        {
            for (var step = stepNow - 1; step <= stepNow + 1; step++)
            {
                if (previousStep is long used && step <= used)
                    continue;
                BinaryPrimitives.WriteInt64BigEndian(counter, step);
                HMACSHA1.HashData(key, counter, digest);
                var offset = digest[^1] & 15;
                var number = (BinaryPrimitives.ReadInt32BigEndian(digest.Slice(offset, 4)) & int.MaxValue) % 1_000_000;
                if (CryptographicOperations.FixedTimeEquals(provided, Encoding.ASCII.GetBytes(number.ToString("D6",
                    System.Globalization.CultureInfo.InvariantCulture))))
                    return step;
            }

            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
