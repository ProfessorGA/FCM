using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace FriendsPlatform.Infrastructure.Social;

public sealed class SocialProtection
{
    private readonly byte[] key;
    private readonly byte[] auditKey;

    public SocialProtection(IConfiguration config, IHostEnvironment environment)
    {
        var configured = config["Social:DataKey"];
        if (string.IsNullOrWhiteSpace(configured) && !environment.IsDevelopment())
            throw new InvalidOperationException("Social__DataKey is required.");

        key = string.IsNullOrWhiteSpace(configured)
            ? RandomNumberGenerator.GetBytes(32)
            : Convert.FromBase64String(configured);
        if (key.Length != 32)
            throw new InvalidOperationException("Social__DataKey must encode exactly 32 bytes.");

        auditKey = HMACSHA256.HashData(key, "fcm-review-audit-v1"u8);
    }

    public byte[] Encrypt(string plaintext, Guid recordId)
    {
        var input = Encoding.UTF8.GetBytes(plaintext);
        var output = EncryptBytes(input, recordId);
        CryptographicOperations.ZeroMemory(input);
        return output;
    }

    public byte[] EncryptBytes(ReadOnlySpan<byte> input, Guid recordId)
    {
        var output = new byte[28 + input.Length];
        RandomNumberGenerator.Fill(output.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(output.AsSpan(0, 12), input, output.AsSpan(28), output.AsSpan(12, 16), recordId.ToByteArray());
        return output;
    }

    public string Decrypt(byte[] payload, Guid recordId)
    {
        if (payload.Length == 0)
            return "";

        var output = DecryptBytes(payload, recordId);
        var plaintext = Encoding.UTF8.GetString(output);
        CryptographicOperations.ZeroMemory(output);
        return plaintext;
    }

    public byte[] DecryptBytes(byte[] payload, Guid recordId)
    {
        var output = new byte[payload.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(payload.AsSpan(0, 12), payload.AsSpan(28), payload.AsSpan(12, 16), output, recordId.ToByteArray());
        return output;
    }

    public string AuditHash(ChatReviewAudit entry)
    {
        var payload = FormattableString.Invariant(
            $"v1|{entry.Sequence}|{entry.ActorId:D}|{entry.SessionId:D}|{entry.ConversationId:D}|{entry.CreatedAt.ToUnixTimeMilliseconds()}|{entry.PreviousHash}|{Convert.ToBase64String(entry.Reason)}");
        return Convert.ToHexString(HMACSHA256.HashData(auditKey, Encoding.UTF8.GetBytes(payload)));
    }

    public string AuditHash(PrivacyAuditEntry entry)
    {
        var payload = FormattableString.Invariant(
            $"privacy-v1|{entry.RequestId:D}|{entry.Sequence}|{entry.ActorId:D}|{entry.SessionId:D}|{entry.Action}|{entry.CreatedAt.ToUnixTimeMilliseconds()}|{entry.PreviousHash}|{Convert.ToBase64String(entry.Reason)}");
        return Convert.ToHexString(HMACSHA256.HashData(auditKey, Encoding.UTF8.GetBytes(payload)));
    }

    public string AuditHash(PlatformAuditEntry entry)
    {
        var payload = FormattableString.Invariant(
            $"platform-v1|{entry.Sequence}|{entry.ActorId:D}|{entry.SessionId:D}|{entry.TargetId:D}|{entry.Action}|{entry.CreatedAt.ToUnixTimeMilliseconds()}|{entry.PreviousHash}|{Convert.ToBase64String(entry.EncryptedDetail)}");
        return Convert.ToHexString(HMACSHA256.HashData(auditKey, Encoding.UTF8.GetBytes(payload)));
    }
}
