using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Choirs.Commands;
using NoteFusion.Application.Referrals;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NSubstitute;

namespace NoteFusion.Tests.Referrals;

/// <summary>
/// Referral programme: a code per account and attribution at sign-up; an invited account counted as a real person once it
/// has waited out its first week and passes every check (verified, not a throwaway or shared inbox, a finished
/// transcription, seen on two days doing five things, on a phone or browser of its own); a free week of Pro for every ten
/// counted, at most twelve a year; a free month of the Choir plan when five counted singers are in the director's choir;
/// an admin's freeze; and the console's alerts for a code being farmed.
/// </summary>
public sealed class ReferralTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>When the invited accounts in these tests signed up: past their week of waiting.</summary>
    private static readonly DateTime Joined = Now.AddDays(-8);

    // The referrer's code, fixed so the tests never depend on the generator.
    private const string Code = "K7PQ2MZD";

    private static User Referrer(TestHarness h)
    {
        var user = User.Create("Ada Referrer", "ada@example.com", "hash", Now.AddDays(-90));
        user.SetReferralCode(Code);
        h.Db.Users.Add(user);
        return user;
    }

    private static User Singer(TestHarness h, string name, string email, Guid? referredBy = null, DateTime? joined = null)
    {
        var user = User.Create(name, email, "hash", joined ?? Joined);
        if (referredBy is not null)
            user.AttributeReferral(referredBy.Value);
        h.Db.Users.Add(user);
        return user;
    }

    /// <summary>
    /// An invited account that behaves like a person: verified, a finished transcription on its own phone, and six things
    /// done over its first two days. Each check's test takes one of these away.
    /// </summary>
    private static User RealSinger(
        TestHarness h, string name, string email, Guid referrerId, string? device = null, DateTime? joined = null,
        bool verified = true, bool transcribed = true, int days = 2, int actions = 6)
    {
        var at = joined ?? Joined;
        var user = Singer(h, name, email, referrerId, at);
        if (verified)
            h.MarkEmailVerified(user);
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"job-{user.Id:N}", user.Id, at.AddMinutes(5), device ?? $"phone-{user.Id:N}"));
        if (transcribed)
            user.MarkReferralTranscribed(at.AddMinutes(6));
        for (var i = 1; i < actions; i++)
            h.Db.UserActivities.Add(UserActivity.Record(
                user.Id, "library.open", null, "phone", at.AddDays(days > 1 && i % 2 == 0 ? 1 : 0).AddMinutes(10 + i)));
        return user;
    }

    private static async Task<int> Count(TestHarness h, DateTime? at = null)
    {
        await h.Db.SaveChangesAsync();
        var counted = await ReferralRewards.CountDueAsync(h.Db, at ?? Now);
        h.Db.ChangeTracker.Clear();
        return counted;
    }

    private static async Task Register(
        TestHarness h, string name, string email, string? referralCode = null)
        => await new RegisterCommandHandler(h.Db, h.Hasher, h.Tokens, h.Clock, h.Email, h.Country)
            .Handle(new RegisterCommand(name, email, "correct horse battery staple", ReferralCode: referralCode), default);

    private static void SeedProPlan(TestHarness h)
        => h.Db.Plans.Add(Plan.Create(
            PlanId("pro_monthly_ngn"), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN",
            BillingInterval.Monthly));

    private static Guid PlanId(string code)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        return new Guid(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"plan:{code}")));
    }

    private static TranscriptionResultDto Result(bool standIn) => new(
        "G major", 0.9, 96, "4/4", "<score-partwise version=\"4.0\" />", "",
        [new NoteEventDto(67, 0, 1, 5, "s", "", 0.95)], ["s"], 0.9, "")
    {
        Source = new SourceDto("youtube", "https://youtu.be/x", "Abide with me", "Choir", null,
            Preview: standIn ? true : null, Notice: standIn ? "Only a 30-second preview was available for this song." : null)
    };

    private static ITranscriptionApi Worker(TranscriptionJob job, TranscriptionResultDto result)
    {
        var api = Substitute.For<ITranscriptionApi>();
        api.GetJobAsync(job.JobId, Arg.Any<CancellationToken>())
            .Returns(Result<TranscriptionJobDto>.Success(new TranscriptionJobDto(job.JobId, TranscriptionStatus.Done, 1, result)));
        return api;
    }

    private static async Task NotifyDone(TestHarness h, TranscriptionJob job, bool standIn = false)
    {
        await h.Db.SaveChangesAsync();
        var done = await new NotifyTranscriptionReadyCommandHandler(
                h.Db, Worker(job, Result(standIn)), h.Clock, h.Push,
                Substitute.For<ITranscriptionNotifier>(), h.WebPush, h.QuotaGate, h.Backing)
            .Handle(new NotifyTranscriptionReadyCommand(job.Id), default);
        Assert.True(done.IsSuccess);
    }

    private static User Fresh(TestHarness h, Guid id)
        => h.Db.Users.AsNoTracking().First(u => u.Id == id);

    private static async Task<IReadOnlyList<string>> Reasons(TestHarness h, Guid id)
        => (await ReferralChecks.EvaluateAsync(h.Db, id, Now))!;

    // -- Codes ----------------------------------------------------------------------

    [Fact]
    public void A_new_code_is_eight_letters_and_numbers_with_no_look_alikes()
    {
        var code = ReferralRewards.NewCode();
        Assert.Equal(8, code.Length);
        Assert.All(code, c => Assert.Contains(c, "ABCDEFGHJKMNPQRSTUVWXYZ23456789"));
    }

    [Fact]
    public void A_code_normalises_and_a_short_or_empty_one_is_not_a_code()
    {
        Assert.Equal(Code, ReferralRewards.NormaliseCode("k7pq-2mzd"));
        Assert.Null(ReferralRewards.NormaliseCode("short"));
        Assert.Null(ReferralRewards.NormaliseCode(null));
        Assert.Null(ReferralRewards.NormaliseCode("   "));
    }

    [Fact]
    public void The_invite_link_carries_the_code()
        => Assert.Equal($"https://notefusion.studio/app?ref={Code}", ReferralRewards.InviteUrl(Code));

    [Fact]
    public async Task A_code_minted_meanwhile_by_another_request_is_the_one_returned()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Referrer", "ada@example.com", "hash", Now);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();

        // Another first visit wrote a code after this request loaded the account.
        await h.Db.Users.Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReferralCode, "WINNER22"));

        Assert.Equal("WINNER22", await ReferralRewards.EnsureCodeAsync(h.Db, user));
        Assert.Equal("WINNER22", user.ReferralCode);
    }

    // -- Attribution at signup -------------------------------------------------------

    [Fact]
    public async Task Signing_up_with_a_code_records_who_invited_them()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        await h.Db.SaveChangesAsync();

        await Register(h, "Ben Singer", "ben@example.com", Code);

        Assert.Equal(referrer.Id, h.Db.Users.AsNoTracking().First(u => u.Email == "ben@example.com").ReferredByUserId);
    }

    [Fact]
    public async Task An_unknown_code_signs_up_exactly_as_if_none_had_been_given()
    {
        using var h = new TestHarness(Now);
        await h.Db.SaveChangesAsync();

        await Register(h, "Ben Singer", "ben@example.com", "ZZZZZZZZ");

        Assert.Null(h.Db.Users.AsNoTracking().First(u => u.Email == "ben@example.com").ReferredByUserId);
    }

    [Fact]
    public async Task The_same_inbox_cannot_invite_itself()
    {
        using var h = new TestHarness(Now);
        _ = Referrer(h);
        await h.Db.SaveChangesAsync();

        // ada+choir@example.com delivers to the same inbox as ada@example.com.
        await Register(h, "Ada Choir", "ada+choir@example.com", Code);

        Assert.Null(h.Db.Users.AsNoTracking().First(u => u.Email == "ada+choir@example.com").ReferredByUserId);
    }

    [Fact]
    public async Task A_frozen_code_signs_up_as_if_none_had_been_given()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        referrer.FreezeReferrals("Farming", Now);
        await h.Db.SaveChangesAsync();

        await Register(h, "Ben Singer", "ben@example.com", Code);

        Assert.Null(h.Db.Users.AsNoTracking().First(u => u.Email == "ben@example.com").ReferredByUserId);
    }

    [Fact]
    public void Attribution_is_first_wins_and_never_points_at_oneself()
    {
        var user = User.Create("Ada", "ada@example.com", "hash", Now);
        Assert.True(user.AttributeReferral(Guid.NewGuid()));
        Assert.False(user.AttributeReferral(Guid.NewGuid()));
        Assert.False(user.AttributeReferral(user.Id));
    }

    // -- A finished transcription is noted, not paid ---------------------------------

    [Fact]
    public async Task A_finished_first_transcription_is_noted_and_pays_nothing_by_itself()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        var job = TranscriptionJob.Record("job-1", singer.Id, Now, "phone-ben");
        job.StartTrial("addr-hash");
        h.Db.TranscriptionJobs.Add(job);

        await NotifyDone(h, job);

        Assert.Equal(Now, Fresh(h, singer.Id).ReferralTranscribedAtUtc);
        Assert.Null(Fresh(h, singer.Id).ReferralCountedAtUtc);
        Assert.Empty(h.Db.Subscriptions.AsNoTracking());
    }

    [Fact]
    public async Task A_stand_in_preview_is_not_noted()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        var job = TranscriptionJob.Record("job-1", singer.Id, Now, "phone-ben");
        job.StartTrial("addr-hash");
        h.Db.TranscriptionJobs.Add(job);

        await NotifyDone(h, job, standIn: true);

        Assert.Null(Fresh(h, singer.Id).ReferralTranscribedAtUtc);
    }

    // -- Counting a real person -------------------------------------------------------

    [Fact]
    public async Task A_real_person_counts_after_their_first_week()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id);

        Assert.Equal(1, await Count(h));
        Assert.Equal(Now, Fresh(h, singer.Id).ReferralCountedAtUtc);
        Assert.Equal(0, await Count(h)); // never counted twice
    }

    [Fact]
    public async Task Nobody_counts_before_their_week_is_out()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, joined: Now.AddDays(-3));

        Assert.Equal(0, await Count(h));
        Assert.Contains(ReferralChecks.Waiting, await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task An_account_that_never_qualified_within_sixty_days_is_no_longer_looked_at()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        _ = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, joined: Now.AddDays(-61));

        Assert.Equal(0, await Count(h));
    }

    [Fact]
    public async Task An_unverified_email_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, verified: false);

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.NotVerified], await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task A_throwaway_inbox_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@mailinator.com", referrer.Id);

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.Throwaway], await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task An_account_without_a_finished_transcription_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, transcribed: false);

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.NoTranscription], await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task An_account_seen_on_one_day_only_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, days: 1);

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.OneDay], await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task An_account_that_hardly_used_the_app_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, actions: 3);

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.FewActions], await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task The_phones_events_count_as_use_of_the_app()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, actions: 1);
        var device = $"phone-{singer.Id:N}";
        foreach (var (name, at) in new[]
                 {
                     ("screen_view", Joined.AddHours(1)), ("record_tap", Joined.AddDays(1)),
                     ("play_tap", Joined.AddDays(1).AddMinutes(1)), ("save_tap", Joined.AddDays(1).AddMinutes(2)),
                 })
            h.Db.AppEvents.Add(AppEvent.TryCreate(singer.Id, name, null, at, device, 80, at)!);

        Assert.Equal(1, await Count(h));
    }

    [Fact]
    public async Task An_account_on_the_referrers_own_phone_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("ada-job", referrer.Id, Now.AddDays(-20), "adas-phone"));
        var singer = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, device: "adas-phone");

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.SharedDevice], await Reasons(h, singer.Id));
    }

    [Fact]
    public async Task Accounts_made_on_one_phone_do_not_count_even_the_first()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        _ = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, device: "one-phone");
        _ = RealSinger(h, "Cal Singer", "cal@example.com", referrer.Id, device: "one-phone");

        Assert.Equal(0, await Count(h));
    }

    [Fact]
    public async Task A_second_account_on_an_inbox_already_counted_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var first = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id);
        first.MarkReferralCounted(Now.AddDays(-1));
        // ben+again@example.com delivers to the same inbox.
        var alias = RealSinger(h, "Ben Again", "ben+again@example.com", referrer.Id);

        Assert.Equal(0, await Count(h));
        Assert.Equal([ReferralChecks.SameInbox], await Reasons(h, alias.Id));
    }

    // -- Ten counted people, one free week ---------------------------------------------

    private static List<User> TenReal(TestHarness h, Guid referrerId, int from = 1, int count = 10)
        => Enumerable.Range(from, count)
            .Select(i => RealSinger(h, $"Singer {i}", $"singer{i}@example.com", referrerId))
            .ToList();

    [Fact]
    public async Task Nine_counted_people_earn_nothing_yet()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        _ = TenReal(h, referrer.Id, count: 9);

        Assert.Equal(9, await Count(h));
        Assert.Empty(h.Db.Subscriptions.AsNoTracking());
        Assert.Empty(h.Db.ReferralWeeks.AsNoTracking());
    }

    [Fact]
    public async Task Ten_counted_people_earn_the_referrer_one_free_week_of_Pro()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        _ = TenReal(h, referrer.Id);

        Assert.Equal(10, await Count(h));

        var sub = Assert.Single(h.Db.Subscriptions.AsNoTracking());
        Assert.Equal(referrer.Id, sub.UserId);
        Assert.Equal(Now.AddDays(7), sub.CurrentPeriodEndUtc);
        Assert.Equal(1, Assert.Single(h.Db.ReferralWeeks.AsNoTracking()).Number);
        Assert.Empty(h.Db.LedgerEntries.AsNoTracking()); // a gift, never revenue
    }

    [Fact]
    public async Task Twenty_counted_people_earn_two_weeks_and_paying_again_pays_nothing_twice()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        _ = TenReal(h, referrer.Id);
        _ = TenReal(h, referrer.Id, from: 11);

        Assert.Equal(20, await Count(h));
        Assert.Equal(0, await ReferralRewards.PayWeeksOwedAsync(h.Db, referrer.Id, Now));

        Assert.Equal(Now.AddDays(14), Assert.Single(h.Db.Subscriptions.AsNoTracking()).CurrentPeriodEndUtc);
        Assert.Equal([1, 2], h.Db.ReferralWeeks.AsNoTracking().OrderBy(w => w.Number).Select(w => w.Number).ToList());
    }

    [Fact]
    public async Task People_paid_a_week_each_under_the_old_rule_count_towards_no_new_week()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        // Five already paid for one by one, then nine new: fourteen counted, but only nine on the rule of ten.
        for (var i = 1; i <= 5; i++)
            Singer(h, $"Old {i}", $"old{i}@example.com", referrer.Id).MarkReferralCounted(Now.AddDays(-20));
        await h.Db.SaveChangesAsync();
        await h.Db.Users.Where(u => u.ReferralCountedAtUtc != null)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReferralPaidOnOldRule, true));
        _ = TenReal(h, referrer.Id, count: 9);

        Assert.Equal(9, await Count(h));
        Assert.Empty(h.Db.ReferralWeeks.AsNoTracking());
    }

    [Fact]
    public async Task A_referrer_is_paid_at_most_a_dozen_weeks_a_year()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        await h.Db.SaveChangesAsync();
        for (var n = 1; n <= 12; n++)
            h.Db.ReferralWeeks.Add(ReferralWeek.Pay(referrer.Id, n, Now.AddDays(-30)));
        for (var i = 1; i <= 130; i++)
            Singer(h, $"Counted {i}", $"counted{i}@example.com", referrer.Id).MarkReferralCounted(Now.AddDays(-2));
        await h.Db.SaveChangesAsync();

        Assert.Equal(0, await ReferralRewards.PayWeeksOwedAsync(h.Db, referrer.Id, Now));
        Assert.Equal(12, h.Db.ReferralWeeks.Count());
    }

    [Fact]
    public async Task Weeks_paid_over_a_year_ago_leave_room_for_new_ones()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        await h.Db.SaveChangesAsync();
        for (var n = 1; n <= 12; n++)
            h.Db.ReferralWeeks.Add(ReferralWeek.Pay(referrer.Id, n, Now.AddDays(-400)));
        for (var i = 1; i <= 130; i++)
            Singer(h, $"Counted {i}", $"counted{i}@example.com", referrer.Id).MarkReferralCounted(Now.AddDays(-2));
        await h.Db.SaveChangesAsync();

        Assert.Equal(1, await ReferralRewards.PayWeeksOwedAsync(h.Db, referrer.Id, Now));
        Assert.Equal(13, h.Db.ReferralWeeks.Max(w => w.Number));
    }

    [Fact]
    public async Task A_referrer_who_already_pays_keeps_their_paid_row_and_gets_a_week_stacked()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        h.Db.Subscriptions.Add(Subscription.Start(
            referrer.Id, PlanId("pro_monthly_ngn"), PaymentProvider.Paystack, Now.AddDays(-10), Now.AddDays(20), "ref-1", Now.AddDays(-10)));
        _ = TenReal(h, referrer.Id);

        await Count(h);

        var row = Assert.Single(h.Db.Subscriptions.AsNoTracking());
        Assert.Equal(PaymentProvider.Paystack, row.Provider);
        Assert.Equal(Now.AddDays(27), row.CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task A_week_given_to_a_Google_Play_member_is_kept_on_top_of_Googles_expiry()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        h.Db.Subscriptions.Add(Subscription.Start(
            referrer.Id, PlanId("pro_monthly_ngn"), PaymentProvider.GooglePlay,
            Now.AddDays(-10), Now.AddDays(20), "pro", Now.AddDays(-10)));
        _ = TenReal(h, referrer.Id);

        await Count(h);

        var row = Assert.Single(h.Db.Subscriptions.AsNoTracking());
        Assert.Equal(Now.AddDays(27), row.CurrentPeriodEndUtc);
        Assert.Equal(7, row.StoreGiftDays);
    }

    [Fact]
    public void A_gift_on_a_row_another_provider_bills_only_moves_the_end()
    {
        var sub = Subscription.Start(
            Guid.NewGuid(), PlanId("pro_monthly_ngn"), PaymentProvider.Paystack, Now, Now.AddDays(30), "ref", Now);
        sub.GiftDays(7, Now);
        Assert.Equal(Now.AddDays(37), sub.CurrentPeriodEndUtc);
        Assert.Equal(0, sub.StoreGiftDays);

        var play = Subscription.Start(
            Guid.NewGuid(), PlanId("pro_monthly_ngn"), PaymentProvider.GooglePlay, Now, Now.AddDays(30), "pro", Now);
        play.GiftDays(7, Now);
        Assert.Equal(7, play.StoreGiftDays);
        play.AttachPayment(PaymentProvider.Bachs, "web", Now);
        Assert.Equal(0, play.StoreGiftDays);
    }

    // -- Freezing a code -------------------------------------------------------------

    private static User Admin(TestHarness h)
    {
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", "hash", Now.AddDays(-200));
        h.Db.Users.Add(admin);
        return admin;
    }

    [Fact]
    public async Task A_frozen_code_counts_no_one_and_unfreezing_lets_them_count()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var admin = Admin(h);
        _ = TenReal(h, referrer.Id);
        await h.Db.SaveChangesAsync();

        var freeze = new SetReferralFreezeCommandHandler(h.Db, h.AuditAs(admin), h.Clock);
        Assert.True((await freeze.Handle(new SetReferralFreezeCommand(referrer.Id, true, "Ten accounts in an hour"), default)).IsSuccess);
        Assert.Equal(0, await Count(h));
        Assert.Empty(h.Db.ReferralWeeks.AsNoTracking());

        Assert.True((await freeze.Handle(new SetReferralFreezeCommand(referrer.Id, false), default)).IsSuccess);
        Assert.Equal(10, await Count(h));
        Assert.Single(h.Db.ReferralWeeks.AsNoTracking());

        var audit = h.Db.AdminAuditLogs.AsNoTracking().OrderBy(a => a.OccurredAtUtc).Select(a => a.Action).ToList();
        Assert.Equal([AdminAuditAction.FreezeReferrals, AdminAuditAction.UnfreezeReferrals], audit);
    }

    [Fact]
    public async Task Freezing_needs_a_reason()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var admin = Admin(h);
        await h.Db.SaveChangesAsync();

        var result = await new SetReferralFreezeCommandHandler(h.Db, h.AuditAs(admin), h.Clock)
            .Handle(new SetReferralFreezeCommand(referrer.Id, true, "  "), default);

        Assert.Equal("ADMIN_REFERRAL_FREEZE_REASON", result.Error.Code);
        Assert.Null(Fresh(h, referrer.Id).ReferralFrozenAtUtc);
    }

    [Fact]
    public async Task The_console_lists_each_invite_with_the_reasons_it_does_not_count()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        _ = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id);
        _ = RealSinger(h, "Cal Singer", "cal@example.com", referrer.Id, verified: false, days: 1);
        await Count(h);

        var view = (await new AdminReferralsQueryHandler(h.Db, h.Clock).Handle(new AdminReferralsQuery(referrer.Id), default)).Value;

        Assert.Equal(Code, view.Code);
        Assert.Equal(2, view.InvitedCount);
        Assert.Equal(1, view.CountedCount);
        var ben = view.Invited.Single(i => i.FullName == "Ben Singer");
        Assert.NotNull(ben.CountedAtUtc);
        Assert.Empty(ben.Reasons);
        var cal = view.Invited.Single(i => i.FullName == "Cal Singer");
        Assert.Equal([ReferralChecks.NotVerified, ReferralChecks.OneDay], cal.Reasons.Select(r => r.Code).ToList());
        Assert.All(cal.Reasons, r => Assert.False(string.IsNullOrWhiteSpace(r.Words)));
    }

    // -- The choir reward ------------------------------------------------------------

    private static Choir Choir(TestHarness h, User director)
    {
        var planId = Guid.NewGuid();
        h.Db.Plans.Add(Plan.Create(
            planId, "choir_monthly_ngn", "NoteFusion Choir (Monthly)", 2_500_000, "NGN",
            BillingInterval.Monthly, 25));
        var choir = NoteFusion.Core.Entities.Choir.Start(
            director.Id, "Lagos Choir", ChoirAccess.NewInviteCode(), planId,
            25, PaymentProvider.Paystack, Now.AddDays(-20), Now.AddDays(10), Now.AddDays(-20));
        h.Db.Choirs.Add(choir);
        return choir;
    }

    private static async Task Join(TestHarness h, Guid userId, string inviteCode)
    {
        await h.Db.SaveChangesAsync();
        var result = await new JoinChoirCommandHandler(
                h.Db, new StubCurrentUser(userId), h.Clock, h.QuotaGate)
            .Handle(new JoinChoirCommand(inviteCode), default);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Five_counted_singers_in_the_choir_earn_the_director_a_free_month()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        for (var i = 1; i <= 5; i++)
            await Join(h, RealSinger(h, $"Singer {i}", $"singer{i}@example.com", director.Id).Id, choir.InviteCode);

        // Joining alone earns nothing: the singers have not been counted yet.
        Assert.Null(h.Db.Choirs.AsNoTracking().Single().ReferralRewardGrantedAtUtc);

        await Count(h);

        var after = h.Db.Choirs.AsNoTracking().Single();
        Assert.Equal(Now.AddDays(10).AddMonths(1), after.CurrentPeriodEndUtc);
        Assert.Equal(Now, after.ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task The_choir_month_is_granted_once_no_matter_how_many_more_are_counted()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        for (var i = 1; i <= 7; i++)
            await Join(h, RealSinger(h, $"Singer {i}", $"singer{i}@example.com", director.Id).Id, choir.InviteCode);

        await Count(h);

        Assert.Equal(Now.AddDays(10).AddMonths(1), h.Db.Choirs.AsNoTracking().Single().CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task Counted_singers_below_the_threshold_earn_the_director_nothing()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        for (var i = 1; i <= 4; i++)
            await Join(h, RealSinger(h, $"Singer {i}", $"singer{i}@example.com", director.Id).Id, choir.InviteCode);

        await Count(h);

        Assert.Null(h.Db.Choirs.AsNoTracking().Single().ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task Singers_who_joined_another_directors_choir_earn_that_director_nothing()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var otherDirector = Singer(h, "Dee Director", "dee@example.com", joined: Now.AddDays(-90));
        var choir = Choir(h, otherDirector);
        for (var i = 1; i <= 5; i++)
            await Join(h, RealSinger(h, $"Singer {i}", $"singer{i}@example.com", referrer.Id).Id, choir.InviteCode);

        await Count(h);

        Assert.Null(h.Db.Choirs.AsNoTracking().Single().ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task Five_singers_on_one_phone_earn_the_director_no_month()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        for (var i = 1; i <= 5; i++)
            await Join(h, RealSinger(h, $"Singer {i}", $"singer{i}@example.com", director.Id, device: "one-phone").Id, choir.InviteCode);

        await Count(h);

        Assert.Null(h.Db.Choirs.AsNoTracking().Single().ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public void A_choirs_free_month_on_Google_Play_is_kept_as_gift_days()
    {
        var choir = NoteFusion.Core.Entities.Choir.Start(
            Guid.NewGuid(), "Lagos Choir", "ABCDEFGH", Guid.NewGuid(), 25, PaymentProvider.GooglePlay,
            Now, Now.AddDays(31), Now);
        Assert.True(choir.GrantReferralFreeMonth(Now));
        Assert.Equal(31, choir.StoreGiftDays);
    }

    // -- Status and validation -------------------------------------------------------

    [Fact]
    public async Task The_status_names_the_code_the_link_the_people_and_the_weeks()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        _ = TenReal(h, referrer.Id, count: 12);
        _ = RealSinger(h, "Late Singer", "late@example.com", referrer.Id, joined: Now.AddDays(-2));
        await Count(h);

        var status = (await new GetMyReferralStatusQueryHandler(h.Db, new StubCurrentUser(referrer.Id), h.Clock)
            .Handle(new GetMyReferralStatusQuery(), default)).Value;

        Assert.Equal(Code, status.Code);
        Assert.Equal($"https://notefusion.studio/app?ref={Code}", status.InviteUrl);
        Assert.Equal(13, status.InvitedCount);
        Assert.Equal(12, status.CountedCount);
        Assert.Equal(1, status.WaitingCount);
        Assert.Equal(1, status.RewardedCount); // weeks earned
        Assert.Equal(10, status.PeoplePerWeek);
        Assert.False(status.Paused);
        Assert.Equal(ReferralRewards.ChoirRewardMemberThreshold, status.ChoirRewardThreshold);
    }

    [Fact]
    public async Task The_status_lists_each_invite_by_first_name_with_where_it_stands()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        _ = RealSinger(h, "Ben Singer", "ben@example.com", referrer.Id, joined: Now.AddDays(-9));
        _ = RealSinger(h, "Cal Singer", "cal@example.com", referrer.Id, verified: false, joined: Now.AddDays(-3));
        _ = RealSinger(h, "Dee Singer", "dee@example.com", referrer.Id, device: $"phone-{referrer.Id:N}", joined: Now.AddDays(-8));
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-referrer", referrer.Id, Now.AddDays(-20), $"phone-{referrer.Id:N}"));
        _ = RealSinger(h, "eve@example.com", "eve@example.com", referrer.Id, joined: Now.AddDays(-2));
        await Count(h);

        var status = (await new GetMyReferralStatusQueryHandler(h.Db, new StubCurrentUser(referrer.Id), h.Clock)
            .Handle(new GetMyReferralStatusQuery(), default)).Value;

        var invites = status.Invites!;
        Assert.Equal(["Someone", "Cal", "Dee", "Ben"], invites.Select(i => i.FirstName).ToList()); // newest first
        Assert.Equal(ReferralChecks.InviteState.Counted, invites[3].State);
        Assert.Equal((ReferralChecks.InviteState.Waiting, "Needs to verify their email"), (invites[1].State, invites[1].Reason));
        Assert.Equal((ReferralChecks.InviteState.WontCount, ReferralChecks.CannotCountWords), (invites[2].State, invites[2].Reason));
        Assert.Equal(Now.AddDays(5), invites[0].CountsFromUtc);
        // Nothing but a first name: never an address, and never which check caught it.
        Assert.All(invites, i => Assert.DoesNotContain("@", i.FirstName + i.Reason));
        Assert.All(invites, i => Assert.DoesNotContain("phone", i.Reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_counted_invite_says_it_counts_and_one_paid_on_the_old_rule_says_its_week()
    {
        var lagos = NoteFusion.Application.Practice.PracticeTime.DefaultZone;
        Assert.Equal(new InviteView("counted", "Counts towards your next free week", null),
            ReferralChecks.ForOwner(Joined, counted: true, paidOnOldRule: false, [], Now, lagos));
        Assert.Equal("Earned you a free week", ReferralChecks.ForOwner(Joined, true, true, [], Now, lagos).Reason);
    }

    [Theory]
    [InlineData(ReferralChecks.SharedDevice)]
    [InlineData(ReferralChecks.SameInbox)]
    [InlineData(ReferralChecks.Throwaway)]
    [InlineData(ReferralChecks.NotActive)]
    [InlineData(ReferralChecks.Team)]
    public void A_check_that_would_teach_a_farmer_is_only_this_one_cant_count(string reason)
    {
        var view = ReferralChecks.ForOwner(
            Now.AddDays(-3), false, false, [ReferralChecks.Waiting, ReferralChecks.NotVerified, reason], Now,
            NoteFusion.Application.Practice.PracticeTime.DefaultZone);
        Assert.Equal(("wontCount", "This one can't count", (DateTime?)null), (view.State, view.Reason, view.CountsFromUtc));
    }

    [Fact]
    public void A_waiting_invite_names_the_one_thing_it_waits_on()
    {
        var lagos = NoteFusion.Application.Practice.PracticeTime.DefaultZone;
        var joined = new DateTime(2026, 12, 14, 23, 30, 0, DateTimeKind.Utc);
        var now = joined.AddDays(2);
        string Words(params string[] reasons) => ReferralChecks.ForOwner(joined, false, false, reasons, now, lagos).Reason;

        // The week's end in the owner's own zone: 21 Dec 23:30 UTC is 22 Dec in Lagos.
        Assert.Equal("Counts from 22 Dec if they keep using NoteFusion", Words(ReferralChecks.Waiting));
        Assert.Equal("Needs to verify their email", Words(ReferralChecks.Waiting, ReferralChecks.NotVerified, ReferralChecks.NoTranscription));
        Assert.Equal("Waiting for their first finished transcription", Words(ReferralChecks.Waiting, ReferralChecks.NoTranscription, ReferralChecks.OneDay));
        Assert.Equal("Counts once they've used NoteFusion a little more", Words(ReferralChecks.Waiting, ReferralChecks.FewActions));
        Assert.Equal("Paused while your invite rewards are paused", Words(ReferralChecks.Frozen, ReferralChecks.NotVerified));
        Assert.Equal("Counts at the next check", Words());
        Assert.Equal(joined.AddDays(ReferralChecks.WaitDays), ReferralChecks.ForOwner(joined, false, false, [ReferralChecks.Waiting], now, lagos).CountsFromUtc);
    }

    [Fact]
    public void Too_little_use_past_the_first_two_weeks_or_sixty_days_gone_will_not_count()
    {
        var lagos = NoteFusion.Application.Practice.PracticeTime.DefaultZone;
        Assert.Equal(("wontCount", "This one can't count"), Pair(ReferralChecks.ForOwner(Now.AddDays(-20), false, false, [ReferralChecks.OneDay], Now, lagos)));
        Assert.Equal(("wontCount", "Didn't qualify within 60 days of joining"),
            Pair(ReferralChecks.ForOwner(Now.AddDays(-70), false, false, [ReferralChecks.TooLate], Now, lagos)));
        static (string, string) Pair(InviteView v) => (v.State, v.Reason);
    }

    [Theory]
    [InlineData("Ada Obi", "Ada")]
    [InlineData("ada@example.com", "Someone")]
    [InlineData("  ", "Someone")]
    [InlineData(null, "Someone")]
    public void An_invited_person_is_shown_by_first_name_and_never_an_address(string? fullName, string shown)
        => Assert.Equal(shown, ReferralChecks.FirstNameForOwner(fullName));

    [Fact]
    public async Task Validating_a_code_names_only_the_referrers_first_name()
    {
        using var h = new TestHarness(Now);
        _ = Referrer(h);
        await h.Db.SaveChangesAsync();

        var handler = new ValidateReferralCodeQueryHandler(h.Db);
        var valid = (await handler.Handle(new ValidateReferralCodeQuery(Code), default)).Value;
        Assert.True(valid.Valid);
        Assert.Equal("Ada", valid.ReferrerFirstName);

        var unknown = (await handler.Handle(new ValidateReferralCodeQuery("ZZZZZZZZ"), default)).Value;
        Assert.False(unknown.Valid);
        Assert.Null(unknown.ReferrerFirstName);
    }

    // -- The console's alerts ----------------------------------------------------------

    private static async Task<IReadOnlyList<string>> Alerts(TestHarness h)
    {
        var admin = Admin(h);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
            "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        await h.Db.SaveChangesAsync();
        var run = await new SendAdminConsoleAlertsCommandHandler(h.Db, h.WebPush, new AdminConsoleAlertSettings())
            .Handle(new SendAdminConsoleAlertsCommand(Now.AddMinutes(-1), Now, new Dictionary<string, DateTime>()), default);
        return run.Value.Alerted;
    }

    [Fact]
    public async Task A_burst_of_sign_ups_on_one_code_tells_the_admins()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        for (var i = 1; i <= 5; i++)
            Singer(h, $"Bot {i}", $"bot{i}@example.com", referrer.Id, Now.AddMinutes(-10 - i));

        Assert.Contains($"referral-burst:{referrer.Id}", await Alerts(h));
        var push = h.WebPush.SentToConsole.Single(p => p.Notification.Title.Contains("invite code")).Notification;
        Assert.Contains("Ada", push.Body);
        Assert.Equal($"/users/{referrer.Id}", push.Url);
    }

    [Fact]
    public async Task Invites_on_shared_phones_tell_the_admins()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        for (var i = 1; i <= 3; i++)
            _ = RealSinger(h, $"Bot {i}", $"bot{i}@example.com", referrer.Id, device: "farm-phone", joined: Now.AddDays(-2).AddHours(-i));

        Assert.Contains($"referral-devices:{referrer.Id}", await Alerts(h));
    }

    [Fact]
    public async Task Invites_that_never_become_real_users_tell_the_admins()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        for (var i = 1; i <= 8; i++)
            Singer(h, $"Ghost {i}", $"ghost{i}@example.com", referrer.Id, Now.AddDays(-20).AddHours(-i));

        Assert.Contains($"referral-not-real:{referrer.Id}", await Alerts(h));
    }

    [Fact]
    public async Task A_frozen_code_raises_no_more_alerts_for_its_invites()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        referrer.FreezeReferrals("Farming", Now.AddDays(-1));
        for (var i = 1; i <= 8; i++)
            Singer(h, $"Ghost {i}", $"ghost{i}@example.com", referrer.Id, Now.AddDays(-20).AddHours(-i));

        Assert.DoesNotContain($"referral-not-real:{referrer.Id}", await Alerts(h));
    }
}
