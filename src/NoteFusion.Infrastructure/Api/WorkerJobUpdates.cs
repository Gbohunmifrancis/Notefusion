using System.Text.Json;
using NoteFusion.Application.Transcriptions.Dtos;

namespace NoteFusion.Infrastructure.Api;

/// <summary>
/// Reads what the worker posts to this API: the progress beside its completion webhook (<c>app.jobs.progress</c>), and
/// the webhook's own body.
/// </summary>
public static class WorkerJobUpdates
{
    /// <summary>Longest body a progress post may have: a job's state and its song's title, never a result.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>
    /// The worker's <c>JobResponse</c> for a job still running, in this API's terms as its GET would answer; null when
    /// the body is not one. Any result in it is dropped: the outcome is read from the worker by the API itself.
    /// </summary>
    public static TranscriptionJobDto? Read(string jobId, string body)
    {
        try
        {
            var wire = JsonSerializer.Deserialize(body, ApiJsonContext.Default.JobResponse);
            if (wire is null || string.IsNullOrEmpty(wire.Status))
                return null;
            var job = TranscriptionApiClient.MapJob(jobId, wire with { Result = null });
            return job.IsSuccess ? job.Value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The worker's <c>JobResponse</c> for a job that ended, as its completion webhook posts it: the body its GET
    /// answers, the result whole (<c>app.jobs.queue._trigger_webhook</c>). Done with its result, or failed, in this
    /// API's terms. Null for anything else (no body, one too large or cut off, not that JSON, a job still running),
    /// which the caller answers by asking the worker as it always did.
    /// </summary>
    public static async Task<TranscriptionJobDto?> ReadEndedAsync(string jobId, Stream body, CancellationToken ct)
    {
        try
        {
            var wire = await JsonSerializer.DeserializeAsync(body, ApiJsonContext.Default.JobResponse, ct);
            var done = string.Equals(wire?.Status, "done", StringComparison.OrdinalIgnoreCase);
            var failed = string.Equals(wire?.Status, "failed", StringComparison.OrdinalIgnoreCase);
            if (wire is null || !(failed || (done && wire.Result is { Key: not null, MusicXml: not null, Notes: not null })))
                return null;
            var job = TranscriptionApiClient.MapJob(jobId, failed ? wire with { Result = null } : wire);
            return job.IsSuccess ? job.Value : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or OperationCanceledException)
        {
            return null;
        }
    }
}
