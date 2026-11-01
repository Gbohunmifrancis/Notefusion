using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing.Queries;

/// <summary>
/// The total revenue balance, derived by summing the immutable ledger — never read from a stored
/// column, so it cannot drift from the entries that justify it. Admin-only (wired at the controller).
/// Entries are in more than one currency (NGN and USD plans), so the balance is kept per currency and never
/// added across them: <see cref="LedgerBalanceDto.BalanceMinor"/> is the oldest entry's currency only, and
/// <see cref="LedgerBalanceDto.ByCurrency"/> holds every currency.
/// </summary>
public sealed record GetLedgerBalanceQuery : IRequest<Result<LedgerBalanceDto>>;

public sealed class GetLedgerBalanceQueryHandler : IRequestHandler<GetLedgerBalanceQuery, Result<LedgerBalanceDto>>
{
    private readonly IApplicationDbContext _db;

    public GetLedgerBalanceQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<LedgerBalanceDto>> Handle(GetLedgerBalanceQuery request, CancellationToken ct)
    {
        var rows = await _db.LedgerEntries
            .GroupBy(e => e.Currency)
            .Select(g => new
            {
                Currency = g.Key,
                Sum = g.Sum(e => e.Direction == Core.Enums.LedgerDirection.Credit ? e.AmountMinor : -e.AmountMinor)
            })
            .ToListAsync(ct);
        var byCurrency = rows
            .GroupBy(r => r.Currency.ToUpperInvariant())
            .Select(g => new CurrencyBalanceDto(g.Key, g.Sum(r => r.Sum)))
            .OrderBy(b => b.Currency)
            .ToList();

        var currency = (await _db.LedgerEntries
            .OrderBy(e => e.CreatedAtUtc)
            .Select(e => e.Currency)
            .FirstOrDefaultAsync(ct) ?? "USD").ToUpperInvariant();
        var balance = byCurrency.FirstOrDefault(b => b.Currency == currency)?.BalanceMinor ?? 0;

        return new LedgerBalanceDto(balance, currency, byCurrency);
    }
}
