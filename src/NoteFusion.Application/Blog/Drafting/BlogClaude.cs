using NoteFusion.Application.Common.Ai;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Blog.Drafting;

/// <summary>Claude's answer for the blog: the JSON text and the call's tokens.</summary>
public sealed record BlogClaudeReply(string Json, int Input, int Output, int CacheRead);

/// <summary>
/// Claude for the blog (Infrastructure: <c>BlogClaudeClient</c>, the same <c>Anthropic__*</c> key and model as the rest of
/// the app, on a pipeline with time for a 2,000-word post). It writes the drafts and plans the topics while it is set up;
/// without it the blog drafts with Gemini as before.
/// </summary>
public interface IBlogClaude
{
    bool Ready { get; }

    /// <summary>The model that answers, recorded on each draft.</summary>
    string Model { get; }

    Task<Result<BlogClaudeReply>> AskAsync(ClaudeAsk ask, CancellationToken ct);
}

/// <summary>Claude is not set up: the blog keeps to Gemini.</summary>
public sealed class NoBlogClaude : IBlogClaude
{
    public static readonly NoBlogClaude Instance = new();
    public bool Ready => false;
    public string Model => string.Empty;
    public Task<Result<BlogClaudeReply>> AskAsync(ClaudeAsk ask, CancellationToken ct) => Task.FromResult(Result.Failure<BlogClaudeReply>(AiErrors.Off));
}
