using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social;

/// <summary>Tokens a platform handed over: on connecting, or on a refresh.</summary>
public sealed record SocialTokenGrant(
    string AccessToken, DateTime AccessExpiresAtUtc, string? RefreshToken, DateTime? RefreshExpiresAtUtc,
    string AccountId, string Scopes);

/// <summary>The connected account as the platform names it.</summary>
public sealed record SocialProfile(string AccountId, string Handle);

/// <summary>One Instagram media container: an image, a reel, a carousel item, or the carousel itself (<see cref="Children"/>).</summary>
public sealed record InstagramContainer(
    string? ImageUrl = null, string? VideoUrl = null, string? Caption = null, bool CarouselItem = false,
    IReadOnlyList<string>? Children = null);

/// <summary>The Instagram API with Instagram Login (graph.instagram.com). Every failure is a plain sentence; a
/// <see cref="ErrorType.Network"/> one means the platform was not reached (nothing was made) and may be tried again.</summary>
public interface IInstagramApi
{
    /// <summary>Trades the sign-in's code for a long-lived (60-day) token.</summary>
    Task<Result<SocialTokenGrant>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);
    Task<Result<SocialProfile>> GetProfileAsync(string accessToken, CancellationToken ct);
    Task<Result<SocialTokenGrant>> RefreshAsync(string accessToken, CancellationToken ct);
    Task<Result<string>> CreateContainerAsync(string accessToken, string accountId, InstagramContainer container, CancellationToken ct);

    /// <summary>The container's status_code: IN_PROGRESS, FINISHED, PUBLISHED, ERROR or EXPIRED.</summary>
    Task<Result<string>> GetContainerStatusAsync(string accessToken, string containerId, CancellationToken ct);
    Task<Result<string>> PublishAsync(string accessToken, string accountId, string containerId, CancellationToken ct);
    Task<Result<string?>> GetPermalinkAsync(string accessToken, string mediaId, CancellationToken ct);
}

/// <summary>Starting a TikTok video: to the inbox as a draft, or posted outright with its caption and privacy.</summary>
public sealed record TikTokInit(bool DirectPost, long VideoBytes, string? Title = null, string? Privacy = null);

public sealed record TikTokUpload(string PublishId, string UploadUrl);

/// <summary>A TikTok publish's state (PROCESSING_UPLOAD, PROCESSING_DOWNLOAD, SEND_TO_USER_INBOX, PUBLISH_COMPLETE, FAILED).</summary>
public sealed record TikTokStatus(string Status, string? FailReason, string? PostId);

/// <summary>TikTok's Login Kit and Content Posting API (open.tiktokapis.com).</summary>
public interface ITikTokApi
{
    Task<Result<SocialTokenGrant>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);
    Task<Result<SocialTokenGrant>> RefreshAsync(string refreshToken, CancellationToken ct);
    Task<Result<SocialProfile>> GetProfileAsync(string accessToken, string openId, CancellationToken ct);

    /// <summary>The privacy levels the account may post with (creator_info).</summary>
    Task<Result<IReadOnlyList<string>>> GetPrivacyOptionsAsync(string accessToken, CancellationToken ct);
    Task<Result<TikTokUpload>> InitAsync(string accessToken, TikTokInit init, CancellationToken ct);

    /// <summary>Sends the file to <paramref name="uploadUrl"/> in TikTok's chunks.</summary>
    Task<Result> UploadAsync(string uploadUrl, Stream video, long bytes, string contentType, CancellationToken ct);
    Task<Result<TikTokStatus>> GetStatusAsync(string accessToken, string publishId, CancellationToken ct);
    Task RevokeAsync(string accessToken, CancellationToken ct);
}

/// <summary>The posts' files: kept where the platforms can fetch them (Instagram reads a public https address).</summary>
public interface ISocialMediaStore
{
    /// <summary>Stores a file (an image becomes a JPEG, as Instagram takes no other). <paramref name="bytes"/> is its length.</summary>
    Task<Result<SocialMediaItem>> SaveAsync(Stream content, string contentType, long bytes, CancellationToken ct);
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct);

    /// <summary>A file stored here, read back from the store (its type and size as stored), or null.</summary>
    Task<SocialMediaItem?> FindAsync(string key, CancellationToken ct);
    Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct);
}

/// <summary>Encrypts the platforms' tokens for the database, and reads them back.</summary>
public interface ISocialTokenCipher
{
    string Protect(string token);

    /// <summary>The token, or null when it cannot be read (a different signing key).</summary>
    string? Unprotect(string cipher);
}

/// <summary>The OAuth <c>state</c>: names the platform and the admin, signed, short-lived and good once.</summary>
public interface ISocialOAuthState
{
    string Create(SocialPlatform platform, Guid adminId);
    (SocialPlatform Platform, Guid AdminId)? Take(string? state);
}
