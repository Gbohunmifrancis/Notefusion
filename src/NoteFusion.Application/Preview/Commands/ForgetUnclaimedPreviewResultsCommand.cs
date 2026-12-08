using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Preview.Commands;

/// <summary>
/// Pay per song: clears the result and free part a hidden website preview kept for the account that would claim it, once
/// it has gone unclaimed <see cref="PreviewJob.KeepUnclaimedResultFor"/> after it settled. The row stays: the preview limits,
/// the funnel and the counts read it. Run by the retention sweep; answers how many were cleared.
/// </summary>
public sealed record ForgetUnclaimedPreviewResultsCommand : IRequest<Result<int>>;

public sealed class ForgetUnclaimedPreviewResultsCommandHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<ForgetUnclaimedPreviewResultsCommand, Result<int>>
{
    public async Task<Result<int>> Handle(ForgetUnclaimedPreviewResultsCommand request, CancellationToken ct)
    {
        var before = clock.UtcNow - PreviewJob.KeepUnclaimedResultFor;
        var cleared = await db.PreviewJobs
            .Where(p => p.HiddenUntilClaimed && p.ClaimedJobId == null && p.CompletedAtUtc < before
                        && (p.ResultJson != null || p.FreePartJson != null))
            .ExecuteUpdateAsync(u => u
                .SetProperty(p => p.ResultJson, (string?)null)
                .SetProperty(p => p.FreePartJson, (string?)null), ct);
        return cleared;
    }
}
