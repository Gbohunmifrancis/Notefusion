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

/// <summary>A tool Claude may call in a conversation: its name, what it is for and the JSON schema of its input.</summary>
public sealed record ClaudeTool(string Name, string Description, JsonObject InputSchema);

/// <summary>
/// One turn of a conversation: the system prompt, the tools, the messages so far (the API's own array), the schema the
/// final text answer follows, how hard to think and the longest reply.
/// </summary>
public sealed record ClaudeChat(
    string System,
    IReadOnlyList<ClaudeTool> Tools,
    JsonArray Messages,
    JsonObject AnswerSchema,
    string Effort,
    int MaxTokens = 16000);

/// <summary>The tokens a call used: new input, output, input read from the cache and input written to it.</summary>
public sealed record ClaudeUsage(int Input, int Output, int CacheRead, int CacheWrite);

/// <summary>A reply: why it stopped (<c>tool_use</c> or <c>end_turn</c>), its whole content array (thinking, text and tool_use blocks, to be sent back as the assistant turn) and its tokens.</summary>
public sealed record ClaudeReply(string StopReason, JsonArray Content, ClaudeUsage Usage);

/// <summary>
/// Claude's Messages API, for the features that use it inside the app (the support reply drafts, the practice coach,
/// the tonic solfa page reader). The answer is the JSON text that follows the ask's schema; the caller parses it.
/// </summary>
public interface IClaude
{
    /// <summary>The API key is set (<c>Anthropic__ApiKey</c>).</summary>
    bool Ready { get; }

    Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct);

    /// <summary>One turn of a conversation with tools.</summary>
    Task<Result<ClaudeReply>> ChatAsync(ClaudeChat chat, CancellationToken ct);
}

public static class AiErrors
{
    public static readonly Error Off =
        Error.Validation("AI_OFF", "This isn't switched on yet. Try again later.");

    public static readonly Error Busy =
        Error.Network("AI_BUSY", "That's busy right now. Try again in a minute.");

    public static Error Failed(string reason) =>
        Error.Failure("AI_FAILED", $"That didn't work: {reason}");

    /// <summary>
    /// Claude declined the request (its <c>refusal</c> stop). Only a conversation's reply reads it so (<c>ChatAsync</c>, Notes),
    /// where it is counted towards the account's pause; every other caller keeps <see cref="Failed"/>.
    /// </summary>
    public static readonly Error Declined =
        Error.Failure("AI_DECLINED", "That request was declined.");
}
