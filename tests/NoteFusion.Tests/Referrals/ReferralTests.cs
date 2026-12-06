using Microsoft.EntityFrameworkCore;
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
/// Referral programme: a code per account, attribution at signup, a free week of Pro for the referrer
/// when the invited singer's first transcription genuinely finishes, and a free month of the Choir plan
/// when five of the director's invited singers are in their choir. One reward per invited account,
/// and a referrer can never be paid for inviting themselves.
/// </summary>
public sealed class ReferralTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    // The referrer's code, fixed so the tests never depend on the generator.
    private const string Code = "K7PQ2MZD";

    private static User Referrer(TestHarness h)
    {
        var user = User.Create("Ada Referrer", "ada@example.com", "hash", Now.AddDays(-30));
        user.SetReferralCode(Code);
        h.Db.Users.Add(user);
        return user;
    }

    private static User Singer(TestHarness h, string name, string email, Guid? referredBy = null)
    {
        var user = User.Create(name, email, "hash", Now);
        if (referredBy is not null)
            user.AttributeReferral(referredBy.Value);
        h.Db.Users.Add(user);
        return user;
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

    // Each account on its own phone unless a test says otherwise: one phone is one person to the reward.
    private static TranscriptionJob TrialJob(TestHarness h, Guid userId, string jobId, string? device = null)
    {
        var job = TranscriptionJob.Record(jobId, userId, Now, device ?? $"phone-{userId:N}");
        job.StartTrial("addr-hash");
        h.Db.TranscriptionJobs.Add(job);
        return job;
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
        => Assert.Equal(
            $"https://notefusion.studio/app?ref={Code}", ReferralRewards.InviteUrl(Code));

    // -- Attribution at signup -------------------------------------------------------

    [Fact]
    public async Task Signing_up_with_a_code_records_who_invited_them()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        await h.Db.SaveChangesAsync();

        await Register(h, "Ben Singer", "ben@example.com", Code);

        var singer = h.Db.Users.AsNoTracking().First(u => u.Email == "ben@example.com");
        Assert.Equal(referrer.Id, singer.ReferredByUserId);
    }

    [Fact]
    public async Task An_unknown_code_signs_up_exactly_as_if_none_had_been_given()
    {
        using var h = new TestHarness(Now);
        await h.Db.SaveChangesAsync();

        await Register(h, "Ben Singer", "ben@example.com", "ZZZZZZZZ");

        var singer = h.Db.Users.AsNoTracking().First(u => u.Email == "ben@example.com");
        Assert.Null(singer.ReferredByUserId);
    }

    [Fact]
    public async Task The_same_inbox_cannot_invite_itself()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        await h.Db.SaveChangesAsync();

        // ada+choir@example.com delivers to the same inbox as ada@example.com.
        await Register(h, "Ada Choir", "ada+choir@example.com", Code);

        var singer = h.Db.Users.AsNoTracking().First(u => u.Email == "ada+choir@example.com");
        Assert.Null(singer.ReferredByUserId);
    }

    [Fact]
    public void Attribution_is_first_wins_and_never_points_at_oneself()
    {
        var user = User.Create("Ada", "ada@example.com", "hash", Now);
        Assert.True(user.AttributeReferral(Guid.NewGuid()));
        Assert.False(user.AttributeReferral(Guid.NewGuid()));
        Assert.False(user.AttributeReferral(user.Id));
    }

    // -- The singer reward ------------------------------------------------------------

    [Fact]
    public async Task A_finished_first_transcription_pays_the_referrer_a_free_week_of_Pro()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, singer.Id, "job-1"));

        var grant = Assert.Single(h.Db.Subscriptions);
        Assert.Equal(referrer.Id, grant.UserId);
        Assert.True(grant.IsGift);
        Assert.Null(grant.Provider);
        Assert.Equal(Now.AddDays(7), grant.CurrentPeriodEndUtc);
        Assert.Equal(Now, Fresh(h, singer.Id).ReferralRewardedAtUtc);
        Assert.Empty(h.Db.LedgerEntries);
        Assert.Empty(h.Db.PaymentTransactions);
    }

    [Fact]
    public async Task A_second_finished_transcription_pays_nothing_twice()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, singer.Id, "job-1"));
        await NotifyDone(h, TrialJob(h, singer.Id, "job-2"));

        var grant = Assert.Single(h.Db.Subscriptions);
        Assert.Equal(Now.AddDays(7), grant.CurrentPeriodEndUtc);
        Assert.Equal(Now, Fresh(h, singer.Id).ReferralRewardedAtUtc);
    }

    [Fact]
    public async Task A_stand_in_pays_nothing()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, singer.Id, "job-1"), standIn: true);

        Assert.Empty(h.Db.Subscriptions);
        Assert.Null(Fresh(h, singer.Id).ReferralRewardedAtUtc);
    }

    [Fact]
    public async Task A_referrer_who_already_pays_keeps_their_paid_row_and_gets_a_week_stacked()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        var paid = Subscription.Start(
            referrer.Id, PlanId("pro_monthly_ngn"), PaymentProvider.Paystack,
            Now.AddDays(-30), Now.AddDays(30), "prov-sub-1", Now.AddDays(-30));
        h.Db.Subscriptions.Add(paid);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, singer.Id, "job-1"));

        var grant = Assert.Single(h.Db.Subscriptions);
        Assert.Equal(paid.Id, grant.Id);
        Assert.Equal(PaymentProvider.Paystack, grant.Provider);
        Assert.False(grant.IsGift);
        Assert.Equal(Now.AddDays(37), grant.CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task The_referrer_is_not_paid_when_the_invited_account_was_not_referred_by_them()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        _ = Referrer(h);
        var stranger = Singer(h, "Cal Singer", "cal@example.com");
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, stranger.Id, "job-1"));

        Assert.Empty(h.Db.Subscriptions);
    }

    [Fact]
    public async Task A_second_account_on_the_same_inbox_earns_no_second_week()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var first = Singer(h, "Ben Singer", "ben@gmail.com", referrer.Id);
        var alias = Singer(h, "Ben Again", "b.e.n+2@gmail.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, first.Id, "job-1"));
        await NotifyDone(h, TrialJob(h, alias.Id, "job-2"));

        Assert.Equal(Now.AddDays(7), Assert.Single(h.Db.Subscriptions).CurrentPeriodEndUtc);
        Assert.Null(Fresh(h, alias.Id).ReferralRewardedAtUtc);
    }

    [Fact]
    public async Task A_transcription_from_the_referrers_own_phone_earns_nothing()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("own-job", referrer.Id, Now.AddDays(-2), "ada-phone"));
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, singer.Id, "job-1", device: "ada-phone"));

        Assert.Empty(h.Db.Subscriptions);
        Assert.Null(Fresh(h, singer.Id).ReferralRewardedAtUtc);
    }

    [Fact]
    public async Task Fresh_accounts_on_a_phone_that_already_earned_a_week_earn_no_more()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var first = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        var second = Singer(h, "Cal Singer", "cal@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, first.Id, "job-1", device: "shared-phone"));
        await NotifyDone(h, TrialJob(h, second.Id, "job-2", device: "shared-phone"));

        Assert.Equal(Now.AddDays(7), Assert.Single(h.Db.Subscriptions).CurrentPeriodEndUtc);
        Assert.Null(Fresh(h, second.Id).ReferralRewardedAtUtc);
    }

    [Fact]
    public async Task A_referrer_earns_at_most_a_dozen_weeks_a_year()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        for (var i = 0; i < ReferralRewards.MaxProWeeksPerYear; i++)
            Singer(h, $"Old {i}", $"old{i}@example.com", referrer.Id).MarkReferralRewarded(Now.AddDays(-30));
        var next = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, next.Id, "job-1"));

        Assert.Empty(h.Db.Subscriptions);
        Assert.Null(Fresh(h, next.Id).ReferralRewardedAtUtc);
    }

    [Fact]
    public async Task Weeks_earned_over_a_year_ago_leave_room_for_new_ones()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        for (var i = 0; i < ReferralRewards.MaxProWeeksPerYear; i++)
            Singer(h, $"Old {i}", $"old{i}@example.com", referrer.Id).MarkReferralRewarded(Now.AddDays(-400));
        var next = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, next.Id, "job-1"));

        Assert.Equal(Now.AddDays(7), Assert.Single(h.Db.Subscriptions).CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task A_week_given_to_a_Google_Play_member_is_kept_on_top_of_Googles_expiry()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var referrer = Referrer(h);
        var singer = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        var play = Subscription.Start(
            referrer.Id, PlanId("pro_monthly_ngn"), PaymentProvider.GooglePlay,
            Now.AddDays(-10), Now.AddDays(20), "pro", Now.AddDays(-10));
        h.Db.Subscriptions.Add(play);
        await h.Db.SaveChangesAsync();

        await NotifyDone(h, TrialJob(h, singer.Id, "job-1"));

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

    [Fact]
    public void A_choirs_free_month_on_Google_Play_is_kept_as_gift_days()
    {
        var choir = NoteFusion.Core.Entities.Choir.Start(
            Guid.NewGuid(), "Lagos Choir", "ABCDEFGH", Guid.NewGuid(), 25, PaymentProvider.GooglePlay,
            Now, Now.AddDays(31), Now);
        Assert.True(choir.GrantReferralFreeMonth(Now));
        Assert.Equal(31, choir.StoreGiftDays);
    }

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

    // -- The choir reward ------------------------------------------------------------

    private static Choir Choir(TestHarness h, User director)
    {
        var planId = Guid.NewGuid();
        h.Db.Plans.Add(Plan.Create(
            planId, "choir_monthly_ngn", "NoteFusion Choir (Monthly)", 2_500_000, "NGN",
            BillingInterval.Monthly, 25));
        var choir = NoteFusion.Core.Entities.Choir.Start(
            director.Id, "Lagos Choir", ChoirAccess.NewInviteCode(), planId,
            25, PaymentProvider.Paystack, Now, Now.AddMonths(1), Now);
        h.Db.Choirs.Add(choir);
        return choir;
    }

    private static async Task Join(TestHarness h, Guid userId, string inviteCode)
    {
        var result = await new JoinChoirCommandHandler(
                h.Db, new StubCurrentUser(userId), h.Clock, h.QuotaGate)
            .Handle(new JoinChoirCommand(inviteCode), default);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Five_referred_singers_in_the_choir_earn_the_director_a_free_month()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        await h.Db.SaveChangesAsync();

        for (var i = 1; i <= 5; i++)
        {
            var singer = Singer(h, $"Singer {i}", $"singer{i}@example.com", director.Id);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
            await NotifyDone(h, TrialJob(h, singer.Id, $"job-{i}"));
        }

        var after = h.Db.Choirs.AsNoTracking().Single();
        Assert.Equal(Now.AddMonths(2), after.CurrentPeriodEndUtc);
        Assert.Equal(Now, after.ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task The_choir_month_is_granted_once_no_matter_how_many_more_join()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        await h.Db.SaveChangesAsync();

        for (var i = 1; i <= 6; i++)
        {
            var singer = Singer(h, $"Singer {i}", $"singer{i}@example.com", director.Id);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
            await NotifyDone(h, TrialJob(h, singer.Id, $"job-{i}"));
        }

        var after = h.Db.Choirs.AsNoTracking().Single();
        Assert.Equal(Now.AddMonths(2), after.CurrentPeriodEndUtc);
        Assert.Equal(Now, after.ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task Singers_below_the_threshold_earn_the_director_nothing()
    {
        using var h = new TestHarness(Now);
        var director = Referrer(h);
        var choir = Choir(h, director);
        await h.Db.SaveChangesAsync();

        for (var i = 1; i <= 4; i++)
        {
            var singer = Singer(h, $"Singer {i}", $"singer{i}@example.com", director.Id);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
        }

        var after = h.Db.Choirs.AsNoTracking().Single();
        Assert.Equal(Now.AddMonths(1), after.CurrentPeriodEndUtc);
        Assert.Null(after.ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task Singers_who_joined_another_directors_choir_earn_that_director_nothing()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var otherDirector = Singer(h, "Dee Director", "dee@example.com");
        var choir = Choir(h, otherDirector);
        await h.Db.SaveChangesAsync();

        for (var i = 1; i <= 5; i++)
        {
            var singer = Singer(h, $"Singer {i}", $"singer{i}@example.com", referrer.Id);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
        }

        var after = h.Db.Choirs.AsNoTracking().Single();
        Assert.Equal(Now.AddMonths(1), after.CurrentPeriodEndUtc);
        Assert.Null(after.ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task Singers_in_the_choir_who_never_transcribed_earn_the_director_nothing()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        await h.Db.SaveChangesAsync();

        for (var i = 1; i <= 6; i++)
        {
            var singer = Singer(h, $"Singer {i}", $"singer{i}@example.com", director.Id);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
        }

        var after = h.Db.Choirs.AsNoTracking().Single();
        Assert.Equal(Now.AddMonths(1), after.CurrentPeriodEndUtc);
        Assert.Null(after.ReferralRewardGrantedAtUtc);
    }

    [Fact]
    public async Task Five_singers_on_one_phone_earn_the_director_no_month()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var director = Referrer(h);
        var choir = Choir(h, director);
        await h.Db.SaveChangesAsync();

        for (var i = 1; i <= 5; i++)
        {
            var singer = Singer(h, $"Singer {i}", $"singer{i}@example.com", director.Id);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
            await NotifyDone(h, TrialJob(h, singer.Id, $"job-{i}", device: "one-phone"));
        }

        Assert.Null(h.Db.Choirs.AsNoTracking().Single().ReferralRewardGrantedAtUtc);
    }

    // -- Status and validation -------------------------------------------------------

    [Fact]
    public async Task The_status_names_the_code_the_link_and_the_rewards()
    {
        using var h = new TestHarness(Now);
        var referrer = Referrer(h);
        var invited = Singer(h, "Ben Singer", "ben@example.com", referrer.Id);
        invited.MarkReferralRewarded(Now);
        _ = Singer(h, "Cal Singer", "cal@example.com", referrer.Id);
        var choir = Choir(h, referrer);
        await h.Db.SaveChangesAsync();

        // Three in the choir, two of whom have transcribed: only those two count towards the free month.
        for (var i = 1; i <= 3; i++)
        {
            var singer = Singer(h, $"Choir {i}", $"choir{i}@example.com", referrer.Id);
            if (i <= 2)
                singer.MarkReferralRewarded(Now);
            await h.Db.SaveChangesAsync();
            await Join(h, singer.Id, choir.InviteCode);
        }

        var status = (await new GetMyReferralStatusQueryHandler(h.Db, new StubCurrentUser(referrer.Id))
            .Handle(new GetMyReferralStatusQuery(), default)).Value;

        Assert.Equal(Code, status.Code);
        Assert.Equal($"https://notefusion.studio/app?ref={Code}", status.InviteUrl);
        Assert.Equal(5, status.InvitedCount);
        Assert.Equal(3, status.RewardedCount);
        Assert.Equal(2, status.ChoirReferredMembers);
        Assert.Equal(ReferralRewards.ChoirRewardMemberThreshold, status.ChoirRewardThreshold);
        Assert.Null(status.ChoirRewardGrantedAtUtc);
    }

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
}
