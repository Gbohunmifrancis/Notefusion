using System.Net;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Support;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Media;

/// <summary>
/// Pictures sent in the support chat, in the profile photos' R2 bucket (<see cref="R2ImageStorage"/>'s, as the backings and
/// Notes' pages are: the same deploy settings reach it) under <c>support/{folder}/{random}.jpg</c>, the folder being the
/// thread's owner (<see cref="SupportPictureRules.FolderOf"/>). That bucket is served publicly from its custom domain, so a
/// name is 128 random bits that never leave the server, and every object is <c>private, no-store</c>: only the API reads
/// them, to hand a picture to its thread's customer and the admins. Every call goes through
/// <see cref="Http.OutboundResilience.FileStore"/> on a client of its own, the SDK's own retries off.
/// </summary>
internal sealed class R2SupportPictureStore : ISupportPictureStore
{
    internal const string HttpClientName = "r2-support";
    internal const string Prefix = "support";

    /// <summary>A closed account's pictures are deleted this many at a time.</summary>
    private const int DeletesAtOnce = 8;

    private readonly IAmazonS3 _client;
    private readonly R2Settings _settings;
    private readonly ILogger<R2SupportPictureStore> _logger;

    public R2SupportPictureStore(R2Settings settings, IHttpClientFactory http, ILogger<R2SupportPictureStore> logger)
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

    public async Task<Result<string>> SaveAsync(string folder, byte[] jpeg, CancellationToken ct)
    {
        var key = $"{FolderPrefix(folder)}{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}.jpg";
        try
        {
            using var body = new MemoryStream(jpeg, writable: false);
            await _client.PutObjectAsync(
                new PutObjectRequest
                {
                    BucketName = _settings.BucketName,
                    Key = key,
                    InputStream = body,
                    ContentType = "image/jpeg",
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
            _logger.LogWarning(ex, "[r2] a support picture was not stored.");
            return SupportErrors.PictureUnavailable;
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
            return SupportErrors.PictureNotFound;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[r2] a support picture could not be read.");
            return ProviderErrors.Unavailable;
        }
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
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
                    // The folder's own sweep still finds it when the account closes.
                    _logger.LogWarning(ex, "[r2] a support picture was not deleted.");
                }
            });
    }

    public async Task DeleteFolderAsync(string folder, CancellationToken ct)
    {
        var keys = new List<string>();
        try
        {
            var request = new ListObjectsV2Request { BucketName = _settings.BucketName, Prefix = FolderPrefix(folder) };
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
            _logger.LogError(ex, "[r2] the support pictures in {Folder} could not be listed; they were not deleted.", folder);
            return;
        }

        await DeleteAsync(keys, ct);
    }

    internal static string FolderPrefix(string folder) => $"{Prefix}/{folder}/";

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

/// <summary>
/// Default <see cref="ISupportPictureStore"/> when R2 is not configured (a local run), as <see cref="LoggingBackingStorage"/>
/// is for backings: nothing is kept, so a picture is refused as the store being unavailable.
/// </summary>
internal sealed class LoggingSupportPictureStore(ILogger<LoggingSupportPictureStore> logger) : ISupportPictureStore
{
    public Task<Result<string>> SaveAsync(string folder, byte[] jpeg, CancellationToken ct)
    {
        logger.LogInformation("[support] no R2 bucket configured: a {Bytes}-byte picture was not kept.", jpeg.Length);
        return Task.FromResult<Result<string>>(SupportErrors.PictureUnavailable);
    }

    public Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct)
        => Task.FromResult<Result<byte[]>>(SupportErrors.PictureNotFound);

    public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct) => Task.CompletedTask;

    public Task DeleteFolderAsync(string folder, CancellationToken ct) => Task.CompletedTask;
}
