using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Transcriptions;

/// <summary>
/// Pay per song: a song credit opening one take's whole sheet, the same way whether its owner tapped Unlock
/// (<c>UnlockSongCommand</c>) or paid at a checkout that named it (<c>PaymentFulfillment</c>). The spend is the job's own
/// stamp (<see cref="TranscriptionJob.CreditUnlockedAtUtc"/>), which <see cref="TrialUsage.CountSongCreditsAsync"/> counts
/// once per job, so a tap and a fulfilment that open the same take together spend one credit between them.
/// </summary>
internal static class SongUnlock
{
    /// <summary>
    /// The take is one a credit can open: a free part or a locked take not yet open and not rough (a rough take shows every
    /// note already, and costs nothing).
    /// </summary>
    public static bool IsLocked(TranscriptionJob job)
        => job.Access is SongAccess.FreePart or SongAccess.Locked && !job.Unlocked && !job.Rough;

    /// <summary>Settled with its whole read banked: there is a sheet to open. A running or failed take has none.</summary>
    public static bool HasSheet(TranscriptionJob job) => job.SettledAtUtc is not null && job.ResultJson is not null;

    /// <summary>
    /// The store's 30-second preview stood in for the song (YouTube refused it, <see cref="JobCharge.StoodIn"/>): not the song
    /// asked for, so a credit never opens it. Read off the banked result, only when it says so.
    /// </summary>
    public static bool IsStandIn(TranscriptionJob job)
        => job.ResultJson is { } json && json.Contains("\"preview\":true")
           && TranscriptionResultCache.Deserialize(json) is { } result && JobCharge.StoodIn(result);

    /// <summary>
    /// Opens <paramref name="job"/> (<see cref="IsLocked"/> and <see cref="HasSheet"/>, the caller's to check) and every
    /// sheet filed from it; staged, for the caller's save. A whole read under the trial's floor is opened rough
    /// (<see cref="TranscriptionJob.UnlockRough"/>), so the credit comes back by itself.
    /// </summary>
    public static async Task ApplyAsync(IApplicationDbContext db, TranscriptionJob job, DateTime utcNow, CancellationToken ct)
    {
        var whole = TranscriptionResultCache.Deserialize(job.ResultJson!);
        if (whole is not null && FreeTrial.TooUnsure(job, whole))
            job.UnlockRough(utcNow);
        else
            job.UnlockWithCredit(utcNow);

        var sheets = await db.Transcriptions
            .Where(t => t.UserId == job.UserId && t.SourceJobId == job.JobId)
            .ToListAsync(ct);
        foreach (var sheet in sheets)
            sheet.Unlock();
    }

    // A payment opens its take without the save lease the filing holds (fulfilment runs on every payment path), so a sheet
    // filed while the payment lands could be written cut after the payment looked for it. Each side therefore looks again
    // after its own commit: the payment for sheets of the take still cut (OpenSheetsAsync), the filing for its take opened
    // (OpenIfTakeOpenedAsync). Whichever commits second sees the other's write. The owner's reads also treat a sheet whose
    // take is open as whole (SongView.OwnerAsync).

    /// <summary>After a payment that opened <paramref name="jobId"/> committed: open any of its sheets still saved cut.</summary>
    public static async Task OpenSheetsAsync(IApplicationDbContext db, Guid userId, string jobId, CancellationToken ct)
    {
        if (!await db.TranscriptionJobs.AsNoTracking()
                .AnyAsync(j => j.UserId == userId && j.JobId == jobId && j.CreditUnlockedAtUtc != null, ct))
            return;
        var cut = await db.Transcriptions
            .Where(t => t.UserId == userId && t.SourceJobId == jobId && !t.Unlocked
                        && (t.Access == SongAccess.FreePart || t.Access == SongAccess.Locked))
            .ToListAsync(ct);
        if (cut.Count == 0)
            return;
        foreach (var sheet in cut)
            sheet.Unlock();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>After <paramref name="sheet"/> was saved cut: open it when its take was opened meanwhile.</summary>
    public static async Task OpenIfTakeOpenedAsync(IApplicationDbContext db, Transcription sheet, CancellationToken ct)
    {
        if (sheet.SourceJobId is not { } jobId || !SongView.MayBeCut(sheet.Access, sheet.Unlocked))
            return;
        var opened = await db.TranscriptionJobs.AsNoTracking()
            .AnyAsync(j => j.UserId == sheet.UserId && j.JobId == jobId && j.CreditUnlockedAtUtc != null, ct);
        if (!opened)
            return;
        sheet.Unlock();
        await db.SaveChangesAsync(ct);
    }
}
