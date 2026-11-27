using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Ai;

/// <summary>
/// The <see cref="ISolfaPageReader"/> a submit uses: our own reader on the worker first (<see cref="ISolfaPageWorker"/>),
/// and Claude (<see cref="ClaudeSolfaPageReader"/>) only when the worker is not sure of the page or cannot answer, and
/// Claude is set up. Unsure with no Claude to ask, the worker's reading is taken all the same: the job comes back to be
/// checked (a page read is always offered for a check). <c>SolfaPages__Reader=claude</c> asks Claude alone, as before.
/// </summary>
internal sealed class SolfaPageReader(
    ISolfaPageWorker worker,
    ClaudeSolfaPageReader claude,
    IClaude claudeClient,
    IOptions<SolfaPageReaderOptions> options,
    ILogger<SolfaPageReader> logger) : ISolfaPageReader
{
    public async Task<Result<SolfaPageRead>> ReadAsync(byte[] file, string fileName, CancellationToken ct)
    {
        var settings = options.Value;
        if (string.Equals(settings.Reader, "claude", StringComparison.OrdinalIgnoreCase))
            return await claude.ReadAsync(file, fileName, ct);

        var own = await worker.ReadSolfaPageAsync(file, fileName, ct);
        if (own.IsSuccess && (own.Value.Confidence >= settings.SureAbove || !claudeClient.Ready))
        {
            logger.LogInformation("Solfa page read by our own reader ({Notation}, {Notes} notes, confidence {Confidence:0.00}).",
                own.Value.Read.Notation, own.Value.Read.Notes.Count, own.Value.Confidence);
            return Sure(own.Value);
        }
        if (!claudeClient.Ready)
            return own.Error;

        var asked = await claude.ReadAsync(file, fileName, ct);
        if (asked.IsSuccess || own.IsFailure)
        {
            logger.LogInformation("Solfa page read by Claude ({Why}).", own.IsFailure ? "our reader could not answer" : $"our reader was {own.Value.Confidence:0.00} sure");
            return asked;
        }
        logger.LogInformation("Claude could not read the page ({Code}); our own reading is kept.", asked.Error.Code);
        return Sure(own.Value);
    }

    /// <summary>Our reading, carrying how sure our reader was of it for the sheet's confidence.</summary>
    private static SolfaPageRead Sure(WorkerSolfaPageRead own) => own.Read with { ReaderConfidence = own.Confidence };
}
