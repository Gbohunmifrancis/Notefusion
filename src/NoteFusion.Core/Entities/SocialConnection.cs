using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// NoteFusion's own account on a platform, connected once by an admin from the console (OAuth). One per platform
/// (<see cref="Platform"/> is unique): connecting again replaces it. The tokens are stored encrypted
/// (<see cref="AccessTokenCipher"/>, <see cref="RefreshTokenCipher"/>), never in the clear, and are refreshed by the
/// publishing worker before they lapse.
/// </summary>
public class SocialConnection : BaseEntity
{
    public const int ErrorMaxLength = 400;

    private SocialConnection() { } // EF Core

    public SocialPlatform Platform { get; private set; }

    /// <summary>The platform's id for the account (Instagram's user id, TikTok's open_id).</summary>
    public string AccountId { get; private set; } = string.Empty;

    /// <summary>The account's name as the platform shows it (@notefusion).</summary>
    public string Handle { get; private set; } = string.Empty;

    public string AccessTokenCipher { get; private set; } = string.Empty;
    public string? RefreshTokenCipher { get; private set; }
    public DateTime AccessExpiresAtUtc { get; private set; }
    public DateTime? RefreshExpiresAtUtc { get; private set; }

    /// <summary>The permissions the account granted, as the platform listed them.</summary>
    public string Scopes { get; private set; } = string.Empty;

    public DateTime ConnectedAtUtc { get; private set; }
    public Guid ConnectedByUserId { get; private set; }
    public DateTime? RefreshedAtUtc { get; private set; }

    /// <summary>Why the last refresh failed (admin-only), cleared by the next success.</summary>
    public string? LastError { get; private set; }

    public static SocialConnection Connect(
        SocialPlatform platform, string accountId, string handle, string accessTokenCipher, DateTime accessExpiresAtUtc,
        string? refreshTokenCipher, DateTime? refreshExpiresAtUtc, string scopes, Guid adminId, DateTime utcNow) => new()
    {
        Id = Guid.NewGuid(),
        Platform = platform,
        AccountId = Guard.NotNullOrWhiteSpace(accountId),
        Handle = handle.Trim(),
        AccessTokenCipher = Guard.NotNullOrWhiteSpace(accessTokenCipher),
        AccessExpiresAtUtc = accessExpiresAtUtc,
        RefreshTokenCipher = refreshTokenCipher,
        RefreshExpiresAtUtc = refreshExpiresAtUtc,
        Scopes = scopes.Trim(),
        ConnectedByUserId = Guard.AgainstEmpty(adminId),
        ConnectedAtUtc = utcNow,
    };

    /// <summary>A refresh: new tokens (TikTok may hand back a new refresh token; Instagram has none).</summary>
    public void Refreshed(string accessTokenCipher, DateTime accessExpiresAtUtc, string? refreshTokenCipher,
        DateTime? refreshExpiresAtUtc, DateTime utcNow)
    {
        AccessTokenCipher = Guard.NotNullOrWhiteSpace(accessTokenCipher);
        AccessExpiresAtUtc = accessExpiresAtUtc;
        if (refreshTokenCipher is not null)
        {
            RefreshTokenCipher = refreshTokenCipher;
            RefreshExpiresAtUtc = refreshExpiresAtUtc;
        }
        RefreshedAtUtc = utcNow;
        LastError = null;
    }

    public void RefreshFailed(string error) =>
        LastError = error.Length > ErrorMaxLength ? error[..ErrorMaxLength] : error;
}
