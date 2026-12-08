using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Activity;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Preview.Commands;

/// <summary>
/// Carries one open website preview to its end without the browser: asks the worker where it got to and,
/// when the answer is terminal, the job is lost, or it is past the deadline, records the outcome.
/// </summary>
/// <remarks>
/// Until this existed only the visitor's own poll ever completed a preview, so every visitor who closed the
/// tab while it ran (a linked song takes minutes) left a preview "still running" for good — and the worker's
/// completion webhook for it was answered 404, because the webhook only looked for account jobs. Run by the
/// webhook and by the completion sweep, as <see cref="NotifyTranscriptionReadyCommand"/> is for account jobs,
/// with the same deadline. A preview has no owner to push, so this records, and tells a visitor still watching the
/// preview's event stream that it has ended.
/// </remarks>
public sealed record SettlePreviewJobCommand(Guid PreviewRowId) : IRequest<Result>;

public sealed class SettlePreviewJobCommandHandler : IRequestHandler<SettlePreviewJobCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ITranscriptionApi _api;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;
    private readonly IQuotaGate? _gate;
    private readonly IBackingStorage? _backing;

    public SettlePreviewJobCommandHandler(
        IApplicationDbContext db, ITranscriptionApi api, IDateTimeProvider clock, IJobEvents events,
        IQuotaGate? gate = null, IBackingStorage? backing = null)
    {
        _gate = gate;
        _backing = backing;
        _db = db;
        _api = api;
        _clock = clock;
        _events = events;
    }

    public async Task<Result> Handle(SettlePreviewJobCommand request, CancellationToken ct)
    {
        var preview = await _db.PreviewJobs.FirstOrDefaultAsync(p => p.Id == request.PreviewRowId, ct);
        if (preview is null)
            return TranscriptionErrors.JobNotFound;
        if (preview.CompletedAtUtc is not null)
            return Result.Success();

        await SettleAsync(preview, ct);
        // Pay per song: a take its account claimed while it ran is that account's now, before the watcher asks.
        await PreviewClaims.FileIfClaimedAsync(_db, _gate, _clock, _backing, preview, ct);
        if (preview.CompletedAtUtc is not null)
            _events.Publish(preview.JobId, new JobEvent(JobEvent.Ended));
        return Result.Success();
    }

    private async Task SettleAsync(PreviewJob preview, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var expired = now - preview.CreatedAtUtc > NotifyTranscriptionReadyCommand.GiveUpAfter;

        Result<TranscriptionJobDto> poll;
        try
        {
            poll = await _api.GetJobAsync(preview.JobId, ct);
        }
        catch (Exception) when (expired && !ct.IsCancellationRequested)
        {
            await PreviewOutcome.RecordAsync(_db, preview, null, PreviewOutcome.ExpiredReason, now, ct);
            return;
        }

        if (poll.IsFailure)
        {
            if (poll.Error.Type == ErrorType.NotFound)
                await PreviewOutcome.RecordAsync(_db, preview, null, PreviewOutcome.LostReason, now, ct);
            else if (expired)
                await PreviewOutcome.RecordAsync(_db, preview, null, PreviewOutcome.ExpiredReason, now, ct);
            return;
        }

        var job = poll.Value;
        if (job.Status is TranscriptionStatus.Done or TranscriptionStatus.Failed)
            await PreviewOutcome.RecordAsync(_db, preview, job, job.Error, now, ct);
        else if (preview.HiddenUntilClaimed
                     ? now - preview.CreatedAtUtc > PreviewOutcome.HiddenHeldFor
                     : expired)
            await PreviewOutcome.RecordAsync(_db, preview, null,
                preview.HiddenUntilClaimed ? PreviewOutcome.HiddenExpiredReason : PreviewOutcome.ExpiredReason, now, ct);
    }
}

/// <summary>Records how a preview ended, once: the browser's poll and the background follow-up share it.</summary>
public static class PreviewOutcome
{
    /// <summary>The worker no longer knows the job: it restarted under it.</summary>
    public const string LostReason = "The transcription service restarted and lost the preview.";

    /// <summary>No result by the deadline.</summary>
    public const string ExpiredReason = "No result after 30 minutes; the preview was given up on.";

    /// <summary>
    /// Pay per song: how long a hidden preview (<see cref="PreviewJob.HiddenUntilClaimed"/>) the worker still reports queued
    /// or running is waited for. It is read whole in the visitors' lane, behind every account's take, so a busy queue is
    /// not a lost job: it is held as an account's job is (<see cref="TrialUsage.HeldFor"/>), not the 30 minutes of a
    /// thirty-second preview. With no answer from the worker it is still given up at 30 minutes, and at once on its 404.
    /// </summary>
    public static readonly TimeSpan HiddenHeldFor = TrialUsage.HeldFor;

    /// <summary>A hidden preview still not finished at <see cref="HiddenHeldFor"/>.</summary>
    public const string HiddenExpiredReason = "Still not finished after 4 hours; the preview was given up on.";

    /// <summary>
    /// Completes <paramref name="preview"/> from the worker's terminal answer, or as failed when
    /// <paramref name="job"/> is null, logs it, and commits. A no-op on a preview already completed. A pay-per-song
    /// preview (<see cref="PreviewJob.HiddenUntilClaimed"/>) keeps its whole result and free part for the account that
    /// claims it.
    /// </summary>
    public static async Task<bool> RecordAsync(
        IApplicationDbContext db, PreviewJob preview, TranscriptionJobDto? job, string? reason, DateTime now, CancellationToken ct)
    {
        var succeeded = job is { Status: TranscriptionStatus.Done, Result: not null };
        if (!preview.Complete(succeeded, job?.Result?.Source?.Title ?? job?.Source?.Title, now))
            return false;

        if (succeeded && preview.HiddenUntilClaimed)
            preview.KeepResult(
                TranscriptionResultCache.Serialize(job!.Result!), TranscriptionResultCache.SerializeFreePart(job.Result!));
        if (succeeded)
            await ActivityRecorder.FinishAsync(db, preview.JobId, job!.Result!, now, ct);
        else
            await ActivityRecorder.FailAsync(db, preview.JobId, reason, now, ct,
                job?.FailureStage ?? "worker", job?.FailureCode ?? (reason == LostReason ? "job_lost" : "no_answer"));
        await db.SaveChangesAsync(ct);
        return true;
    }
}
