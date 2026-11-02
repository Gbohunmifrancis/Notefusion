using System.Text.Json.Nodes;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Ai;

/// <summary>A file Claude reads with the question: an image (JPEG, PNG, WebP) or a PDF, as its bytes.</summary>
public sealed record ClaudeFile(string MediaType, byte[] Data);

/// <summary>
/// One question for Claude: the system prompt (the same bytes every call, so the prompt cache holds it), the question's
/// text, any files read with it, the JSON schema the answer must follow, how hard to think (<c>low</c> to <c>max</c>)
/// and the longest answer.
/// </summary>
public sealed record ClaudeAsk(
    string System,
    string Text,
    JsonObject Schema,
    string Effort = "low",
    int MaxTokens = 4000,
    IReadOnlyList<ClaudeFile>? Files = null);

/// <summary>
/// Claude's Messages API, for the features that use it inside the app (the support reply drafts, the practice coach,
/// the tonic solfa page reader). The answer is the JSON text that follows the ask's schema; the caller parses it.
/// </summary>
public interface IClaude
{
    /// <summary>The API key is set (<c>Anthropic__ApiKey</c>).</summary>
    bool Ready { get; }

    Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct);
}

public static class AiErrors
{
    public static readonly Error Off =
        Error.Validation("AI_OFF", "This isn't switched on yet. Try again later.");

    public static readonly Error Busy =
        Error.Network("AI_BUSY", "That's busy right now. Try again in a minute.");

    public static Error Failed(string reason) =>
        Error.Failure("AI_FAILED", $"That didn't work: {reason}");
}
