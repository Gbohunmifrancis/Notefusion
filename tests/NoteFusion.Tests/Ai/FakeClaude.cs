using NoteFusion.Application.Common.Ai;
using NoteFusion.Shared.Results;

namespace NoteFusion.Tests.Ai;

/// <summary>Claude for the tests: answers with the JSON given (or an error), and keeps every ask it was sent.</summary>
public sealed class FakeClaude : IClaude
{
    private readonly Func<ClaudeAsk, Result<string>> _answer;

    public FakeClaude(string json, bool ready = true) : this(_ => json, ready) { }

    public FakeClaude(Func<ClaudeAsk, Result<string>> answer, bool ready = true)
    {
        _answer = answer;
        Ready = ready;
    }

    private readonly Queue<Result<ClaudeReply>> _replies = new();

    /// <summary>A fake for conversation calls: each <see cref="ChatAsync"/> takes the next scripted reply.</summary>
    public FakeClaude(Queue<Result<ClaudeReply>> replies, Func<ClaudeAsk, Result<string>>? answer = null) : this(answer ?? (_ => "{}"))
    {
        _replies = replies;
    }

    public bool Ready { get; }

    public List<ClaudeChat> Chats { get; } = [];

    public Task<Result<ClaudeReply>> ChatAsync(ClaudeChat chat, CancellationToken ct)
    {
        Chats.Add(chat);
        return Task.FromResult(_replies.Count > 0 ? _replies.Dequeue() : AiErrors.Failed("no scripted reply"));
    }

    public List<ClaudeAsk> Asks { get; } = [];

    public Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct)
    {
        Asks.Add(ask);
        return Task.FromResult(_answer(ask));
    }
}
