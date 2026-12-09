using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Music;

/// <summary>
/// The console's Music page: counts read off the song and groove rows. Credits are 2,292 a generation sent to ElevenLabs, read from
/// how far each row got; trial against Pro is the owner's membership now (the rows do not record it); nothing a person wrote leaves.
/// </summary>
public class MusicAnalyticsTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private const string Secret = "my private idea about grandma";

    private static string Request(string language, string style, string? styleText = null) =>
        "{\"words\":null,\"idea\":\"" + Secret + "\",\"language\":\"" + language + "\",\"style\":\"" + style + "\",\"styleText\":"
        + (styleText is null ? "null" : "\"" + styleText + "\"") + ",\"voice\":\"female\",\"pace\":\"medium\",\"length\":\"short\",\"meter\":\"4/4\"}";

    private static User AddUser(TestHarness h, string email, bool pro)
    {
        var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-60));
        h.Db.Users.Add(user);
        if (pro)
        {
            var plan = Plan.Create(Guid.NewGuid(), $"pro_{user.Id:N}", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
            h.Db.Plans.Add(plan);
            h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-10), Now.AddDays(20), null, Now.AddDays(-10)));
        }
        h.Db.SaveChanges();
        return user;
    }

    private static MusicSong Song(TestHarness h, User u, DateTime at, string language, string style, MusicStatus reach, double? confidence = null,
        string? failCode = null, int generations = 0, bool trial = false)
    {
        var song = MusicSong.Queue(u.Id, Request(language, style), "dev", at, trial);
        Set(song, generations);
        if ((reach >= MusicStatus.Planned && reach != MusicStatus.Failed) || failCode == "MUSIC_REFUSED")
            song.Plan("{}", "A private title");
        if (reach is MusicStatus.Composed or MusicStatus.Reading or MusicStatus.Done)
            song.Compose("backing/k.mp3", "[]", null);
        if (reach is MusicStatus.Reading or MusicStatus.Done)
            song.Read("job-1");
        if (reach == MusicStatus.Done)
        {
            var sheet = new Transcription(u.Id, "Song", new MusicalKey(7, KeyMode.Major), 96, "4/4", "<score/>",
                [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], confidence ?? 0.8);
            h.Db.Transcriptions.Add(sheet);
            song.Finish(sheet.Id, at.AddMinutes(5));
        }
        if (reach == MusicStatus.Failed)
            song.Fail(failCode!, at.AddMinutes(1));
        h.Db.MusicSongs.Add(song);
        h.Db.SaveChanges();
        return song;
    }

    /// <summary>The count the worker saved before each send (the rows' own setter is private).</summary>
    private static void Set(object row, int generations)
        => row.GetType().GetProperty("Generations")!.SetValue(row, generations);

    private static void Groove(TestHarness h, User u, DateTime at, string feel, string? failCode = null, string? text = null,
        int generations = 0, bool trial = false)
    {
        var groove = MusicGroove.Queue(u.Id, Guid.NewGuid(), feel, text, 96, "4/4", "dev", at, trial);
        Set(groove, generations);
        if (failCode is null)
            groove.Finish("backing/g.mp3", 4, at.AddMinutes(1));
        else
            groove.Fail(failCode, at.AddMinutes(1));
        h.Db.MusicGrooves.Add(groove);
        h.Db.SaveChanges();
    }

    private static Task<NoteFusion.Shared.Results.Result<NoteFusion.Application.Analytics.Dtos.MusicAnalyticsDto>> Query(TestHarness h)
        => new GetMusicAnalyticsQueryHandler(h.Db, h.Clock).Handle(new GetMusicAnalyticsQuery(), CancellationToken.None);

    [Fact]
    public async Task Counts_songs_grooves_credits_trial_and_pro_and_confidence_from_the_rows()
    {
        using var h = new TestHarness(Now);
        var ada = AddUser(h, "ada@example.com", pro: true);
        var bola = AddUser(h, "bola@example.com", pro: false);
        var d1 = Now.AddDays(-1); // 8 Dec
        var d2 = Now.AddHours(-2); // 9 Dec

        // Ada was on her free try when she asked the first; she is Pro now, and the row still says Trial.
        Song(h, ada, d1, "en", "highlife", MusicStatus.Done, 0.8, generations: 1, trial: true);
        Song(h, ada, d2, "yo", "afrobeats", MusicStatus.Done, 0.6, generations: 2);                       // refused, then made
        Song(h, bola, d2, "en", "highlife", MusicStatus.Failed, failCode: "MUSIC_REFUSED", generations: 2, trial: true);
        Song(h, ada, d2, "en", "custom", MusicStatus.Failed, failCode: "AI_DECLINED");                    // never sent
        Song(h, ada, d2, "en", "highlife", MusicStatus.Planned);                                          // not sent yet
        Song(h, ada, d2, "en", "highlife", MusicStatus.Failed, failCode: "MUSIC_TIMED_OUT");              // timed out, never sent
        Song(h, ada, Now.AddDays(-90), "en", "highlife", MusicStatus.Done, 0.1, generations: 1);          // outside the window

        Groove(h, ada, d1, "highlife", generations: 1);
        Groove(h, ada, d2, "highlife", "MUSIC_GROOVE_OFF_TEMPO", generations: 2);                         // off tempo twice
        Groove(h, ada, d2, "custom", "MUSIC_SHEET_GONE", text: Secret);                                   // never sent
        Groove(h, bola, d2, "afrobeat", "MUSIC_STALLED", generations: 1, trial: true);

        var r = await Query(h);

        Assert.True(r.IsSuccess);
        var d = r.Value;
        Assert.Equal(6, d.Songs);
        Assert.Equal(4, d.Grooves);
        Assert.Equal(9, d.Generations);
        Assert.Equal(2_292, MusicAnalytics.CreditsPerGeneration);
        Assert.Equal(9L * 2_292, d.CreditsSpent);
        Assert.Equal(2, d.TrialSongs);
        Assert.Equal(4, d.ProSongs);
        Assert.Equal(0.7, d.MeanConfidence!.Value, 3);

        Assert.Equal([("highlife", 4), ("afrobeats", 1), ("custom", 1)], d.ByPreset.Select(p => (p.Id, p.Count)));
        Assert.Equal([("en", 5), ("yo", 1)], d.ByLanguage.Select(p => (p.Id, p.Count)));
        Assert.Equal(("highlife", 2), (d.ByFeel[0].Id, d.ByFeel[0].Count));
        Assert.Equal(6, d.Failures.Sum(f => f.Count));
        Assert.Equal(1, d.Failures.Single(f => f.Code == "MUSIC_REFUSED").Count);
        Assert.Equal(1, d.Failures.Single(f => f.Code == "MUSIC_GROOVE_OFF_TEMPO").Count);

        var eighth = d.Days.Single(x => x.Date == "2026-12-08");
        Assert.Equal((1, 1, 0), (eighth.Songs, eighth.Grooves, eighth.Failed));
        var ninth = d.Days.Single(x => x.Date == "2026-12-09");
        Assert.Equal((5, 3, 6), (ninth.Songs, ninth.Grooves, ninth.Failed));
        Assert.Equal(30 + 1, d.Days.Count);
    }

    [Fact]
    public async Task Nothing_a_person_wrote_is_in_the_answer_and_an_empty_window_is_zero()
    {
        using var h = new TestHarness(Now);
        var empty = await Query(h);
        Assert.Equal(0, empty.Value.CreditsSpent);
        Assert.Null(empty.Value.MeanConfidence);

        var ada = AddUser(h, "ada@example.com", pro: true);
        Song(h, ada, Now.AddHours(-1), "en", "custom", MusicStatus.Done);
        Groove(h, ada, Now.AddHours(-1), "custom", text: Secret);
        var json = System.Text.Json.JsonSerializer.Serialize((await Query(h)).Value);
        Assert.DoesNotContain("grandma", json);
        Assert.DoesNotContain("private title", json);
    }
}
