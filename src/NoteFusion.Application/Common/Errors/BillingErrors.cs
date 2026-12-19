using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

/// <summary>Billing/payment error codes (module: billing).</summary>
public static class BillingErrors
{
    public static readonly Error PlanNotFound =
        Error.NotFound("BILLING_PLAN_NOT_FOUND", "That plan does not exist or is no longer offered.");

    /// <summary>
    /// The plan exists, but not for this account's region. Deliberately distinct from
    /// <see cref="PlanNotFound"/>: a client that never showed the plan cannot have produced this by accident,
    /// so it means either a stale paywall or someone posting an id they were not given — and those want
    /// different follow-ups.
    /// </summary>
    public static readonly Error PlanNotAvailableInRegion =
        Error.Forbidden("BILLING_PLAN_NOT_AVAILABLE_IN_REGION",
            "That plan is not available in your region. Please choose one of the plans shown to you.");

    public static readonly Error CurrencyUnsupported =
        Error.Failure("BILLING_CURRENCY_UNSUPPORTED", "No payment provider is available for this currency.");

    public static readonly Error ProviderNotConfigured =
        Error.Failure("BILLING_PROVIDER_NOT_CONFIGURED", "The selected payment provider is not configured.");

    /// <summary>
    /// The payment page could not be opened. Deliberately says nothing about why: the provider's own
    /// reason (an error code, an HTTP status, an account setting) is for the log and the transaction row,
    /// never for the customer's screen.
    /// </summary>
    public static readonly Error GatewayInitiationFailed =
        Error.Network("BILLING_GATEWAY_INITIATION_FAILED",
            "We couldn't open the payment page just now. Please try again in a minute.");

    public static readonly Error WebhookEventNotFound =
        Error.NotFound("BILLING_WEBHOOK_EVENT_NOT_FOUND", "The webhook event was not found.");

    public static readonly Error TransactionNotFound =
        Error.NotFound("BILLING_TRANSACTION_NOT_FOUND", "No payment matches the webhook reference.");

    /// <summary>No checkout of the caller's has that reference (another account's reads the same).</summary>
    public static readonly Error CheckoutNotFound =
        Error.NotFound("BILLING_CHECKOUT_NOT_FOUND", "That checkout was not found.");

    public static readonly Error SubscriptionNotFound =
        Error.NotFound("BILLING_SUBSCRIPTION_NOT_FOUND", "That subscription no longer exists.");

    public static readonly Error VerificationMismatch =
        Error.Conflict("BILLING_VERIFICATION_MISMATCH",
            "The provider's amount or currency did not match the payment; not fulfilling.");

    public static Error VerificationMismatchDetail(long expectedAmount, string expectedCurrency, long actualAmount, string actualCurrency, string? raw = null) =>
        Error.Conflict("BILLING_VERIFICATION_MISMATCH",
            $"The provider's amount or currency did not match the payment; not fulfilling. Expected {expectedAmount} {expectedCurrency}, received {actualAmount} '{actualCurrency}'.");

    public static readonly Error NotAuthenticated =
        Error.Unauthorized("BILLING_NOT_AUTHENTICATED", "You must be signed in to do that.");

    public static readonly Error NoActiveSubscription =
        Error.NotFound("BILLING_NO_ACTIVE_SUBSCRIPTION", "You do not have an active subscription to cancel.");

    /// <summary>Lifetime access was bought outright; there is nothing more to buy.</summary>
    public static readonly Error AlreadyLifetime =
        Error.Conflict("BILLING_ALREADY_LIFETIME", "You have lifetime Pro, so there is nothing more to buy.");

    public static readonly Error LifetimeNotCancelable =
        Error.Failure("BILLING_LIFETIME_NOT_CANCELABLE",
            "Lifetime access was bought outright, so there is nothing to cancel.");

    /// <summary>
    /// Takes the allowance that was actually enforced, because it is regional — naming a global number here
    /// would contradict the count the trial pill had been showing that user all along.
    /// </summary>
    /// <summary>A Pro account has used this month's song allowance; the number named is the one enforced.</summary>
    public static Error SongCreditsExhausted(int allowance) =>
        Error.Forbidden("BILLING_SONG_CREDITS_EXHAUSTED",
            $"You have transcribed all {allowance} of this month's songs. Your allowance resets next month.");

    /// <summary>
    /// A choir's shared monthly pool is spent (or held by songs still running). Same code as
    /// <see cref="SongCreditsExhausted"/>, so the clients treat it the same way.
    /// </summary>
    public static Error ChoirSongsExhausted(int pool) =>
        Error.Forbidden("BILLING_SONG_CREDITS_EXHAUSTED",
            $"Your choir has transcribed all {pool} of this month's songs. The choir's songs reset next month.");

    /// <summary>
    /// A Pro account already has <paramref name="max"/> songs running. Songs take the worker's fast lane, so
    /// one account starting many at once would hold every other subscriber up behind it.
    /// </summary>
    public static Error SongsInProgress(int max) =>
        Error.Conflict("BILLING_SONGS_IN_PROGRESS",
            $"You have {max} songs in progress. Wait for one to finish, then try again.");

    /// <summary>
    /// A free account has had its one song preview and has no bought transcription left; a whole song takes
    /// one bought transcription, or Pro.
    /// </summary>
    public static readonly Error SongPreviewUsed =
        Error.Forbidden("BILLING_SONG_PREVIEW_USED",
            "You have used your free song preview. Buy just this song, or upgrade to Pro to transcribe full songs from a link.");

    /// <summary>
    /// This week's free transcriptions are spent, bought transcriptions included. Takes both numbers that were
    /// actually enforced, so the refusal agrees with the count the app had been showing, and says when the free
    /// ones come back (<paramref name="resetsAtUtc"/>, <see cref="FreeTier.NextReset"/>) in the account's own
    /// <paramref name="timeZone"/>, or in UTC when none is known (<see cref="FreeTier.ResetWhen"/>).
    /// </summary>
    public static Error FreeTierLimitReached(int free, int bought, DateTime resetsAtUtc, string? timeZone)
    {
        var back = FreeTier.ResetWhen(resetsAtUtc, timeZone);
        return Error.Forbidden("BILLING_FREE_TIER_LIMIT",
            (free == 1
                ? bought > 0
                    ? $"You've used this week's free transcription and the {bought} extra you had. The free one comes back on {back}. "
                    : $"You've used this week's free transcription. It comes back on {back}. "
                : bought > 0
                    ? $"You've used this week's {free} free transcriptions and the {bought} extra you had. The free ones come back on {back}. "
                    : $"You've used this week's {free} free transcriptions. They come back on {back}. ")
            + "Buy just this song, or upgrade to Pro for unlimited transcriptions.");
    }

    /// <summary>
    /// Pay per song: an unlock tapped with no song credit left. The clients answer it with the one song and the pack.
    /// </summary>
    public static readonly Error NoSongCredits =
        Error.Forbidden("BILLING_NO_SONG_CREDITS", "Buy this song to unlock it.");

    /// <summary>
    /// Pay per song: a checkout named a take to unlock that is open already (unlocked, whole or rough) or from before pay
    /// per song. Refused before any row is written, so nobody pays to open what they can already see.
    /// </summary>
    public static readonly Error SongNotLocked =
        Error.Conflict("SONG_NOT_LOCKED", "This song is already unlocked. There is nothing more to pay for it.");

    /// <summary>
    /// Pay per song: a free account whose month's free part is used has sent its day's <see cref="PayPerSong.LockedPerDay"/>
    /// locked takes. Says when the next may be sent (<paramref name="nextUtc"/>, a day after the oldest of them) in the
    /// account's own <paramref name="timeZone"/>, or in UTC when none is known (<see cref="FreeTier.ResetWhen"/>).
    /// </summary>
    public static Error LockedTakesLimit(DateTime nextUtc, string? timeZone)
        => Error.Forbidden("BILLING_LOCKED_TAKES_LIMIT",
            $"You've sent {PayPerSong.LockedPerDay} songs to unlock today. You can send another on {FreeTier.ResetWhen(nextUtc, timeZone)}. "
            + "Unlock one of them, or upgrade to Pro for every song in full.");

    /// <summary>
    /// A free account with no bought transcription left asked for a song with the voice isolated. The free
    /// weekly ones cover hums and recordings only; a song takes a bought transcription, a choir seat or Pro.
    /// </summary>
    public static readonly Error SongNotFree =
        Error.Forbidden("BILLING_SONG_NOT_FREE",
            "Songs with instruments aren't part of the free weekly transcriptions, which cover hums and recordings. Buy just this song, or upgrade to Pro for full songs.");

    /// <summary>
    /// A Pro member asked for a one-song purchase. Pro already includes every transcription, so the
    /// purchase would be money for nothing; the paywall hides the product from members and this holds it.
    /// </summary>
    public static readonly Error SingleNotNeededOnPro =
        Error.Conflict("BILLING_SINGLE_NOT_NEEDED",
            "You're on Pro, so every transcription is already included. There is nothing more to buy.");

    /// <summary>
    /// A Notes pack asked for by an account that is not Pro now. Packs top up a member's month; a free account's Notes is
    /// its ten, then Pro. Hidden from everyone else's list, and refused here because the list is advice.
    /// </summary>
    public static readonly Error NotesPackProOnly =
        Error.Forbidden("BILLING_NOTES_PACK_PRO_ONLY", "Notes credit packs are for Pro members.");

    /// <summary>
    /// A Notes pack asked for by anything but the website: the app sells none (Google Play's payments policy). The sentence
    /// names no place, as the phone shows a server's sentence as it comes and never points to buying elsewhere.
    /// </summary>
    public static readonly Error NotesPackWebOnly =
        Error.Forbidden("BILLING_NOTES_PACK_WEB_ONLY", "Notes credit packs can't be bought here.");

    /// <summary>
    /// The Christmas carol pack asked for by an account that has every carol already: a Pro member (a choir seat too) or
    /// one that bought it. Hidden from their list, and refused here because the list is advice.
    /// </summary>
    public static readonly Error CarolPackNotNeeded =
        Error.Conflict("BILLING_CAROL_PACK_NOT_NEEDED", "You already have every carol's part tracks. There is nothing more to buy.");

    /// <summary>The carol pack asked for by anything but the website: the app sells none (Google Play's payments policy).</summary>
    public static readonly Error CarolPackWebOnly =
        Error.Forbidden("BILLING_CAROL_PACK_WEB_ONLY", "The Christmas carol pack can't be bought here.");

    /// <summary>The server has no Google Play service account, so a purchase cannot be checked or granted.</summary>
    public static readonly Error PlayNotConfigured =
        Error.Network("BILLING_PLAY_NOT_CONFIGURED",
            "We couldn't confirm your Google Play purchase just now. It is safe with Google; please try again in a minute.");

    /// <summary>Google could not be asked about a purchase (a timeout, an outage). Nothing is lost: it is asked again.</summary>
    public static readonly Error PlayUnavailable =
        Error.Network("BILLING_PLAY_UNAVAILABLE",
            "We couldn't confirm your Google Play purchase just now. It is safe with Google; please try again in a minute.");

    /// <summary>A purchase token Google does not know for this app, or for a product we do not sell.</summary>
    public static readonly Error PlayPurchaseNotFound =
        Error.NotFound("BILLING_PLAY_PURCHASE_NOT_FOUND", "We couldn't find that Google Play purchase.");

    /// <summary>
    /// The purchase was made while signed in to another NoteFusion account (its obfuscated account id, or the
    /// account that claimed the token first). One Google purchase serves one account.
    /// </summary>
    public static readonly Error PlayOtherAccount =
        Error.Conflict("BILLING_PLAY_OTHER_ACCOUNT",
            "This Google Play purchase was made on a different NoteFusion account. Sign in to that account to use it, or cancel it in Google Play.");

    /// <summary>
    /// Web checkout or cancel for a membership Google Play renews. Paying again on the web would charge twice for
    /// one period, and cancelling here would not stop Google's next charge.
    /// </summary>
    public static readonly Error ManagedByGooglePlay =
        Error.Conflict("BILLING_MANAGED_BY_GOOGLE_PLAY",
            "Your Pro renews through Google Play on your phone. Manage or cancel it in Google Play.");

    /// <summary>"Renew automatically" asked for a plan, offer or client it is not offered for.</summary>
    public static readonly Error AutoRenewNotAvailable =
        Error.Validation("BILLING_AUTO_RENEW_NOT_AVAILABLE",
            "Automatic renewal isn't available for this plan. You can still pay for it once.");

    /// <summary>"Pay with OPay" asked for a plan, client or option it is not offered for.</summary>
    public static readonly Error OpayNotAvailable =
        Error.Validation("BILLING_OPAY_NOT_AVAILABLE",
            "Pay with OPay isn't available for this plan. You can pay the usual way.");

    /// <summary>A plan of the same kind already renews by itself: a second subscription would charge twice.</summary>
    public static readonly Error AlreadyRenews =
        Error.Conflict("BILLING_ALREADY_RENEWS",
            "Your plan already renews automatically, so there is nothing more to pay. You can stop it from your account.");

    /// <summary>Stop auto-renew with no subscription renewing.</summary>
    public static readonly Error NothingRenews =
        Error.NotFound("BILLING_NOTHING_RENEWS", "Nothing on your account renews automatically.");

    /// <summary>Bachs could not be reached to stop the renewal; nothing changed, so it can be tried again.</summary>
    public static readonly Error StopAutoRenewFailed =
        Error.Failure("BILLING_STOP_AUTO_RENEW_FAILED",
            "We couldn't stop the renewal just now. Please try again in a minute.");
}
