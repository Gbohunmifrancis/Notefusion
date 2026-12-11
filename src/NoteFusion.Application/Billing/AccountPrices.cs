using NoteFusion.Application.Common;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Billing;

/// <summary>
/// The prices an account is offered (<see cref="PlanEligibility"/>: its country's set, the standard dollar set when
/// unknown), the cheapest of each on sale, said as <see cref="PaymentPushCopy.Money"/> says them ("₦1,500", "$1.99");
/// null for one not on sale to it. Words only: what the founder's note and Home's tips quote.
/// </summary>
/// <param name="ProMonthly">Pro by the month.</param>
/// <param name="Song">One song (a <see cref="BillingInterval.Single"/> plan buying one).</param>
/// <param name="Pack">A pack of songs (a single plan buying more than one), sold only while pay per song is on.</param>
public sealed record AccountPrices(string? ProMonthly, string? Song, string? Pack)
{
    public static async Task<AccountPrices> ReadAsync(IApplicationDbContext db, Guid userId, CancellationToken ct, PricingSettings? pricing = null)
    {
        var country = await db.Users.Where(u => u.Id == userId).Select(u => u.Country).FirstOrDefaultAsync(ct);
        var plans = (await db.Plans.AsNoTracking()
                .Where(p => p.IsActive && p.ChoirSeats == null
                            && (p.Interval == BillingInterval.Monthly || p.Interval == BillingInterval.Single))
                .Select(p => new { p.Code, p.Currency, p.AmountMinor, p.Interval, p.Songs })
                .ToListAsync(ct))
            .Where(p => PlanEligibility.IsOffered(p.Code, p.Currency, country, pricing))
            .ToList();
        string? Cheapest(BillingInterval interval, Func<int, bool> songs) => plans
            .Where(p => p.Interval == interval && songs(p.Songs))
            .OrderBy(p => p.AmountMinor).Select(p => PaymentPushCopy.Money(p.AmountMinor, p.Currency)).FirstOrDefault();
        return new AccountPrices(
            Cheapest(BillingInterval.Monthly, _ => true),
            Cheapest(BillingInterval.Single, n => n == 1),
            Cheapest(BillingInterval.Single, n => n > 1));
    }
}
