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

    public bool Ready { get; }

    public List<ClaudeAsk> Asks { get; } = [];

    public Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct)
    {
        Asks.Add(ask);
        return Task.FromResult(_answer(ask));
    }
}
