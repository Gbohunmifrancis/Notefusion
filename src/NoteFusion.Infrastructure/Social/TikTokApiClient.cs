using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Social;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;
using static NoteFusion.Infrastructure.Social.SocialHttp;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// TikTok's Login Kit (tokens) and Content Posting API on <c>open.tiktokapis.com</c>: a video goes to the account's
/// inbox as a draft (<c>/v2/post/publish/inbox/video/init/</c>) or, with direct posting on, is posted
/// (<c>/v2/post/publish/video/init/</c>); either way the file is sent from our store in TikTok's chunks (5–64 MB,
/// the last up to 128 MB; a file under 5 MB in one piece).
/// </summary>
internal sealed class TikTokApiClient : ITikTokApi
{
    private const string Name = "TikTok";
    private const string Api = "https://open.tiktokapis.com";
    public const long ChunkBytes = 10L * 1024 * 1024;
    public const long MinChunkBytes = 5L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly SocialSettings _settings;
    private readonly IDateTimeProvider _clock;

    public TikTokApiClient(HttpClient http, SocialSettings settings, IDateTimeProvider clock)
    {
        _http = http;
        _settings = settings;
        _clock = clock;
    }

    /// <summary>TikTok's v2 answers carry <c>error.code</c>, "ok" on success; the OAuth endpoints a flat <c>error</c>.</summary>
    private static string? ReadError(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("error", out var e))
            return null;
        if (e.ValueKind == JsonValueKind.String)
            return Text(json, "error_description") ?? e.GetString();
        var code = Text(e, "code");
        return code is null or "ok" ? null : $"{code}: {Text(e, "message")}";
    }

    private Task<Result<JsonElement>> Send(HttpRequestMessage request, CancellationToken ct) =>
        SendAsync(_http, request, Name, ReadError, ct);

    private static HttpRequestMessage Json(string path, string token, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Api + path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    /// <summary>A file's chunks as TikTok counts them: (size, count), the remainder riding on the last.</summary>
    public static (long ChunkSize, int Count) Chunks(long bytes) =>
        bytes < MinChunkBytes ? (bytes, 1) : (Math.Min(ChunkBytes, bytes), (int)Math.Max(1, bytes / Math.Min(ChunkBytes, bytes)));

    public Task<Result<SocialTokenGrant>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) =>
        TokenAsync(new()
        {
            ["client_key"] = _settings.TikTokClientKey,
            ["client_secret"] = _settings.TikTokClientSecret,
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri,
        }, ct);

    public Task<Result<SocialTokenGrant>> RefreshAsync(string refreshToken, CancellationToken ct) =>
        TokenAsync(new()
        {
            ["client_key"] = _settings.TikTokClientKey,
            ["client_secret"] = _settings.TikTokClientSecret,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        }, ct);

    private async Task<Result<SocialTokenGrant>> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        var token = await Send(new HttpRequestMessage(HttpMethod.Post, $"{Api}/v2/oauth/token/")
        {
            Content = new FormUrlEncodedContent(form),
        }, ct);
        if (token.IsFailure)
            return token.Error;
        var j = token.Value;
        if (Text(j, "access_token") is not { } access)
            return SocialErrors.Refused(Name, "no token came back.");
        var now = _clock.UtcNow;
        return new SocialTokenGrant(access, now.AddSeconds(Number(j, "expires_in") ?? 86_400),
            Text(j, "refresh_token"), Number(j, "refresh_expires_in") is { } r ? now.AddSeconds(r) : null,
            Text(j, "open_id") ?? string.Empty, Text(j, "scope") ?? string.Empty);
    }

    public async Task<Result<SocialProfile>> GetProfileAsync(string accessToken, string openId, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{Api}/v2/user/info/?fields=open_id,display_name");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var info = await Send(request, ct);
        if (info.IsFailure)
            return info.Error;
        var user = info.Value.TryGetProperty("data", out var d) && d.TryGetProperty("user", out var u) ? u : default;
        var id = Text(user, "open_id") ?? openId;
        return string.IsNullOrEmpty(id)
            ? SocialErrors.Refused(Name, "the account's id did not come back.")
            : new SocialProfile(id, Text(user, "display_name") ?? "TikTok account");
    }

    public async Task<Result<IReadOnlyList<string>>> GetPrivacyOptionsAsync(string accessToken, CancellationToken ct)
    {
        var info = await Send(Json("/v2/post/publish/creator_info/query/", accessToken, new { }), ct);
        if (info.IsFailure)
            return info.Error;
        var options = new List<string>();
        if (info.Value.TryGetProperty("data", out var d) && d.TryGetProperty("privacy_level_options", out var o)
            && o.ValueKind == JsonValueKind.Array)
            options.AddRange(o.EnumerateArray().Select(x => x.GetString()).OfType<string>());
        return options;
    }

    public async Task<Result<TikTokUpload>> InitAsync(string accessToken, TikTokInit init, CancellationToken ct)
    {
        var (chunk, count) = Chunks(init.VideoBytes);
        var source = new { source = "FILE_UPLOAD", video_size = init.VideoBytes, chunk_size = chunk, total_chunk_count = count };
        object body = init.DirectPost
            ? new { post_info = new { title = init.Title ?? string.Empty, privacy_level = init.Privacy ?? "SELF_ONLY" }, source_info = source }
            : new { source_info = source };
        var path = init.DirectPost ? "/v2/post/publish/video/init/" : "/v2/post/publish/inbox/video/init/";
        var started = await Send(Json(path, accessToken, body), ct);
        if (started.IsFailure)
            return started.Error;
        var data = started.Value.TryGetProperty("data", out var d) ? d : default;
        return Text(data, "publish_id") is { } id && Text(data, "upload_url") is { } url
            ? new TikTokUpload(id, url)
            : SocialErrors.Refused(Name, "no upload address came back.");
    }

    public async Task<Result> UploadAsync(string uploadUrl, Stream video, long bytes, string contentType, CancellationToken ct)
    {
        var (chunk, count) = Chunks(bytes);
        var buffer = new byte[Math.Min(bytes, chunk * 2)];
        long first = 0;
        for (var i = 0; i < count; i++)
        {
            var size = i == count - 1 ? bytes - first : chunk;
            if (size > buffer.Length)
                buffer = new byte[size];
            await video.ReadExactlyAsync(buffer.AsMemory(0, (int)size), ct);
            using var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl)
            {
                Content = new ByteArrayContent(buffer, 0, (int)size),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            request.Content.Headers.ContentRange = new ContentRangeHeaderValue(first, first + size - 1, bytes);
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
            {
                return SocialErrors.Unavailable(Name);
            }
            using (response)
            {
                if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.PartialContent or HttpStatusCode.OK))
                    return SocialErrors.Refused(Name, $"the upload was refused (HTTP {(int)response.StatusCode}).");
            }
            first += size;
        }
        return Result.Success();
    }

    public async Task<Result<TikTokStatus>> GetStatusAsync(string accessToken, string publishId, CancellationToken ct)
    {
        var status = await Send(Json("/v2/post/publish/status/fetch/", accessToken, new { publish_id = publishId }), ct);
        if (status.IsFailure)
            return status.Error;
        var data = status.Value.TryGetProperty("data", out var d) ? d : default;
        string? postId = null;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("publicaly_available_post_id", out var ids)
            && ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() > 0)
            postId = ids[0].GetRawText().Trim('"');
        return new TikTokStatus(Text(data, "status") ?? "PROCESSING_UPLOAD", Text(data, "fail_reason"), postId);
    }

    public async Task RevokeAsync(string accessToken, CancellationToken ct)
    {
        // Best effort: the row is forgotten either way.
        await Send(new HttpRequestMessage(HttpMethod.Post, $"{Api}/v2/oauth/revoke/")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_key"] = _settings.TikTokClientKey,
                ["client_secret"] = _settings.TikTokClientSecret,
                ["token"] = accessToken,
            }),
        }, ct);
    }
}
