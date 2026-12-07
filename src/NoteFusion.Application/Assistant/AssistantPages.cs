using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// <c>read_page</c>'s wait: the page was sent for transcription with the message (the send command), so the tool only waits for
/// that job to settle, reading its row again every few seconds. And the pages of turns whose conversation was deleted, deleted.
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
        IApplicationDbContext db, Guid userId, string jobId, TimeSpan wait, Func<string, Task> stage, CancellationToken ct,
        IDateTimeProvider? clock = null)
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
                if (result is null)
                    return AssistantErrors.NotRead;
                // As its owner may see it (pay per song): Notes reads no more of a song than they do.
                var isPro = clock is not null && await ProStatus.IsProAsync(db, clock, userId, ct);
                return SheetSummary.FromJob(job, SongView.Result(result, job, isPro));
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

    /// <summary>
    /// Deletes the pages of <paramref name="turns"/>, whose scrub is already saved, from the store and forgets them on each turn,
    /// whatever happens to the request from here; a page the store kept stays named for the 7-day sweep. The conversation
    /// delete's, and the turn runner's for a turn it finds in a deleted conversation.
    /// </summary>
    public static async Task DeleteAsync(IApplicationDbContext db, IAssistantUploads uploads, IReadOnlyCollection<AssistantTurn> turns)
    {
        var pages = turns.Select(t => t.PageUploadKey).OfType<string>().ToList();
        IReadOnlyCollection<string> kept = pages.Count == 0 ? [] : await uploads.DeleteAsync(pages, CancellationToken.None);
        var forgot = false;
        foreach (var turn in turns.Where(t => t.PageJobId is not null || t.PageUploadKey is not null))
        {
            if (turn.PageUploadKey is { } key && kept.Contains(key))
                continue;
            turn.ForgetPage();
            forgot = true;
        }
        if (forgot)
            await db.SaveChangesAsync(CancellationToken.None);
    }
}
