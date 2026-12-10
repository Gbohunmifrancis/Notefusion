using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin;

/// <summary>
/// What paid for a transcription, as the console labels it on an account's lists: the month's free take, a locked
/// take, one unlocked with a song credit, or under the old rules a trial, a week's free one or a bought one. Read off
/// the job's own stamps (<see cref="Transcriptions.JobCharge"/> writes them), never recomputed from allowances.
/// The console turns each code into words (web-admin <c>lib/allowance</c>).
/// </summary>
public static class JobAllowance
{
    public const string Pro = "pro";
    public const string Whole = "whole";
    public const string WrittenSong = "writtenSong";
    public const string SongTrim = "songTrim";
    public const string FreeTake = "freeTake";
    public const string FreeTakeUnlocked = "freeTakeUnlocked";
    public const string Locked = "locked";
    public const string Unlocked = "unlocked";
    public const string Rough = "rough";
    public const string Trial = "trial";
    public const string Bought = "bought";
    public const string WeeklyFree = "weeklyFree";
    public const string LinkPreview = "linkPreview";
    public const string LowAccuracy = "lowAccuracy";
    public const string NotCounted = "notCounted";

    /// <summary>The stamps on a job that say what paid for it.</summary>
    public sealed record Facts(
        SongAccess Access,
        bool WasPro,
        bool IsTrial,
        bool PaidByCredit,
        TranscriptionJobKind Kind,
        bool WrittenSong,
        bool SongTrim,
        bool Charged,
        bool SongCreditCharged,
        bool LowAccuracyWaived,
        bool CreditUnlocked,
        bool Settled,
        bool HasResult);

    /// <summary>The label's code for one job.</summary>
    public static string Of(Facts f)
    {
        if (f.WrittenSong)
            return WrittenSong;
        if (f.SongTrim)
            return SongTrim;

        switch (f.Access)
        {
            case SongAccess.Whole:
                return f.WasPro ? Pro : Whole;
            case SongAccess.FreePart:
            case SongAccess.Locked:
                // A paid unlock of a read under the floor is stamped rough and its credit handed back, so rough wins.
                if (f.LowAccuracyWaived)
                    return Rough;
                if (f.CreditUnlocked)
                    return f.Access == SongAccess.FreePart ? FreeTakeUnlocked : Unlocked;
                if (f.Access == SongAccess.FreePart)
                    return f.Charged || !f.Settled ? FreeTake : NotCounted;
                // A locked take that failed (settled with no result) never counted against the day.
                return f.Settled && !f.HasResult ? NotCounted : Locked;
        }

        // Made before pay per song: the old rules.
        if (f.WasPro)
            return Pro;
        if (f.LowAccuracyWaived)
            return LowAccuracy;
        var spent = f.Charged || f.SongCreditCharged || !f.Settled;
        if (f.IsTrial)
            return spent ? Trial : NotCounted;
        if (f.PaidByCredit)
            return spent ? Bought : NotCounted;
        if (f.Kind is TranscriptionJobKind.Link or TranscriptionJobKind.Song)
            return spent ? LinkPreview : NotCounted;
        return spent ? WeeklyFree : NotCounted;
    }

    /// <summary>Each of <paramref name="jobIds"/>' label code, by job id; one query, the jobs' results never read.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<string> jobIds, CancellationToken ct)
    {
        if (jobIds.Count == 0)
            return new Dictionary<string, string>();
        var rows = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => jobIds.Contains(j.JobId))
            .Select(j => new
            {
                j.JobId,
                Facts = new Facts(
                    j.Access, j.WasPro, j.IsTrial, j.PaidByCredit, j.Kind,
                    j.MusicSongId != null, j.TrimOfJobId != null,
                    j.TrialConsumedAtUtc != null, j.SongCreditConsumedAtUtc != null,
                    j.LowAccuracyWaivedAtUtc != null, j.CreditUnlockedAtUtc != null,
                    j.SettledAtUtc != null, j.ResultJson != null)
            })
            .ToListAsync(ct);
        var labels = new Dictionary<string, string>();
        foreach (var row in rows)
            labels[row.JobId] = Of(row.Facts);
        return labels;
    }
}
