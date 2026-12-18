using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Referrals;

/// <summary>
/// The referral programme: a singer earns a free week of Pro for every <see cref="PeoplePerWeek"/> invited people who
/// turn out to be real users (<see cref="ReferralChecks"/>, counted by <see cref="CountDueAsync"/> once each has waited
/// out <see cref="ReferralChecks.WaitDays"/>); a director whose choir holds <see cref="ChoirRewardMemberThreshold"/> such
/// singers gets a free month of the Choir plan. Paid automatically, never by hand; an admin can freeze a code.
/// </summary>
/// <remarks>
/// Both rewards are grants, not payments: they attach a real plan and move a period end, and write no
/// <c>PaymentTransaction</c> and no ledger entry, exactly as <c>GiftProCommand</c> comps Pro — a gift is
/// not revenue. Prices, payment processing and subscription billing are untouched: the Pro week stacks
/// onto whatever the referrer already has (or opens a gift subscription), and the choir month extends the
/// choir's own period, never the director's Pro row.
/// </remarks>
public static class ReferralRewards
{
    /// <summary>An invite code is eight letters and numbers, like a choir invite code.</summary>
    public const int CodeLength = 8;

    /// <summary>The length of each reward: a free week of Pro.</summary>
    public const int ProWeekDays = 7;

    /// <summary>Invited people counted as real users that earn their referrer one free week of Pro.</summary>
    public const int PeoplePerWeek = 10;

    /// <summary>
    /// Referred singers in the director's choir that earn the free month. Five: a choir that can sing in
    /// parts (four voices) with one to spare, rather than a single singer a director happened to invite.
    /// A product call, kept here in one place so it can be tuned; the choir model itself records no
    /// minimum size.
    /// </summary>
    public const int ChoirRewardMemberThreshold = 5;

    /// <summary>
    /// Free Pro weeks one referrer can be paid in any 365 days: 120 real people, a champion's year. A week past it waits
    /// until the window frees one.
    /// </summary>
    public const int MaxProWeeksPerYear = 12;

    /// <summary>
    /// The plan a referral Pro week attaches to: the monthly Pro plan, as <c>GiftProCommand</c> gifts a
    /// month of it. The price is never charged and never reaches the ledger; the plan is there because a
    /// subscription has to point at one, and the naira monthly code is the one the seeder still creates.
    /// </summary>
    public const string ProGiftPlanCode = "pro_monthly_ngn";

    /// <summary>The link a singer shares: the web app signs the member up (or in) and attributes them.</summary>
    public static string InviteUrl(string code) => $"https://notefusion.studio/app?ref={code}";

    /// <summary>
    /// A fresh invite code: eight characters from an alphabet with no look-alikes (no 0/O, 1/I/L), as
    /// <see cref="ChoirAccess.NewInviteCode"/> makes a choir's, so a code read aloud at rehearsal is typed
    /// right. About 40 bits; the sign-up route is rate-limited like a sign-in, so guessing one is not a way in.
    /// </summary>
    public static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        Span<char> code = stackalloc char[CodeLength];
        for (var i = 0; i < code.Length; i++)
            code[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(code);
    }

    /// <summary>A typed or pasted code, upper-cased with spaces and dashes taken out; null when it cannot be one.</summary>
    public static string? NormaliseCode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var code = new string([.. input.Where(char.IsLetterOrDigit)]).ToUpperInvariant();
        return code.Length == CodeLength ? code : null;
    }

    /// <summary>
    /// Mints this account's invite code when it has none, and returns it. The code is written by one conditional
    /// UPDATE (only while the account still has none), so two first visits at once agree on one code rather than
    /// the later save overwriting a code the earlier one already handed out; the tracked <paramref name="user"/> is
    /// given the same code. A collision with another account's code (the unique index) is retried; ten failing
    /// means something else is wrong, and throwing says so rather than reusing a code.
    /// </summary>
    public static async Task<string> EnsureCodeAsync(
        IApplicationDbContext db, User user, CancellationToken ct = default)
    {
        if (user.ReferralCode is { } existing)
            return existing;

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = NewCode();
            if (await db.Users.AnyAsync(u => u.ReferralCode == candidate, ct))
                continue;

            int written;
            try
            {
                written = await db.Users
                    .Where(u => u.Id == user.Id && u.ReferralCode == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.ReferralCode, candidate), ct);
            }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException)
            {
                continue; // another account took this code between the look and the write
            }

            // Written now, or by a concurrent first visit a moment ago: either way the stored code is the one.
            var stored = written == 1
                ? candidate
                : await db.Users.Where(u => u.Id == user.Id).Select(u => u.ReferralCode).FirstOrDefaultAsync(ct);
            if (stored is not null)
            {
                user.SetReferralCode(stored);
                return stored;
            }
        }

        throw new InvalidOperationException("Could not mint a referral code: the code space is exhausted.");
    }

    /// <summary>
    /// Attributes a new account to the owner of <paramref name="code"/>, or leaves it unattributed.
    /// Silent on every refusal, so sign-up never leaks whether a code is real: an unknown code, the
    /// account's own code, a code from the same inbox (one person, two addresses, inviting
    /// themselves) and a frozen code all sign up exactly as if no code had been given. The referrer must be an
    /// account in good standing: a suspended account earns no rewards.
    /// </summary>
    public static async Task<bool> AttributeAsync(
        IApplicationDbContext db, User user, string? code, CancellationToken ct = default)
    {
        if (NormaliseCode(code) is not { } clean)
            return false;

        var referrer = await db.Users.AsNoTracking()
            .Where(u => u.ReferralCode == clean)
            .Select(u => new { u.Id, u.IsActive, u.CanonicalEmail, u.ReferralFrozenAtUtc })
            .FirstOrDefaultAsync(ct);
        if (referrer is null || !referrer.IsActive || referrer.ReferralFrozenAtUtc is not null || referrer.Id == user.Id)
            return false;

        // The inbox is the person: aliases share one (<see cref="User.CanonicalEmail"/>), so a code used
        // from the same inbox is the owner inviting themselves, however the address is spelled. A
        // referrer whose inbox was never recorded cannot be compared, so the check passes then.
        if (referrer.CanonicalEmail is not null
            && user.CanonicalEmail is not null
            && string.Equals(referrer.CanonicalEmail, user.CanonicalEmail, StringComparison.Ordinal))
            return false;

        return user.AttributeReferral(referrer.Id);
    }

    /// <summary>
    /// Notes an invited account's first transcription that counted (<see cref="Transcriptions.JobCharge.ApplyAsync"/> says
    /// which: a first finish, charged, not a stand-in preview or a low-accuracy pass), one of the checks before it counts
    /// towards its referrer. Both finish paths call it after their own save; one conditional UPDATE, so either may.
    /// Never throws: a referral must not be what breaks a transcription's result.
    /// </summary>
    public static async Task<bool> NoteTranscriptionAsync(
        IApplicationDbContext db, TranscriptionJob job, DateTime utcNow, CancellationToken ct = default)
    {
        try
        {
            return await db.Users
                .Where(u => u.Id == job.UserId && u.ReferredByUserId != null && u.ReferralTranscribedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReferralTranscribedAtUtc, utcNow), ct) == 1;
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or System.Data.Common.DbException)
        {
            return false;
        }
    }

    /// <summary>
    /// Counts every invited account due a look (past its <see cref="ReferralChecks.WaitDays"/>, inside its
    /// <see cref="ReferralChecks.GiveUpAfterDays"/>, its inviter's code not frozen) that passes every
    /// <see cref="ReferralChecks"/>, then pays its inviter any week now owed and its choir's month. At most
    /// <paramref name="batch"/> accounts a run, oldest first. Returns how many were counted.
    /// </summary>
    public static async Task<int> CountDueAsync(
        IApplicationDbContext db, DateTime utcNow, int batch = 500, CancellationToken ct = default)
    {
        var waitedSince = utcNow.AddDays(-ReferralChecks.WaitDays);
        var giveUpBefore = utcNow.AddDays(-ReferralChecks.GiveUpAfterDays);
        var due = await (
                from u in db.Users.AsNoTracking()
                join r in db.Users.AsNoTracking() on u.ReferredByUserId equals r.Id
                where u.ReferralCountedAtUtc == null && u.ReferralTranscribedAtUtc != null
                      && u.CreatedAt <= waitedSince && u.CreatedAt > giveUpBefore
                      && r.ReferralFrozenAtUtc == null && r.IsActive
                orderby u.CreatedAt
                select new { u.Id, ReferrerId = r.Id })
            .Take(batch)
            .ToListAsync(ct);

        var counted = 0;
        foreach (var invited in due)
        {
            var reasons = await ReferralChecks.EvaluateAsync(db, invited.Id, utcNow, ct);
            if (reasons is not { Count: 0 })
                continue;

            var claimed = await db.Users
                .Where(u => u.Id == invited.Id && u.ReferralCountedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReferralCountedAtUtc, utcNow), ct);
            if (claimed != 1)
                continue;
            counted++;

            await PayWeeksOwedAsync(db, invited.ReferrerId, utcNow, ct);

            // The singer now counts towards their director's free month too.
            var choir = await (
                    from m in db.ChoirMembers
                    join c in db.Choirs on m.ChoirId equals c.Id
                    where m.UserId == invited.Id && c.OwnerId == invited.ReferrerId
                    select c)
                .FirstOrDefaultAsync(ct);
            if (choir is not null)
                await ApplyForChoirJoinAsync(db, choir, utcNow, ct);
        }

        return counted;
    }

    /// <summary>
    /// Pays <paramref name="referrerId"/> every week now owed: one for each <see cref="PeoplePerWeek"/> invited people
    /// counted (those already paid a week each under the old rule left out), less the weeks already paid, at most
    /// <see cref="MaxProWeeksPerYear"/> in any 365 days. Each week is a <see cref="ReferralWeek"/> row, unique on its
    /// number, so two runs cannot both pay it: the loser's save fails and nothing more is paid this time. Nothing for a
    /// frozen or suspended referrer. Returns the weeks paid now.
    /// </summary>
    public static async Task<int> PayWeeksOwedAsync(
        IApplicationDbContext db, Guid referrerId, DateTime utcNow, CancellationToken ct = default)
    {
        var referrer = await db.Users.AsNoTracking()
            .Where(u => u.Id == referrerId)
            .Select(u => new { u.IsActive, u.ReferralFrozenAtUtc })
            .FirstOrDefaultAsync(ct);
        if (referrer is null || !referrer.IsActive || referrer.ReferralFrozenAtUtc is not null)
            return 0;

        var people = await db.Users.CountAsync(
            u => u.ReferredByUserId == referrerId && u.ReferralCountedAtUtc != null && !u.ReferralPaidOnOldRule, ct);
        var owed = people / PeoplePerWeek;
        var paid = await db.ReferralWeeks.CountAsync(w => w.ReferrerId == referrerId, ct);
        if (paid >= owed)
            return 0;

        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == ProGiftPlanCode, ct);
        if (plan is null)
            return 0;

        var yearAgo = utcNow.AddDays(-365);
        var paidNow = 0;
        while (paid < owed)
        {
            var thisYear = await db.ReferralWeeks.CountAsync(w => w.ReferrerId == referrerId && w.GrantedAtUtc > yearAgo, ct);
            if (thisYear >= MaxProWeeksPerYear)
                break;

            db.ReferralWeeks.Add(ReferralWeek.Pay(referrerId, paid + 1, utcNow));
            await GrantProDaysAsync(db, referrerId, plan.Id, ProWeekDays, utcNow, ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                // Another run paid this week a moment ago (the unique number), or a payment landed on the referrer's
                // subscription row at once: what this run added is let go, and the next run pays what is still owed.
                foreach (var entry in ex.Entries)
                {
                    if (entry.State == EntityState.Added)
                        entry.State = EntityState.Detached;
                    else
                        await entry.ReloadAsync(ct);
                }
                break;
            }
            paid++;
            paidNow++;
        }

        return paidNow;
    }

    /// <summary>
    /// <paramref name="days"/> free days of Pro for <paramref name="userId"/> (an invite's week, a practice prize):
    /// stacked onto the period they already have, or a fresh gift subscription when they have none. A paying member
    /// keeps their paid row (and its provider): the days only move the date access runs to, so their next renewal
    /// starts that much later rather than their money being taken early; on Google Play they are kept as
    /// <see cref="Subscription.StoreGiftDays"/> on top of Google's own expiry. A lapsed row is re-pointed at the gift,
    /// as <c>GiftProCommand</c> does; a lifetime account already has Pro forever, so the days add nothing and are not
    /// granted. Returns the row that now carries the days (not yet saved), or null for a lifetime account.
    /// </summary>
    internal static async Task<Subscription?> GrantProDaysAsync(
        IApplicationDbContext db, Guid userId, Guid planId, int days, DateTime utcNow, CancellationToken ct)
    {
        var sub = await db.Subscriptions
            .OrderByDescending(s => s.CurrentPeriodEndUtc)
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);

        if (sub is null)
        {
            sub = Subscription.Grant(userId, planId, utcNow, utcNow.AddDays(days), utcNow);
            db.Subscriptions.Add(sub);
            return sub;
        }

        if (sub.IsLifetime)
            return null;

        if (sub.IsActiveAt(utcNow))
            sub.GiftDays(days, utcNow);
        else
            sub.ApplyGrant(planId, utcNow, utcNow.AddDays(days), utcNow);
        return sub;
    }

    /// <summary>
    /// The director's reward, checked whenever a singer joins a choir and whenever a singer in it is counted: once
    /// <see cref="ChoirRewardMemberThreshold"/> singers who signed up with the director's code and have each been counted
    /// as a real user (<see cref="User.ReferralCountedAtUtc"/>, so each a separate person by the same checks) are in the choir, the choir's plan runs a month longer, free. Called from the join handler, inside its
    /// seat lease, so two singers taking the last places towards the threshold cannot both pay it; the
    /// choir's flag and its concurrency token hold the same rule across processes. A lapsed choir cannot
    /// be joined, so the month always extends a running plan.
    /// </summary>
    public static async Task<bool> ApplyForChoirJoinAsync(
        IApplicationDbContext db, Choir choir, DateTime utcNow, CancellationToken ct = default)
    {
        if (choir.ReferralRewardGrantedAtUtc is not null)
            return false;

        var referredMembers = await (
                from m in db.ChoirMembers
                join u in db.Users on m.UserId equals u.Id
                where m.ChoirId == choir.Id && u.ReferredByUserId == choir.OwnerId && u.ReferralCountedAtUtc != null
                select m.UserId)
            .CountAsync(ct);
        if (referredMembers < ChoirRewardMemberThreshold)
            return false;

        if (!choir.GrantReferralFreeMonth(utcNow))
            return false;

        // As for the singer's week: a concurrent join landing on the same choir row loses the race on
        // its concurrency token, and the month must not be what breaks the join that already succeeded.
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            foreach (var entry in ex.Entries)
                await entry.ReloadAsync(ct);
            return false;
        }

        return true;
    }
}

/// <summary>
/// The caller's invite code, link and rewards so far, for the referrals screen. <c>RewardedCount</c> is the free weeks
/// earned (its name from when each invite paid one; older apps print it as weeks). <c>CountedCount</c> are the invited
/// people counted as real users, <c>WaitingCount</c> those still inside their first weeks, <c>PeoplePerWeek</c> how many
/// make a week, and <c>Paused</c> says an admin froze the code. <c>Invites</c> are the newest
/// <see cref="GetMyReferralStatusQuery.Listed"/> people invited, each by first name with where they stand.
/// </summary>
public sealed record ReferralStatusDto(
    string Code,
    string InviteUrl,
    int InvitedCount,
    int RewardedCount,
    int ChoirReferredMembers,
    int ChoirRewardThreshold,
    DateTime? ChoirRewardGrantedAtUtc,
    int CountedCount = 0,
    int WaitingCount = 0,
    int PeoplePerWeek = ReferralRewards.PeoplePerWeek,
    bool Paused = false,
    IReadOnlyList<ReferralInviteDto>? Invites = null);

/// <summary>
/// One person the caller invited, as the caller sees them: the first name only (never an address or a device), when they
/// joined, <c>State</c> counted | waiting | wontCount and the plain sentence why (<see cref="ReferralChecks.ForOwner"/>),
/// and for one waiting the day it can count from.
/// </summary>
public sealed record ReferralInviteDto(string FirstName, DateTime JoinedAtUtc, string State, string Reason, DateTime? CountsFromUtc);

/// <summary>The caller's referral status. Minting the code is the one write: accounts made before referrals existed have none until they first ask.</summary>
public sealed record GetMyReferralStatusQuery : IRequest<Result<ReferralStatusDto>>
{
    /// <summary>The invites listed, newest first.</summary>
    public const int Listed = 50;
}

public sealed class GetMyReferralStatusQueryHandler(
    IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock)
    : IRequestHandler<GetMyReferralStatusQuery, Result<ReferralStatusDto>>
{
    public async Task<Result<ReferralStatusDto>> Handle(GetMyReferralStatusQuery request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
            return BillingErrors.NotAuthenticated;

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return UserErrors.NotFound;

        var code = await ReferralRewards.EnsureCodeAsync(db, user, ct);
        await db.SaveChangesAsync(ct);

        var invited = await db.Users.CountAsync(u => u.ReferredByUserId == userId, ct);
        var counted = await db.Users.CountAsync(
            u => u.ReferredByUserId == userId && u.ReferralCountedAtUtc != null && !u.ReferralPaidOnOldRule, ct);
        var giveUpBefore = clock.UtcNow.AddDays(-ReferralChecks.GiveUpAfterDays);
        var waiting = await db.Users.CountAsync(
            u => u.ReferredByUserId == userId && u.ReferralCountedAtUtc == null && u.CreatedAt > giveUpBefore, ct);
        var weeks = await db.ReferralWeeks.CountAsync(w => w.ReferrerId == userId, ct)
                    + await db.Users.CountAsync(u => u.ReferredByUserId == userId && u.ReferralPaidOnOldRule, ct);

        var choir = await db.Choirs.FirstOrDefaultAsync(c => c.OwnerId == userId, ct);
        var choirReferred = choir is null
            ? 0
            : await (
                    from m in db.ChoirMembers
                    join u in db.Users on m.UserId equals u.Id
                    where m.ChoirId == choir.Id && u.ReferredByUserId == userId && u.ReferralCountedAtUtc != null
                    select m.UserId)
                .CountAsync(ct);

        // Each invite by first name, newest first; only those still inside their sixty days are checked (the rest are
        // counted or past it), so a long list costs no more than its waiting few.
        var now = clock.UtcNow;
        var zone = PracticeTime.Resolve(user.TimeZone);
        var rows = await db.Users.AsNoTracking()
            .Where(u => u.ReferredByUserId == userId)
            .OrderByDescending(u => u.CreatedAt)
            .Take(GetMyReferralStatusQuery.Listed)
            .Select(u => new { u.Id, u.FullName, u.CreatedAt, u.ReferralCountedAtUtc, u.ReferralPaidOnOldRule })
            .ToListAsync(ct);
        var invites = new List<ReferralInviteDto>(rows.Count);
        foreach (var r in rows)
        {
            var isCounted = r.ReferralCountedAtUtc is not null;
            IReadOnlyList<string> reasons = isCounted
                ? []
                : r.CreatedAt <= giveUpBefore
                    ? [ReferralChecks.TooLate]
                    : await ReferralChecks.EvaluateAsync(db, r.Id, now, ct) ?? [];
            var view = ReferralChecks.ForOwner(r.CreatedAt, isCounted, r.ReferralPaidOnOldRule, reasons, now, zone);
            invites.Add(new ReferralInviteDto(ReferralChecks.FirstNameForOwner(r.FullName), r.CreatedAt, view.State, view.Reason, view.CountsFromUtc));
        }

        return new ReferralStatusDto(
            code,
            ReferralRewards.InviteUrl(code),
            invited,
            weeks,
            choirReferred,
            ReferralRewards.ChoirRewardMemberThreshold,
            choir?.ReferralRewardGrantedAtUtc,
            counted,
            waiting,
            ReferralRewards.PeoplePerWeek,
            user.ReferralFrozenAtUtc is not null,
            invites);
    }
}

/// <summary>Whether an invite code belongs to someone, and their first name for the "X invited you" note.</summary>
public sealed record ReferralValidationDto(bool Valid, string? ReferrerFirstName);

/// <summary>An invite code as a sign-up link carries it. Anonymous: a code is random, and a first name is all it names.</summary>
public sealed record ValidateReferralCodeQuery(string? Code) : IRequest<Result<ReferralValidationDto>>;

public sealed class ValidateReferralCodeQueryHandler(IApplicationDbContext db)
    : IRequestHandler<ValidateReferralCodeQuery, Result<ReferralValidationDto>>
{
    public async Task<Result<ReferralValidationDto>> Handle(ValidateReferralCodeQuery request, CancellationToken ct)
    {
        if (ReferralRewards.NormaliseCode(request.Code) is not { } code)
            return new ReferralValidationDto(false, null);

        var referrer = await db.Users.AsNoTracking()
            .Where(u => u.ReferralCode == code)
            .Select(u => u.FullName)
            .FirstOrDefaultAsync(ct);
        return referrer is null
            ? new ReferralValidationDto(false, null)
            : new ReferralValidationDto(true, ChoirAccess.FirstName(referrer));
    }
}
