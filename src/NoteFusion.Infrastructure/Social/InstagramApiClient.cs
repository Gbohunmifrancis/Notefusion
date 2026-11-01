using System.Net.Http.Headers;
using System.Text.Json;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Social;
using NoteFusion.Shared.Results;
using static NoteFusion.Infrastructure.Social.SocialHttp;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// The Instagram API with Instagram Login (Business Login for Instagram): <c>api.instagram.com</c> for the sign-in's
/// code, <c>graph.instagram.com</c> for everything else. Secrets and tokens go in POST bodies or the Authorization
/// header wherever the API allows; the token exchanges that take them in the address are GETs by Instagram's design.
/// </summary>
internal sealed class InstagramApiClient : IInstagramApi
{
    /// <summary>The Graph API version the publishing calls name.</summary>
    public const string Version = "v26.0";
    private const string Name = "Instagram";
    private const string Graph = "https://graph.instagram.com";

    private readonly HttpClient _http;
    private readonly SocialSettings _settings;
    private readonly IDateTimeProvider _clock;

    public InstagramApiClient(HttpClient http, SocialSettings settings, IDateTimeProvider clock)
    {
        _http = http;
        _settings = settings;
        _clock = clock;
    }

    private static string? ReadError(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e)
            ? Text(e, "error_user_msg") ?? Text(e, "message") ?? "an error"
            : Text(json, "error_message");

    private Task<Result<JsonElement>> Send(HttpRequestMessage request, CancellationToken ct) =>
        SendAsync(_http, request, Name, ReadError, ct);

    private static HttpRequestMessage Get(string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static HttpRequestMessage Post(string url, Dictionary<string, string> form) =>
        new(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };

    public async Task<Result<SocialTokenGrant>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        var shortLived = await Send(Post("https://api.instagram.com/oauth/access_token", new()
        {
            ["client_id"] = _settings.InstagramAppId,
            ["client_secret"] = _settings.InstagramAppSecret,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri,
            ["code"] = code,
        }), ct);
        if (shortLived.IsFailure)
            return shortLived.Error;
        // Documented both flat and inside a "data" array.
        var row = shortLived.Value.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            && data.GetArrayLength() > 0 ? data[0] : shortLived.Value;
        if (Text(row, "access_token") is not { } token)
            return Application.Common.Errors.SocialErrors.Refused(Name, "no token came back.");

        var longLived = await Send(new HttpRequestMessage(HttpMethod.Get,
            $"{Graph}/access_token?grant_type=ig_exchange_token&client_secret={Uri.EscapeDataString(_settings.InstagramAppSecret)}" +
            $"&access_token={Uri.EscapeDataString(token)}"), ct);
        if (longLived.IsFailure)
            return longLived.Error;
        return Grant(longLived.Value, Text(row, "user_id") ?? string.Empty, Text(row, "permissions") ?? string.Empty);
    }

    public async Task<Result<SocialTokenGrant>> RefreshAsync(string accessToken, CancellationToken ct)
    {
        var refreshed = await Send(new HttpRequestMessage(HttpMethod.Get,
            $"{Graph}/refresh_access_token?grant_type=ig_refresh_token&access_token={Uri.EscapeDataString(accessToken)}"), ct);
        return refreshed.IsFailure ? refreshed.Error : Grant(refreshed.Value, string.Empty, string.Empty);
    }

    private Result<SocialTokenGrant> Grant(JsonElement json, string accountId, string scopes)
    {
        if (Text(json, "access_token") is not { } token)
            return Application.Common.Errors.SocialErrors.Refused(Name, "no token came back.");
        var seconds = Number(json, "expires_in") ?? 60L * 24 * 3600;
        return new SocialTokenGrant(token, _clock.UtcNow.AddSeconds(seconds), null, null, accountId, scopes);
    }

    public async Task<Result<SocialProfile>> GetProfileAsync(string accessToken, CancellationToken ct)
    {
        var me = await Send(Get($"{Graph}/{Version}/me?fields=user_id,username", accessToken), ct);
        if (me.IsFailure)
            return me.Error;
        // user_id is the professional account's id, the one the publishing calls take.
        var id = Text(me.Value, "user_id") ?? Text(me.Value, "id");
        return id is null
            ? Application.Common.Errors.SocialErrors.Refused(Name, "the account's id did not come back.")
            : new SocialProfile(id, Text(me.Value, "username") ?? id);
    }

    public async Task<Result<string>> CreateContainerAsync(string accessToken, string accountId, InstagramContainer c,
        CancellationToken ct)
    {
        var form = new Dictionary<string, string> { ["access_token"] = accessToken };
        if (c.Children is { Count: > 0 } children)
        {
            form["media_type"] = "CAROUSEL";
            form["children"] = string.Join(',', children);
        }
        else if (c.VideoUrl is { } video)
        {
            form["media_type"] = c.CarouselItem ? "VIDEO" : "REELS";
            form["video_url"] = video;
        }
        else if (c.ImageUrl is { } image)
        {
            form["image_url"] = image;
        }
        if (c.CarouselItem)
            form["is_carousel_item"] = "true";
        if (!c.CarouselItem && !string.IsNullOrWhiteSpace(c.Caption))
            form["caption"] = c.Caption;

        var made = await Send(Post($"{Graph}/{Version}/{Uri.EscapeDataString(accountId)}/media", form), ct);
        if (made.IsFailure)
            return made.Error;
        return Text(made.Value, "id") is { } id
            ? id
            : Application.Common.Errors.SocialErrors.Refused(Name, "no container came back.");
    }

    public async Task<Result<string>> GetContainerStatusAsync(string accessToken, string containerId, CancellationToken ct)
    {
        var status = await Send(Get($"{Graph}/{Version}/{Uri.EscapeDataString(containerId)}?fields=status_code", accessToken), ct);
        if (status.IsFailure)
            return status.Error;
        return Text(status.Value, "status_code") ?? "IN_PROGRESS";
    }

    public async Task<Result<string>> PublishAsync(string accessToken, string accountId, string containerId, CancellationToken ct)
    {
        var published = await Send(Post($"{Graph}/{Version}/{Uri.EscapeDataString(accountId)}/media_publish", new()
        {
            ["creation_id"] = containerId,
            ["access_token"] = accessToken,
        }), ct);
        if (published.IsFailure)
            return published.Error;
        return Text(published.Value, "id") is { } id
            ? id
            : Application.Common.Errors.SocialErrors.Refused(Name, "no post id came back.");
    }

    public async Task<Result<string?>> GetPermalinkAsync(string accessToken, string mediaId, CancellationToken ct)
    {
        var media = await Send(Get($"{Graph}/{Version}/{Uri.EscapeDataString(mediaId)}?fields=permalink", accessToken), ct);
        return media.IsFailure ? media.Error : Text(media.Value, "permalink");
    }
}
