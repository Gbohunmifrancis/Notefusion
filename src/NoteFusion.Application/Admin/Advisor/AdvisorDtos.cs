using NoteFusion.Application.Analytics.Dtos;

namespace NoteFusion.Application.Admin.Advisor;

/*
 * The console's Advisor (GET /api/admin/advisor): live numbers, who to follow up with and why, who is likely to pay and
 * when, who may not buy again, which traffic sources turn into paying accounts, how well the scores did a month back,
 * and Claude's brief. Customers only (AnalyticsScope). Mirrored in web-admin/src/api/types.ts.
 */

/// <summary>Today so far (the reporting day, Lagos) against the same hours a week ago, and who is on now.</summary>
public sealed record AdvisorPulseDto(
    int OnlineNow,
    int VisitorsNow,
    int SignupsToday,
    int SignupsLastWeek,
    int ActiveToday,
    int ActiveLastWeek,
    int TranscriptionsToday,
    int TranscriptionsLastWeek,
    int PaymentsToday,
    IReadOnlyList<CurrencyAmountDto> RevenueToday,
    int PaymentsLast7Days,
    IReadOnlyList<CurrencyAmountDto> RevenueLast7Days,
    DateTime? LastPaymentUtc);

/// <summary>One day ahead and the payments expected on it (a sum of chances).</summary>
public sealed record AdvisorForecastDayDto(DateTime DayUtc, double Expected);

/// <summary>
/// The payments the scores expect: each member whose period ends in the next 30 days at their chance of buying again,
/// on the day it ends, and each likely payer at their chance of paying within 30 days, on the day their signals point
/// to. <paramref name="NextLikelyByUtc"/> is the first day by which at least one payment is more likely than not.
/// </summary>
public sealed record AdvisorForecastDto(
    DateTime? NextLikelyByUtc,
    double ChanceIn7Days,
    double Expected7Days,
    double Expected30Days,
    IReadOnlyList<CurrencyAmountDto> ExpectedRevenue30Days,
    int RenewalsDue30Days,
    double RenewalsExpected30Days,
    double RenewalRate,
    int PaidLast30Days,
    double? DaysBetweenPayments,
    DateTime? LastPaymentUtc,
    IReadOnlyList<AdvisorForecastDayDto> Days);

/// <summary>
/// One account on a list. <paramref name="Reason"/> is why it is on the follow-up list ("renew", "lapsed", "checkout",
/// "limit", "rescue", "new"), null elsewhere; <paramref name="PayChance"/> is for people without a running membership,
/// <paramref name="RenewChance"/> for members.
/// </summary>
public sealed record AdvisorPersonRowDto(
    Guid UserId,
    string Name,
    string Email,
    string? Country,
    string Stage,
    string? Reason,
    string Why,
    double? PayChance,
    double? RenewChance,
    DateTime? ExpectedPayUtc,
    long? ExpectedAmountMinor,
    string? Currency,
    int? DaysToEnd,
    IReadOnlyList<string> PainPoints,
    bool EmailOptedOut,
    DateTime? DraftedAtUtc,
    DateTime? FollowedUpAtUtc);

/// <summary>
/// A traffic source over the last 60 days: browsers that arrived from it (the Traffic page's count), the accounts that
/// signed up having first arrived from it, and how far those got.
/// </summary>
public sealed record AdvisorSourceDto(
    string Source,
    int Visitors,
    int Signups,
    int Transcribed,
    int Paid,
    double? SignupRate,
    double? PaidRate);

/// <summary>
/// How the scores did: the same reading run as of <paramref name="AsOfUtc"/> (37 days back), against what happened in
/// the 30 days after it. <paramref name="Top"/> is the tenth scored most likely to pay (at least 5), and
/// <paramref name="RenewalsCalledRight"/> how many decided renewals the renewal chance called the right side of half.
/// </summary>
public sealed record AdvisorBacktestDto(
    DateTime AsOfUtc,
    int Scored,
    int Paid,
    double? BaseRate,
    int Top,
    int TopPaid,
    double? TopRate,
    IReadOnlyList<AdvisorBand> Bands,
    int RenewalsDue,
    int Renewed,
    int RenewalsCalledRight);

/// <summary>Claude's part: whether it is set up, and the day's asks against their cap.</summary>
public sealed record AdvisorAiDto(bool Ready, int AsksToday, int AsksPerDay);

/// <summary>A follow-up sent from the Advisor, and what the person did after it.</summary>
public sealed record AdvisorSentDto(
    Guid UserId,
    string Name,
    string Reason,
    string Subject,
    DateTime SentAtUtc,
    bool CameBack,
    bool PaidSince);

public sealed record AdvisorDto(
    DateTime NowUtc,
    AdvisorPulseDto Pulse,
    AdvisorForecastDto Forecast,
    IReadOnlyList<AdvisorPersonRowDto> FollowUps,
    IReadOnlyList<AdvisorPersonRowDto> LikelyToPay,
    IReadOnlyList<AdvisorPersonRowDto> AtRisk,
    IReadOnlyList<AdvisorSourceDto> Sources,
    AdvisorBacktestDto Backtest,
    AdvisorBriefDto? Brief,
    DateTime? BriefAtUtc,
    AdvisorAiDto Ai,
    IReadOnlyList<AdvisorSentDto> Sent,
    // What the watch noticed by itself and has not been put away (AdvisorWatchHandlers.OpenAsync), newest first.
    IReadOnlyList<AdvisorAlertDto>? Alerts = null);

/// <summary>One line of an account's recent doings.</summary>
public sealed record AdvisorTimelineDto(DateTime AtUtc, string Line);

/// <summary>One account in full: its row, the facts behind it, what moved its score, its recent doings, Claude's last
/// reading (if any) and the follow-ups sent to it.</summary>
public sealed record AdvisorPersonDto(
    AdvisorPersonRowDto Row,
    string? TimeZone,
    string SignupSource,
    DateTime JoinedUtc,
    int ActiveDays14,
    int Transcriptions30,
    int Failed30,
    int Payments,
    string? Membership,
    IReadOnlyList<ScoreDriver> Drivers,
    IReadOnlyList<string> FeedbackNotes,
    IReadOnlyList<AdvisorTimelineDto> Timeline,
    AdvisorReadingDto? Reading,
    DateTime? ReadingAtUtc,
    IReadOnlyList<AdvisorSentDto> Sent);
