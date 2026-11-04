using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// The free transcriptions after the trial (<see cref="FreeTrial"/>; every account here has spent it): what spends one,
/// what does not, who is metered at all, and how many they get — <see cref="FreeTier.TrialGenerations"/> a week (back
/// every Friday at 18:00 West Africa Time), everywhere.
/// <para>
/// The count is kept on <c>TranscriptionJobs</c> rather than on saved <c>Transcriptions</c>, and that is
/// the regression these tests exist to pin. Counting saved rows meant deleting a transcription handed the
/// slot straight back — an unlimited free tier for anyone who noticed the Library had a delete button.
/// </para>
/// <para>
/// The charge lands on the poll, not the submit, because the poll is the only point where the API learns
/// a transcription actually succeeded: submit always answers <c>Pending</c>, and the status comes from the
/// ML service rather than the client. So a job that fails costs nothing, and a client cannot dodge the
/// charge without also giving up its result.
/// </para>
/// </summary>
public class TrialQuotaTests
{
    private static readonly DateTime Now = new(2026, 8, 19, 12, 0, 0, DateTimeKind.Utc);

    // ---------------------------------------------------------------- the gate on submit

    [Fact]
    public async Task A_free_account_is_blocked_once_the_weeks_one_is_spent()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations);

        var result = await Submit(h, user);

        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", result.Error.Code);
    }

    [Fact]
    public async Task A_free_account_with_one_left_can_still_submit()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations - 1);

        var result = await Submit(h, user);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Deleting_a_saved_transcription_does_not_hand_the_slot_back()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        // The week's successful generations, nothing left in the Library: exactly the state a user reaches by
        // transcribing and then deleting every sheet. Under the old saved-row count this was 0 used.
        Spend(h, user, FreeTier.TrialGenerations);
        Assert.Empty(h.Db.Transcriptions);

        var result = await Submit(h, user);

        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", result.Error.Code);
    }

    [Fact]
    public async Task A_pro_account_is_not_metered_at_all()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);
        Spend(h, user, 10); // well past the free limit, from a lapsed spell on the free tier

        var result = await Submit(h, user);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Submitting_attributes_the_job_but_spends_nothing_yet()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        var result = await Submit(h, user);

        var job = Assert.Single(h.Db.TranscriptionJobs.Where(j => !j.IsTrial));
        Assert.Equal(result.Value, job.JobId);
        Assert.Equal(user.Id, job.UserId);
        Assert.Null(job.TrialConsumedAtUtc); // the audio has not been transcribed yet
    }

    // ---------------------------------------------------------------- one number everywhere

    [Theory]
    [InlineData("NG")]
    [InlineData("GB")]
    [InlineData(null)]
    public async Task Every_country_gets_the_same_one(string? country)
    {
        using var h = new TestHarness(Now);
        var user = SeedAbroad(h, country: country);
        Assert.Equal(FreeTier.TrialGenerations, await Total(h, user));
        Spend(h, user, FreeTier.TrialGenerations);

        var result = await Submit(h, user);

        // The refusal names the number the pill had been showing: a different one would read as a billing bug.
        Assert.Equal("BILLING_FREE_TIER_LIMIT", result.Error.Code);
        Assert.Contains("You've used this week's free transcription.", result.Error.Message);
        Assert.Equal(0, await Remaining(h, user));
    }

    // ---------------------------------------------------------------- a running job holds its place

    [Fact]
    public async Task Starting_several_at_once_cannot_get_past_the_weeks_one()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi(); // shared, so each submission gets its own job id

        // None has finished, so none is charged yet. Counting finished jobs alone let all of these through.
        for (var i = 0; i < FreeTier.TrialGenerations; i++)
            Assert.True((await Submit(h, user, api)).IsSuccess);
        var oneMore = await Submit(h, user, api);

        Assert.Equal("BILLING_FREE_TIER_LIMIT", oneMore.Error.Code);
        Assert.Equal(0, await Remaining(h, user)); // and the pill says so while they run
    }

    [Fact]
    public async Task A_job_still_queued_past_half_an_hour_keeps_holding_its_place()
    {
        // The worker runs one job at a time and queues up to fifty, so on a busy evening a free account's
        // last transcription can wait well past thirty minutes. It used to stop holding its place then:
        // the account started another, both finished, both were charged: one more than the week's.
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations - 1);
        var api = new FakeTranscriptionApi();
        Assert.True((await Submit(h, user, api)).IsSuccess);

        h.Clock.UtcNow = Now + TrialUsage.RunningFor + TimeSpan.FromMinutes(10);

        Assert.Equal(0, await Remaining(h, user));
        Assert.Equal("BILLING_FREE_TIER_LIMIT", (await Submit(h, user, api)).Error.Code);
    }

    [Fact]
    public async Task A_job_that_settles_without_a_result_frees_its_place()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();
        for (var i = 0; i < FreeTier.TrialGenerations; i++)
            await Submit(h, user, api);

        // The sweep closes a failed job with no result; that costs nothing and gives the place back.
        h.Db.TranscriptionJobs.First(j => !j.IsTrial).Settle(null, Now.AddMinutes(1));
        h.Db.SaveChanges();

        Assert.Equal(1, await Remaining(h, user));
        Assert.True((await Submit(h, user, api)).IsSuccess);
    }

    [Fact]
    public async Task A_job_the_worker_lost_stops_holding_a_place_when_the_sweep_gives_up_on_it()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("lost", user.Id, Now - TrialUsage.HeldFor - TimeSpan.FromMinutes(1)));
        h.Db.SaveChanges();

        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, user));
    }

    [Fact]
    public async Task A_finished_job_is_counted_once_not_as_running_and_charged()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();
        var jobId = (await Submit(h, user, api)).Value;
        Assert.Equal(FreeTier.TrialGenerations - 1, await Remaining(h, user));

        api.Status = TranscriptionStatus.Done;
        await Poll(h, user, jobId, api);

        Assert.Equal(FreeTier.TrialGenerations - 1, await Remaining(h, user));
    }

    // ---------------------------------------------------------------- the charge on poll

    [Fact]
    public async Task A_finished_job_spends_exactly_one_trial_however_often_it_is_polled()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();
        var jobId = (await Submit(h, user, api)).Value;

        api.Status = TranscriptionStatus.Done;
        await Poll(h, user, jobId, api);
        var firstStamp = h.Db.TranscriptionJobs.Single(j => j.JobId == jobId).TrialConsumedAtUtc;

        h.Clock.UtcNow = Now.AddMinutes(5);
        await Poll(h, user, jobId, api);
        await Poll(h, user, jobId, api);

        var job = h.Db.TranscriptionJobs.Single(j => j.JobId == jobId);
        Assert.NotNull(job.TrialConsumedAtUtc);
        Assert.Equal(firstStamp, job.TrialConsumedAtUtc); // the later polls did not re-stamp it
    }

    [Fact]
    public async Task A_job_that_fails_costs_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();
        var jobId = (await Submit(h, user, api)).Value;

        api.Status = TranscriptionStatus.Failed;
        await Poll(h, user, jobId, api);

        Assert.Null(h.Db.TranscriptionJobs.Single(j => j.JobId == jobId).TrialConsumedAtUtc);
    }

    [Fact]
    public async Task A_job_still_running_costs_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();
        var jobId = (await Submit(h, user, api)).Value;

        api.Status = TranscriptionStatus.Processing;
        await Poll(h, user, jobId, api);

        Assert.Null(h.Db.TranscriptionJobs.Single(j => j.JobId == jobId).TrialConsumedAtUtc);
    }

    [Fact]
    public async Task A_pro_accounts_finished_job_costs_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);
        var api = new FakeTranscriptionApi();
        var jobId = (await Submit(h, user, api)).Value;

        api.Status = TranscriptionStatus.Done;
        await Poll(h, user, jobId, api);

        // Left unspent on purpose: if this subscription lapses next year, these jobs must not already
        // have eaten the week's free one.
        Assert.Null(h.Db.TranscriptionJobs.Single(j => j.JobId == jobId).TrialConsumedAtUtc);
    }

    [Fact]
    public async Task Polling_a_job_belonging_to_someone_else_is_a_not_found()
    {
        using var h = new TestHarness(Now);
        var owner = Seed(h);
        var stranger = Seed(h, "nosy@example.com");
        var api = new FakeTranscriptionApi { Status = TranscriptionStatus.Done };
        var jobId = (await Submit(h, owner, api)).Value;

        var result = await Poll(h, stranger, jobId, api);

        // NotFound, not Forbidden: confirming the id exists is itself the leak.
        Assert.True(result.IsFailure);
        Assert.Equal("TRANS_JOB_NOT_FOUND", result.Error.Code);
        Assert.Equal(0, api.PollCount); // and the ML service was never asked
        Assert.Null(h.Db.TranscriptionJobs.Single(j => j.JobId == jobId).TrialConsumedAtUtc);
    }

    [Fact]
    public async Task A_job_with_no_row_is_not_found_and_the_worker_is_not_asked()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi { Status = TranscriptionStatus.Done };

        // An anonymous preview's id, or one made up. Passing the worker's answer through handed any
        // signed-in caller a result that was never theirs, uncharged and unredacted.
        var result = await Poll(h, user, "preview-job-id", api);

        Assert.True(result.IsFailure);
        Assert.Equal("TRANS_JOB_NOT_FOUND", result.Error.Code);
        Assert.Equal(0, api.PollCount);
    }

    // ---------------------------------------------------------------- the ceiling is per handset too

    [Fact]
    public async Task A_second_account_on_a_spent_handset_is_blocked()
    {
        using var h = new TestHarness(Now);
        var first = Seed(h);
        var second = Seed(h, "second@example.com");
        Spend(h, first, FreeTier.TrialGenerations, "phone-a");

        var result = await Submit(h, second, device: "phone-a");

        // Adding a second Google account to an Android phone is four taps, and used to be worth a fresh
        // trial. The week's free one is shared by every account on the handset.
        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", result.Error.Code);
    }

    [Fact]
    public async Task A_second_account_on_the_handset_waits_for_the_first_accounts_running_job()
    {
        // The handset's last free one is still running under the first account. The count shared charged
        // jobs across the handset but held running ones per account only, so switching account while it ran
        // was one free transcription more on the same phone.
        using var h = new TestHarness(Now);
        var first = Seed(h);
        var second = Seed(h, "second@example.com");
        Spend(h, first, FreeTier.TrialGenerations - 1, "phone-a");
        var api = new FakeTranscriptionApi();
        Assert.True((await Submit(h, first, api, device: "phone-a")).IsSuccess);

        Assert.Equal(0, await Remaining(h, second, "phone-a"));
        Assert.Equal("BILLING_FREE_TIER_LIMIT", (await Submit(h, second, api, device: "phone-a")).Error.Code);
    }

    [Fact]
    public async Task The_number_shown_matches_the_number_the_gate_enforces()
    {
        using var h = new TestHarness(Now);
        var first = Seed(h);
        var second = Seed(h, "second@example.com");
        Spend(h, first, FreeTier.TrialGenerations, "phone-a");

        // FreeTier's doc forbids these two from disagreeing, and the device half is where they would: a
        // pill reading "1 free left" above a paywall that refuses it is the bug this pins.
        Assert.Equal(0, await Remaining(h, second, "phone-a"));
        Assert.Equal("BILLING_FREE_TIER_LIMIT", (await Submit(h, second, device: "phone-a")).Error.Code);
    }

    [Fact]
    public async Task An_install_that_sends_no_device_is_asked_to_update_rather_than_given_a_free_one()
    {
        using var h = new TestHarness(Now);
        var first = Seed(h);
        var second = Seed(h, "second@example.com");
        Spend(h, first, FreeTier.TrialGenerations, "phone-a");
        var api = new FakeTranscriptionApi();

        // Leaving the header out used to count the account and its inbox only, so every new account on the
        // phone had a fresh week. The count shown is still the account's own, but the gate gives no free one.
        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, second));
        var refused = await Submit(h, second, api, noDevice: true);

        Assert.Equal("TRANS_DEVICE_REQUIRED", refused.Error.Code);
        Assert.Empty(h.Db.TranscriptionJobs.Where(j => j.UserId == second.Id && !j.IsTrial));
    }

    [Fact]
    public async Task The_same_account_on_a_second_handset_is_still_capped()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations, "phone-a");

        var result = await Submit(h, user, device: "phone-b");

        // The per-account half of the count is untouched: a new phone is not a new allowance.
        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", result.Error.Code);
    }

    [Fact]
    public async Task A_pro_account_on_a_spent_handset_still_submits()
    {
        using var h = new TestHarness(Now);
        var free = Seed(h);
        var paid = Seed(h, "paid@example.com");
        GoPro(h, paid);
        Spend(h, free, FreeTier.TrialGenerations, "phone-a");

        // Someone who pays does not inherit a flatmate's exhausted trial.
        Assert.True((await Submit(h, paid, device: "phone-a")).IsSuccess);
    }

    // ---------------------------------------------------------------- one a week, back Friday 18:00 WAT

    /// <summary>The week <see cref="Now"/> (Wed 19 Aug 2026) falls in ends on Fri 21 Aug at 18:00 WAT, 17:00 UTC.</summary>
    private static readonly DateTime Reset = new(2026, 8, 21, 17, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_free_one_comes_back_on_friday_at_six_west_africa_time()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations);

        h.Clock.UtcNow = Reset.AddMinutes(-1); // 17:59 WAT
        Assert.Equal(0, await Remaining(h, user));
        Assert.Equal("BILLING_FREE_TIER_LIMIT", (await Submit(h, user)).Error.Code);

        h.Clock.UtcNow = Reset; // 18:00 WAT
        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, user));
        Assert.True((await Submit(h, user)).IsSuccess);
    }

    [Fact]
    public async Task Last_weeks_transcriptions_do_not_count_this_week()
    {
        // An account that used its free ones before the change, or last week, simply has this week's.
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var lastWeek = Reset.AddDays(-7).AddMinutes(-1); // Fri 14 Aug, 17:59 WAT
        for (var i = 0; i < FreeTier.TrialGenerations; i++)
            SpendAt(h, user, lastWeek, $"old-{i}");

        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, user));
        Assert.Equal(FreeTier.TrialGenerations, (await Shown(h, user)).FreeTranscriptionsRemaining);

        SpendAt(h, user, Reset.AddDays(-7), "this-week"); // Fri 14 Aug, 18:00 WAT: this week's first

        Assert.Equal(FreeTier.TrialGenerations - 1, await Remaining(h, user));
        Assert.Equal(FreeTier.TrialGenerations - 1, (await Shown(h, user)).FreeTranscriptionsRemaining);
    }

    [Fact]
    public async Task A_job_started_before_the_reset_counts_in_the_week_it_was_started()
    {
        // Counted in the week whose gate let it through: running across six o'clock it does not hold a place in
        // the new week, and charged after six it is still last week's.
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations - 1);
        var api = new FakeTranscriptionApi();
        h.Clock.UtcNow = Reset.AddMinutes(-30);
        var jobId = (await Submit(h, user, api)).Value;
        Assert.Equal(0, await Remaining(h, user));

        h.Clock.UtcNow = Reset.AddMinutes(5);
        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, user));
        api.Status = TranscriptionStatus.Done;
        await Poll(h, user, jobId, api);

        Assert.NotNull(h.Db.TranscriptionJobs.Single(j => j.JobId == jobId).TrialConsumedAtUtc);
        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, user));
    }

    [Fact]
    public async Task The_inbox_and_the_handset_share_this_weeks_one_but_not_last_weeks()
    {
        using var h = new TestHarness(Now);
        var first = Seed(h);
        var alias = Seed(h, "free+choir@example.com");
        var flatmate = Seed(h, "flatmate@example.com");
        for (var i = 0; i < FreeTier.TrialGenerations; i++)
            SpendAt(h, first, Reset.AddDays(-7).AddHours(-1), $"old-{i}", "phone-a");

        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, alias, "phone-b"));
        Assert.Equal(FreeTier.TrialGenerations, await Remaining(h, flatmate, "phone-a"));

        Spend(h, first, FreeTier.TrialGenerations, "phone-a");

        Assert.Equal(0, await Remaining(h, alias, "phone-b")); // same inbox, another phone
        Assert.Equal(0, await Remaining(h, flatmate, "phone-a")); // another inbox, same phone
        Assert.Equal("BILLING_FREE_TIER_LIMIT", (await Submit(h, alias, device: "phone-b")).Error.Code);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", (await Submit(h, flatmate, device: "phone-a")).Error.Code);
    }

    [Theory]
    [InlineData(TranscriptionMode.Melody)]
    [InlineData(TranscriptionMode.Chords)]
    [InlineData(TranscriptionMode.Choir)]
    public async Task Hums_chord_takes_and_choir_recordings_are_all_free_ones(TranscriptionMode mode)
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        Assert.True((await Submit(h, user, mode: mode)).IsSuccess);

        Assert.False(h.Db.TranscriptionJobs.Single(j => !j.IsTrial).PaidByCredit);
        Assert.Equal(FreeTier.TrialGenerations - 1, (await Shown(h, user)).FreeTranscriptionsRemaining);
    }

    [Fact]
    public async Task The_app_is_told_this_weeks_count_and_when_it_comes_back()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations);

        var shown = await Shown(h, user);

        Assert.Equal(0, shown.FreeTranscriptionsRemaining);
        Assert.Equal(FreeTier.TrialGenerations, shown.FreeTranscriptionsPerWeek);
        Assert.Equal(Reset, shown.FreeResetsAtUtc);
        // The fields older apps read keep their meaning: free ones left plus bought ones, out of the week's plus bought.
        Assert.Equal(0, shown.TrialGenerationsRemaining);
        Assert.Equal(FreeTier.TrialGenerations, shown.TrialGenerationsTotal);
    }

    [Fact]
    public async Task Without_a_known_zone_the_refusal_says_the_reset_in_utc()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Spend(h, user, FreeTier.TrialGenerations);

        var refused = await Submit(h, user);

        Assert.Equal("BILLING_FREE_TIER_LIMIT", refused.Error.Code);
        Assert.Contains("this week's free transcription.", refused.Error.Message);
        Assert.Contains("It comes back on Friday at 17:00 UTC.", refused.Error.Message);
        Assert.DoesNotContain("West Africa", refused.Error.Message);
    }

    [Theory]
    [InlineData("Europe/London", "Friday at 6pm")]       // Fri 21 Aug 17:00 UTC is 18:00 BST
    [InlineData("America/New_York", "Friday at 1pm")]    // 13:00 EDT
    [InlineData("Australia/Sydney", "Saturday at 3am")]  // 03:00 AEST the next morning
    public async Task The_refusal_says_when_the_free_ones_come_back_in_the_account_s_own_time(string zone, string back)
    {
        using var h = new TestHarness(Now);
        var user = SeedAbroad(h);
        await h.Db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.TimeZone, zone));
        Spend(h, user, FreeTier.TrialGenerations);

        var refused = await Submit(h, user);

        Assert.Equal("BILLING_FREE_TIER_LIMIT", refused.Error.Code);
        Assert.Equal($"You've used this week's free transcription. It comes back on {back}. " +
                     "Buy just this song, or upgrade to Pro for unlimited transcriptions.", refused.Error.Message);
    }

    // ---------------------------------------------------------------- where the handset is

    [Fact]
    public async Task The_first_submission_from_a_handset_records_where_it_is()
    {
        // A new account, so its trial covers both submissions: this is about the handset, not the allowance.
        using var h = new TestHarness(Now);
        var user = Seed(h, trialSpent: false);
        var api = new FakeTranscriptionApi(); // one instance, so the two submissions get distinct job ids
        h.Country.Country = "NG";
        h.ClientIp.Current = "102.89.1.1";

        await Submit(h, user, api, "phone-a");

        var device = Assert.Single(h.Db.TrialDevices);
        Assert.Equal("NG", device.FirstSeenCountry);
        Assert.Equal("102.89.1.1", device.FirstSeenIp);
        Assert.Equal(Now, device.FirstSeenAtUtc);
        Assert.Equal(1, h.Country.Calls);

        // A second generation by the same account on the same handset teaches us nothing new. geojs's free
        // tier is metered per calling address and a dyno shares egress with strangers, so GeoSettings puts
        // the budget at sign-ups per day — one lookup per submission would blow straight through it.
        h.Clock.UtcNow = Now.AddHours(1);
        await Submit(h, user, api, "phone-a");

        Assert.Equal(1, h.Country.Calls);
        Assert.Equal(Now.AddHours(1), h.Db.TrialDevices.Single().LastSeenAtUtc);
    }

    [Fact]
    public async Task A_new_account_on_a_known_handset_is_located_again()
    {
        // New accounts, so the handset's trial covers both submissions: this is about the handset, not the allowance.
        using var h = new TestHarness(Now);
        var first = Seed(h, trialSpent: false);
        var second = Seed(h, "second@example.com", trialSpent: false);
        var api = new FakeTranscriptionApi(); // shared, so the two submissions get distinct job ids
        h.Country.Country = "NG";
        await Submit(h, first, api, "phone-a");

        h.Country.Country = "GB";
        await Submit(h, second, api, "phone-a");

        var device = h.Db.TrialDevices.Single();
        Assert.Equal(2, h.Country.Calls); // the one case a second lookup earns its keep
        Assert.Equal("NG", device.FirstSeenCountry); // first observation wins, as with User.RecordCountry
        Assert.Equal("GB", device.LastSeenCountry); // and the move is what a human would want to see
    }

    // ---------------------------------------------------------------- fixtures

    /// <param name="trialSpent">Past its trial (<see cref="TrialFixtures.SpendTrial"/>), as every test about the week is.</param>
    private static User Seed(TestHarness h, string email = "free@example.com", bool trialSpent = true)
    {
        var user = User.Create("Free User", email, h.Hasher.Hash("password123"), Now.AddDays(-30));

        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        if (trialSpent)
            TrialFixtures.SpendTrial(h, user.Id);
        return user;
    }

    /// <summary>An account in <paramref name="country"/>, or with none recorded.</summary>
    private static User SeedAbroad(TestHarness h, string email = "abroad@example.com", string? country = "GB")
    {
        var user = User.Create("Abroad User", email, h.Hasher.Hash("password123"), Now.AddDays(-30));
        if (country is not null)
            user.RecordCountry(country);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        TrialFixtures.SpendTrial(h, user.Id);
        return user;
    }

    private static void GoPro(TestHarness h, User user)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "NoteFusion Pro", 499, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(
            user.Id, plan.Id, PaymentProvider.Paystack,
            Now.AddDays(-3), Now.AddDays(27), "prov-sub-1", Now.AddDays(-3)));
        h.Db.SaveChanges();
    }

    /// <summary>Records <paramref name="count"/> already-successful generations against the account.</summary>
    private static void Spend(TestHarness h, User user, int count, string? device = null)
    {
        for (var i = 0; i < count; i++)
        {
            var job = TranscriptionJob.Record($"spent-{user.Id}-{i}", user.Id, Now.AddDays(-1), device); // earlier this free week
            job.ConsumeTrial(Now.AddDays(-1));
            h.Db.TranscriptionJobs.Add(job);
        }

        h.Db.SaveChanges();
    }

    /// <summary>One charged free transcription submitted (and charged) at <paramref name="at"/>.</summary>
    private static void SpendAt(TestHarness h, User user, DateTime at, string jobId, string? device = null)
    {
        var job = TranscriptionJob.Record($"{jobId}-{user.Id}", user.Id, at, device);
        job.ConsumeTrial(at.AddMinutes(1));
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
    }

    /// <param name="device">The handset; the account's own phone when none is named.</param>
    /// <param name="noDevice">An install that sends no device header at all.</param>
    private static Task<Result<string>> Submit(
        TestHarness h, User user, FakeTranscriptionApi? api = null, string? device = null,
        TranscriptionMode mode = TranscriptionMode.Melody, bool noDevice = false)
        => new SubmitTranscriptionCommandHandler(
                api ?? new FakeTranscriptionApi(), h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(noDevice ? null : device ?? StubDeviceFingerprint.OwnPhone(user.Id)),
                h.DeviceRegister, h.Activity(user.Id), h.QuotaGate)
            .Handle(
                new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), "clip.m4a", mode, null, null),
                CancellationToken.None);

    /// <summary>
    /// What the app would show this caller on this handset. The same query the trial pill reads, so a test
    /// can compare it against what the gate actually did.
    /// </summary>
    private static async Task<int> Remaining(TestHarness h, User user, string? device = null)
        => (await Shown(h, user, device)).TrialGenerationsRemaining;

    /// <summary>The ceiling the app prints beside it, which must be the one the gate enforced.</summary>
    private static async Task<int> Total(TestHarness h, User user, string? device = null)
        => (await Shown(h, user, device)).TrialGenerationsTotal;

    private static async Task<Application.Billing.Dtos.SubscriptionDto> Shown(
        TestHarness h, User user, string? device = null)
        => (await new GetMySubscriptionQueryHandler(
                h.Db, new StubCurrentUser(user.Id), h.Clock, new StubDeviceFingerprint(device))
            .Handle(new GetMySubscriptionQuery(), CancellationToken.None))
            .Value;

    private static Task<Result<TranscriptionJobDto>> Poll(
        TestHarness h, User user, string jobId, FakeTranscriptionApi api)
        => new GetTranscriptionJobQueryHandler(api, h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(jobId), CancellationToken.None);

    [Fact]
    public async Task A_job_the_worker_has_forgotten_is_reported_as_lost_not_as_a_bare_404()
    {
        // The worker's queue is in memory. When it restarts under a running job (an out-of-memory kill,
        // a deploy), every poll after that is a 404, and the client used to show "Transcription service
        // returned 404" forever. The job row says we handed this job out and never settled it, so the
        // poll now answers with a failed job that says what happened — and nothing is charged.
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();
        var submitted = await Submit(h, user, api);
        Assert.True(submitted.IsSuccess);

        api.Lost = true;
        var poll = await Poll(h, user, submitted.Value, api);

        Assert.True(poll.IsSuccess, poll.IsFailure ? poll.Error.Message : "");
        Assert.Equal(TranscriptionStatus.Failed, poll.Value.Status);
        Assert.Contains("restarted", poll.Value.Error);
        Assert.Equal(0, await TrialUsage.CountUsedAsync(h.Db, user.Id, null, Now, CancellationToken.None));
    }

    /// <summary>
    /// Stands in for the Python worker. The status is the test's to set, which is the whole point: in
    /// production it is the ML service's answer, so neither the client nor the handler can invent it.
    /// </summary>
    private sealed class FakeTranscriptionApi : ITranscriptionApi
    {
        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => Task.FromResult(Result<HarmonyDto>.Success(new HarmonyDto(null, null)));

        private int _next;

        public TranscriptionStatus Status { get; set; } = TranscriptionStatus.Pending;
        public int PollCount { get; private set; }

        /// <summary>When set, the worker answers every poll with "no such job" — what a restart looks like.</summary>
        public bool Lost { get; set; }

        public Task<Result<string>> SubmitAsync(
            Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => Task.FromResult(Result<string>.Success($"job-{++_next}"));

        public Task<Result<string>> SubmitScoreAsync(
            Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => Task.FromResult(Result<string>.Success($"job-{++_next}"));

        public Task<Result<string>> SubmitLinkAsync(
            string url, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(Stream.Null, "link", options, ct);

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
        {
            PollCount++;
            if (Lost)
                return Task.FromResult<Result<TranscriptionJobDto>>(Error.NotFound("Api.Job", "The transcription service no longer has this job."));
            var progress = Status == TranscriptionStatus.Done ? 1d : 0.5d;
            return Task.FromResult(Result<TranscriptionJobDto>.Success(
                new TranscriptionJobDto(jobId, Status, progress, null)));
        }


        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => Task.FromResult(Result<GradeResultDto>.Success(new GradeResultDto(100, target.Notes.Count, 0, 0, 0, 0, 0, 0, "Spot on.", [])));

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => Task.FromResult(Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null)));

        /// <summary>Not exercised here — quota has nothing to do with the health page.</summary>
        public Task<Result<int>> PingAsync(CancellationToken ct = default)
            => Task.FromResult(Result<int>.Success(1));
    }
}
