using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Ai;

/// <summary>
/// <see cref="ISolfaPageReader"/> with Claude's vision: a photo is turned the way its camera saw it and made at most
/// <see cref="PageImage.LongestSide"/> pixels on its longest side (<see cref="PageImage"/>), a PDF goes as it is; the rules and
/// schema are the embedded <see cref="SolfaReaderPrompt"/>.
/// </summary>
internal sealed class ClaudeSolfaPageReader : ISolfaPageReader
{
    public const int MaxTokens = 16000;

    private readonly IClaude _claude;

    public ClaudeSolfaPageReader(IClaude claude) => _claude = claude;

    public async Task<Result<SolfaPageRead>> ReadAsync(byte[] file, string fileName, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var isPdf = Path.GetExtension(fileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        if (PageImage.Prepare(file, isPdf ? PageImage.Pdf : "image/*") is not { } prepared)
            return SolfaPageErrors.NotSolfa;
        var page = new ClaudeFile(prepared.MediaType, prepared.Data);

        var answer = await _claude.AskAsync(new ClaudeAsk(
            SolfaReaderPrompt.System, "Read this page.", SolfaReaderPrompt.Schema(), SolfaReaderPrompt.Effort, MaxTokens, [page]), ct);
        if (answer.IsFailure)
            return answer.Error;
        return SolfaPageRead.Parse(answer.Value) is { } read ? read : AiErrors.Failed("the page's reading couldn't be read.");
    }
}
