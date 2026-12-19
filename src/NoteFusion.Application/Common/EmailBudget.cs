using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common;

/// <summary>One window the sending quota is counted over: the last <see cref="Length"/>, capped at <see cref="Limit"/>.</summary>
public sealed record EmailWindow(string Name, TimeSpan Length, int Limit);

/// <summary>
/// What one window has sent (every kind of its stream, from the <c>email_sends</c> rows) against its limit, and the
/// count at which optional mail stops. Also the System Health card's shape. <paramref name="Stream"/> is
/// <see cref="EmailStreams.Transactional"/> or <see cref="EmailStreams.Promotional"/> while the two go through
/// different providers, null while one provider carries everything.
/// </summary>
public sealed record EmailWindowUsage(string Window, int Sent, int Limit, int OptionalCeiling, string? Stream = null);

/// <summary>The names the email providers are recorded by (<c>email_sends.Provider</c>).</summary>
public static class EmailProviders
{
    public const string Resend = "resend";
    public const string Cloudflare = "cloudflare";
    /// <summary>Development's log: nothing left the server.</summary>
    public const string Log = "log";
}

/// <summary>
/// The two kinds of mail, kept apart so a spam complaint about an offer never costs a sign-up code its inbox:
/// transactional mail (what a person's own action caused: codes, resets, receipts, security notices, welcome, support)
/// goes through Cloudflare Email Service when it is set up, which allows nothing else; promotional mail (offers,
/// email-library templates, founder notes and Advisor follow-ups, the checkout reminder) goes through Resend.
/// </summary>
public static class EmailStreams
{
    public const string Transactional = "transactional";
    public const string Promotional = "promotional";

    /// <summary>Marketing mail, by its kind: never sent through Cloudflare, whose terms allow transactional mail only.</summary>
    public static bool IsPromotional(EmailKind kind) => kind is
        EmailKind.Offer
        or EmailKind.Announcement
        or EmailKind.Outreach
        or EmailKind.AdvisorFollowUp
        or EmailKind.CheckoutReminder;

    public static string Of(EmailKind kind) => IsPromotional(kind) ? Promotional : Transactional;
}

/// <summary>
/// The sending quota's rules, kept in one place so the sender, the batches and the tests read the same numbers.
/// The provider caps mail per day and per month (Resend's free plan: 100 and 3,000), and the essential mail an
/// account cannot work without (a verification code, a reset link, a receipt) must never be the email that finds
/// the cap used up. So the optional mail (welcome, waitlist confirmation, checkout reminder, transcription tips,
/// outreach, seasonal offers) goes only while every capped window is under <see cref="EmailQuotaSettings.OptionalShare"/> of its
/// limit, counting mail of every kind; past that only essential mail is sent, and it always is.
/// <para>
/// Essential mail a stranger can cause has ceilings of its own, or one script could spend the day's quota and the
/// next real code, reset link or receipt would be the one refused. Sign-up mail (a verification code, the "you
/// already have an account" notice: anyone can ask for one for any address) stops at
/// <see cref="EmailQuotaSettings.SignUpShare"/>; mail an account asks for itself (a reset link, the password-changed
/// and payment-failed notices, the deletion page's) at <see cref="EmailQuotaSettings.AccountShare"/>; one inbox is
/// sent at most <see cref="PerRecipientDaily"/> of those a day; and the assistant's hand-over notices to the admins
/// at most <see cref="AdminNoticesPerDay"/> a day. What is left is for receipts, the admins' own codes and alerts,
/// and what a person sends from the console.
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// The windows are rolling: the last 24 hours, 7 days and 31 days. Resend's day is the UTC calendar day, and a
/// rolling 24 hours always counts at least as much, so it never lets through more than Resend allows. Resend does
/// not say when its month starts (calendar month or billing date); 31 rolling days hold under either.
/// </para>
/// <para>
/// A held message is not lost where something can try it again: the batches ask <see cref="IEmailQuota"/> before
/// claiming, so a held tip, reminder or outreach note stays due for a later run. An inline optional email (the
/// welcome, the waitlist confirmation) is simply skipped: a welcome a day late says nothing.
/// </para>
/// <para>
/// Resend also counts mail it receives for us, which this count cannot see; the essential share's headroom covers it.
/// </para>
/// </remarks>
public static class EmailBudget
{
    public static readonly TimeSpan Day = TimeSpan.FromHours(24);
    public static readonly TimeSpan Week = TimeSpan.FromDays(7);
    public static readonly TimeSpan Month = TimeSpan.FromDays(31);

    public const string HeldCode = "EMAIL_QUOTA_HELD";

    /// <summary>What an optional send held back by the quota reports (outreach keeps it for a later run).</summary>
    public static readonly Error Held = Error.Failure(
        HeldCode, "Held back: optional email has used its share of the sending quota for now.");

    /// <summary>For callers built without a quota (tests, tools): nothing is ever held, nothing recorded.</summary>
    public static readonly IEmailQuota Unlimited = new NoQuota();

    public static bool IsHeld(Error error) => error.Code == HeldCode;

    /// <summary>The mail that can wait: everything but what an account needs to sign in, pay, or stay safe.</summary>
    public static bool IsOptional(EmailKind kind) => kind is
        EmailKind.Welcome
        or EmailKind.WaitlistConfirmation
        or EmailKind.CheckoutReminder
        or EmailKind.TranscriptionTips
        or EmailKind.Outreach
        or EmailKind.Offer
        or EmailKind.SupportFollowUp
        or EmailKind.AdvisorFollowUp
        or EmailKind.Announcement;

    /// <summary>The windows that have a limit, shortest first.</summary>
    /// <summary>Anyone can have one sent to any address: the sign-up form's code and its "already registered" notice.</summary>
    public static bool IsSignUp(EmailKind kind) => kind is EmailKind.Verification or EmailKind.AccountAlreadyExists;

    /// <summary>What an account can have sent to itself as often as it asks.</summary>
    public static bool IsAccountMail(EmailKind kind) => kind is
        EmailKind.PasswordReset
        or EmailKind.PasswordChanged
        or EmailKind.PasswordChangeCode
        or EmailKind.PaymentFailed
        or EmailKind.AccountDeletion
        or EmailKind.SecurityNotice;

    /// <summary>One inbox gets at most this many sign-up and account emails in 24 hours, whoever asks for them.</summary>
    public const int PerRecipientDaily = 8;

    /// <summary>The assistant's hand-over emails to the admins (<see cref="EmailKind.AdminNotice"/>) in 24 hours, in all.</summary>
    public const int AdminNoticesPerDay = 12;

    /// <summary>
    /// The admins' security mail (<see cref="EmailKind.AdminSecurity"/>) in 24 hours, in all: a prober can cause some, so
    /// it cannot spend the room a receipt needs. Each admin gets every one, so this is a few events a day at most.
    /// </summary>
    public const int AdminSecurityPerDay = 40;

    /// <summary>
    /// The admins' status alerts (<see cref="EmailKind.AdminStatus"/>) in 24 hours, in all: a flapping service could
    /// otherwise spend the day's room on them.
    /// </summary>
    public const int AdminStatusPerDay = 60;

    /// <summary>The kinds with a daily ceiling of their own, in all; null for the rest.</summary>
    public static int? DailyCeiling(EmailKind kind) => kind switch
    {
        EmailKind.AdminNotice => AdminNoticesPerDay,
        EmailKind.AdminSecurity => AdminSecurityPerDay,
        EmailKind.AdminStatus => AdminStatusPerDay,
        _ => null,
    };

    /// <summary>
    /// The share of each capped window at which mail of <paramref name="kind"/> stops: 1 for mail that is never held
    /// on the windows (a receipt, an admin's code, a letter from the console).
    /// </summary>
    public static double Share(EmailKind kind, EmailQuotaSettings settings)
        => IsOptional(kind) ? settings.OptionalShare
            : IsSignUp(kind) ? settings.SignUpShare
            : IsAccountMail(kind) ? settings.AccountShare
            : 1;

    public static IReadOnlyList<EmailWindow> Windows(EmailQuotaSettings settings)
    {
        var windows = new List<EmailWindow>(3);
        if (settings.DailyLimit is int day and > 0)
            windows.Add(new EmailWindow("day", Day, day));
        if (settings.WeeklyLimit is int week and > 0)
            windows.Add(new EmailWindow("week", Week, week));
        if (settings.MonthlyLimit is int month and > 0)
            windows.Add(new EmailWindow("month", Month, month));
        return windows;
    }

    /// <summary>
    /// The transactional stream's windows while the streams are split (<see cref="EmailQuotaSettings.SplitStreams"/>):
    /// <see cref="EmailQuotaSettings.TransactionalDailyLimit"/> and <see cref="EmailQuotaSettings.TransactionalMonthlyLimit"/>.
    /// </summary>
    public static IReadOnlyList<EmailWindow> TransactionalWindows(EmailQuotaSettings settings)
    {
        var windows = new List<EmailWindow>(2);
        if (settings.TransactionalDailyLimit is int day and > 0)
            windows.Add(new EmailWindow("day", Day, day));
        if (settings.TransactionalMonthlyLimit is int month and > 0)
            windows.Add(new EmailWindow("month", Month, month));
        return windows;
    }

    /// <summary>
    /// The stream mail of <paramref name="kind"/> is counted in: null while one provider carries everything, else
    /// <see cref="EmailStreams.Of"/>.
    /// </summary>
    public static string? StreamOf(EmailKind kind, EmailQuotaSettings settings)
        => settings.SplitStreams ? EmailStreams.Of(kind) : null;

    /// <summary>The windows a stream is counted over: the transactional stream's own, else the plan's (Resend's).</summary>
    public static IReadOnlyList<EmailWindow> WindowsOf(string? stream, EmailQuotaSettings settings)
        => stream == EmailStreams.Transactional ? TransactionalWindows(settings) : Windows(settings);

    /// <summary>
    /// The count (all kinds) at which a window stops taking optional mail: the share of its limit, rounded down.
    /// In decimal, so 0.29 of 100 is 29 and not the 28 that 28.999999999999996 would floor to.
    /// </summary>
    public static int OptionalCeiling(int limit, double share)
        => (int)Math.Floor(limit * (decimal)Math.Clamp(share, 0, 1));

    /// <summary>Whether a window that has sent <paramref name="sent"/> may still send an optional email.</summary>
    public static bool AllowsOptional(int sent, int limit, double share) => sent < OptionalCeiling(limit, share);

    private sealed class NoQuota : IEmailQuota
    {
        public Task<bool> AllowsOptionalAsync(EmailKind kind, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> AllowsAsync(EmailKind kind, string recipient, CancellationToken ct) => Task.FromResult(true);

        public Task RecordSentAsync(EmailKind kind, string? recipient = null, string? provider = null) => Task.CompletedTask;

        public Task<IReadOnlyList<EmailWindowUsage>> ReadUsageAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<EmailWindowUsage>>([]);
    }
}
