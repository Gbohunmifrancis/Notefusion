using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Preview.Commands;

/// <summary>
/// A signed-in account says "that preview was mine": the conversion event the funnel counts.
/// Idempotent, and tolerant of a job id it has never seen (an old tab) — claiming a preview read before pay per song
/// changes nothing about what the account may do, so there is nothing to refuse. A pay-per-song preview
/// (<see cref="Core.Entities.PreviewJob.HiddenUntilClaimed"/>) becomes the account's take (<see cref="PreviewClaims"/>), and
/// the answer names its job.
/// </summary>
public sealed record ClaimPreviewCommand(string JobId) : IRequest<Result<ClaimedPreviewDto?>>;

/// <summary>The account's job the claimed preview became, read like any of its jobs.</summary>
public sealed record ClaimedPreviewDto(string JobId);

public sealed class ClaimPreviewCommandHandler : IRequestHandler<ClaimPreviewCommand, Result<ClaimedPreviewDto?>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IQuotaGate _gate;
    private readonly IBackingStorage _backing;

    public ClaimPreviewCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IQuotaGate gate, IBackingStorage backing)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _gate = gate;
        _backing = backing;
    }

    public async Task<Result<ClaimedPreviewDto?>> Handle(ClaimPreviewCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var hidden = await _db.PreviewJobs.AsNoTracking()
            .Where(p => p.JobId == request.JobId).Select(p => (bool?)p.HiddenUntilClaimed).FirstOrDefaultAsync(cancellationToken);
        if (hidden is null)
            return Result.Success<ClaimedPreviewDto?>(null);

        if (hidden.Value)
        {
            var job = await PreviewClaims.TakeAsync(_db, _gate, _clock, _backing, request.JobId, userId, cancellationToken);
            return Result.Success<ClaimedPreviewDto?>(job is null ? null : new ClaimedPreviewDto(job.JobId));
        }

        var preview = await _db.PreviewJobs.FirstAsync(p => p.JobId == request.JobId, cancellationToken);
        if (preview.Claim(userId, _clock.UtcNow))
            await _db.SaveChangesAsync(cancellationToken);
        return Result.Success<ClaimedPreviewDto?>(null);
    }
}
