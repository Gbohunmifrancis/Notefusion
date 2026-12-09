using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Referrals;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Transcriptions;

/// <summary>
/// What a finished job costs, spent once whichever path sees it finish first (the client's GET or the completion push):
/// a song credit for a song (a Pro song or a free account's link preview), a free or bought transcription otherwise,
/// nothing for Pro — and nothing at all for a link whose song YouTube refused, where the store's 30-second preview stood
/// in (<see cref="StoodIn"/>). That is not the song that was asked for, so it is handed over free, as a failed job is.
/// A trial's or the free week's transcription that came out too unsure of itself is free too, a few times
/// (<see cref="ApplyAsync"/>). Pay per song: the month's free part uses the month, a locked take costs nothing (a song
/// credit is spent only by unlocking it), and either under the floor is rough while a pass is left.
/// </summary>
public static class JobCharge
{
    /// <summary>
    /// <see cref="Apply"/>, and the trial's floor (<see cref="FreeTrial"/>): a trial's transcription or the free week's
    /// one that finished too unsure of itself (<see cref="FreeTrial.TooUnsure"/>) is handed over free while the account,
    /// its inbox and its device have a low-accuracy pass left. Idempotent, as both finish paths may see the same job.
    /// </summary>
    /// <returns>
    /// Whether this finish counts for a referral: the first look at a counted finish (not a stand-in preview, not a
    /// low-accuracy pass). The caller notes it with <see cref="ReferralRewards.NoteTranscriptionAsync"/> after its own
    /// save, so the referral never commits the job's charge early or rolls it back.
    /// </returns>
    public static async Task<bool> ApplyAsync(
        IApplicationDbContext db, TranscriptionJob job, TranscriptionResultDto? result, bool isPro, DateTime utcNow,
        CancellationToken ct = default)
    {
        if (result is not null && StoodIn(result))
            return false;

        // An unlocked song's one Trim (pay per song) was paid for by the unlock: nothing to charge, and not a finish of its
        // own for a referral.
        if (job.TrimOfJobId is not null)
            return false;

        // A written song (Write a song) is paid for by its own allowance, counted from its row: it touches no trial, free week,
        // song credit or pay-per-song state, and it is not a finish for a referral.
        if (job.MusicSongId is not null)
            return false;

        // Whether this call is the one that first settles the job: a repeat look (the other finish path a
        // moment later) must not pay the referral reward twice, and a job settled before referrals existed
        // is never re-charged, so its referrer earns nothing from history.
        var fresh = job.TrialConsumedAtUtc is null
            && job.SongCreditConsumedAtUtc is null
            && job.LowAccuracyWaivedAtUtc is null;

        // Pay per song (SongAccess): the month's free part and a locked take are never a trial, a free week's one or a
        // song credit. Under the floor, while a pass is left, either is rough (whole, free, the month's take not used);
        // otherwise the free part uses the month and a locked take costs nothing until it is unlocked with a credit.
        if (job.Access is SongAccess.FreePart or SongAccess.Locked)
        {
            if (fresh)
            {
                if (result is not null && FreeTrial.TooUnsure(job, result)
                    && await FreeTrial.CountPassesUsedAsync(db, job, ct) < FreeTrial.LowAccuracyPasses)
                {
                    job.WaiveLowAccuracy(utcNow);
                }
                else if (job.Access == SongAccess.FreePart)
                {
                    job.ConsumeTrial(utcNow);
                }
            }
            // The referral counts the month's free part that came out well. A locked take does not count (nothing is paid
            // or used by it), which also keeps a take that stamps nothing from being noted on every look.
            return job.Access == SongAccess.FreePart && fresh && job.LowAccuracyWaivedAtUtc is null;
        }

        var free = job.IsTrial || (!isPro && !job.IsSong && !job.PaidByCredit);
        if (!free)
        {
            Apply(job, result, isPro, utcNow);
        }
        else if (fresh)
        {
            if (result is not null && FreeTrial.TooUnsure(job, result)
                && await FreeTrial.CountPassesUsedAsync(db, job, ct) < FreeTrial.LowAccuracyPasses)
            {
                job.WaiveLowAccuracy(utcNow);
            }
            else
            {
                job.ConsumeTrial(utcNow);
            }
        }

        // A genuine finish: the referrer's free week is earned here, not at sign-up, and only once. A waived
        // low-accuracy pass is not one (it is how junk takes on throwaway accounts would earn it).
        return fresh && job.LowAccuracyWaivedAtUtc is null;
    }

    public static void Apply(TranscriptionJob job, TranscriptionResultDto? result, bool isPro, DateTime utcNow)
    {
        if (result is not null && StoodIn(result))
            return;
        if (job.MusicSongId is not null)
            return;
        if (job.IsSong)
        {
            // A song is its own allowance (Pro monthly songs, or the one free preview) and never a trial
            // generation: the preview exists precisely so a free account can try the feature without it
            // costing one of their recordings.
            job.ConsumeSongCredit(utcNow);
        }
        else if (!isPro)
        {
            job.ConsumeTrial(utcNow);
        }
    }

    /// <summary>YouTube refused the song and the store's 30-second preview stood in (the worker's <c>source.preview</c>).</summary>
    public static bool StoodIn(TranscriptionResultDto result) => result.Source?.Preview == true;
}
