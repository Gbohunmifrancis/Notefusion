using System.Net;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Assistant;

/// <summary>
/// The photos and PDFs sent to Notes, in the backings' R2 bucket (<see cref="R2BackingStorage"/>: the same deploy settings
/// reach it) under <c>assistant/{userId:N}/{random}.{jpg|png|webp|pdf}</c>. That bucket is served publicly from its custom
/// domain, so a name is 128 random bits that never leave the server, and every object is <c>private, no-store</c>: only the
/// API reads them, to hand a page to Claude. Every call goes through <see cref="Http.OutboundResilience.FileStore"/> on a
/// client of its own, the SDK's own retries off.
/// </summary>
internal sealed class R2AssistantUploads : IAssistantUploads
{
    internal const string HttpClientName = "r2-assistant";
    internal const string Prefix = "assistant";

    /// <summary>A closed account's or a week's pages are deleted this many at a time.</summary>
    private const int DeletesAtOnce = 8;

    private readonly IAmazonS3 _client;
    private readonly R2Settings _settings;
    private readonly ILogger<R2AssistantUploads> _logger;

    public R2AssistantUploads(R2Settings settings, IHttpClientFactory http, ILogger<R2AssistantUploads> logger)
    {
        _settings = settings;
        _logger = logger;
        _client = new AmazonS3Client(
            new BasicAWSCredentials(settings.AccessKeyId, settings.SecretAccessKey),
            new AmazonS3Config
            {
                ServiceURL = settings.ServiceUrl,
                // R2 has one region, "auto" (see R2ImageStorage).
                AuthenticationRegion = "auto",
                HttpClientFactory = new PooledHttpClients(http),
                MaxErrorRetry = 0,
                // Cloudflare's documented settings for R2: checksums only where the S3 API requires one.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
    }

    /// <summary>The file name's extension for a page's media type; null for anything that is not a page.</summary>
    internal static string? ExtensionFor(string mediaType) => mediaType switch
    {
        "image/jpeg" => "jpg",
        "image/png" => "png",
        "image/webp" => "webp",
        "application/pdf" => "pdf",
        _ => null,
    };

    public async Task<Result<string>> SaveAsync(Guid userId, byte[] data, string mediaType, CancellationToken ct)
    {
        var type = mediaType.Trim().ToLowerInvariant();
        if (ExtensionFor(type) is not { } extension)
            return AssistantErrors.PageType;
        var key = $"{UserPrefix(userId)}{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}.{extension}";
        try
        {
            using var body = new MemoryStream(data, writable: false);
            await _client.PutObjectAsync(
                new PutObjectRequest
                {
                    BucketName = _settings.BucketName,
                    Key = key,
                    InputStream = body,
                    ContentType = type,
                    // Never cached at the bucket's public edge: only the API reads these.
                    Headers = { CacheControl = "private, no-store" },
                    // R2's requirement, as for the photos (R2ImageStorage).
                    DisablePayloadSigning = true,
                    DisableDefaultChecksumValidation = true,
                },
                ct);
            return key;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[r2] a Notes page for {UserId} was not stored.", userId);
            return ProviderErrors.Unavailable;
        }
    }

    public async Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct)
    {
        try
        {
            using var response = await _client.GetObjectAsync(_settings.BucketName, key, ct);
            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, ct);
            return buffer.ToArray();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return AssistantErrors.NotFound;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[r2] a Notes page could not be read.");
            return ProviderErrors.Unavailable;
        }
    }

    public async Task<IReadOnlyCollection<string>> DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var kept = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(keys, new ParallelOptions { MaxDegreeOfParallelism = DeletesAtOnce, CancellationToken = ct },
            async (key, token) =>
            {
                try
                {
                    // R2 answers 204 whether or not the object was there.
                    await _client.DeleteObjectAsync(_settings.BucketName, key, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // Handed back, so the caller keeps the key to try again; the account's own sweep also finds it.
                    _logger.LogWarning(ex, "[r2] a Notes page was not deleted.");
                    kept.Add(key);
                }
            });
        return kept.ToList();
    }

    public async Task DeleteAllForUserAsync(Guid userId, CancellationToken ct)
    {
        var keys = new List<string>();
        try
        {
            var request = new ListObjectsV2Request { BucketName = _settings.BucketName, Prefix = UserPrefix(userId) };
            do
            {
                var page = await _client.ListObjectsV2Async(request, ct);
                keys.AddRange(page.S3Objects?.Select(o => o.Key) ?? []);
                request.ContinuationToken = page.IsTruncated == true ? page.NextContinuationToken : null;
            }
            while (request.ContinuationToken is not null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[r2] the Notes pages of closed account {UserId} could not be listed; they were not deleted.", userId);
            return;
        }

        await DeleteAsync(keys, ct);
    }

    /// <summary>One folder per account, so a closed account's pages are found without the turns that named them.</summary>
    internal static string UserPrefix(Guid userId) => $"{Prefix}/{userId:N}/";

    /// <summary>
    /// Hands the S3 client the named client from <see cref="IHttpClientFactory"/>, a fresh one per call (the factory pools the
    /// handlers), so every request goes through the client's resilience pipeline.
    /// </summary>
    private sealed class PooledHttpClients(IHttpClientFactory factory) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => factory.CreateClient(HttpClientName);

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;

        public override string GetConfigUniqueString(IClientConfig clientConfig) => HttpClientName;
    }
}
