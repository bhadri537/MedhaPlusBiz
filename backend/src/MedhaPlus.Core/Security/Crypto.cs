using System.Security.Cryptography;
using System.Text;
using MedhaPlus.Core.Common;
using Microsoft.Extensions.Options;

namespace MedhaPlus.Core.Security;

public interface IFieldEncryptor
{
    string Encrypt(string plaintext);
    string Decrypt(string ciphertext);
}

/// <summary>
/// AES-256-GCM field encryption. Output format: "v1:" + base64(nonce|tag|ciphertext).
/// Values without the prefix are returned as-is so plaintext rows written before encryption still read.
/// </summary>
public sealed class AesGcmFieldEncryptor : IFieldEncryptor
{
    private const string Prefix = "v1:";
    private readonly byte[] _key;

    public AesGcmFieldEncryptor(IOptions<SecurityOptions> options) : this(options.Value.EncryptionKey) { }

    public AesGcmFieldEncryptor(string base64Key)
    {
        _key = KeyMaterial.Derive(base64Key, "field-encryption");
    }

    public string Encrypt(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return plaintext;
        var data = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[data.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, data, cipher, tag);
        var buffer = new byte[nonce.Length + tag.Length + cipher.Length];
        nonce.CopyTo(buffer, 0);
        tag.CopyTo(buffer, 12);
        cipher.CopyTo(buffer, 28);
        return Prefix + Convert.ToBase64String(buffer);
    }

    public string Decrypt(string ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext) || !ciphertext.StartsWith(Prefix, StringComparison.Ordinal)) return ciphertext;
        var buffer = Convert.FromBase64String(ciphertext[Prefix.Length..]);
        var nonce = buffer.AsSpan(0, 12);
        var tag = buffer.AsSpan(12, 16);
        var cipher = buffer.AsSpan(28);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }
}

public interface IHasher
{
    /// <summary>Keyed, deterministic hash for lookups of sensitive values (e.g. phone numbers).</summary>
    string Keyed(string value);
}

public sealed class HmacHasher : IHasher
{
    private readonly byte[] _key;
    public HmacHasher(IOptions<SecurityOptions> options) : this(options.Value.HashingKey) { }
    public HmacHasher(string key) { _key = KeyMaterial.Derive(key, "lookup-hash"); }

    public string Keyed(string value) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(value)));

    public static string Sha256(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal static class KeyMaterial
{
    /// <summary>Accepts any configured secret and derives a 32-byte purpose-specific key from it.</summary>
    public static byte[] Derive(string secret, string purpose)
    {
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException($"A secret for '{purpose}' must be configured (see Security section in appsettings).");
        byte[] ikm;
        try { ikm = Convert.FromBase64String(secret); }
        catch (FormatException) { ikm = Encoding.UTF8.GetBytes(secret); }
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, info: Encoding.UTF8.GetBytes(purpose));
    }
}
