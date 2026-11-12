using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Social.Drafting;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Infrastructure.Social;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Ai;

/// <summary>
/// <see cref="IClaude"/> over Claude's Messages API (<c>POST /v1/messages</c>), sent through the app's own resilient
/// HttpClient (<see cref="OutboundResilience.Anthropic"/>) as the Social page's writer is. The model and key are
/// <c>Anthropic__Model</c> and <c>Anthropic__ApiKey</c>; adaptive thinking at the ask's effort, the answer held to the
/// ask's JSON schema, the system prompt cached, and a policy refusal re-served by Anthropic's default fallback. A busy
/// Claude (429, 529, 5xx, no answer) is asked once more after its <c>retry-after</c> (at most 20 s).
/// </summary>
internal sealed class ClaudeClient : IClaude
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly ClaudeSettings _settings;
    private readonly ILogger<ClaudeClient> _logger;

    public ClaudeClient(HttpClient http, ClaudeSettings settings, ILogger<ClaudeClient> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public bool Ready => _settings.Ready;

    public async Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct)
    {
        var raw = await AskRawAsync(ask, ct);
        return raw.IsFailure ? raw.Error : Read(raw.Value);
    }

    /// <summary>The whole response body of a 200 (the blog reads its token counts too), with the same retry and refusals.</summary>
    internal Task<Result<string>> AskRawAsync(ClaudeAsk ask, CancellationToken ct) =>
        Ready ? SendBodyAsync(Body(ask, _settings.Model).ToJsonString(), ct) : Task.FromResult<Result<string>>(AiErrors.Off);

    public async Task<Result<ClaudeReply>> ChatAsync(ClaudeChat chat, CancellationToken ct)
    {
        if (!Ready)
            return AiErrors.Off;
        var raw = await SendBodyAsync(ChatBody(chat, _settings.Model).ToJsonString(), ct);
        return raw.IsFailure ? raw.Error : ReadReply(raw.Value);
    }

    private async Task<Result<string>> SendBodyAsync(string body, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (status, text, wait) = await SendAsync(body, ct);
            if (status == HttpStatusCode.OK)
                return text;
            var busy = status is null or HttpStatusCode.TooManyRequests or (HttpStatusCode)529 || (int)status >= 500;
            if (busy && attempt == 1)
            {
                await Task.Delay(wait ?? TimeSpan.FromSeconds(5), ct);
                continue;
            }
            if (busy)
                return AiErrors.Busy;
            _logger.LogWarning("Claude refused a request ({Status}): {Message}", (int)status!, ErrorMessage(text) ?? "no message");
            return AiErrors.Failed("the request was refused.");
        }
    }

    /// <summary>The request: the cached system prompt, the files then the question, and the answer's schema.</summary>
    public static JsonObject Body(ClaudeAsk ask, string model)
    {
        var content = new JsonArray();
        foreach (var file in ask.Files ?? [])
        {
            var source = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = file.MediaType,
                ["data"] = Convert.ToBase64String(file.Data),
            };
            content.Add(new JsonObject
            {
                ["type"] = file.MediaType == "application/pdf" ? "document" : "image",
                ["source"] = source,
            });
        }
        content.Add(new JsonObject { ["type"] = "text", ["text"] = ask.Text });

        return new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = ask.MaxTokens,
            ["system"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = ask.System,
                ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            }),
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }),
            ["output_config"] = new JsonObject
            {
                ["effort"] = ask.Effort,
                ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = ask.Schema.DeepClone() },
            },
            ["fallbacks"] = "default",
        };
    }

    /// <summary>
    /// A conversation turn's request: the cached system prompt and tools (strict, the last one marking the cache), the
    /// chat's messages, the final answer's schema, and no <c>tool_choice</c> (a forced one is refused on Opus 5.5).
    /// </summary>
    public static JsonObject ChatBody(ClaudeChat chat, string model)
    {
        var tools = new JsonArray();
        foreach (var tool in chat.Tools)
        {
            var schema = (JsonObject)tool.InputSchema.DeepClone();
            schema.TryAdd("additionalProperties", false);
            tools.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["strict"] = true,
                ["input_schema"] = schema,
            });
        }
        if (tools.Count > 0)
            tools[^1]!["cache_control"] = new JsonObject { ["type"] = "ephemeral" };

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = chat.MaxTokens,
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            ["system"] = new JsonArray(new JsonObject
            {
                ["type"] = "text",
                ["text"] = chat.System,
                ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            }),
        };
        if (tools.Count > 0)
            body["tools"] = tools;
        body["messages"] = chat.Messages.DeepClone();
        body["output_config"] = new JsonObject
        {
            ["effort"] = chat.Effort,
            ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = chat.AnswerSchema.DeepClone() },
        };
        body["fallbacks"] = "default";
        return body;
    }

    /// <summary>
    /// A turn's reply: a refusal is <see cref="AiErrors.Declined"/> (Notes counts those) and a cut-off answer a failure; the
    /// whole content array is kept.
    /// </summary>
    public static Result<ClaudeReply> ReadReply(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var stop = root.TryGetProperty("stop_reason", out var s) ? s.GetString() : null;
            if (stop == "refusal")
                return AiErrors.Declined;
            if (stop == "max_tokens")
                return AiErrors.Failed("the answer ran too long.");
            if (stop is null)
                return AiErrors.Failed("the answer couldn't be read.");
            var content = JsonNode.Parse(root.GetProperty("content").GetRawText())!.AsArray();
            var usage = root.TryGetProperty("usage", out var u) ? u : default;
            int Count(string name) =>
                usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0;
            return new ClaudeReply(stop, content,
                new ClaudeUsage(Count("input_tokens"), Count("output_tokens"), Count("cache_read_input_tokens"), Count("cache_creation_input_tokens")));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return AiErrors.Failed("the answer couldn't be read.");
        }
    }

    /// <summary>The answer: its stop reason checked, then its last text block (thinking blocks come first).</summary>
    public static Result<string> Read(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var stop = root.TryGetProperty("stop_reason", out var s) ? s.GetString() : null;
            if (stop == "refusal")
                return AiErrors.Failed("it was declined.");
            if (stop == "max_tokens")
                return AiErrors.Failed("the answer ran too long.");
            string? answer = null;
            foreach (var block in root.GetProperty("content").EnumerateArray())
                if (block.GetProperty("type").GetString() == "text")
                    answer = block.GetProperty("text").GetString();
            return string.IsNullOrWhiteSpace(answer) ? AiErrors.Failed("no answer came back.") : answer;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return AiErrors.Failed("the answer couldn't be read.");
        }
    }

    private async Task<(HttpStatusCode? Status, string Text, TimeSpan? Wait)> SendAsync(string body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ClaudeSocialWriter.Endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", _settings.ApiKey);
        request.Headers.Add("anthropic-version", ClaudeSocialWriter.ApiVersion);
        request.Headers.Add("anthropic-beta", ClaudeSocialWriter.FallbackBeta);
        try
        {
            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            return (response.StatusCode, text, RetryAfter(response.Headers.RetryAfter));
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
        {
            _logger.LogWarning("Claude did not answer: {Kind}", ex.GetType().Name);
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

    private static string? ErrorMessage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
