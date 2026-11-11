using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// <c>read_page</c>'s wait: the page was sent for transcription with the message (the send command), so the tool only waits for
/// that job to settle, reading its row again every few seconds.
/// </summary>
public static class AssistantPages
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3);

    /// <summary>After this long the stage says the page is still being read.</summary>
    public static readonly TimeSpan StillAfter = TimeSpan.FromMinutes(1);

    public const string StillStage = "Still reading the page…";

    /// <summary>
    /// The job's sheet once it is done; <see cref="AssistantErrors.NotRead"/> when it failed, <see cref="AssistantErrors.NotFound"/>
    /// when it is not the member's, and <see cref="AssistantErrors.StillReading"/> once <paramref name="wait"/> has passed (the
    /// sheet still reaches the Library as any job's does). <paramref name="stage"/> is told once when the wait runs long.
    /// </summary>
    public static async Task<Result<SheetSummary>> WaitAsync(
        IApplicationDbContext db, Guid userId, string jobId, TimeSpan wait, Func<string, Task> stage, CancellationToken ct)
    {
        var waited = Stopwatch.StartNew();
        var told = false;
        while (true)
        {
            var job = await db.TranscriptionJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == jobId && j.UserId == userId, ct);
            if (job is null)
                return AssistantErrors.NotFound;
            if (job.SettledAtUtc is not null)
            {
                var result = job.ResultJson is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson);
                return result is null ? AssistantErrors.NotRead : SheetSummary.FromJob(job, result);
            }

            var left = wait - waited.Elapsed;
            if (left <= TimeSpan.Zero)
                return AssistantErrors.StillReading;
            if (!told && waited.Elapsed >= StillAfter)
            {
                told = true;
                await stage(StillStage);
            }
            await Task.Delay(left < Every ? left : Every, ct);
        }
    }
}
