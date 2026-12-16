using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Referrals;

/// <summary>
/// Whether an invited account is a real person who uses NoteFusion, and so counts towards its referrer's rewards. Every
/// check reads rows the server wrote or keeps itself (sign-ups, transcriptions, the activity log, app and website events),
/// never anything a client says about itself, and an account counts only when every check passes after
/// <see cref="WaitDays"/>: a made-up account would have to keep behaving like a person for a week, on two days, on a phone
/// or browser of its own.
/// </summary>
public static class ReferralChecks
{
    /// <summary>Days after sign-up before an invited account can count: fakes rarely keep acting like people for a week.</summary>
    public const int WaitDays = 7;

    /// <summary>Days after sign-up an invited account has to qualify; after them it is no longer looked at.</summary>
    public const int GiveUpAfterDays = 60;

    /// <summary>The window, from sign-up, in which the account must be seen on <see cref="ActiveDaysNeeded"/> days.</summary>
    public const int ActiveWindowDays = 14;

    /// <summary>Different days (UTC) the account must be seen on within <see cref="ActiveWindowDays"/>.</summary>
    public const int ActiveDaysNeeded = 2;

    /// <summary>Things done in the app or on the website within <see cref="ActiveWindowDays"/>, past signing up.</summary>
    public const int ActionsNeeded = 5;

    /// <summary>Rows read per source when counting days and actions: far more than the checks need.</summary>
    private const int RowsRead = 500;

    // The reasons an invited account does not count (yet). Codes for the console, which shows the words beside them.
    public const string Waiting = "waiting";
    public const string TooLate = "too-late";
    public const string NotVerified = "email";
    public const string Throwaway = "throwaway";
    public const string SameInbox = "same-inbox";
    public const string NoTranscription = "no-transcription";
    public const string OneDay = "one-day";
    public const string FewActions = "few-actions";
    public const string SharedDevice = "shared-device";
    public const string Frozen = "frozen";
    public const string NotActive = "not-active";
    public const string Team = "team";

    /// <summary>The console's words for each reason.</summary>
    public static string Words(string reason) => reason switch
    {
        Waiting => $"Waiting out its first {WaitDays} days",
        TooLate => $"Did not qualify within {GiveUpAfterDays} days",
        NotVerified => "Email not verified",
        Throwaway => "A throwaway inbox",
        SameInbox => "Same inbox as the inviter or another invited account",
        NoTranscription => "No finished transcription yet",
        OneDay => $"Seen on fewer than {ActiveDaysNeeded} days in its first {ActiveWindowDays}",
        FewActions => $"Fewer than {ActionsNeeded} things done in the app or on the website",
        SharedDevice => "Uses a phone or browser another account uses",
        Frozen => "The inviter's code is frozen",
        NotActive => "Suspended or closed",
        Team => "A team or test account",
        _ => reason,
    };

    /// <summary>The states an invite is in on its owner's screen.</summary>
    public static class InviteState
    {
        public const string Counted = "counted";
        public const string Waiting = "waiting";
        public const string WontCount = "wontCount";
    }

    /// <summary>
    /// The reasons that can never pass once failed, or that would teach someone farming invites which check caught them
    /// (an inbox, a device, a throwaway domain, a suspension, a team account): the owner is told only that it can't count.
    /// </summary>
    private static readonly HashSet<string> NeverCounts = [Throwaway, SameInbox, SharedDevice, NotActive, Team];

    /// <summary>What the owner is told when an invite can't count and why must not be said.</summary>
    public const string CannotCountWords = "This one can't count";

    /// <summary>
    /// An invited person's first name for the inviter, and nothing more: a name typed as an address (or holding one) is
    /// never shown, as an address is not the inviter's to see.
    /// </summary>
    public static string FirstNameForOwner(string? fullName)
    {
        var first = (fullName ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrEmpty(first) || first.Contains('@') ? "Someone" : first;
    }

    /// <summary>
    /// One invite as its owner sees it: counted, waiting (with the one thing it waits on) or won't count, in a plain sentence.
    /// Pure: <paramref name="reasons"/> are <see cref="EvaluateAsync"/>'s for an account not yet counted, and the words never
    /// name an inbox, a device, a throwaway domain or how much use the checks want. A date is the day in
    /// <paramref name="zone"/>, the owner's own.
    /// </summary>
    public static InviteView ForOwner(
        DateTime joinedAtUtc, bool counted, bool paidOnOldRule, IReadOnlyCollection<string> reasons, DateTime utcNow, TimeZoneInfo zone)
    {
        if (counted)
            return new InviteView(InviteState.Counted, paidOnOldRule ? "Earned you a free week" : "Counts towards your next free week", null);
        if (reasons.Any(NeverCounts.Contains))
            return new InviteView(InviteState.WontCount, CannotCountWords, null);
        if (reasons.Contains(TooLate))
            return new InviteView(InviteState.WontCount, $"Didn't qualify within {GiveUpAfterDays} days of joining", null);
        // The first two weeks are when an account has to be seen using NoteFusion; past them, too little use never counts.
        var quiet = reasons.Contains(OneDay) || reasons.Contains(FewActions);
        if (quiet && utcNow > joinedAtUtc.AddDays(ActiveWindowDays))
            return new InviteView(InviteState.WontCount, CannotCountWords, null);

        var from = joinedAtUtc.AddDays(WaitDays);
        string words;
        if (reasons.Contains(Frozen))
            words = "Paused while your invite rewards are paused";
        else if (reasons.Contains(NotVerified))
            words = "Needs to verify their email";
        else if (reasons.Contains(NoTranscription))
            words = "Waiting for their first finished transcription";
        else if (quiet)
            words = "Counts once they've used NoteFusion a little more";
        else if (reasons.Contains(Waiting))
            words = $"Counts from {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(from, DateTimeKind.Utc), zone).ToString("d MMM", CultureInfo.InvariantCulture)} if they keep using NoteFusion";
        else
            words = "Counts at the next check";
        return new InviteView(InviteState.Waiting, words, from);
    }

    /// <summary>
    /// Every reason the invited account <paramref name="userId"/> does not count towards its referrer at
    /// <paramref name="utcNow"/>; empty when it counts (or already has). Null when it is not an invited account.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> EvaluateAsync(
        IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct = default)
    {
        var u = await db.Users.AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => new
            {
                x.Id, x.CreatedAt, x.Email, x.CanonicalEmail, x.EmailVerified, x.IsActive, x.ClosedAtUtc, x.Role, x.IsInternal,
                x.ReferredByUserId, x.ReferralTranscribedAtUtc, x.ReferralCountedAtUtc,
            })
            .FirstOrDefaultAsync(ct);
        if (u?.ReferredByUserId is not { } referrerId)
            return null;
        if (u.ReferralCountedAtUtc is not null)
            return [];

        var referrer = await db.Users.AsNoTracking()
            .Where(x => x.Id == referrerId)
            .Select(x => new { x.CanonicalEmail, x.ReferralFrozenAtUtc, x.IsActive })
            .FirstOrDefaultAsync(ct);

        var reasons = new List<string>();
        if (utcNow < u.CreatedAt.AddDays(WaitDays))
            reasons.Add(Waiting);
        else if (utcNow > u.CreatedAt.AddDays(GiveUpAfterDays))
            reasons.Add(TooLate);
        if (referrer is null || referrer.ReferralFrozenAtUtc is not null || !referrer.IsActive)
            reasons.Add(Frozen);
        if (!u.IsActive || u.ClosedAtUtc is not null)
            reasons.Add(NotActive);
        if (u.Role == UserRole.Admin || u.IsInternal)
            reasons.Add(Team);
        if (!u.EmailVerified)
            reasons.Add(NotVerified);
        if (DisposableEmailDomains.IsDisposable(u.Email))
            reasons.Add(Throwaway);

        // The inbox is the person (aliases folded): the inviter's own, or one another invited account already counted on.
        if (u.CanonicalEmail is not null
            && (string.Equals(u.CanonicalEmail, referrer?.CanonicalEmail, StringComparison.Ordinal)
                || await db.Users.AnyAsync(x => x.Id != u.Id && x.CanonicalEmail == u.CanonicalEmail && x.ReferralCountedAtUtc != null, ct)))
            reasons.Add(SameInbox);

        if (u.ReferralTranscribedAtUtc is null)
            reasons.Add(NoTranscription);

        // Seen on two days, doing five things: the server's own records of what the account did, from the activity log
        // (written whatever the analytics consent), the phone's and the website's events, and its transcriptions.
        var windowEnd = u.CreatedAt.AddDays(ActiveWindowDays);
        var times = new List<DateTime>();
        times.AddRange(await db.UserActivities.AsNoTracking()
            .Where(a => a.UserId == u.Id && a.Name != UserActivity.SignUp && a.OccurredAtUtc >= u.CreatedAt && a.OccurredAtUtc <= windowEnd)
            .OrderBy(a => a.OccurredAtUtc).Select(a => a.OccurredAtUtc).Take(RowsRead).ToListAsync(ct));
        times.AddRange(await db.AppEvents.AsNoTracking()
            .Where(e => e.UserId == u.Id && e.ReceivedAtUtc >= u.CreatedAt && e.ReceivedAtUtc <= windowEnd)
            .OrderBy(e => e.ReceivedAtUtc).Select(e => e.ReceivedAtUtc).Take(RowsRead).ToListAsync(ct));
        times.AddRange(await db.WebEvents.AsNoTracking()
            .Where(e => e.UserId == u.Id && e.OccurredAtUtc >= u.CreatedAt && e.OccurredAtUtc <= windowEnd)
            .OrderBy(e => e.OccurredAtUtc).Select(e => e.OccurredAtUtc).Take(RowsRead).ToListAsync(ct));
        times.AddRange(await db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.UserId == u.Id && j.CreatedAtUtc >= u.CreatedAt && j.CreatedAtUtc <= windowEnd)
            .OrderBy(j => j.CreatedAtUtc).Select(j => j.CreatedAtUtc).Take(RowsRead).ToListAsync(ct));
        if (times.Select(t => t.Date).Distinct().Count() < ActiveDaysNeeded)
            reasons.Add(OneDay);
        if (times.Count < ActionsNeeded)
            reasons.Add(FewActions);

        if (await SharesADeviceAsync(db, u.Id, ct))
            reasons.Add(SharedDevice);

        return reasons;
    }

    /// <summary>
    /// Whether any phone or browser this account used (its transcriptions', app events' and website events' device, all
    /// the same hash of the device id) was also used by another account: the inviter's own phone, a second account made on
    /// the same one, a farm of accounts on one device. A family sharing a phone loses the reward too; that is the price.
    /// </summary>
    public static async Task<bool> SharesADeviceAsync(IApplicationDbContext db, Guid userId, CancellationToken ct = default)
    {
        var devices = new HashSet<string>(StringComparer.Ordinal);
        devices.UnionWith(await db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.UserId == userId && j.DeviceFingerprint != null)
            .Select(j => j.DeviceFingerprint!).Distinct().Take(50).ToListAsync(ct));
        devices.UnionWith(await db.AppEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.DeviceHash != null)
            .Select(e => e.DeviceHash!).Distinct().Take(50).ToListAsync(ct));
        devices.UnionWith(await db.WebEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.DeviceHash != null)
            .Select(e => e.DeviceHash!).Distinct().Take(50).ToListAsync(ct));
        if (devices.Count == 0)
            return false;

        var list = devices.ToList();
        return await db.TranscriptionJobs.AnyAsync(j => j.UserId != userId && j.DeviceFingerprint != null && list.Contains(j.DeviceFingerprint), ct)
               || await db.AppEvents.AnyAsync(e => e.UserId != userId && e.DeviceHash != null && list.Contains(e.DeviceHash), ct)
               || await db.WebEvents.AnyAsync(e => e.UserId != null && e.UserId != userId && e.DeviceHash != null && list.Contains(e.DeviceHash), ct);
    }
}

/// <summary>One invite on its owner's screen (<see cref="ReferralChecks.ForOwner"/>).</summary>
public sealed record InviteView(string State, string Reason, DateTime? CountsFromUtc);
