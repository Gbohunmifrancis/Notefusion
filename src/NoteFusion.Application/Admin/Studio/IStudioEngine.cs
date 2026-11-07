using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Studio;

/// <summary>
/// The worker as the publishing studio uses it (docs/ARRANGEME.md): a song read on the queue's lowest lane
/// (<c>priority=studio</c>, started only while no user's job is waiting or running, with no callback, so no
/// user path ever hears of it), its reading fetched back, and arrangements engraved from that reading. A
/// client of its own, apart from <see cref="Common.Interfaces.ITranscriptionApi"/>, so the studio adds nothing
/// to what a user's submit does.
/// </summary>
public interface IStudioEngine
{
    /// <summary>A song behind a link (YouTube, Spotify, Apple Music), read whole up to the worker's cap. The job id.</summary>
    Task<Result<string>> ReadLinkAsync(string url, CancellationToken ct);

    /// <summary>An uploaded recording of the song, its voice isolated from the band first. The job id.</summary>
    Task<Result<string>> ReadUploadAsync(Stream audio, string fileName, CancellationToken ct);

    /// <summary>Where the read stands, and the reading once it is done. NotFound when the worker no longer knows the job.</summary>
    Task<Result<StudioReadingStatus>> ReadingAsync(string jobId, CancellationToken ct);

    /// <summary>An arrangement of a stored reading: the PDF, its MusicXML and the checks. Seconds, not minutes.</summary>
    Task<Result<StudioArrangement>> ArrangeAsync(StudioArrangeRequest request, CancellationToken ct);
}

/// <param name="Status">pending, processing, done or failed.</param>
/// <param name="ReadingJson">The worker's reading as JSON once done.</param>
public sealed record StudioReadingStatus(
    string Status, string? Stage, double Progress, int? QueuePosition, string? Error, string? ReadingJson);

public sealed record StudioArrangeRequest(
    string ReadingJson, string Format, string Title, string Writers, string Copyright, string Arranger, string Artist,
    string Lyrics);

/// <param name="ChecksJson">The checks as the worker wrote them: <c>[{id, ok, level, label, detail}]</c>.</param>
/// <param name="SummaryJson">Key, meter, tempo, pages, how far it was moved, and the arranger's report.</param>
public sealed record StudioArrangement(byte[] Pdf, string MusicXml, string ChecksJson, string SummaryJson);
