using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// The rewarded ad (<see cref="RewardedAds"/>): AdMob's callback is believed only under Google's signature, unlocks the
/// one sheet it was watched for (its job and its saved copy) on the account's own sheet, once per transaction, at most
/// <see cref="RewardedAds.PerDay"/> a day; and the phone is offered the rewarded unit only beside banner ads.
/// </summary>
public class RewardedAdsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private const string UnitId = "ca-app-pub-9689970545592081/5550001111";
    private const long KeyId = 3335741209;

    private readonly ECDsa _google = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TestHarness _h = new(Now);

    public void Dispose()
    {
        _google.Dispose();
        _h.Dispose();
    }

    [Fact]
    public void A_signature_is_checked_over_the_query_up_to_the_signature()
    {
        var query = Signed("ad_network=1&ad_unit=5550001111&custom_data=job%3Aj1&reward_amount=1&reward_item=play&timestamp=1&transaction_id=t1&user_id=u");
        var split = AdMobRewardCallback.Split(query);
        Assert.NotNull(split);
        Assert.Equal(KeyId, split.Value.KeyId);
        // Google signs the decoded query: the raw one, with custom_data's %3A, never verifies, as every real reward
        // showed in production on 21 Nov (AdMob's own test, nothing escaped, passed).
        Assert.False(AdMobRewardCallback.Verify(split.Value.Message, split.Value.Signature, Pem()));
        Assert.True(AdMobRewardCallback.VerifyQuery(split.Value.Message, split.Value.Signature, Pem()));
        Assert.False(AdMobRewardCallback.VerifyQuery(split.Value.Message.Replace("t1", "t2"), split.Value.Signature, Pem()));

        var reward = AdMobRewardCallback.Parse(split.Value.Message);
        Assert.Equal("5550001111", reward!.AdUnit);
        Assert.Equal("job:j1", reward.CustomData);
        Assert.Null(AdMobRewardCallback.Split("ad_unit=1&transaction_id=t"));
        Assert.Equal("5550001111", AdMobRewardCallback.UnitNumber(UnitId));
    }

    [Fact]
    public async Task A_rewarded_ad_unlocks_the_job_and_its_saved_sheet_once()
    {
        var user = Seed();
        var job = TranscriptionJob.Record("job-1", user.Id, Now.AddMinutes(-5));
        _h.Db.TranscriptionJobs.Add(job);
        var sheet = Sheet(user.Id, "job-1");
        _h.Db.SaveChanges();
        Assert.False(job.Unlocked);

        Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, "job:job-1", "tx-1")));
        Assert.True(job.Unlocked);
        Assert.True(sheet.Unlocked);

        Assert.Equal(RewardOutcome.AlreadyRecorded, await Grant(Callback(user.Id, "job:job-1", "tx-1")));
        Assert.Single(_h.Db.RewardedAdGrants);
    }

    [Fact]
    public async Task A_saved_sheet_named_unlocks_it_and_the_job_it_came_from()
    {
        var user = Seed();
        var job = TranscriptionJob.Record("job-2", user.Id, Now.AddMinutes(-5));
        _h.Db.TranscriptionJobs.Add(job);
        var sheet = Sheet(user.Id, "job-2");
        _h.Db.SaveChanges();

        Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, $"sheet:{sheet.Id}", "tx-2")));
        Assert.True(sheet.Unlocked);
        Assert.True(job.Unlocked);
    }

    [Fact]
    public async Task Nothing_is_unlocked_without_googles_signature_for_another_unit_or_someone_elses_sheet()
    {
        var user = Seed();
        var other = Seed("other@example.com");
        var theirs = TranscriptionJob.Record("theirs", other.Id, Now.AddMinutes(-5));
        _h.Db.TranscriptionJobs.Add(theirs);
        _h.Db.SaveChanges();

        var forged = Callback(user.Id, "job:theirs", "tx-f").Replace("transaction_id=tx-f", "transaction_id=tx-g");
        Assert.True((await Handle(forged)).IsFailure);

        Assert.Equal(RewardOutcome.NotGranted, await Grant(Callback(user.Id, "job:theirs", "tx-3")));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(Callback(user.Id, "job:theirs", "tx-4", unit: "9999")));
        Assert.False(theirs.Unlocked);
        Assert.Empty(_h.Db.RewardedAdGrants.Where(g => g.Granted));
    }

    [Fact]
    public async Task At_most_five_a_day()
    {
        var user = Seed();
        for (var i = 0; i <= RewardedAds.PerDay; i++)
            _h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"j{i}", user.Id, Now.AddMinutes(-5)));
        _h.Db.SaveChanges();

        for (var i = 0; i < RewardedAds.PerDay; i++)
            Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, $"job:j{i}", $"t{i}")));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(Callback(user.Id, $"job:j{RewardedAds.PerDay}", "t-last")));
        Assert.False(_h.Db.TranscriptionJobs.Single(j => j.JobId == $"j{RewardedAds.PerDay}").Unlocked);
    }

    [Fact]
    public async Task The_rewarded_unit_comes_only_beside_banner_ads()
    {
        var user = Seed();
        TrialFixtures.SpendTrial(_h, user.Id);
        var on = new AdsSettings
        {
            Enabled = true, SharePercent = 100, AndroidBannerUnitId = "ca-app-pub-9689970545592081/1", AndroidRewardedUnitId = UnitId,
        };
        Assert.Equal(UnitId, (await Read(user, on)).AdRewardedUnitId);
        Assert.Null((await Read(user, new AdsSettings { Enabled = false, AndroidBannerUnitId = "x", AndroidRewardedUnitId = UnitId })).AdRewardedUnitId);
    }

    [Fact]
    public async Task The_practice_unit_comes_only_beside_banner_ads()
    {
        const string practice = "ca-app-pub-9689970545592081/5550002222";
        var user = Seed();
        TrialFixtures.SpendTrial(_h, user.Id);
        var on = new AdsSettings
        {
            Enabled = true, AndroidBannerUnitId = "ca-app-pub-9689970545592081/1", AndroidRewardedUnitId = UnitId,
            AndroidPracticeRewardedUnitId = practice,
        };
        Assert.Equal(practice, (await Read(user, on)).AdPracticeUnitId);
        Assert.Null((await Read(user, new AdsSettings
        {
            Enabled = false, AndroidBannerUnitId = "x", AndroidPracticeRewardedUnitId = practice,
        })).AdPracticeUnitId);
        Assert.Null((await Read(user, new AdsSettings { Enabled = true, AndroidBannerUnitId = "x" })).AdPracticeUnitId);
    }

    [Fact]
    public async Task Ad_on_legacy_job_unlocks_as_before()
    {
        var user = Seed();
        var job = TranscriptionJob.Record("leg", user.Id, Now.AddMinutes(-5));
        _h.Db.TranscriptionJobs.Add(job);
        var sheet = Sheet(user.Id, "leg");
        _h.Db.SaveChanges();

        Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, "job:leg", "tl")));
        Assert.True(job.Unlocked);
        Assert.True(sheet.Unlocked);
    }

    [Fact]
    public async Task Ad_on_free_part_opens_playback_not_the_sheet()
    {
        var user = Seed();
        var job = TranscriptionJob.Record("fp", user.Id, Now.AddMinutes(-5));
        job.StampAccess(SongAccess.FreePart);
        _h.Db.TranscriptionJobs.Add(job);
        var sheet = Sheet(user.Id, "fp");
        sheet.StampFreePart(SongAccess.FreePart, null);
        _h.Db.SaveChanges();
        Assert.False(job.PlaybackOpen);

        Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, "job:fp", "tf")));
        Assert.True(job.PlaybackOpen);
        Assert.False(job.Unlocked);
        Assert.NotNull(job.RewardUnlockedAtUtc);
        Assert.False(sheet.Unlocked);
        Assert.Equal(SongAccess.FreePart, sheet.Access);

        // Named by the saved copy, the same.
        var job2 = TranscriptionJob.Record("fp2", user.Id, Now.AddMinutes(-5));
        job2.StampAccess(SongAccess.FreePart);
        _h.Db.TranscriptionJobs.Add(job2);
        var sheet2 = Sheet(user.Id, "fp2");
        sheet2.StampFreePart(SongAccess.FreePart, null);
        _h.Db.SaveChanges();
        Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, $"sheet:{sheet2.Id}", "tf2")));
        Assert.True(job2.PlaybackOpen);
        Assert.False(job2.Unlocked);
        Assert.Equal(SongAccess.FreePart, sheet2.Access);
    }

    [Fact]
    public async Task Ad_on_rough_locked_job_opens_playback_only()
    {
        var user = Seed();
        var job = TranscriptionJob.Record("rough", user.Id, Now.AddMinutes(-5));
        job.StampAccess(SongAccess.Locked);
        job.WaiveLowAccuracy(Now.AddMinutes(-4));
        _h.Db.TranscriptionJobs.Add(job);
        _h.Db.SaveChanges();

        Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, "job:rough", "tr")));
        Assert.True(job.PlaybackOpen);
        Assert.False(job.Unlocked);
    }

    [Fact]
    public async Task Ad_on_locked_job_grants_nothing_and_spends_no_cap()
    {
        var user = Seed();
        var locked = TranscriptionJob.Record("locked", user.Id, Now.AddMinutes(-5));
        locked.StampAccess(SongAccess.Locked);
        var whole = TranscriptionJob.Record("whole", user.Id, Now.AddMinutes(-5));
        whole.StampAccess(SongAccess.Whole);
        _h.Db.TranscriptionJobs.AddRange(locked, whole);
        for (var i = 0; i < RewardedAds.PerDay; i++)
            _h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"k{i}", user.Id, Now.AddMinutes(-5)));
        _h.Db.SaveChanges();

        Assert.Equal(RewardOutcome.NotGranted, await Grant(Callback(user.Id, "job:locked", "tk1")));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(Callback(user.Id, "job:whole", "tk2")));
        Assert.False(locked.PlaybackOpen);
        Assert.Null(locked.RewardUnlockedAtUtc);
        Assert.Null(whole.RewardUnlockedAtUtc);
        Assert.Equal(2, _h.Db.RewardedAdGrants.Count(g => !g.Granted));

        // The refused ads left the day's five untouched.
        for (var i = 0; i < RewardedAds.PerDay; i++)
            Assert.Equal(RewardOutcome.Granted, await Grant(Callback(user.Id, $"job:k{i}", $"tg{i}")));
    }

    private User Seed(string email = "free@example.com")
    {
        var user = User.Create("Free User", email, _h.Hasher.Hash("password123"), Now.AddDays(-90));
        _h.Db.Users.Add(user);
        _h.Db.SaveChanges();
        return user;
    }

    private Transcription Sheet(Guid userId, string jobId)
    {
        var sheet = new Transcription(userId, "Sheet", KeyParser.Parse("C major").Value, 100, "4/4", "<x/>", [], 0.9, jobId);
        _h.Db.Transcriptions.Add(sheet);
        return sheet;
    }

    private string Callback(Guid userId, string customData, string transaction, string unit = "5550001111")
        => Signed($"ad_network=5450213213286189855&ad_unit={unit}&custom_data={Uri.EscapeDataString(customData)}"
                  + $"&reward_amount=1&reward_item=playback&timestamp=1763640000000&transaction_id={transaction}&user_id={userId}");

    private string Signed(string message)
    {
        // Google signs the query decoded (its own verifier reads java.net.URI.getQuery()), not as it travels.
        var sig = _google.SignData(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(message)), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var websafe = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"?{message}&signature={websafe}&key_id={KeyId}";
    }

    private string Pem() => _google.ExportSubjectPublicKeyInfoPem();

    private async Task<RewardOutcome> Grant(string query)
    {
        var result = await Handle(query);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private Task<NoteFusion.Shared.Results.Result<RewardOutcome>> Handle(string query)
        => new GrantRewardedAdCommandHandler(
                _h.Db, new Keys(KeyId, Pem()), new AdsSettings { AndroidRewardedUnitId = UnitId }, _h.Clock,
                NullLogger<GrantRewardedAdCommandHandler>.Instance)
            .Handle(new GrantRewardedAdCommand(query), CancellationToken.None);

    private async Task<NoteFusion.Application.Billing.Dtos.SubscriptionDto> Read(User user, AdsSettings ads)
    {
        var result = await new GetMySubscriptionQueryHandler(
                _h.Db, new StubCurrentUser(user.Id), _h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                new StubClientIpAddress(null), ads)
            .Handle(new GetMySubscriptionQuery(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private sealed class Keys(long id, string pem) : IAdMobVerifierKeys
    {
        public Task<string?> PemAsync(long keyId, CancellationToken ct) => Task.FromResult(keyId == id ? pem : null);
    }
}
