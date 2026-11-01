using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social.Drafting;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// Drafts a post with Claude's Messages API (<c>POST /v1/messages</c>), sent over the app's own resilient HttpClient
/// (every outside call goes through <see cref="OutboundResilience"/>) rather than the SDK's. The system prompt is the
/// writer's rules and the brand brief (<see cref="SocialWriterPrompt"/>), cached; the answer is held to a JSON schema
/// (structured outputs), so it parses as <see cref="SocialDraftDto"/>. Adaptive thinking (Opus 5.5's own) at the
/// configured effort; a policy refusal is re-served by Anthropic's default fallback (<c>fallbacks: "default"</c>).
/// A busy Claude (429, 529, 5xx, no answer) is asked once more after its <c>retry-after</c> (at most 20 s), then the
/// admin is told to try again.
/// </summary>
internal sealed class ClaudeSocialWriter : ISocialWriter
{
    public const string Endpoint = "https://api.anthropic.com/v1/messages";
    public const string ApiVersion = "2026-10-21";
    public const string FallbackBeta = "server-side-fallback-2026-07-01";
    public const int MaxTokens = 16000;
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly ClaudeSettings _settings;
    private readonly ILogger<ClaudeSocialWriter> _logger;

    public ClaudeSocialWriter(HttpClient http, ClaudeSettings settings, ILogger<ClaudeSocialWriter> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public async Task<Result<SocialDraftDto>> DraftAsync(SocialDraftRequest request, CancellationToken ct)
    {
        var body = Body(request).ToJsonString();
        for (var attempt = 1; ; attempt++)
        {
            var (status, text, wait) = await SendAsync(body, ct);
            if (status == HttpStatusCode.OK)
                return Read(text);
            var busy = status is null or HttpStatusCode.TooManyRequests or (HttpStatusCode)529 || (int)status >= 500;
            if (busy && attempt == 1)
            {
                await Task.Delay(wait ?? TimeSpan.FromSeconds(5), ct);
                continue;
            }
            if (busy)
                return SocialErrors.WriterBusy;
            var message = ErrorMessage(text) ?? $"HTTP {(int)status!}";
            _logger.LogWarning("Claude refused a social draft ({Status}): {Message}", (int)status!, message);
            return SocialErrors.WriterFailed(message);
        }
    }

    /// <summary>The request: the cached system prompt, the idea, and the draft's schema.</summary>
    public JsonObject Body(SocialDraftRequest request) => new()
    {
        ["model"] = _settings.Model,
        ["max_tokens"] = MaxTokens,
        ["system"] = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = SocialWriterPrompt.System,
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
        }),
        ["messages"] = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["content"] =
                $"Format: {request.Format}\nPlatforms: {string.Join(", ", request.Platforms)}\n\n" +
                $"The team's idea for this post:\n<idea>\n{request.Idea}\n</idea>",
        }),
        ["output_config"] = new JsonObject
        {
            ["effort"] = _settings.Effort,
            ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = Schema() },
        },
        ["fallbacks"] = "default",
    };

    /// <summary>The draft's JSON schema: every field required, no others.</summary>
    public static JsonObject Schema()
    {
        static JsonObject Text() => new() { ["type"] = "string" };
        static JsonObject Texts() => new() { ["type"] = "array", ["items"] = Text() };
        static JsonObject Obj(params string[] fields)
        {
            var props = new JsonObject();
            foreach (var f in fields)
                props[f] = Text();
            return new JsonObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = new JsonArray(fields.Select(f => (JsonNode)f).ToArray()),
                ["additionalProperties"] = false,
            };
        }

        var fields = new[] { "hooks", "caption", "hashtags", "onScreenText", "script", "shotList", "slides", "altText", "notes" };
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["hooks"] = Texts(),
                ["caption"] = Text(),
                ["hashtags"] = Texts(),
                ["onScreenText"] = Texts(),
                ["script"] = new JsonObject { ["type"] = "array", ["items"] = Obj("at", "line", "shot") },
                ["shotList"] = Texts(),
                ["slides"] = new JsonObject { ["type"] = "array", ["items"] = Obj("title", "body") },
                ["altText"] = Text(),
                ["notes"] = Text(),
            },
            ["required"] = new JsonArray(fields.Select(f => (JsonNode)f).ToArray()),
            ["additionalProperties"] = false,
        };
    }

    private async Task<(HttpStatusCode? Status, string Text, TimeSpan? Wait)> SendAsync(string body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", _settings.ApiKey);
        request.Headers.Add("anthropic-version", ApiVersion);
        request.Headers.Add("anthropic-beta", FallbackBeta);
        try
        {
            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            return (response.StatusCode, text, RetryAfter(response.Headers.RetryAfter));
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
        {
            _logger.LogWarning("Claude did not answer a social draft: {Kind}", ex.GetType().Name);
            return (null, string.Empty, null);
        }
    }

    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? header)
    {
        var wait = header?.Delta ?? (header?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
        if (wait is not { } w || w <= TimeSpan.Zero)
            return null;
        return w > LongestWait ? LongestWait : w;
    }

    /// <summary>The answer: its stop reason checked, then the text block read as the draft.</summary>
    public static Result<SocialDraftDto> Read(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var stop = root.TryGetProperty("stop_reason", out var s) ? s.GetString() : null;
            if (stop == "refusal")
                return SocialErrors.WriterFailed("it declined this idea. Reword it and try again.");
            if (stop == "max_tokens")
                return SocialErrors.WriterFailed("the answer ran too long. Try a narrower idea.");
            foreach (var block in root.GetProperty("content").EnumerateArray())
            {
                if (block.GetProperty("type").GetString() != "text")
                    continue;
                var draft = JsonSerializer.Deserialize<SocialDraftDto>(block.GetProperty("text").GetString() ?? "{}", Json);
                if (draft is not null)
                    return Normalise(draft);
            }
            return SocialErrors.WriterFailed("no draft came back.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return SocialErrors.WriterFailed("the answer couldn't be read.");
        }
    }

    /// <summary>Never a null list, whatever the model left out.</summary>
    private static SocialDraftDto Normalise(SocialDraftDto d) => d with
    {
        Hooks = d.Hooks ?? [],
        Caption = d.Caption ?? string.Empty,
        Hashtags = d.Hashtags ?? [],
        OnScreenText = d.OnScreenText ?? [],
        Script = d.Script ?? [],
        ShotList = d.ShotList ?? [],
        Slides = d.Slides ?? [],
        AltText = d.AltText ?? string.Empty,
        Notes = d.Notes ?? string.Empty,
    };

    private static string? ErrorMessage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m)
                ? m.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
