using NoteFusion.Application.Ads;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.GooglePlay;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing.Queries;

/// <summary>
/// The caller's subscription state — the single source of truth the app uses to gate Pro features.
/// Returns an inactive placeholder (rather than NotFound) when the user has never subscribed, so the
/// client has one uniform shape to branch on.
/// </summary>
public sealed record GetMySubscriptionQuery : IRequest<Result<SubscriptionDto>>;

public sealed class GetMySubscriptionQueryHandler : IRequestHandler<GetMySubscriptionQuery, Result<SubscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IDeviceFingerprint _device;
    private readonly IClientIpAddress? _ip;
    private readonly AdsSettings _ads;
    private readonly PricingSettings _pricing;
    private readonly PaystackRenewalSettings? _paystackRenewals;

    public GetMySubscriptionQueryHandler(
        IApplicationDbContext db,
        ICurrentUser currentUser,
        IDateTimeProvider clock,
        IDeviceFingerprint device,
        IClientIpAddress? ip = null,
        AdsSettings? ads = null,
        PricingSettings? pricing = null,
        PaystackRenewalSettings? paystackRenewals = null)
    {
        _paystackRenewals = paystackRenewals;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _device = device;
        _ip = ip;
        _ads = ads ?? new AdsSettings();
        _pricing = pricing ?? new PricingSettings();
    }

    public async Task<Result<SubscriptionDto>> Handle(GetMySubscriptionQuery request, CancellationToken ct)
    {
        var read = await ReadAsync(ct);
        if (read.IsFailure || !_pricing.PayPerSong || _currentUser.UserId is not { } userId)
            return read;
        return await WithPayPerSongAsync(read.Value, userId, ct);
    }

    /// <summary>
    /// Pay per song: what a free account is told about its free take and credits, and the old fields as a shipped app reads
    /// them (a free one a month, the credits as bought songs, no trial). Pro, a choir seat and a gift running are not metered:
    /// they keep every old field as it was and read no more rows.
    /// </summary>
    private async Task<SubscriptionDto> WithPayPerSongAsync(SubscriptionDto dto, Guid userId, CancellationToken ct)
    {
        if (dto.IsActive)
            return dto with { PayPerSong = true, LockedTakesLeftToday = Common.PayPerSong.LockedPerDay };

        var now = _clock.UtcNow;
        var accounts = await TrialUsage.MailboxAccountsAsync(_db, userId, ct);
        var take = await TrialUsage.ReadFreeTakeAsync(_db, userId, _device.Current, now, ct, accounts);
        var credits = await TrialUsage.CountSongCreditsAsync(_db, userId, now, ct);
        var free = take.Available ? 1 : 0;
        return dto with
        {
            PayPerSong = true,
            FreeTakeAvailable = take.Available,
            FreeTakeResetsAtUtc = take.ResetsAtUtc,
            SongCredits = credits.Remaining,
            LockedTakesLeftToday = Math.Max(0, Common.PayPerSong.LockedPerDay - take.LockedToday),
            FreeTranscriptionsRemaining = free,
            FreeTranscriptionsPerWeek = 1,
            FreeResetsAtUtc = take.ResetsAtUtc,
            BoughtTranscriptionsRemaining = credits.Remaining,
            BoughtTranscriptionsTotal = credits.Bought,
            FreeTrialRemaining = 0,
            TrialGenerationsRemaining = free + credits.Remaining,
            TrialGenerationsTotal = 1 + credits.Bought
        };
    }

    private async Task<Result<SubscriptionDto>> ReadAsync(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return BillingErrors.NotAuthenticated;

        // The ceiling is resolved once and fed to both halves of what the app displays.
        var account = await _db.Users
            .Where(u => u.Id == userId)
            .Select(u => new { u.Country, u.FreeHarmonyUsedAtUtc, u.Role, u.IsInternal })
            .FirstOrDefaultAsync(ct);
        var country = account?.Country;

        // Counted by the same helper the submit gate uses, against the same country, so the number the
        // app shows and the number that triggers the paywall cannot drift apart. That includes the
        // device half (a second account on a spent handset sees 0 left, not 3 followed by a refusal), the
        // transcriptions still running, which hold their place until they settle, and the ones bought.
        // The trial shown is the one the submit would give: none from an address other accounts have spent it from.
        // The accounts on this inbox are read once and handed to every count that shares the pool.
        var accounts = await TrialUsage.MailboxAccountsAsync(_db, userId, ct);
        var allowance = await TrialUsage.ReadAsync(_db, userId, _device.Current, country, _clock.UtcNow, ct,
            FreeTrial.HashAddress(_ip?.Current), accounts);
        var total = allowance.Total;
        var remaining = allowance.Remaining;

        var now = _clock.UtcNow;
        var sub = await _db.Subscriptions
            .OrderByDescending(s => s.CurrentPeriodEndUtc)
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var ownPro = sub is not null && sub.IsActiveAt(now);

        // Pro through a choir as well (ProStatus): a singer, or the director, of a choir whose plan runs.
        var choir = await ChoirAccess.FindAsync(_db, userId, now, ct);
        var choirActive = choir is not null && choir.Choir.IsActiveAt(now);
        var isPro = ownPro || choirActive;

        // One free Learn my part session a week, on the weekly free sheet (FreeLearnMyPart): Pro never needs it.
        var freeLearnMyPartAvailable = !isPro && await FreeLearnMyPart.AvailableAsync(_db, userId, now, ct);

        // The song allowance, by the same counts the link submit gate enforces — songs still running
        // included, as the trial pill includes running transcriptions, so the count never shows a song
        // left that the gate would refuse. Every pool the account may draw on: its own, then its choir's.
        int songsTotal, songsRemaining;
        if (isPro)
        {
            var own = ownPro
                ? Math.Max(0, SongCredits.ProMonthlyAllowance - await SongCredits.CountHeldThisMonthAsync(_db, userId, now, ct))
                : 0;
            var pooled = choirActive
                ? Math.Max(0, SongCredits.ChoirMonthlyPool - await SongCredits.CountChoirHeldThisMonthAsync(_db, choir!.Choir.Id, now, ct))
                : 0;
            songsTotal = (ownPro ? SongCredits.ProMonthlyAllowance : 0) + (choirActive ? SongCredits.ChoirMonthlyPool : 0);
            songsRemaining = own + pooled;
        }
        else
        {
            songsTotal = SongCredits.FreePreviews;
            songsRemaining = Math.Max(0, songsTotal - await SongCredits.CountPreviewsUsedAsync(_db, userId, _device.Current, now, ct, accounts));
        }

        var choirName = choirActive ? choir!.Choir.Name : null;
        var choirRole = choirActive ? (choir!.IsDirector ? ChoirAccess.DirectorRole : ChoirAccess.MemberRole) : null;

        // Who bills the choir, told to its director only: a singer has nothing to manage.
        var choirBilling = choir is { IsDirector: true }
            ? await BillingOfAsync(userId, choir.Choir.Provider, GooglePlaySync.ChoirProduct, now, ct)
            : StoreBilling.None;

        // Pro through the choir alone: the membership shown is the choir's plan and period.
        if (!ownPro && choirActive)
        {
            var choirPlan = await _db.Plans.FirstOrDefaultAsync(p => p.Id == choir!.Choir.PlanId, ct);
            return new SubscriptionDto(
                IsActive: true, choirPlan?.Code, SubscriptionStatus.Active, choir!.Choir.CurrentPeriodEndUtc,
                remaining, total, IsLifetime: false, IsGift: false,
                songsRemaining, songsTotal, choirPlan?.Name,
                FreeHarmonyAvailable: false,
                FreeLearnMyPartAvailable: false,
                BoughtTranscriptionsRemaining: allowance.BoughtRemaining,
                BoughtTranscriptionsTotal: allowance.Bought,
                ChoirName: choirName,
                ChoirRole: choirRole,
                ChoirPeriodEndUtc: choir!.Choir.CurrentPeriodEndUtc,
                FreeTranscriptionsRemaining: allowance.FreeRemaining,
                FreeTranscriptionsPerWeek: allowance.Free,
                FreeResetsAtUtc: allowance.FreeResetsAtUtc,
                BilledThrough: choirBilling.BilledThrough,
                AutoRenews: choirBilling.AutoRenews,
                PaymentIssue: choirBilling.PaymentIssue,
                StoreProductId: choirBilling.StoreProductId,
                RenewsOnUtc: choirBilling.RenewsOnUtc);
        }

        // Banner ads for a free account (Ads/AppAds): decided here, where Pro and the trial are already known.
        // Pay per song has no trial: it counts as spent for every account, so a free account is shown ads at once.
        bool AdsFor(bool pro) => account is not null
            && AppAds.Show(_ads, pro, _pricing.PayPerSong ? 0 : allowance.TrialRemaining, account.Role);

        string? RewardedUnit() => string.IsNullOrWhiteSpace(_ads.AndroidRewardedUnitId) ? null : _ads.AndroidRewardedUnitId.Trim();
        // One unit per placement, so AdMob reports each apart; a banner placement without its own shows the shared one.
        string? Unit(string? own, string? fallback = null)
            => !string.IsNullOrWhiteSpace(own) ? own.Trim() : string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
        string? PracticeUnit() => string.IsNullOrWhiteSpace(_ads.AndroidPracticeRewardedUnitId) ? null : _ads.AndroidPracticeRewardedUnitId.Trim();
        // The fast-lane ad ("Watch an ad · fast lane") plays its own unit, else the practice unit: how many are left, beside it only.
        string? FastLaneUnit() => string.IsNullOrWhiteSpace(_ads.AndroidFastLaneRewardedUnitId)
            ? PracticeUnit() : _ads.AndroidFastLaneRewardedUnitId.Trim();
        async Task<int?> FastLaneLeft(string? fastUnit)
            => fastUnit is null ? null : await FastLaneAds.LeftAsync(_db, userId, now, ct);

        if (sub is null)
        {
            var showAds = AdsFor(pro: false);
            var practiceUnit = showAds ? PracticeUnit() : null;
            var fastUnit = showAds ? FastLaneUnit() : null;
            return new SubscriptionDto(
                IsActive: false, PlanCode: null, Status: null, CurrentPeriodEndUtc: null,
                TrialGenerationsRemaining: remaining, TrialGenerationsTotal: total,
                IsLifetime: false, IsGift: false,
                SongCreditsRemaining: songsRemaining, SongCreditsTotal: songsTotal,
                FreeHarmonyAvailable: account is { FreeHarmonyUsedAtUtc: null },
                FreeLearnMyPartAvailable: freeLearnMyPartAvailable,
                BoughtTranscriptionsRemaining: allowance.BoughtRemaining,
                BoughtTranscriptionsTotal: allowance.Bought,
                ChoirPeriodEndUtc: choir?.Choir.CurrentPeriodEndUtc,
                FreeTranscriptionsRemaining: allowance.FreeRemaining,
                FreeTranscriptionsPerWeek: allowance.Free,
                FreeResetsAtUtc: allowance.FreeResetsAtUtc,
                FreeTrialRemaining: allowance.TrialRemaining,
                FreeTrialTotal: FreeTrial.Transcriptions,
                // A director whose Google Play choir plan is on hold is told so, though nothing is running.
                PaymentIssue: choirBilling.PaymentIssue,
                StoreProductId: choirBilling.PaymentIssue is null ? null : choirBilling.StoreProductId,
                BilledThrough: choirBilling.PaymentIssue is null ? null : choirBilling.BilledThrough,
                ShowAds: showAds,
                AdBannerUnitId: showAds ? _ads.AndroidBannerUnitId : null,
                AdRewardedUnitId: showAds ? RewardedUnit() : null,
                AdPracticeUnitId: practiceUnit,
                FastLaneAdsLeft: await FastLaneLeft(fastUnit),
                AdFastLaneUnitId: fastUnit,
                AdTabBannerUnitId: showAds ? Unit(_ads.AndroidTabBannerUnitId, _ads.AndroidBannerUnitId) : null,
                AdHymnBannerUnitId: showAds ? Unit(_ads.AndroidHymnBannerUnitId, _ads.AndroidBannerUnitId) : null,
                AdNativeUnitId: showAds ? Unit(_ads.AndroidNativeUnitId) : null,
                AdRewardedInterstitialUnitId: showAds ? Unit(_ads.AndroidRewardedInterstitialUnitId) : null);
        }

        var plan = await _db.Plans.FirstOrDefaultAsync(p => p.Id == sub.PlanId, ct);
        var billing = await BillingOfAsync(userId, sub.Provider, GooglePlaySync.ProProduct, now, ct);
        // A lapsed membership, paid or a gift, is a free account and shown ads like any other.
        var memberAds = !isPro && AdsFor(pro: false);
        var memberPracticeUnit = memberAds ? PracticeUnit() : null;
        var memberFastUnit = memberAds ? FastLaneUnit() : null;

        return new SubscriptionDto(
            isPro, plan?.Code, sub.Status, sub.CurrentPeriodEndUtc,
            remaining, total, sub.IsLifetime, sub.IsGift,
            songsRemaining, songsTotal, plan?.Name,
            FreeHarmonyAvailable: !isPro && account is { FreeHarmonyUsedAtUtc: null },
            FreeLearnMyPartAvailable: freeLearnMyPartAvailable,
            BoughtTranscriptionsRemaining: allowance.BoughtRemaining,
            BoughtTranscriptionsTotal: allowance.Bought,
            ChoirName: choirName,
            ChoirRole: choirRole,
            ChoirPeriodEndUtc: choir?.Choir.CurrentPeriodEndUtc,
            FreeTranscriptionsRemaining: allowance.FreeRemaining,
            FreeTranscriptionsPerWeek: allowance.Free,
            FreeResetsAtUtc: allowance.FreeResetsAtUtc,
            FreeTrialRemaining: isPro ? 0 : allowance.TrialRemaining,
            FreeTrialTotal: FreeTrial.Transcriptions,
            BilledThrough: billing.BilledThrough,
            AutoRenews: billing.AutoRenews,
            PaymentIssue: billing.PaymentIssue,
            StoreProductId: billing.StoreProductId,
            RenewsOnUtc: billing.RenewsOnUtc,
            ShowAds: memberAds,
            AdBannerUnitId: memberAds ? _ads.AndroidBannerUnitId : null,
            AdRewardedUnitId: memberAds ? RewardedUnit() : null,
            AdPracticeUnitId: memberPracticeUnit,
            FastLaneAdsLeft: await FastLaneLeft(memberFastUnit),
            AdFastLaneUnitId: memberFastUnit,
            AdTabBannerUnitId: memberAds ? Unit(_ads.AndroidTabBannerUnitId, _ads.AndroidBannerUnitId) : null,
            AdHymnBannerUnitId: memberAds ? Unit(_ads.AndroidHymnBannerUnitId, _ads.AndroidBannerUnitId) : null,
            AdNativeUnitId: memberAds ? Unit(_ads.AndroidNativeUnitId) : null,
            AdRewardedInterstitialUnitId: memberAds ? Unit(_ads.AndroidRewardedInterstitialUnitId) : null);
    }

    /// <summary>
    /// Who bills a membership. Google Play's is read off the account's live token for the product (the one whose
    /// access runs latest): whether Google will charge again, and a renewal it could not take.
    /// </summary>
    private async Task<StoreBilling> BillingOfAsync(
        Guid userId, PaymentProvider? provider, string productId, DateTime now, CancellationToken ct)
    {
        if (provider is null)
            return StoreBilling.None;
        if (provider != PaymentProvider.GooglePlay)
        {
            // Bought on the website: renewing by itself only while a Bachs subscription of this kind will charge again.
            var choir = productId == GooglePlaySync.ChoirProduct;
            var renewing = await BachsRenewals.RenewingAsync(_db, userId, choir, ct);
            if (renewing is not null)
                return new StoreBilling("web", true, renewing.HasPaymentIssue ? "retrying" : null, null, renewing.NextBilledAtUtc);

            // A naira plan renewing on its saved card: charged ChargeAhead before the membership ends.
            var card = await PaystackRenewals.RenewingAsync(_db, _paystackRenewals, userId, choir, ct);
            if (card is null)
                return new StoreBilling("web", false, null, null);
            var end = await PaystackRenewals.MembershipEndAsync(_db, userId, choir, ct);
            return new StoreBilling("web", true, card.HasPaymentIssue ? "retrying" : null, null,
                end is { } e ? e - PaystackRenewals.ChargeAhead : null);
        }

        var token = await _db.GooglePlayPurchases.AsNoTracking()
            .Where(p => p.UserId == userId && p.ProductId == productId && p.ReplacedByToken == null)
            .OrderByDescending(p => p.ExpiryUtc)
            .FirstOrDefaultAsync(ct);
        if (token is null)
            return new StoreBilling("googlePlay", false, null, productId);

        var issue = token.State switch
        {
            GooglePlaySync.StateGrace => "grace",
            GooglePlaySync.StateOnHold => "hold",
            _ => null
        };
        var renews = token.AutoRenewing && GooglePlaySync.IsEntitledState(token.State) && token.ExpiryUtc > now;
        return new StoreBilling("googlePlay", renews, issue, productId);
    }

    private sealed record StoreBilling(
        string? BilledThrough, bool AutoRenews, string? PaymentIssue, string? StoreProductId, DateTime? RenewsOnUtc = null)
    {
        public static readonly StoreBilling None = new(null, false, null, null);
    }
}
