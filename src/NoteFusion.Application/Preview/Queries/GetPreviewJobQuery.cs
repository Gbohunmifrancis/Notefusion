using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Preview.Commands;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Preview.Queries;

/// <summary>
/// Polls an anonymous preview. Only a job id this API minted as a preview answers here — a
/// stranger's real job id gets NotFound — and the result is handed over as a free account would
/// see it: notes, solfa and staff, no MIDI, no parts. Pay per song (<see cref="Core.Entities.PreviewJob.HiddenUntilClaimed"/>):
/// how far it has got and nothing of the sheet, which waits for the account that claims it (<c>Hidden</c>).
/// </summary>
public sealed record GetPreviewJobQuery(string JobId) : IRequest<Result<TranscriptionJobDto>>;

public sealed class GetPreviewJobQueryHandler : IRequestHandler<GetPreviewJobQuery, Result<TranscriptionJobDto>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IQuotaGate? _gate;
    private readonly IBackingStorage? _backing;

    public GetPreviewJobQueryHandler(
        ITranscriptionApi api, IApplicationDbContext db, IDateTimeProvider clock, IQuotaGate? gate = null, IBackingStorage? backing = null)
    {
        _gate = gate;
        _backing = backing;
        _api = api;
        _db = db;
        _clock = clock;
    }

    public async Task<Result<TranscriptionJobDto>> Handle(GetPreviewJobQuery request, CancellationToken cancellationToken)
    {
        var preview = await _db.PreviewJobs.FirstOrDefaultAsync(p => p.JobId == request.JobId, cancellationToken);
        if (preview is null)
            return TranscriptionErrors.JobNotFound;

        var result = await _api.GetJobAsync(request.JobId, cancellationToken);
        if (result.IsFailure)
        {
            // The worker does not know a preview that never ended: it restarted under it. Recorded as failed,
            // so it stops counting as running, and the browser is told plainly instead of polling a 404.
            if (result.Error.Type == ErrorType.NotFound && preview.CompletedAtUtc is null)
            {
                await PreviewOutcome.RecordAsync(_db, preview, null, PreviewOutcome.LostReason, _clock.UtcNow, cancellationToken);
                return new TranscriptionJobDto(request.JobId, TranscriptionStatus.Failed, 0, null,
                    "The transcription service restarted while working on this, so the preview was lost. Create a free account to try it again.",
                    ErrorCode: Core.Entities.TranscriptionJob.LostCode, Hidden: preview.HiddenUntilClaimed ? true : null);
            }
            return result;
        }

        var job = result.Value;
        if (job.Status is TranscriptionStatus.Done or TranscriptionStatus.Failed)
            await PreviewOutcome.RecordAsync(_db, preview, job, job.Error, _clock.UtcNow, cancellationToken);
        if (preview.HiddenUntilClaimed)
        {
            await PreviewClaims.FileIfClaimedAsync(_db, _gate, _clock, _backing, preview, cancellationToken);
            return new TranscriptionJobDto(job.JobId, job.Status, job.Progress, null, job.Error, job.Stage,
                QueuePosition: job.QueuePosition, ErrorCode: job.ErrorCode, Hidden: true);
        }
        return job.Result is null ? job : job with { Result = ProGate.ForFree(job.Result) };
    }
}
