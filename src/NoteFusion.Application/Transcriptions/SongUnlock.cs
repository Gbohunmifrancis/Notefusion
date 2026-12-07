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
}
