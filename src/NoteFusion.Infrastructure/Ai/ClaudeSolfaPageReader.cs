using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Shared.Results;
using SkiaSharp;

namespace NoteFusion.Infrastructure.Ai;

/// <summary>
/// <see cref="ISolfaPageReader"/> with Claude's vision: a photo is turned the way its camera saw it and made at most
/// <see cref="LongestSide"/> pixels on its longest side (Claude reads no more detail than about that, and the request stays
/// small), a PDF goes as it is; the rules and schema are the embedded <see cref="SolfaReaderPrompt"/>.
/// </summary>
internal sealed class ClaudeSolfaPageReader : ISolfaPageReader
{
    public const int LongestSide = 2000;
    public const int MaxTokens = 16000;

    private readonly IClaude _claude;

    public ClaudeSolfaPageReader(IClaude claude) => _claude = claude;

    public async Task<Result<SolfaPageRead>> ReadAsync(byte[] file, string fileName, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var page = Path.GetExtension(fileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            ? new ClaudeFile("application/pdf", file)
            : Photo(file);
        if (page is null)
            return SolfaPageErrors.NotSolfa;

        var answer = await _claude.AskAsync(new ClaudeAsk(
            SolfaReaderPrompt.System, "Read this page.", SolfaReaderPrompt.Schema(), SolfaReaderPrompt.Effort, MaxTokens, [page]), ct);
        if (answer.IsFailure)
            return answer.Error;
        return SolfaPageRead.Parse(answer.Value) is { } read ? read : AiErrors.Failed("the page's reading couldn't be read.");
    }

    /// <summary>The photo upright and small enough to send, as a JPEG; null when it is no picture.</summary>
    internal static ClaudeFile? Photo(byte[] file)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > AvatarImage.MaxPixels)
            return null;
        using var stored = SKBitmap.Decode(codec);
        if (stored is null || stored.Width == 0 || stored.Height == 0)
            return null;
        using var turned = AvatarImage.Upright(stored, codec.EncodedOrigin);
        var upright = turned ?? stored;
        var scale = Math.Min(1.0, (double)LongestSide / Math.Max(upright.Width, upright.Height));
        using var sized = scale < 1.0
            ? upright.Resize(new SKImageInfo((int)Math.Round(upright.Width * scale), (int)Math.Round(upright.Height * scale)), SKSamplingOptions.Default)
            : null;
        using var image = SKImage.FromBitmap(sized ?? upright);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        return encoded is null ? null : new ClaudeFile("image/jpeg", encoded.ToArray());
    }
}
