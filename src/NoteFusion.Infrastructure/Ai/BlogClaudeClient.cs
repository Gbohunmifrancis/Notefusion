using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Social.Drafting;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Ai;

/// <summary>
/// Claude for the blog: the app's Claude client on an HttpClient of its own (<c>OutboundResilience.AnthropicBlog</c>, minutes
/// for a long post), reading the answer's token counts as well as its JSON.
/// </summary>
internal sealed class BlogClaudeClient : IBlogClaude
{
    private readonly ClaudeClient _client;
    private readonly ClaudeSettings _settings;

    public BlogClaudeClient(HttpClient http, ClaudeSettings settings, ILogger<ClaudeClient> logger)
    {
        _client = new ClaudeClient(http, settings, logger);
        _settings = settings;
    }

    public bool Ready => _settings.Ready;

    public string Model => _settings.Model;

    public async Task<Result<BlogClaudeReply>> AskAsync(ClaudeAsk ask, CancellationToken ct)
    {
        var raw = await _client.AskRawAsync(ask, ct);
        if (raw.IsFailure)
            return raw.Error;
        var answer = ClaudeClient.Read(raw.Value);
        if (answer.IsFailure)
            return answer.Error;
        var (input, output, cached) = Usage(raw.Value);
        return new BlogClaudeReply(answer.Value, input, output, cached);
    }

    /// <summary>The response's <c>usage</c>: input (uncached, cache writes and cache reads together), output, cache reads.</summary>
    public static (int Input, int Output, int CacheRead) Usage(string response)
    {
        try
        {
            using var doc = JsonDocument.Parse(response);
            if (!doc.RootElement.TryGetProperty("usage", out var u))
                return (0, 0, 0);
            int N(string name) => u.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            var read = N("cache_read_input_tokens");
            return (N("input_tokens") + N("cache_creation_input_tokens") + read, N("output_tokens"), read);
        }
        catch (JsonException)
        {
            return (0, 0, 0);
        }
    }
}
