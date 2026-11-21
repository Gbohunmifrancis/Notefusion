using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Practice;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Ads;

/// <summary>
/// The practice rewards a rewarded ad can buy (<see cref="RewardedAds"/>, <c>customData</c> <c>hearts</c> or
/// <c>xp:{sessionId}</c>): a heart back, never above five; a good take's XP doubled, once, on the singer's own take; each
/// kind with its own cap in any 24 hours, so one never uses up another; and the callback takes either of our two units.
/// </summary>
public class PracticeRewardedAdsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);
    private const string UnlockUnitId = "ca-app-pub-9689970545592081/5550001111";
    private const string PracticeUnitId = "ca-app-pub-9689970545592081/5550002222";
    private const long KeyId = 3335741209;

    private readonly ECDsa _google = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TestHarness _h = new(Now);
    private int _tx;

    public void Dispose()
    {
        _google.Dispose();
        _h.Dispose();
    }

    // ── Hearts ──────────────────────────────────────────────────────────────

    [Fact]
    public void Target_reads_hearts_and_a_take_to_double()
    {
        var session = Guid.NewGuid();
        Assert.Equal(("hearts", ""), RewardedAds.Target("hearts"));
        Assert.Equal(("xp", session.ToString()), RewardedAds.Target($"xp:{session.ToString().ToUpperInvariant()}"));
        Assert.Null(RewardedAds.Target("xp:not-a-take"));
        Assert.Null(RewardedAds.Target("hearts:1"));
        Assert.Equal(("job", "j1"), RewardedAds.Target("job:j1"));
    }

    [Fact]
    public async Task A_heart_ad_gives_one_heart()
    {
        var user = Seed();
        Loss(user, Now.AddMinutes(-30));
        Assert.Equal(4, (await Hearts(user)).Hearts);

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "hearts"));

        var hearts = await Hearts(user);
        Assert.Equal(5, hearts.Hearts);
        Assert.Equal(PracticeRules.HeartAdsPerDay - 1, hearts.HeartAdsLeft);
        Assert.Equal(PracticeHearts.HeartsTarget, _h.Db.RewardedAdGrants.Single().Target);
    }

    [Fact]
    public async Task A_heart_ad_at_full_is_recorded_not_granted()
    {
        var user = Seed();

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, "hearts"));

        var row = _h.Db.RewardedAdGrants.Single();
        Assert.False(row.Granted);
        Assert.Equal(PracticeRules.HeartAdsPerDay, (await Hearts(user)).HeartAdsLeft);
        // AdMob sending it again finds the transaction used.
        Assert.Equal(RewardOutcome.AlreadyRecorded, await Grant(user.Id, "hearts", row.TransactionId));
    }

    [Fact]
    public async Task An_ungranted_heart_ad_does_not_count_toward_the_ten()
    {
        var user = Seed();
        for (var i = 0; i < PracticeRules.HeartAdsPerDay - 1; i++)
            Seeded(user, "hearts", granted: true, Now.AddHours(-3).AddMinutes(i));
        Seeded(user, "hearts", granted: false, Now.AddHours(-2));
        Loss(user, Now.AddMinutes(-10));

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "hearts"));
    }

    [Fact]
    public async Task The_eleventh_heart_ad_in_a_day_is_not_granted()
    {
        var user = Seed();
        for (var i = 0; i < PracticeRules.HeartAdsPerDay; i++)
            Seeded(user, "hearts", granted: true, Now.AddHours(-3).AddMinutes(i));
        Loss(user, Now.AddMinutes(-10));
        Assert.Equal(4, (await Hearts(user)).Hearts);

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, "hearts"));
        Assert.Equal(4, (await Hearts(user)).Hearts);

        // A day on, the cap has rolled past them.
        _h.Clock.UtcNow = Now.AddHours(22);
        Loss(user, _h.Clock.UtcNow.AddMinutes(-1));
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "hearts"));
    }

    // ── Double XP ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Double_xp_doubles_one_good_take_once()
    {
        var user = Seed();
        // A day already at the cap, then a good take: its doubled part rides over the cap.
        for (var i = 0; i < 10; i++)
            Take(user, PracticeKind.Drill, 100, Now.AddMinutes(-60 + i));
        var good = Take(user, PracticeKind.Drill, 85, Now.AddMinutes(-5));
        var before = PracticeMath.XpByDay(await PracticeRecorder.FactsAsync(_h.Db, user.Id, default))[Today];
        Assert.True(before >= PracticeRules.DailyXpCap);

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, $"xp:{good.Id}"));

        var after = PracticeMath.XpByDay(await PracticeRecorder.FactsAsync(_h.Db, user.Id, default))[Today];
        Assert.Equal(before + PracticeRules.BaseXp(PracticeKind.Drill, 85), after);
        Assert.Equal(PracticeRules.DoubleXpAdsPerDay - 1, (await Hearts(user)).DoubleXpAdsLeft);

        // Once per take.
        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"xp:{good.Id}"));
        Assert.Equal(after, PracticeMath.XpByDay(await PracticeRecorder.FactsAsync(_h.Db, user.Id, default))[Today]);
    }

    [Fact]
    public async Task Double_xp_is_not_granted_for_another_singers_take_a_take_under_80_or_a_game()
    {
        var user = Seed();
        var other = Seed("other@example.com");
        var theirs = Take(other, PracticeKind.Drill, 95, Now.AddMinutes(-5));
        var weak = Take(user, PracticeKind.Drill, 79, Now.AddMinutes(-4));
        var game = Take(user, PracticeKind.Game, 100, Now.AddMinutes(-3));

        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"xp:{theirs.Id}"));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"xp:{weak.Id}"));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"xp:{game.Id}"));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"xp:{Guid.NewGuid()}"));
        Assert.Empty(_h.Db.RewardedAdGrants.Where(g => g.Granted));
    }

    [Fact]
    public async Task At_most_five_double_xp_ads_a_day()
    {
        var user = Seed();
        var takes = Enumerable.Range(0, PracticeRules.DoubleXpAdsPerDay + 1)
            .Select(i => Take(user, PracticeKind.Scale, 90, Now.AddMinutes(-30 + i)))
            .ToList();

        foreach (var take in takes.Take(PracticeRules.DoubleXpAdsPerDay))
            Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, $"xp:{take.Id}"));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, $"xp:{takes[^1].Id}"));
    }

    // ── One kind never uses up another ──────────────────────────────────────

    [Fact]
    public async Task Heart_and_xp_ads_never_use_up_the_five_sheet_unlocks()
    {
        var user = Seed();
        for (var i = 0; i < PracticeRules.HeartAdsPerDay; i++)
            Seeded(user, "hearts", granted: true, Now.AddHours(-2).AddMinutes(i));
        for (var i = 0; i < PracticeRules.DoubleXpAdsPerDay; i++)
            Seeded(user, $"xp:{Guid.NewGuid()}", granted: true, Now.AddHours(-1).AddMinutes(i));
        var job = TranscriptionJob.Record("job-1", user.Id, Now.AddMinutes(-5));
        _h.Db.TranscriptionJobs.Add(job);
        _h.Db.SaveChanges();

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "job:job-1", unit: "5550001111"));
        Assert.True(job.Unlocked);
    }

    [Fact]
    public async Task Five_sheet_unlocks_never_use_up_hearts_or_double_xp()
    {
        var user = Seed();
        for (var i = 0; i < RewardedAds.PerDay; i++)
            Seeded(user, $"job:j{i}", granted: true, Now.AddHours(-1).AddMinutes(i));
        Loss(user, Now.AddMinutes(-20));
        var good = Take(user, PracticeKind.Drill, 90, Now.AddMinutes(-5));

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "hearts"));
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, $"xp:{good.Id}"));
    }

    // ── Our units only ──────────────────────────────────────────────────────

    [Fact]
    public async Task The_callback_takes_both_of_our_units_and_refuses_a_third()
    {
        var user = Seed();
        Loss(user, Now.AddMinutes(-30));
        Loss(user, Now.AddMinutes(-20));

        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "hearts", unit: "5550002222"));
        Assert.Equal(RewardOutcome.Granted, await Grant(user.Id, "hearts", unit: "5550001111"));
        Loss(user, Now.AddMinutes(-1));
        Assert.Equal(RewardOutcome.NotGranted, await Grant(user.Id, "hearts", unit: "9999999999"));
        Assert.Equal(2, _h.Db.RewardedAdGrants.Count(g => g.Granted));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private User Seed(string email = "free@example.com")
    {
        var user = User.Create("Free User", email, _h.Hasher.Hash("password123"), Now.AddDays(-90));
        _h.Db.Users.Add(user);
        _h.Db.SaveChanges();
        return user;
    }

    private PracticeSession Take(User user, PracticeKind kind, int score, DateTime at)
    {
        var s = PracticeSession.Record(user.Id, kind, score, 8, 0, 0, 0, 6, at, DateOnly.FromDateTime(at), "g1u1-a@60");
        _h.Db.PracticeSessions.Add(s);
        _h.Db.SaveChanges();
        return s;
    }

    private void Loss(User user, DateTime at)
    {
        var s = PracticeSession.Record(user.Id, PracticeKind.Drill, 30, 1, 0, 2, 0, 3, at, DateOnly.FromDateTime(at), "d");
        s.MarkHeartSpent();
        _h.Db.PracticeSessions.Add(s);
        _h.Db.SaveChanges();
    }

    private void Seeded(User user, string target, bool granted, DateTime at)
    {
        _h.Db.RewardedAdGrants.Add(RewardedAdGrant.Record(user.Id, $"seed-{++_tx}", target, granted, at));
        _h.Db.SaveChanges();
    }

    private Task<NoteFusion.Application.Practice.Dtos.HeartsDto> Hearts(User user)
        => PracticeHearts.ReadAsync(_h.Db, user.Id, pro: false, user.CreatedAt, _h.Clock.UtcNow, default);

    private async Task<RewardOutcome> Grant(Guid userId, string customData, string? transaction = null, string unit = "5550002222")
    {
        var query = Signed($"ad_network=5450213213286189855&ad_unit={unit}&custom_data={Uri.EscapeDataString(customData)}"
                           + $"&reward_amount=1&reward_item=practice&timestamp=1763640000000&transaction_id={transaction ?? $"tx-{++_tx}"}&user_id={userId}");
        var result = await new GrantRewardedAdCommandHandler(
                _h.Db, new Keys(KeyId, _google.ExportSubjectPublicKeyInfoPem()),
                new AdsSettings { AndroidRewardedUnitId = UnlockUnitId, AndroidPracticeRewardedUnitId = PracticeUnitId }, _h.Clock,
                NullLogger<GrantRewardedAdCommandHandler>.Instance)
            .Handle(new GrantRewardedAdCommand(query), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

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
}
