using NoteFusion.Application.Music;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Music;

/// <summary>
/// The allowance, counted from the song and groove rows alone (as Notes' credits are counted from turn rows): Pro's 10 songs and
/// 30 grooves a UTC month; a free account's one of each, ever, shared by its inbox and phone; a failed row costs nothing.
/// </summary>
public class MusicAllowanceTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly MusicSettings Settings = new() { Enabled = true };

    private static User Seed(TestHarness h, string email)
    {
        var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-30));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void GoPro(TestHarness h, User user, DateTime until)
    {
        var start = Now.AddDays(-20);
        var plan = Plan.Create(Guid.NewGuid(), $"pro_monthly_usd_{user.Id:N}", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, start, until, null, start));
        h.Db.SaveChanges();
    }

    private static void Song(TestHarness h, User user, DateTime at, bool failed = false, string? device = null)
    {
        var song = MusicSong.Queue(user.Id, "{}", device ?? StubDeviceFingerprint.OwnPhone(user.Id), at);
        if (failed)
            song.Fail("MUSIC_FAILED", at);
        h.Db.MusicSongs.Add(song);
        h.Db.SaveChanges();
    }

    private static void Groove(TestHarness h, User user, DateTime at, bool failed = false, string? device = null)
    {
        // A sheet that was never saved, or has been deleted: the count never looks at it.
        var groove = MusicGroove.Queue(user.Id, Guid.NewGuid(), "highlife", null, 96, "4/4", device ?? StubDeviceFingerprint.OwnPhone(user.Id), at);
        if (failed)
            groove.Fail("MUSIC_FAILED", at);
        h.Db.MusicGrooves.Add(groove);
        h.Db.SaveChanges();
    }

    private static Task<MusicBalance> Read(TestHarness h, User user, bool pro, string? device = "own")
        => MusicAllowance.ReadAsync(h.Db, h.Clock, Settings, user.Id, device == "own" ? StubDeviceFingerprint.OwnPhone(user.Id) : device, pro, default);

    [Fact]
    public async Task Pro_has_ten_songs_and_thirty_grooves_a_UTC_month_that_come_back_on_the_first()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, Now.AddDays(60));
        for (var i = 0; i < 4; i++)
            Song(h, ada, Now.AddDays(-1));
        for (var i = 0; i < 31; i++)
            Groove(h, ada, Now.AddDays(-1));
        Song(h, ada, new DateTime(2026, 11, 30, 23, 59, 0, DateTimeKind.Utc)); // last month's

        var december = await Read(h, ada, pro: true);
        Assert.Equal((6, 10, 0, 30), (december.SongsLeft, december.SongsPerMonth, december.GroovesLeft, december.GroovesPerMonth));
        Assert.False(december.TrialSong);
        Assert.False(december.TrialGroove);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), december.ResetsAtUtc);

        h.Clock.UtcNow = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var january = await Read(h, ada, pro: true);
        Assert.Equal((10, 30), (january.SongsLeft, january.GroovesLeft));
        Assert.Equal(new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc), january.ResetsAtUtc);
    }

    [Fact]
    public async Task A_free_account_has_one_song_and_one_groove_ever_shared_with_its_inbox_and_phone()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@gmail.com");
        var alias = Seed(h, "a.da+x@gmail.com");  // the same inbox
        var chi = Seed(h, "chi@example.com");      // another inbox, on Ada's phone
        var tolu = Seed(h, "tolu@example.com");
        Song(h, ada, Now.AddDays(-40), device: "phone-1");

        var spent = await Read(h, ada, pro: false, "phone-1");
        Assert.Equal((0, 0, 1, false, true), (spent.SongsLeft, spent.SongsPerMonth, spent.GroovesLeft, spent.TrialSong, spent.TrialGroove));
        Assert.Null(spent.ResetsAtUtc);
        Assert.Equal(0, (await Read(h, alias, pro: false)).SongsLeft);
        Assert.Equal(0, (await Read(h, chi, pro: false, "phone-1")).SongsLeft);
        var fresh = await Read(h, tolu, pro: false);
        Assert.Equal((1, 1, true, true), (fresh.SongsLeft, fresh.GroovesLeft, fresh.TrialSong, fresh.TrialGroove));

        // Once ever: months later it has not come back.
        h.Clock.UtcNow = Now.AddDays(200);
        Assert.Equal(0, (await Read(h, ada, pro: false, "phone-1")).SongsLeft);
    }

    [Fact]
    public async Task A_failed_row_costs_nothing_and_a_groove_row_counts_after_its_sheet_is_gone()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        Song(h, ada, Now.AddDays(-1), failed: true);
        Groove(h, ada, Now.AddDays(-1), failed: true);
        var untouched = await Read(h, ada, pro: false);
        Assert.Equal((1, 1), (untouched.SongsLeft, untouched.GroovesLeft));

        Groove(h, ada, Now.AddDays(-1));   // its sheet does not exist
        var made = await Read(h, ada, pro: false);
        Assert.Equal((1, 0), (made.SongsLeft, made.GroovesLeft));
    }

    [Fact]
    public async Task Without_a_phone_a_free_account_is_counted_by_account_and_inbox_only()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        var chi = Seed(h, "chi@example.com");
        Song(h, chi, Now.AddDays(-1), device: "phone-1");

        Assert.Equal(1, (await Read(h, ada, pro: false, device: null)).SongsLeft);
        Assert.Equal(0, (await Read(h, ada, pro: false, device: "phone-1")).SongsLeft);
    }

    [Fact]
    public async Task The_limits_come_from_the_settings()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, Now.AddDays(10));
        var small = new MusicSettings { Enabled = true, ProSongsPerMonth = 2, ProGroovesPerMonth = 3 };
        Song(h, ada, Now.AddDays(-1));

        var balance = await MusicAllowance.ReadAsync(h.Db, h.Clock, small, ada.Id, null, true, default);

        Assert.Equal((1, 2, 3, 3), (balance.SongsLeft, balance.SongsPerMonth, balance.GroovesLeft, balance.GroovesPerMonth));
    }
}
