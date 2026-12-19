using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Carols;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing.Queries;

/// <summary>
/// Lists the plans this caller may buy, cheapest first. Filtered by region (<see cref="PlanEligibility"/>): a
/// Nigerian account sees the naira plans, an account in a regional market the regional dollar plans, anyone
/// else the standard dollar plans, and an account with no known country the naira and standard dollar plans.
/// Hiding is only half of it; <see cref="Commands.InitiateCheckoutCommandHandler"/> re-checks the same rule,
/// because this list is advice and the checkout is the decision.
/// </summary>
/// <param name="Choir">
/// The choir plans instead of the individual ones. Listed apart (<c>GET api/billing/plans/choir</c>) because
/// app builds already in people's hands render every plan in the main list as a Pro option.
/// </param>
/// <param name="Single">
/// The one-song purchase (<see cref="BillingInterval.Single"/>) instead of the Pro plans, and never to a Pro
/// member. Listed apart (<c>GET api/billing/plans/single</c>) for the same reason: an older web page or app
/// build labels any plan in the main list that is not yearly "Monthly … a month", so a one-song purchase
/// there reads as a month of Pro.
/// </param>
/// <param name="Notes">
/// The Notes pack (<see cref="BillingInterval.NotesPack"/>, 100 Notes credits) instead of the Pro plans, and only to a Pro
/// member (<see cref="ProStatus"/>). Listed apart (<c>GET api/billing/plans/notes</c>) for the same reason, and never in
/// any other list.
/// </param>
/// <param name="Carols">
/// The Christmas carol pack (<see cref="BillingInterval.CarolPack"/>) instead of the Pro plans, and only to an account that
/// does not have every carol already (<see cref="CarolAccess"/>). Listed apart (<c>GET api/billing/plans/carols</c>).
/// </param>
/// <param name="Packs">
/// With <paramref name="Single"/>: the song packs too (a Single plan of more than one song, the five-song pack). Only a
/// client that asks (<c>GET api/billing/plans/single?packs=true</c>) is shown them: builds already in people's hands label
/// every plan in that list "Just this song", so a pack there would read as a second one. Its checkout is open either way.
/// </param>
public sealed record GetPlansQuery(bool Choir = false, bool Single = false, bool Notes = false, bool Carols = false, bool Packs = false)
    : IRequest<Result<IReadOnlyList<PlanDto>>>;

public sealed class GetPlansQueryHandler : IRequestHandler<GetPlansQuery, Result<IReadOnlyList<PlanDto>>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IBachsSubscriptions? _bachs;

    private readonly PricingSettings? _pricing;
    private readonly PaystackRenewalSettings? _paystackRenewals;
    private readonly BachsOpaySettings? _bachsOpay;

    public GetPlansQueryHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IBachsSubscriptions? bachs = null,
        PricingSettings? pricing = null, PaystackRenewalSettings? paystackRenewals = null, BachsOpaySettings? bachsOpay = null)
    {
        _bachsOpay = bachsOpay;
        _pricing = pricing;
        _paystackRenewals = paystackRenewals;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _bachs = bachs;
    }

    public async Task<Result<IReadOnlyList<PlanDto>>> Handle(GetPlansQuery request, CancellationToken ct)
    {
        // The account's stored country, not the country of whoever is asking right now: the offer must stay
        // put when a user travels. Null for an anonymous caller, which is offered what an account with no
        // resolved country gets: naira and the standard dollar set.
        var country = _currentUser.UserId is { } userId
            ? await _db.Users.Where(u => u.Id == userId).Select(u => u.Country).FirstOrDefaultAsync(ct)
            : null;

        // A member has every transcription already, so the one-song purchase is not offered to them.
        if (request.Single && _currentUser.UserId is { } member && await ProStatus.IsProAsync(_db, _clock, member, ct))
            return Array.Empty<PlanDto>();

        // Notes packs are Pro's alone: nobody else is offered one (the checkout refuses them too).
        var notes = request.Notes && !request.Choir && !request.Single;
        if (notes && (_currentUser.UserId is not { } buyer || !await ProStatus.IsProAsync(_db, _clock, buyer, ct)))
            return Array.Empty<PlanDto>();

        // The carol pack is for an account without every carol: never a visitor (it is bought signed in), Pro or an owner.
        var carols = request.Carols && !request.Choir && !request.Single && !notes;
        if (carols && (_currentUser.UserId is not { } carolBuyer
                       || CarolAccess.HasEveryCarol(await CarolAccess.ForAsync(_db, _clock, carolBuyer, ct))))
            return Array.Empty<PlanDto>();

        var plans = await _db.Plans
            .Where(p => p.IsActive && (p.ChoirSeats != null) == request.Choir)
            // Each list holds one kind of plan: the main and choir lists never carry the one-song purchase or a Notes pack.
            .Where(p => (p.Interval == BillingInterval.Single) == (request.Single && !request.Choir))
            .Where(p => (p.Interval == BillingInterval.NotesPack) == notes)
            .Where(p => (p.Interval == BillingInterval.CarolPack) == carols)
            .Where(p => p.Interval != BillingInterval.Single || p.Songs == 1 || request.Packs)
            .OrderBy(p => p.AmountMinor)
            .Select(p => new PlanDto(p.Id, p.Code, p.Name, p.AmountMinor, p.Currency, p.Interval, p.ChoirSeats, null, false, p.Songs))
            .ToListAsync(ct);

        // Filtered here rather than in the query: the rule is a shared predicate the checkout handler also
        // calls, and duplicating it as EF-translatable SQL is how the two ends drift apart. The plans table
        // holds a handful of rows.
        return plans
            .Where(p => PlanEligibility.IsOffered(p.Code, p.Currency, country, _pricing))
            .Select(p => p.WithSongs() with
            {
                // "Renew automatically" on the website: said per plan, the checkout decides again.
                AutoRenew = (_bachs is not null && BachsRenewals.Offered(p.Code, p.Currency, p.Interval, _bachs)
                             || PaystackRenewals.Offered(p.Currency, p.Interval, _paystackRenewals)),
                // "Pay with OPay" on the website's naira plans: said per plan, the checkout decides again.
                PayWithOpay = BachsOpay.Offered(p.Currency, p.AmountMinor, _bachsOpay)
            })
            .ToList();
    }
}
