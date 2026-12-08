using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library;
using NoteFusion.Application.Referrals;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Preview;

/// <summary>
/// Pay per song: a website visitor's take (<see cref="PreviewJob.HiddenUntilClaimed"/>) becomes the account's that claims it.
/// Under the account's lease (and its device's and inbox's, whose month it shares), it is the month's free part while that
/// is still to be had, else locked; Pro's is whole. The daily cap of locked takes never refuses it: the take was already
/// read. It is then charged by <see cref="JobCharge"/> and filed like any finished job, once.
/// </summary>
public static class PreviewClaims
{
    /// <summary>
    /// The job <paramref name="userId"/>'s claim of preview <paramref name="jobId"/> made: made now when the preview has
    /// finished and is not yet anyone's job, the one made before when it is theirs, and null when there is nothing to make
    /// (a preview still running, one that failed, one read before the switch, or someone else's).
    /// </summary>
    public static async Task<TranscriptionJob?> TakeAsync(
        IApplicationDbContext db, IQuotaGate gate, IDateTimeProvider clock, IBackingStorage backing, string jobId, Guid userId,
        CancellationToken ct)
    {
        var device = await db.PreviewJobs.AsNoTracking()
            .Where(p => p.JobId == jobId).Select(p => p.DeviceFingerprint).FirstOrDefaultAsync(ct);
        var mailbox = await TrialUsage.MailboxOfAsync(db, userId, ct);

        TranscriptionJob job;
        Transcriptions.Dtos.TranscriptionResultDto result;
        bool referralDue;
        await using (await gate.AcquireAllAsync(
                         [QuotaGateExtensions.UserKey(userId), QuotaGateExtensions.DeviceKey(device), QuotaGateExtensions.MailboxKey(mailbox)], ct))
        {
            // Read from the database, not a copy this request may hold: another request may have made the job meanwhile.
            var made = await db.TranscriptionJobs.AsNoTracking()
                .Where(j => j.JobId == jobId).Select(j => new { j.Id, j.UserId }).FirstOrDefaultAsync(ct);
            if (made is not null)
                return made.UserId == userId ? await db.TranscriptionJobs.FirstAsync(j => j.Id == made.Id, ct) : null;

            var preview = await db.PreviewJobs.FirstOrDefaultAsync(p => p.JobId == jobId, ct);
            if (preview is null)
                return null;
            var now = clock.UtcNow;
            if (!preview.Claim(userId, now) && preview.ClaimedByUserId != userId)
                return null;
            if (!preview.HiddenUntilClaimed || !preview.Succeeded || preview.ResultJson is null
                || TranscriptionResultCache.Deserialize(preview.ResultJson) is not { } whole)
            {
                await db.SaveChangesAsync(ct);
                return null;
            }
            result = whole;

            var isPro = await ProStatus.IsProAsync(db, clock, userId, ct);
            var access = isPro ? SongAccess.Whole
                : (await TrialUsage.ReadFreeTakeAsync(db, userId, preview.DeviceFingerprint, now, ct)).Available
                    ? SongAccess.FreePart
                    : SongAccess.Locked;
            job = TranscriptionJob.FromPreview(userId, preview, access, now);
            db.TranscriptionJobs.Add(job);
            preview.ClaimedAs(job.Id);
            preview.KeepResult(null, null); // the job holds it now
            referralDue = await JobCharge.ApplyAsync(db, job, result, isPro, now, ct);
            await db.SaveChangesAsync(ct);
        }

        if (referralDue)
            await ReferralRewards.NoteTranscriptionAsync(db, job, clock.UtcNow, ct);
        await LibraryFiling.FileAsync(db, gate, clock, backing, job, result, ct);
        return job;
    }

    /// <summary>
    /// A hidden preview its account claimed before it finished (a phone claims at sign-up and does not wait): made that
    /// account's take as it settles. Nothing for any other preview.
    /// </summary>
    public static async Task FileIfClaimedAsync(
        IApplicationDbContext db, IQuotaGate? gate, IDateTimeProvider clock, IBackingStorage? backing, PreviewJob preview,
        CancellationToken ct)
    {
        if (gate is null || backing is null
            || preview is not { HiddenUntilClaimed: true, Succeeded: true, ClaimedByUserId: { } owner, ClaimedJobId: null })
            return;
        await TakeAsync(db, gate, clock, backing, preview.JobId, owner, ct);
    }
}
