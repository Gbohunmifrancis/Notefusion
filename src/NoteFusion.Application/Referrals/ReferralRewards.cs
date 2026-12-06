using System.Security.Cryptography;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Referrals;

/// <summary>
/// The referral programme (fix plan item 15): a singer who invites a choir member gets a free week of
/// Pro when that member signs up and transcribes; a director who brings a whole choir gets a free month
/// of the Choir plan. One reward per invited account, paid automatically, never by hand.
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

    /// <summary>A free week of Pro per invited singer who transcribes.</summary>
    public const int ProWeekDays = 7;

    /// <summary>
    /// Referred singers in the director's choir that earn the free month. Five: a choir that can sing in
    /// parts (four voices) with one to spare, rather than a single singer a director happened to invite.
    /// A product call, kept here in one place so it can be tuned; the choir model itself records no
    /// minimum size.
    /// </summary>
    public const int ChoirRewardMemberThreshold = 5;

    /// <summary>
    /// Free Pro weeks one referrer can earn in any 365 days. A choir's worth and then some: a singer who brings a
    /// dozen people is a champion, while one inbox minting accounts for free Pro is stopped at a quarter of a year.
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
    /// account's own code, and a code from the same inbox (one person, two addresses, inviting
    /// themselves) all sign up exactly as if no code had been given. The referrer must be an account in
    /// good standing: a suspended account earns no rewards.
    /// </summary>
    public static async Task<bool> AttributeAsync(
        IApplicationDbContext db, User user, string? code, CancellationToken ct = default)
    {
        if (NormaliseCode(code) is not { } clean)
            return false;

        var referrer = await db.Users.AsNoTracking()
            .Where(u => u.ReferralCode == clean)
            .Select(u => new { u.Id, u.IsActive, u.CanonicalEmail })
            .FirstOrDefaultAsync(ct);
        if (referrer is null || !referrer.IsActive || referrer.Id == user.Id)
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
    /// The singer's reward, paid when a referred account's transcription genuinely finishes: a free week of Pro for
    /// the referrer. <see cref="Transcriptions.JobCharge.ApplyAsync"/> says when a finish is due one (a first finish,
    /// counted, not a stand-in preview or a low-accuracy pass), and both finish paths (the client's poll and the
    /// completion push) call this after their own save, so whichever observes the finish first pays it and the
    /// second finds it already claimed. Never throws: a reward must not be what breaks a transcription's result.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One week per person, not per account: nothing is paid when another account on the same inbox
    /// (<see cref="User.CanonicalEmail"/>) already earned its referrer a week, or when the job came from the
    /// referrer's own phone or browser, or from one another referred account already earned a week on (its
    /// <see cref="TranscriptionJob.DeviceFingerprint"/>). And at most <see cref="MaxProWeeksPerYear"/> a referrer in
    /// any 365 days. A refusal claims nothing.
    /// </para>
    /// <para>
    /// The claim is one conditional UPDATE (<c>ReferralRewardedAtUtc IS NULL</c>), so two finish paths arriving at
    /// once cannot both win it. When the plan the week attaches to is missing, nothing is claimed, so a later
    /// transcription retries rather than the reward being silently lost.
    /// </para>
    /// </remarks>
    public static async Task<bool> ApplyForCompletedJobAsync(
        IApplicationDbContext db, TranscriptionJob job, DateTime utcNow, CancellationToken ct = default)
    {
        try
        {
            return await PayForCompletedJobAsync(db, job, utcNow, ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or System.Data.Common.DbException)
        {
            return false;
        }
    }

    private static async Task<bool> PayForCompletedJobAsync(
        IApplicationDbContext db, TranscriptionJob job, DateTime utcNow, CancellationToken ct)
    {
        var referred = await db.Users.AsNoTracking()
            .Where(u => u.Id == job.UserId)
            .Select(u => new { u.Id, u.ReferredByUserId, u.ReferralRewardedAtUtc, u.CanonicalEmail })
            .FirstOrDefaultAsync(ct);
        if (referred is null
            || referred.ReferredByUserId is not { } referrerId
            || referred.ReferralRewardedAtUtc is not null)
            return false;

        var referrer = await db.Users.AsNoTracking()
            .Where(u => u.Id == referrerId)
            .Select(u => new { u.Id, u.IsActive, u.CanonicalEmail })
            .FirstOrDefaultAsync(ct);
        if (referrer is null || !referrer.IsActive || referrer.Id == referred.Id)
            return false;

        if (!await IsNewPersonAsync(db, job, referred.Id, referred.CanonicalEmail, referrerId, referrer.CanonicalEmail, ct))
            return false;

        var yearAgo = utcNow.AddDays(-365);
        var earnedThisYear = await db.Users.CountAsync(
            u => u.ReferredByUserId == referrerId && u.ReferralRewardedAtUtc != null && u.ReferralRewardedAtUtc > yearAgo, ct);
        if (earnedThisYear >= MaxProWeeksPerYear)
            return false;

        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == ProGiftPlanCode, ct);
        if (plan is null)
            return false;

        var claimed = await db.Users
            .Where(u => u.Id == referred.Id && u.ReferralRewardedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReferralRewardedAtUtc, utcNow), ct);
        if (claimed != 1)
            return false;

        // Two invited singers finishing together can both win their claims and land on the one subscription row at
        // once: the loser's save loses the race on its concurrency token (or, when the referrer had no row at all,
        // on the unique index, both having added one). It is tried once more from the fresh row rather than dropping
        // that singer's week. This runs after the caller's own save, so only this grant's entries are pending here.
        var granted = false;
        for (var attempt = 1; attempt <= 2 && !granted; attempt++)
        {
            try
            {
                await GrantProWeekAsync(db, referrerId, plan.Id, utcNow, ct);
                await db.SaveChangesAsync(ct);
                granted = true;
            }
            catch (DbUpdateException ex)
            {
                foreach (var entry in ex.Entries)
                {
                    if (entry.State == EntityState.Added)
                        entry.State = EntityState.Detached;
                    else
                        await entry.ReloadAsync(ct);
                }
            }
        }

        // The singer now counts towards their director's free month too: a member who joined the choir before
        // their first transcription is only a qualified referral from this moment, not from the join.
        var choir = await (
                from m in db.ChoirMembers
                join c in db.Choirs on m.ChoirId equals c.Id
                where m.UserId == referred.Id && c.OwnerId == referrerId
                select c)
            .FirstOrDefaultAsync(ct);
        if (choir is not null)
            await ApplyForChoirJoinAsync(db, choir, utcNow, ct);

        return granted;
    }

    /// <summary>
    /// Whether the referred account is a person the referrer has not already been paid for: not the referrer's own
    /// inbox, not an inbox another referred account already earned a week on, and not a phone or browser the
    /// referrer transcribes on or another rewarded account did.
    /// </summary>
    private static async Task<bool> IsNewPersonAsync(
        IApplicationDbContext db, TranscriptionJob job, Guid referredId, string? referredInbox,
        Guid referrerId, string? referrerInbox, CancellationToken ct)
    {
        if (referredInbox is not null)
        {
            if (string.Equals(referredInbox, referrerInbox, StringComparison.Ordinal))
                return false;
            if (await db.Users.AnyAsync(
                    u => u.Id != referredId && u.CanonicalEmail == referredInbox && u.ReferralRewardedAtUtc != null, ct))
                return false;
        }

        if (job.DeviceFingerprint is { } device)
        {
            var seenOnDevice = await (
                    from j in db.TranscriptionJobs
                    join u in db.Users on j.UserId equals u.Id
                    where j.DeviceFingerprint == device && j.UserId != referredId
                          && (u.Id == referrerId || u.ReferralRewardedAtUtc != null)
                    select j.Id)
                .AnyAsync(ct);
            if (seenOnDevice)
                return false;
        }

        return true;
    }

    /// <summary>
    /// A free week of Pro for <paramref name="referrerId"/>: seven days stacked onto the period they
    /// already have, or a fresh gift subscription when they have none. A paying referrer keeps their
    /// paid row (and its provider): the week only moves the date access runs to, so their next renewal
    /// starts a week later rather than their money being taken a week early. A lapsed row is re-pointed
    /// at the gift, as <c>GiftProCommand</c> does; a lifetime account already has Pro forever, so the
    /// week adds nothing and is not granted.
    /// </summary>
    internal static async Task GrantProWeekAsync(
        IApplicationDbContext db, Guid referrerId, Guid planId, DateTime utcNow, CancellationToken ct)
    {
        var sub = await db.Subscriptions
            .OrderByDescending(s => s.CurrentPeriodEndUtc)
            .FirstOrDefaultAsync(s => s.UserId == referrerId, ct);

        if (sub is null)
        {
            db.Subscriptions.Add(Subscription.Grant(referrerId, planId, utcNow, utcNow.AddDays(ProWeekDays), utcNow));
            return;
        }

        if (sub.IsLifetime)
            return;

        if (sub.IsActiveAt(utcNow))
            sub.GiftDays(ProWeekDays, utcNow);
        else
            sub.ApplyGrant(planId, utcNow, utcNow.AddDays(ProWeekDays), utcNow);
    }

    /// <summary>
    /// The director's reward, checked whenever a singer joins a choir and whenever a singer in it earns their
    /// referrer's week: once <see cref="ChoirRewardMemberThreshold"/> singers who signed up with the director's code
    /// and have each made a transcription that counted (their week earned, <see cref="User.ReferralRewardedAtUtc"/>,
    /// so each a separate person by the same rules) are in the choir, the choir's plan runs a month longer, free. Called from the join handler, inside its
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
                where m.ChoirId == choir.Id && u.ReferredByUserId == choir.OwnerId && u.ReferralRewardedAtUtc != null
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

/// <summary>The caller's invite code, link and rewards so far, for the referrals screen.</summary>
public sealed record ReferralStatusDto(
    string Code,
    string InviteUrl,
    int InvitedCount,
    int RewardedCount,
    int ChoirReferredMembers,
    int ChoirRewardThreshold,
    DateTime? ChoirRewardGrantedAtUtc);

/// <summary>The caller's referral status. Minting the code is the one write: accounts made before referrals existed have none until they first ask.</summary>
public sealed record GetMyReferralStatusQuery : IRequest<Result<ReferralStatusDto>>;

public sealed class GetMyReferralStatusQueryHandler(
    IApplicationDbContext db, ICurrentUser currentUser)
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
        var rewarded = await db.Users.CountAsync(
            u => u.ReferredByUserId == userId && u.ReferralRewardedAtUtc != null, ct);

        var choir = await db.Choirs.FirstOrDefaultAsync(c => c.OwnerId == userId, ct);
        var choirReferred = choir is null
            ? 0
            : await (
                    from m in db.ChoirMembers
                    join u in db.Users on m.UserId equals u.Id
                    where m.ChoirId == choir.Id && u.ReferredByUserId == userId && u.ReferralRewardedAtUtc != null
                    select m.UserId)
                .CountAsync(ct);

        return new ReferralStatusDto(
            code,
            ReferralRewards.InviteUrl(code),
            invited,
            rewarded,
            choirReferred,
            ReferralRewards.ChoirRewardMemberThreshold,
            choir?.ReferralRewardGrantedAtUtc);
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
