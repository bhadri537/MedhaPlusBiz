using System.Security.Cryptography;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Core.Security;

public record CreatedApiKey(ApiKey Key, string PlainTextKey);

public class ApiKeyService(AppDbContext db)
{
    public const string KeyPrefix = "mpk";

    public async Task<CreatedApiKey> CreateAsync(string name, string role, CancellationToken ct = default)
    {
        if (!Roles.All.Contains(role)) throw new ValidationException($"Unknown role '{role}'.");
        var prefix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var secret = Base64Url(RandomNumberGenerator.GetBytes(24));
        var plain = $"{KeyPrefix}_{prefix}_{secret}";
        var key = new ApiKey { Name = name, Role = role, Prefix = prefix, KeyHash = HmacHasher.Sha256(plain) };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);
        return new CreatedApiKey(key, plain);
    }

    public async Task<ApiKey?> ValidateAsync(string presented, CancellationToken ct = default)
    {
        var parts = presented.Split('_');
        if (parts.Length != 3 || parts[0] != KeyPrefix) return null;
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Prefix == parts[1] && k.RevokedAt == null, ct);
        if (key is null) return null;
        var expected = Convert.FromHexString(key.KeyHash);
        var actual = Convert.FromHexString(HmacHasher.Sha256(presented));
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? key : null;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '-');
}
