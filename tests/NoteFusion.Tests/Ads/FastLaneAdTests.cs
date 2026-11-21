using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Ads;

/// <summary>
/// The fast-lane ad (<see cref="RewardedAds"/>, <c>customData</c> <c>fast</c>): a free account after its trial watches a
/// rewarded ad, and the next transcription it sends within <see cref="FastLaneAds.UsableFor"/> goes in Pro's fast lane,
/// once; at most <see cref="RewardedAds.FastLaneAdsPerDay"/> in any 24 hours, its own cap, and never for Pro, already fast.
/// </summary>
public class FastLaneAdTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private const string UnlockUnitId = "ca-app-pub-9689970545592081/5550001111";
    private const string PracticeUnitId = "ca-app-pub-9689970545592081/5550002222";
    private const string FastLaneUnitId = "ca-app-pub-9689970545592081/5550003333";
    private const string InterstitialUnitId = "ca-app-pub-9689970545592081/5550004444";
    private const long KeyId = 3335741209;
    private const string Link = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    private readonly ECDsa _google = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TestHarness _h = new(Now);
    private readonly FakeApi _api = new();
    private int _tx;

    public void Dispose()
    {
        _google.Dispose();
        _h.Dispose();
    }

    [Fact]
    public void Target_reads_fast()
    {
        Assert.Equal(("fast", ""), RewardedAds.Target("fast"));
        Assert.Null(RewardedAds.Target("fast:1"));
    }

    [Fact]
    public async Task A_fast_lane_ad_puts_the_next_send_in_the_fast_lane()
    {
        var user = Free();
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "fast"));
        var grant = _h.Db.RewardedAdGrants.Single();
        Assert.Equal("fast", grant.Target);
        Assert.Null(grant.UsedAtUtc);

        _h.Clock.UtcNow = Now.AddMinutes(5);
        Assert.True((await Submit(user)).IsSuccess);

        Assert.Equal(TranscribePriority.High, _api.LastOptions!.Priority);
        Assert.Equal(Now.AddMinutes(5), _h.Db.RewardedAdGrants.Single().UsedAtUtc);
    }

    [Fact]
    public async Task It_is_spent_once()
    {
        var user = Free();
        await Grant(user.Id, "fast");
        _h.Clock.UtcNow = Now.AddMinutes(1);
        Assert.True((await Submit(user)).IsSuccess);
        Assert.Equal(TranscribePriority.High, _api.LastOptions!.Priority);

        Assert.True((await Submit(user)).IsSuccess);
        Assert.Equal(TranscribePriority.Normal, _api.LastOptions!.Priority);
    }

    [Fact]
    public async Task It_expires()
    {
        var user = Free();
        await Grant(user.Id, "fast");

        _h.Clock.UtcNow = Now.AddMinutes(11);
        Assert.True((await Submit(user)).IsSuccess);

        Assert.Equal(TranscribePriority.Normal, _api.LastOptions!.Priority);
        Assert.Null(_h.Db.RewardedAdGrants.Single().UsedAtUtc);
    }

    [Fact]
    public async Task The_newest_unused_grant_is_the_one_spent()
    {
        var user = Free();
        Seeded(user, "fast", granted: true, Now.AddMinutes(-8));
        Seeded(user, "fast", granted: false, Now.AddMinutes(-2));
        Seeded(user, "fast", granted: true, Now.AddMinutes(-4));

        Assert.True((await Submit(user)).IsSuccess);

        var used = _h.Db.RewardedAdGrants.Single(g => g.UsedAtUtc != null);
        Assert.Equal(Now.AddMinutes(-4), used.CreatedAtUtc);
    }

    [Fact]
    public async Task A_refused_send_spends_nothing()
    {
        var user = Free();
        await Grant(user.Id, "fast");
        _api.Refuse = true;

        Assert.True((await Submit(user)).IsFailure);

        Assert.Null(_h.Db.RewardedAdGrants.Single().UsedAtUtc);
    }

    [Fact]
    public async Task A_repeated_send_is_its_first_job_and_spends_no_second_grant()
    {
        var user = Free();
        await Grant(user.Id, "fast");
        var first = await Submit(user, key: "take-1.0");
        Assert.Equal(TranscribePriority.High, _api.LastOptions!.Priority);
        await Grant(user.Id, "fast");
        var calls = _api.Calls;

        var again = await Submit(user, key: "take-1.0");

        Assert.Equal(first.Value, again.Value);
        Assert.Equal(calls, _api.Calls);
        Assert.Equal(1, _h.Db.RewardedAdGrants.Count(g => g.UsedAtUtc != null));
    }

    [Fact]
    public async Task A_linked_song_takes_it_too()
    {
        var user = Free();
        await Grant(user.Id, "fast");

        Assert.True((await SubmitLink(user)).IsSuccess);

        Assert.Equal(TranscribePriority.High, _api.LastOptions!.Priority);
        Assert.NotNull(_h.Db.RewardedAdGrants.Single().UsedAtUtc);
    }

    [Fact]
    public async Task The_fourth_in_24_hours_is_not_granted()
    {
        var user = Free();
        for (var i = 0; i < RewardedAds.FastLaneAdsPerDay; i++)
            Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "fast"));

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, "fast"));

        // A day on, the cap has rolled past them.
        _h.Clock.UtcNow = Now.AddHours(24).AddMinutes(1);
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "fast"));
    }

    [Fact]
    public async Task A_Pro_account_is_not_granted()
    {
        var user = Free();
        MakePro(user.Id);

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, "fast"));
        Assert.False(_h.Db.RewardedAdGrants.Single().Granted);
    }

    [Fact]
    public async Task A_choir_singer_is_not_granted()
    {
        var director = Free("director@example.com");
        var singer = Free("singer@example.com");
        var plan = Plan.Create(Guid.NewGuid(), "choir_monthly_ngn", "NoteFusion Choir (Monthly)", 2_500_000, "NGN", BillingInterval.Monthly);
        _h.Db.Plans.Add(plan);
        var choir = Choir.Start(director.Id, "St Mary's", "ABCDEFGH", plan.Id, 25, PaymentProvider.Paystack,
            Now.AddDays(-5), Now.AddDays(25), Now.AddDays(-5));
        _h.Db.Choirs.Add(choir);
        _h.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer.Id, Now.AddDays(-4)));
        _h.Db.SaveChanges();

        Assert.Equal(RewardOutcome.NotGranted, await Grant(singer.Id, "fast"));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(director.Id, "fast"));
        Assert.All(_h.Db.RewardedAdGrants, g => Assert.False(g.Granted));
    }

    [Fact]
    public async Task A_trial_send_is_fast_already_and_leaves_a_waiting_grant_unspent()
    {
        var user = User.Create("New User", "new@example.com", _h.Hasher.Hash("password123"), Now.AddDays(-1));
        user.RecordCountry("NG");
        _h.Db.Users.Add(user);
        _h.Db.SaveChanges();
        Seeded(user, "fast", granted: true, Now.AddMinutes(-2));

        Assert.True((await Submit(user)).IsSuccess);

        Assert.True(_h.Db.TranscriptionJobs.Single().IsTrial);
        Assert.Equal(TranscribePriority.High, _api.LastOptions!.Priority);
        Assert.Null(_h.Db.RewardedAdGrants.Single().UsedAtUtc);
    }

    [Fact]
    public async Task Fast_lane_ads_and_sheet_unlocks_never_use_up_each_other()
    {
        var user = Free();
        for (var i = 0; i < RewardedAds.FastLaneAdsPerDay; i++)
            Seeded(user, "fast", granted: true, Now.AddHours(-2).AddMinutes(i));
        _h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-unlock", user.Id, Now.AddMinutes(-5)));
        _h.Db.SaveChanges();
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "job:job-unlock", unit: "5550001111"));

        var other = Free("other@example.com");
        for (var i = 0; i < RewardedAds.PerDay; i++)
            Seeded(other, $"job:j{i}", granted: true, Now.AddHours(-1).AddMinutes(i));
        Assert.Equal(RewardOutcome.Granted, await Grant(other.Id, "fast"));
    }

    [Fact]
    public async Task The_subscription_says_how_many_are_left_beside_the_practice_unit()
    {
        var user = Free();
        var ads = new AdsSettings
        {
            Enabled = true, SharePercent = 100, AndroidBannerUnitId = "ca-app-pub-9689970545592081/1",
            AndroidRewardedUnitId = UnlockUnitId, AndroidPracticeRewardedUnitId = PracticeUnitId,
        };
        Assert.Equal(RewardedAds.FastLaneAdsPerDay, (await Shown(user, ads)).FastLaneAdsLeft);

        await Grant(user.Id, "fast");
        Seeded(user, "fast", granted: false, Now.AddMinutes(-1));
        Seeded(user, "hearts", granted: true, Now.AddMinutes(-1));
        Assert.Equal(RewardedAds.FastLaneAdsPerDay - 1, (await Shown(user, ads)).FastLaneAdsLeft);

        Assert.Null((await Shown(user, new AdsSettings { Enabled = true, AndroidBannerUnitId = "x" })).FastLaneAdsLeft);
        Assert.Null((await Shown(user, new AdsSettings
        {
            Enabled = false, AndroidBannerUnitId = "x", AndroidPracticeRewardedUnitId = PracticeUnitId,
        })).FastLaneAdsLeft);
    }

    [Fact]
    public async Task The_fast_lane_plays_its_own_unit_when_one_is_set()
    {
        var user = Free();
        var both = new AdsSettings
        {
            Enabled = true, AndroidBannerUnitId = "x", AndroidPracticeRewardedUnitId = PracticeUnitId,
            AndroidFastLaneRewardedUnitId = FastLaneUnitId,
        };
        var shown = await Shown(user, both);
        Assert.Equal(FastLaneUnitId, shown.AdFastLaneUnitId);
        Assert.Equal(PracticeUnitId, shown.AdPracticeUnitId);
        Assert.Equal(RewardedAds.FastLaneAdsPerDay, shown.FastLaneAdsLeft);

        var practiceOnly = await Shown(user, new AdsSettings { Enabled = true, AndroidBannerUnitId = "x", AndroidPracticeRewardedUnitId = PracticeUnitId });
        Assert.Equal(PracticeUnitId, practiceOnly.AdFastLaneUnitId);

        var fastOnly = await Shown(user, new AdsSettings { Enabled = true, AndroidBannerUnitId = "x", AndroidFastLaneRewardedUnitId = FastLaneUnitId });
        Assert.Null(fastOnly.AdPracticeUnitId);
        Assert.Equal(FastLaneUnitId, fastOnly.AdFastLaneUnitId);
        Assert.Equal(RewardedAds.FastLaneAdsPerDay, fastOnly.FastLaneAdsLeft);
    }

    [Fact]
    public async Task The_callback_takes_the_fast_lane_unit_and_still_refuses_a_stranger()
    {
        var user = Free();
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "fast", unit: "5550003333"));
        var query = Signed($"ad_network=5450213213286189855&ad_unit=5550009999&custom_data=fast"
                           + $"&reward_amount=1&reward_item=fast&timestamp=1763640000000&transaction_id=tx-{++_tx}&user_id={user.Id}");
        var refused = await Handler().Handle(new GrantRewardedAdCommand(query), CancellationToken.None);
        Assert.Equal(RewardOutcome.NotGranted, refused.Value);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>A free account after its trial, with bought transcriptions enough for every send a test makes.</summary>
    [Fact]
    public void Target_reads_a_waiting_job()
    {
        Assert.Equal(("lane", "job-7"), RewardedAds.Target("lane:job-7"));
        Assert.Null(RewardedAds.Target("lane:"));
        Assert.True(RewardedAds.IsFastLane("lane:job-7"));
        Assert.True(RewardedAds.IsFastLane("fast"));
        Assert.False(RewardedAds.IsFastLane("job:job-7"));
    }

    [Fact]
    public async Task A_rewarded_interstitial_moves_the_accounts_waiting_job_into_the_fast_lane()
    {
        var user = Free();
        var jobId = await Sent(user);

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, $"lane:{jobId}", "5550004444"));
        Assert.Equal([jobId], _api.Promoted);
        Assert.Equal($"lane:{jobId}", _h.Db.RewardedAdGrants.Single(g => g.Target.StartsWith("lane:")).Target);
    }

    [Fact]
    public async Task A_job_the_worker_had_started_is_not_granted()
    {
        var user = Free();
        var jobId = await Sent(user);
        _api.Promotes = false;

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"lane:{jobId}", "5550004444"));
        Assert.False(_h.Db.RewardedAdGrants.Single(g => g.Target.StartsWith("lane:")).Granted);
    }

    [Fact]
    public async Task Another_accounts_job_is_never_moved()
    {
        var owner = Free();
        var jobId = await Sent(owner);
        var stranger = Free("stranger@example.com");

        Assert.Equal(RewardOutcome.NotGranted, await Grant(stranger.Id, $"lane:{jobId}", "5550004444"));
        Assert.Empty(_api.Promoted);
    }

    [Fact]
    public async Task Both_fast_lanes_share_one_cap()
    {
        var user = Free();
        Seeded(user, "fast", granted: true, Now.AddHours(-2));
        Seeded(user, "lane:old-1", granted: true, Now.AddHours(-1));
        Seeded(user, "lane:old-2", granted: true, Now.AddMinutes(-30));
        var jobId = await Sent(user);

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"lane:{jobId}", "5550004444"));
        Assert.Empty(_api.Promoted);
        Assert.Equal(0, await FastLaneAds.LeftAsync(_h.Db, user.Id, Now, default));
    }

    [Fact]
    public async Task A_Pro_accounts_job_is_in_the_fast_lane_already()
    {
        var user = Free();
        var jobId = await Sent(user);
        MakePro(user.Id);

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"lane:{jobId}", "5550004444"));
        Assert.Empty(_api.Promoted);
    }

    /// <summary>Sends a take and answers its job's id (the worker's), as the phone holds it.</summary>
    private async Task<string> Sent(User user)
    {
        var sent = await Submit(user);
        Assert.True(sent.IsSuccess);
        var job = _h.Db.TranscriptionJobs.OrderByDescending(j => j.CreatedAtUtc).First(j => j.UserId == user.Id && j.SettledAtUtc == null);
        return job.JobId;
    }

    private User Free(string email = "free@example.com")
    {
        var user = User.Create("Free User", email, _h.Hasher.Hash("password123"), Now.AddDays(-90));
        user.RecordCountry("NG");
        _h.Db.Users.Add(user);
        _h.Db.SaveChanges();
        TrialFixtures.SpendTrial(_h, user.Id);
        for (var i = 0; i < 3; i++)
        {
            var tx = PaymentTransaction.Create(user.Id, Guid.NewGuid(), PaymentProvider.Paystack, $"checkout:{email}:{i}", $"NF_{email}_{i}",
                300_000, "NGN", Now.AddDays(-1));
            _h.Db.PaymentTransactions.Add(tx);
            _h.Db.LedgerEntries.Add(LedgerEntry.Create(
                user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 300_000, "NGN", "One song", Now.AddDays(-1)));
        }
        _h.Db.SaveChanges();
        return user;
    }

    private void MakePro(Guid userId)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN", BillingInterval.Monthly);
        _h.Db.Plans.Add(plan);
        _h.Db.Subscriptions.Add(Subscription.Start(userId, plan.Id, PaymentProvider.Paystack, Now.AddDays(-5), Now.AddDays(25), $"sub_{userId:N}", Now));
        _h.Db.SaveChanges();
    }

    private void Seeded(User user, string target, bool granted, DateTime at)
    {
        _h.Db.RewardedAdGrants.Add(RewardedAdGrant.Record(user.Id, $"seed-{++_tx}", target, granted, at));
        _h.Db.SaveChanges();
    }

    private Task<Result<string>> Submit(User user, string? key = null)
        => new SubmitTranscriptionCommandHandler(
                _api, _h.Db, new StubCurrentUser(user.Id), _h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                _h.DeviceRegister, _h.Activity(user.Id), _h.QuotaGate)
            .Handle(new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), "clip.m4a", TranscriptionMode.Melody, null, null,
                IdempotencyKey: key), CancellationToken.None);

    private Task<Result<string>> SubmitLink(User user)
        => new SubmitLinkTranscriptionCommandHandler(
                _api, _h.Db, new StubCurrentUser(user.Id), _h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                _h.Activity(user.Id), _h.QuotaGate)
            .Handle(new SubmitLinkTranscriptionCommand(Link, TranscriptionMode.Melody, null, null), CancellationToken.None);

    private async Task<Application.Billing.Dtos.SubscriptionDto> Shown(User user, AdsSettings ads)
    {
        var result = await new GetMySubscriptionQueryHandler(
                _h.Db, new StubCurrentUser(user.Id), _h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                new StubClientIpAddress(null), ads)
            .Handle(new GetMySubscriptionQuery(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private async Task<RewardOutcome> Grant(Guid userId, string customData, string unit = "5550002222")
    {
        var query = Signed($"ad_network=5450213213286189855&ad_unit={unit}&custom_data={Uri.EscapeDataString(customData)}"
                           + $"&reward_amount=1&reward_item=fast&timestamp=1763640000000&transaction_id=tx-{++_tx}&user_id={userId}");
        var result = await Handler().Handle(new GrantRewardedAdCommand(query), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private GrantRewardedAdCommandHandler Handler()
        => new(_h.Db, new Keys(KeyId, _google.ExportSubjectPublicKeyInfoPem()),
            new AdsSettings
            {
                AndroidRewardedUnitId = UnlockUnitId, AndroidPracticeRewardedUnitId = PracticeUnitId,
                AndroidFastLaneRewardedUnitId = FastLaneUnitId, AndroidRewardedInterstitialUnitId = InterstitialUnitId,
            },
            _h.Clock, NullLogger<GrantRewardedAdCommandHandler>.Instance, _api);

    private string Signed(string message)
    {
        // Google signs the query decoded (its own verifier reads java.net.URI.getQuery()), not as it travels.
        var sig = _google.SignData(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(message)), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var websafe = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"?{message}&signature={websafe}&key_id={KeyId}";
    }

    private sealed class Keys(long id, string pem) : IAdMobVerifierKeys
    {
        public Task<string?> PemAsync(long keyId, CancellationToken ct) => Task.FromResult(keyId == id ? pem : null);
    }

    /// <summary>A worker that takes every job (or refuses it, when told to) and remembers the options it was sent.</summary>
    private sealed class FakeApi : ITranscriptionApi
    {
        public bool Refuse { get; set; }
        public int Calls { get; private set; }
        /// <summary>Whether the worker says it moved a job (it had not started yet); the jobs it was asked to move.</summary>
        public bool Promotes { get; set; } = true;
        public List<string> Promoted { get; } = [];

        public Task<bool> PromoteJobAsync(string jobId, CancellationToken ct = default)
        {
            Promoted.Add(jobId);
            return Task.FromResult(Promotes);
        }
        public TranscribeOptions? LastOptions { get; private set; }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            Calls++;
            LastOptions = options;
            return Task.FromResult(Refuse
                ? Result.Failure<string>(Error.Network("Worker", "down"))
                : Result<string>.Success($"job-{Calls}"));
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(score, fileName, options, ct);

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(Stream.Null, "link", options, ct);

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
            => Task.FromResult(Result<TranscriptionJobDto>.Success(new TranscriptionJobDto(jobId, TranscriptionStatus.Processing, 0.5, null)));

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => Task.FromResult(Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null)));

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
