using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Analytics.Queries;

/// <summary>
/// The console's Notes page for a window (default the last 30 days). Numbers only: no conversation text, title or answer is read.
/// </summary>
/// <param name="From">Inclusive start date (WAT). Null means <paramref name="To"/> minus 30 days.</param>
/// <param name="To">Inclusive end date (WAT). Null means now.</param>
public sealed record GetAssistantAnalyticsQuery(DateTime? From = null, DateTime? To = null)
    : IRequest<Result<AssistantAnalyticsDto>>;

/// <param name="CostPerCreditUsd">Cost over credits charged; null when none were charged.</param>
/// <param name="CostNote">What the cost leaves out.</param>
public sealed record AssistantAnalyticsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    int Conversations,
    int TurnsAnswered,
    int TurnsFailed,
    int CreditsCharged,
    int PacksBought,
    decimal CostUsd,
    decimal? CostPerCreditUsd,
    string CostNote,
    IReadOnlyList<AssistantCountDto> Failures,
    IReadOnlyList<AssistantCountDto> Tools,
    AssistantProposalsDto Proposals,
    IReadOnlyList<AssistantDayDto> Days);

public sealed record AssistantCountDto(string Key, int Count);

public sealed record AssistantProposalsDto(int Offered, int Applied, int Dismissed);

public sealed record AssistantDayDto(
    DateOnly Date, int Conversations, int Answered, int Failed, int FreeCredits, int ProCredits, int BoughtCredits, int Packs);

public sealed class GetAssistantAnalyticsQueryHandler : IRequestHandler<GetAssistantAnalyticsQuery, Result<AssistantAnalyticsDto>>
{
    private const int DefaultWindowDays = 30;
    public const string CostNoteText = "Excludes the occasional summary of long conversations.";

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly AssistantSettings _settings;

    public GetAssistantAnalyticsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, AssistantSettings settings)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
    }

    public async Task<Result<AssistantAnalyticsDto>> Handle(GetAssistantAnalyticsQuery request, CancellationToken ct)
    {
        var rangeResult = AnalyticsRange.Create(request.From, request.To, DefaultWindowDays, _clock.UtcNow);
        if (rangeResult.IsFailure)
            return rangeResult.Error;
        var range = rangeResult.Value;

        // Deleted conversations' turns still count: only the text is gone, and it is never selected here.
        var turns = await _db.AssistantTurns.AsNoTracking()
            .Where(t => t.CreatedAtUtc >= range.FromUtc && t.CreatedAtUtc < range.ToUtc)
            .Select(t => new
            {
                t.Status, t.Pool, t.CreditsCharged, t.ErrorCode, t.ToolsUsed, t.CreatedAtUtc,
                t.InputTokens, t.OutputTokens, t.CacheReadTokens, t.CacheWriteTokens,
            })
            .ToListAsync(ct);
        var conversations = await _db.AssistantConversations.AsNoTracking()
            .Where(c => c.CreatedAtUtc >= range.FromUtc && c.CreatedAtUtc < range.ToUtc)
            .Select(c => c.CreatedAtUtc).ToListAsync(ct);
        var packs = await _db.LedgerEntries.AsNoTracking()
            .Where(e => e.Reason == LedgerEntryReason.AssistantCredits && e.Direction == LedgerDirection.Credit
                        && e.CreatedAtUtc >= range.FromUtc && e.CreatedAtUtc < range.ToUtc)
            .Select(e => e.CreatedAtUtc).ToListAsync(ct);
        var proposals = await _db.AssistantProposals.AsNoTracking()
            .Where(p => p.CreatedAtUtc >= range.FromUtc && p.CreatedAtUtc < range.ToUtc)
            .Select(p => p.Status).ToListAsync(ct);

        var answered = turns.Where(t => t.Status == AssistantTurnStatus.Answered).ToList();
        var failed = turns.Where(t => t.Status == AssistantTurnStatus.Failed).ToList();
        var credits = turns.Sum(t => t.CreditsCharged);

        const decimal million = 1_000_000m;
        var cost = turns.Sum(t =>
            (t.InputTokens * _settings.InputUsdPerMTok
             + t.OutputTokens * _settings.OutputUsdPerMTok
             + t.CacheReadTokens * _settings.CacheReadUsdPerMTok
             + t.CacheWriteTokens * _settings.CacheWriteUsdPerMTok) / million);

        var failures = failed
            .GroupBy(t => string.IsNullOrEmpty(t.ErrorCode) ? "unknown" : t.ErrorCode!)
            .Select(g => new AssistantCountDto(g.Key, g.Count()))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        var tools = turns
            .SelectMany(t => t.ToolsUsed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .GroupBy(n => n)
            .Select(g => new AssistantCountDto(g.Key, g.Count()))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();

        var days = new List<AssistantDayDto>();
        var first = AnalyticsRange.LocalDateOf(range.FromUtc);
        var last = AnalyticsRange.LocalDateOf(range.ToUtc.AddTicks(-1));
        for (var d = first; d <= last; d = d.AddDays(1))
        {
            var onDay = turns.Where(t => AnalyticsRange.LocalDateOf(t.CreatedAtUtc) == d).ToList();
            int Credits(AssistantCreditPool pool) => onDay.Where(t => t.Pool == pool).Sum(t => t.CreditsCharged);
            days.Add(new AssistantDayDto(
                d,
                conversations.Count(c => AnalyticsRange.LocalDateOf(c) == d),
                onDay.Count(t => t.Status == AssistantTurnStatus.Answered),
                onDay.Count(t => t.Status == AssistantTurnStatus.Failed),
                Credits(AssistantCreditPool.Free), Credits(AssistantCreditPool.Pro), Credits(AssistantCreditPool.Bought),
                packs.Count(p => AnalyticsRange.LocalDateOf(p) == d)));
        }

        return new AssistantAnalyticsDto(
            range.FromUtc, range.ToUtc,
            conversations.Count, answered.Count, failed.Count, credits, packs.Count,
            Math.Round(cost, 4), credits == 0 ? null : Math.Round(cost / credits, 4), CostNoteText,
            failures, tools,
            new AssistantProposalsDto(
                proposals.Count,
                proposals.Count(s => s == AssistantProposalStatus.Applied),
                proposals.Count(s => s == AssistantProposalStatus.Dismissed)),
            days);
    }
}
