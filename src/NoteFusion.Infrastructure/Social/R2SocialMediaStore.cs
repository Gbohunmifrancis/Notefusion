using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Shared.Results;
using SkiaSharp;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// The posts' files in the profile photos' R2 bucket under <c>social/{random}.{jpg|mp4|mov}</c>, fetched by Instagram
/// from the bucket's public domain (<see cref="R2Settings.PublicBaseUrl"/>) and streamed to TikTok by the worker. A
/// name is 128 random bits; a photo is stored as a JPEG (Instagram takes no other), at its own size and quality 92.
/// </summary>
internal sealed class R2SocialMediaStore : ISocialMediaStore
{
    internal const string HttpClientName = "r2-social";
    internal const string Prefix = "social/";

    private readonly IAmazonS3 _client;
    private readonly R2Settings _settings;
    private readonly ILogger<R2SocialMediaStore> _logger;

    public R2SocialMediaStore(R2Settings settings, IHttpClientFactory http, ILogger<R2SocialMediaStore> logger)
    {
        _settings = settings;
        _logger = logger;
        _client = new AmazonS3Client(
            new BasicAWSCredentials(settings.AccessKeyId, settings.SecretAccessKey),
            new AmazonS3Config
            {
                ServiceURL = settings.ServiceUrl,
                AuthenticationRegion = "auto",
                HttpClientFactory = new PooledHttpClients(http),
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
    }

    public static string ExtensionFor(string contentType) => contentType switch
    {
        "video/mp4" => "mp4",
        "video/quicktime" => "mov",
        _ => "jpg",
    };

    public static bool IsOurKey(string key) =>
        key.StartsWith(Prefix, StringComparison.Ordinal) && key.Length is > 40 and < 60
        && key[Prefix.Length..].All(ch => char.IsAsciiHexDigitLower(ch) || ch == '.' || char.IsAsciiLetterLower(ch));

    public string UrlFor(string key) => $"{_settings.PublicBaseUrl.TrimEnd('/')}/{key}";

    public async Task<Result<SocialMediaItem>> SaveAsync(Stream content, string contentType, long bytes, CancellationToken ct)
    {
        var video = SocialUploads.IsVideo(contentType);
        Stream body = content;
        MemoryStream? jpeg = null;
        try
        {
            if (!video)
            {
                jpeg = ToJpeg(content);
                if (jpeg is null)
                    return SocialErrors.FileType;
                body = jpeg;
                bytes = jpeg.Length;
                contentType = "image/jpeg";
            }

            var key = $"{Prefix}{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}.{ExtensionFor(contentType)}";
            var put = new PutObjectRequest
            {
                BucketName = _settings.BucketName,
                Key = key,
                InputStream = body,
                ContentType = contentType,
                Headers = { CacheControl = "public, max-age=604800", ContentLength = bytes },
                // R2's requirement, as for the photos (R2ImageStorage).
                DisablePayloadSigning = true,
                DisableDefaultChecksumValidation = true,
                AutoCloseStream = false,
            };
            await _client.PutObjectAsync(put, ct);
            return new SocialMediaItem(key, UrlFor(key), video ? "video" : "image", contentType, bytes);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[r2] a social post's file was not stored.");
            return SocialErrors.UploadFailed;
        }
        finally
        {
            jpeg?.Dispose();
        }
    }

    public async Task<SocialMediaItem?> FindAsync(string key, CancellationToken ct)
    {
        if (!IsOurKey(key))
            return null;
        try
        {
            var head = await _client.GetObjectMetadataAsync(_settings.BucketName, key, ct);
            var type = head.Headers.ContentType ?? string.Empty;
            return new SocialMediaItem(key, UrlFor(key), SocialUploads.IsVideo(type) ? "video" : "image", type, head.ContentLength);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        if (!IsOurKey(key))
            return null;
        try
        {
            var response = await _client.GetObjectAsync(_settings.BucketName, key, ct);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        foreach (var key in keys.Where(IsOurKey))
        {
            try
            {
                await _client.DeleteObjectAsync(_settings.BucketName, key, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[r2] a social post's file was not deleted.");
            }
        }
    }

    /// <summary>The photo as a JPEG at its own size (decoded with SkiaSharp, as the avatars are), or null if it is no image.</summary>
    internal static MemoryStream? ToJpeg(Stream content)
    {
        using var data = SKData.Create(content);
        if (data is null)
            return null;
        using var codec = SKCodec.Create(data);
        if (codec is null)
            return null;
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null)
            return null;
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        if (encoded is null)
            return null;
        var output = new MemoryStream();
        encoded.SaveTo(output);
        output.Position = 0;
        return output;
    }

    /// <summary>The S3 client's HTTP through the factory's resilient client (as R2BackingStorage's, with its own name).</summary>
    private sealed class PooledHttpClients(IHttpClientFactory factory) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => factory.CreateClient(HttpClientName);
        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;
        public override string GetConfigUniqueString(IClientConfig clientConfig) => HttpClientName;
    }
}

/// <summary>Stands in while R2 is not set up: a post cannot carry a file, and the page says why.</summary>
internal sealed class UnavailableSocialMediaStore : ISocialMediaStore
{
    public Task<Result<SocialMediaItem>> SaveAsync(Stream content, string contentType, long bytes, CancellationToken ct) =>
        Task.FromResult<Result<SocialMediaItem>>(SocialErrors.StorageOff);

    public Task<SocialMediaItem?> FindAsync(string key, CancellationToken ct) => Task.FromResult<SocialMediaItem?>(null);
    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream?>(null);
    public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct) => Task.CompletedTask;
}
