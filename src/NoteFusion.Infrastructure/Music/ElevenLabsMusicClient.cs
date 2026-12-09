using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Music;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Music;

/// <summary>ElevenLabs' key (<c>ElevenLabs__ApiKey</c>, a secret), address and the music model (<c>Music__Model</c>).</summary>
public sealed class ElevenLabsSettings
{
    public const string DefaultBaseUrl = "https://api.elevenlabs.io";
    public const string DefaultModel = "music_v2_5";

    public string ApiKey { get; init; } = string.Empty;
    public string BaseUrl { get; init; } = DefaultBaseUrl;
    public string Model { get; init; } = DefaultModel;

    public bool Ready => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Read by hand: the deploy writes every variable, so an unset one is "".</summary>
    public static ElevenLabsSettings Resolve(IConfiguration configuration)
    {
        var e = configuration.GetSection("ElevenLabs");
        var baseUrl = e["BaseUrl"]?.Trim();
        var model = configuration["Music:Model"]?.Trim();
        return new ElevenLabsSettings
        {
            ApiKey = e["ApiKey"]?.Trim() ?? string.Empty,
            BaseUrl = string.IsNullOrEmpty(baseUrl) ? DefaultBaseUrl : baseUrl,
            Model = string.IsNullOrEmpty(model) ? DefaultModel : model,
        };
    }
}

/// <summary>
/// <see cref="IMusicGenerator"/> over ElevenLabs' <c>POST /v1/music/detailed</c> (a composition plan in, a multipart answer of
/// the plan used, the sung words' times and the MP3), through <see cref="OutboundResilience.ElevenLabs"/>: one attempt, never
/// repeated. Logs status codes and ids only, never a prompt, lyric or key.
/// </summary>
internal sealed class ElevenLabsMusicClient : IMusicGenerator
{
    public const string OutputFormat = "mp3_44100_192";

    private readonly HttpClient _http;
    private readonly ElevenLabsSettings _settings;
    private readonly ILogger<ElevenLabsMusicClient> _logger;

    public ElevenLabsMusicClient(HttpClient http, ElevenLabsSettings settings, ILogger<ElevenLabsMusicClient> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public bool Ready => _settings.Ready;

    public async Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct)
    {
        if (!Ready)
            return MusicErrors.Off;

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{_settings.BaseUrl.TrimEnd('/')}/v1/music/detailed?output_format={OutputFormat}")
        {
            Content = new StringContent(Body(plan, _settings.Model).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("xi-api-key", _settings.ApiKey);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (response.StatusCode != HttpStatusCode.OK)
                return Refusal(response.StatusCode, bytes);

            var songId = response.Headers.TryGetValues("song-id", out var ids) ? ids.FirstOrDefault() : null;
            var composed = Read(response.Content.Headers.ContentType, bytes, songId);
            if (composed is null)
            {
                _logger.LogWarning("ElevenLabs answered 200 with no audio");
                return MusicErrors.Failed;
            }
            _logger.LogInformation("ElevenLabs made song {SongId}: {Bytes} bytes, {Words} words", songId, composed.Mp3.Length, composed.Words.Count);
            return composed;
        }
        catch (Exception e) when (OutboundFailure.IsBreakerOpen(e))
        {
            _logger.LogWarning("ElevenLabs breaker is open");
            return MusicErrors.Busy;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or FormatException || OutboundFailure.IsUnanswered(e, ct))
        {
            _logger.LogWarning("ElevenLabs did not answer: {Kind}", e.GetType().Name);
            return MusicErrors.Failed;
        }
    }

    private Error Refusal(HttpStatusCode status, byte[] body)
    {
        _logger.LogWarning("ElevenLabs did not compose ({Status})", (int)status);
        switch (status)
        {
            case HttpStatusCode.TooManyRequests:
                return MusicErrors.Busy;
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                _logger.LogError("ElevenLabs refused our credentials ({Status}): check ElevenLabs__ApiKey", (int)status);
                return MusicErrors.Failed;
            case HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity:
                if (Suggestion(body) is { } found)
                    return MusicErrors.Refused(found);
                return MusicErrors.Failed;
            default:
                return MusicErrors.Failed;
        }
    }

    /// <summary>The suggested rewrite (raw JSON) of a <c>bad_prompt</c> or <c>bad_composition_plan</c> refusal, else null.</summary>
    internal static string? Suggestion(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("detail", out var detail) || detail.ValueKind != JsonValueKind.Object)
                return null;
            var kind = Str(detail, "status") ?? Str(detail, "code");
            if (kind is not ("bad_prompt" or "bad_composition_plan"))
                return null;
            if (detail.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                var name = kind == "bad_prompt" ? "prompt_suggestion" : "composition_plan_suggestion";
                if (data.TryGetProperty(name, out var s) && s.ValueKind != JsonValueKind.Null)
                    return s.ValueKind == JsonValueKind.String ? s.GetString() : s.GetRawText();
            }
            return "";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The request body: <c>model_id</c>, the plan's <c>chunks</c> and, for a sung song, <c>with_timestamps</c>. <c>force_instrumental</c> is never sent (ElevenLabs allows it
    /// with a prompt only, not a composition plan): an instrumental plan says so in its styles instead, with no lyric text.
    /// </summary>
    internal static JsonObject Body(MusicPlan plan, string model)
    {
        var chunks = new JsonArray();
        foreach (var c in plan.Chunks)
        {
            var positive = c.Positive;
            var negative = c.Negative;
            var text = c.Text;
            if (plan.Instrumental)
            {
                positive = With(positive, "instrumental");
                negative = With(negative, "vocals", "singing", "lyrics");
                text = "";
            }
            chunks.Add(new JsonObject
            {
                ["text"] = text,
                ["duration_ms"] = c.DurationMs,
                ["positive_styles"] = new JsonArray(positive.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
                ["negative_styles"] = new JsonArray(negative.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            });
        }
        var body = new JsonObject
        {
            ["model_id"] = model,
            ["composition_plan"] = new JsonObject { ["chunks"] = chunks },
        };
        // The sung words' times (the answer's words_timestamps) come back only when asked; ElevenLabs' default is off. They
        // are the words the worker lays under the notes (known_words): without them it heard the words with Whisper.
        if (!plan.Instrumental)
            body["with_timestamps"] = true;
        return body;
    }

    private static List<string> With(IReadOnlyList<string> styles, params string[] add)
    {
        var all = styles.ToList();
        foreach (var a in add)
            if (!all.Any(x => x.Equals(a, StringComparison.OrdinalIgnoreCase)))
                all.Add(a);
        return all;
    }

    /// <summary>The answer: multipart/mixed (a JSON part and an audio part), or bare audio. Null when there is no audio.</summary>
    internal static ComposedMusic? Read(MediaTypeHeaderValue? contentType, byte[] body, string? songId)
    {
        if (contentType is null || !contentType.MediaType!.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
            return body.Length == 0 ? null : new ComposedMusic(body, [], songId, null);

        var boundary = contentType.Parameters.FirstOrDefault(p => p.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase))?.Value?.Trim().Trim('"');
        if (string.IsNullOrEmpty(boundary))
            return null;

        byte[]? audio = null;
        string? planJson = null;
        var words = new List<SungWord>();
        foreach (var part in MultipartMixed.Parse(body, boundary))
        {
            var type = part.Headers.GetValueOrDefault("content-type") ?? "";
            if (type.Contains("json", StringComparison.OrdinalIgnoreCase))
            {
                using var doc = JsonDocument.Parse(part.Content);
                var root = doc.RootElement;
                if (root.TryGetProperty("composition_plan", out var plan) && plan.ValueKind == JsonValueKind.Object)
                    planJson = plan.GetRawText();
                if (root.TryGetProperty("words_timestamps", out var ws) && ws.ValueKind == JsonValueKind.Array)
                {
                    foreach (var w in ws.EnumerateArray())
                    {
                        var word = Str(w, "word");
                        if (word is null || !w.TryGetProperty("start_ms", out var s) || !w.TryGetProperty("end_ms", out var e)
                            || !s.TryGetDouble(out var sd) || !e.TryGetDouble(out var ed))
                            continue;
                        words.Add(new SungWord(word, (int)Math.Round(sd), (int)Math.Round(ed)));
                    }
                }
            }
            else if (type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) || (audio is null && type.Contains("octet-stream", StringComparison.OrdinalIgnoreCase)))
            {
                audio = part.Content;
            }
        }
        return audio is { Length: > 0 } ? new ComposedMusic(audio, words, songId, planJson) : null;
    }
}

/// <summary>A small multipart/mixed reader that works on bytes (audio is binary), tolerates CRLF or bare LF, and ignores preamble and epilogue.</summary>
internal static class MultipartMixed
{
    internal sealed record Part(IReadOnlyDictionary<string, string> Headers, byte[] Content);

    public static List<Part> Parse(byte[] body, string boundary)
    {
        var parts = new List<Part>();
        var delimiter = Encoding.ASCII.GetBytes("--" + boundary);
        var at = IndexOf(body, delimiter, 0);
        while (at >= 0)
        {
            var pos = at + delimiter.Length;
            if (pos + 1 < body.Length && body[pos] == '-' && body[pos + 1] == '-')
                break; // the closing delimiter
            pos = EndOfLine(body, pos);
            if (pos < 0)
                break;

            // Headers run to the first blank line.
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (pos < body.Length)
            {
                var eol = Array.IndexOf(body, (byte)'\n', pos);
                if (eol < 0)
                    return parts;
                var end = eol > pos && body[eol - 1] == '\r' ? eol - 1 : eol;
                var line = Encoding.ASCII.GetString(body, pos, end - pos);
                pos = eol + 1;
                if (line.Length == 0)
                    break;
                var colon = line.IndexOf(':');
                if (colon > 0)
                    headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }

            // The content ends at the next delimiter, less the line break that belongs to it.
            var next = IndexOf(body, delimiter, pos);
            var contentEnd = next < 0 ? body.Length : next;
            if (next >= 0)
            {
                if (contentEnd - 2 >= pos && body[contentEnd - 2] == '\r' && body[contentEnd - 1] == '\n')
                    contentEnd -= 2;
                else if (contentEnd - 1 >= pos && body[contentEnd - 1] == '\n')
                    contentEnd -= 1;
            }
            parts.Add(new Part(headers, body[pos..contentEnd]));
            at = next;
        }
        return parts;
    }

    private static int EndOfLine(byte[] b, int from)
    {
        var eol = Array.IndexOf(b, (byte)'\n', from);
        return eol < 0 ? -1 : eol + 1;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int from)
        => from > haystack.Length ? -1 : haystack.AsSpan(from).IndexOf(needle) is var i and >= 0 ? from + i : -1;
}

public static class MusicDependencyInjection
{
    /// <summary>ElevenLabs' music on <see cref="OutboundResilience.ElevenLabs"/>, with the music settings; never ready without <c>ElevenLabs__ApiKey</c>.</summary>
    public static IServiceCollection AddMusicGenerator(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ElevenLabsSettings.Resolve(configuration));
        services.AddSingleton(MusicSettingsResolver.Resolve(configuration));
        services.AddHttpClient<IMusicGenerator, ElevenLabsMusicClient>().AddOutboundResilience(OutboundResilience.ElevenLabs);
        // The worker that carries each song and groove through its paid steps (MusicWork); idle while music is off. A stop
        // waits for a compose on the wire (the Api raises the host's ShutdownTimeout to MusicWork.ShutdownTimeout).
        services.AddHostedService<MusicWorker>();
        return services;
    }
}
