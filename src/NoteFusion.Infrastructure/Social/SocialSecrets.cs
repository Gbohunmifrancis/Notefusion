using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Social;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Security;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// The platforms' tokens, encrypted for the database with AES-256-GCM under a key derived from the JWT signing key
/// (<see cref="RsaKeyProvider.DeriveSecret"/>): no new secret to deploy, and the signing key is already backed up.
/// Rotating the signing key makes the stored tokens unreadable (<see cref="Unprotect"/> answers null), and the
/// console asks for the accounts to be connected again.
/// </summary>
public sealed class AesSocialTokenCipher : ISocialTokenCipher
{
    public const string Purpose = "social-tokens/v1";
    private const string Version = "v1.";

    private readonly byte[] _key;

    public AesSocialTokenCipher(RsaKeyProvider keys) =>
        _key = SHA256.HashData(Encoding.UTF8.GetBytes(keys.DeriveSecret(Purpose)));

    public string Protect(string token)
    {
        var plain = Encoding.UTF8.GetBytes(token);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using var aes = new AesGcm(_key, tag.Length);
        aes.Encrypt(nonce, plain, cipher, tag);
        return Version + Base64UrlEncoder.Encode([.. nonce, .. tag, .. cipher]);
    }

    public string? Unprotect(string cipher)
    {
        if (string.IsNullOrEmpty(cipher) || !cipher.StartsWith(Version, StringComparison.Ordinal))
            return null;
        try
        {
            var bytes = Base64UrlEncoder.DecodeBytes(cipher[Version.Length..]);
            int n = AesGcm.NonceByteSizes.MaxSize, t = AesGcm.TagByteSizes.MaxSize;
            if (bytes.Length < n + t)
                return null;
            var plain = new byte[bytes.Length - n - t];
            using var aes = new AesGcm(_key, t);
            aes.Decrypt(bytes.AsSpan(0, n), bytes.AsSpan(n + t), bytes.AsSpan(n, t), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>
/// The OAuth <c>state</c>: the platform, the admin's id, an expiry ten minutes on and a random nonce, signed with
/// HMAC-SHA256 under a key derived from the JWT signing key. Taken once: a nonce seen is remembered until it would
/// have expired (in memory, as the passkey challenges are: a single API instance).
/// </summary>
public sealed class HmacSocialOAuthState : ISocialOAuthState
{
    public const string Purpose = "social-oauth-state/v1";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly byte[] _key;
    private readonly IDateTimeProvider _clock;
    private readonly ConcurrentDictionary<string, DateTime> _used = new();

    public HmacSocialOAuthState(RsaKeyProvider keys, IDateTimeProvider clock)
    {
        _key = Encoding.UTF8.GetBytes(keys.DeriveSecret(Purpose));
        _clock = clock;
    }

    public string Create(SocialPlatform platform, Guid adminId)
    {
        var expires = new DateTimeOffset(_clock.UtcNow + Lifetime).ToUnixTimeSeconds();
        var body = $"{(int)platform}.{adminId:N}.{expires}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12))}";
        var mac = Base64UrlEncoder.Encode(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(body)));
        return $"{body}.{mac}";
    }

    public (SocialPlatform Platform, Guid AdminId)? Take(string? state)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Length > 200)
            return null;
        var parts = state.Split('.');
        if (parts.Length != 5)
            return null;
        var body = string.Join('.', parts[..4]);
        var expected = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(body));
        byte[] given;
        try
        {
            given = Base64UrlEncoder.DecodeBytes(parts[4]);
        }
        catch (FormatException)
        {
            return null;
        }
        if (!CryptographicOperations.FixedTimeEquals(expected, given))
            return null;
        if (!int.TryParse(parts[0], out var platform) || !Enum.IsDefined(typeof(SocialPlatform), platform)
            || !Guid.TryParseExact(parts[1], "N", out var admin) || !long.TryParse(parts[2], out var expires))
            return null;

        var now = _clock.UtcNow;
        var expiry = DateTimeOffset.FromUnixTimeSeconds(expires).UtcDateTime;
        if (expiry <= now)
            return null;
        foreach (var (nonce, until) in _used)
            if (until <= now)
                _used.TryRemove(nonce, out _);
        if (!_used.TryAdd(parts[3], expiry))
            return null;
        return ((SocialPlatform)platform, admin);
    }
}
