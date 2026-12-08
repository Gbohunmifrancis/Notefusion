using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Commands;

/// <summary>
/// Pay per song: the owner opens one of its takes (a free part or a locked take) with a song credit
/// (<c>POST /api/transcriptions/jobs/{jobId}/unlock</c>), and is answered with the job as its GET now reads it, whole. A
/// take that is not locked (open already, whole, rough, from before pay per song, or its owner is Pro) is answered as it is
/// and nothing is spent. Refused, spending nothing: another account's take (<c>TRANS_JOB_NOT_FOUND</c>), one with no
/// finished sheet (<c>TRANS_JOB_NOT_DONE</c>), the store's preview standing in for the song (<c>TRANS_PREVIEW_NOT_UNLOCKABLE</c>)
/// and no credit left (<c>BILLING_NO_SONG_CREDITS</c>).
/// </summary>
public sealed record UnlockSongCommand(string JobId) : IRequest<Result<TranscriptionJobDto>>;

public sealed class UnlockSongCommandHandler : IRequestHandler<UnlockSongCommand, Result<TranscriptionJobDto>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IQuotaGate _gate;
    private readonly IBackingStorage _backing;

    public UnlockSongCommandHandler(
        ITranscriptionApi api, IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IQuotaGate gate,
        IBackingStorage backing)
    {
        _api = api;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _gate = gate;
        _backing = backing;
    }

    public async Task<Result<TranscriptionJobDto>> Handle(UnlockSongCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return TranscriptionErrors.JobNotFound;

        // Under the account's lease, the one every metered submit holds, so two unlocks of two takes with one credit left
        // are counted one after the other; and its save lease, so a filing of this take cannot interleave with the
        // unlock of its sheet. Released before the job is read back, as that read files and takes the save lease itself.
        await using (await _gate.AcquireAllAsync(
                         [QuotaGateExtensions.UserKey(userId), QuotaGateExtensions.SaveKey(userId)], ct))
        {
            var job = await _db.TranscriptionJobs.FirstOrDefaultAsync(j => j.JobId == request.JobId, ct);
            // NotFound for a stranger's take, as its GET answers: confirming the id exists is itself a leak.
            if (job is null || job.UserId != userId)
                return TranscriptionErrors.JobNotFound;

            if (SongUnlock.IsLocked(job) && !await ProStatus.IsProAsync(_db, _clock, userId, ct))
            {
                if (!SongUnlock.HasSheet(job))
                    return TranscriptionErrors.NothingToUnlockYet;
                if (SongUnlock.IsStandIn(job))
                    return TranscriptionErrors.PreviewNotUnlockable;

                var credits = await TrialUsage.CountSongCreditsAsync(_db, userId, _clock.UtcNow, ct);
                if (credits.Remaining < 1)
                {
                    // A checkout naming this take may have opened it in the meantime (fulfilment holds no lease): its
                    // credit is then spent on this take, and the take is answered as it now is.
                    await _db.TranscriptionJobs.Entry(job).ReloadAsync(ct);
                    if (SongUnlock.IsLocked(job))
                        return BillingErrors.NoSongCredits;
                }
                else
                {
                    await SongUnlock.ApplyAsync(_db, job, _clock.UtcNow, ct);
                    await _db.SaveChangesAsync(ct);
                }
            }
        }

        // The backing's bytes are fetched apart (jobs/{id}/backing), as a client that asks ?backing=false does.
        return await new GetTranscriptionJobQueryHandler(_api, _db, _currentUser, _clock, _gate, _backing)
            .Handle(new GetTranscriptionJobQuery(request.JobId, IncludeBacking: false), ct);
    }
}
