using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library;
using NoteFusion.Application.Music;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Music;

/// <summary>
/// Asking for a song or a groove: the switch, the allowance (Pro's month, a free account's one try per account, inbox and phone),
/// the two-in-flight and day limits, the lease that lets one of two simultaneous free requests through, and the groove's own
/// rules (the owner's sheet, playback open, 4/4 or 3/4). Nothing here calls ElevenLabs: a request only writes a Queued row.
/// </summary>
public class MusicRequestTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private static SongRequestDto Song(string idea = "a harvest thanksgiving") => new(
        null, idea, "en", "highlife", null, "female", "medium", "short", "4/4");

    // ── The switch ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_request_is_MUSIC_OFF_while_the_switch_is_off_or_ElevenLabs_is_not_set_up()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var sheet = rig.Sheet(ada);

        foreach (var calls in new[] { rig.As(ada, new MusicSettings()), rig.As(ada, new MusicSettings { Enabled = true }, generatorReady: false) })
        {
            Assert.Equal("MUSIC_OFF", (await calls.SongAsync(Song())).Error.Code);
            Assert.Equal("MUSIC_OFF", (await calls.GrooveAsync(sheet.Id, "highlife")).Error.Code);
        }

        Assert.Empty(rig.H.Db.MusicSongs);
        Assert.Empty(rig.H.Db.MusicGrooves);
    }

    [Fact]
    public async Task A_words_only_request_without_an_idea_binds_and_is_taken()
    {
        // MVC answers 400 "required" for a missing field typed as a non-nullable reference; an idea is optional with words.
        var nullability = new System.Reflection.NullabilityInfoContext();
        Assert.Equal(System.Reflection.NullabilityState.Nullable,
            nullability.Create(typeof(SongRequestDto).GetProperty(nameof(SongRequestDto.Idea))!).ReadState);
        Assert.Equal(System.Reflection.NullabilityState.Nullable,
            nullability.Create(typeof(SongRequestDto).GetConstructors().Single().GetParameters().Single(p => p.Name == "Idea")).WriteState);
        var body = JsonSerializer.Deserialize<SongRequestDto>(
            """{"words":"Praise Him","language":"en","style":"highlife","voice":"female","pace":"medium","length":"short","meter":"4/4"}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Null(body.Idea);

        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var asked = await rig.As(ada).SongAsync(body);

        Assert.True(asked.IsSuccess, asked.IsFailure ? asked.Error.Message : null);
        using var json = JsonDocument.Parse((await rig.H.Db.MusicSongs.AsNoTracking().SingleAsync()).RequestJson);
        Assert.Equal("", json.RootElement.GetProperty("idea").GetString());
        Assert.Equal("Describe the song.", (await rig.As(ada).SongAsync(body with { Words = null })).Error.Message);
    }

    [Fact]
    public async Task A_request_queues_a_row_holding_the_phone_and_what_was_asked()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);

        var asked = await rig.As(ada).SongAsync(Song() with { Words = "  Praise Him  ", Idea = "  harvest  " });

        Assert.True(asked.IsSuccess, asked.IsFailure ? asked.Error.Message : null);
        var row = await rig.H.Db.MusicSongs.AsNoTracking().SingleAsync();
        Assert.Equal(asked.Value, row.Id);
        Assert.Equal((ada.Id, MusicStatus.Queued, StubDeviceFingerprint.OwnPhone(ada.Id), Now), (row.UserId, row.Status, row.DeviceFingerprint, row.CreatedAtUtc));
        using var json = JsonDocument.Parse(row.RequestJson);
        Assert.Equal("Praise Him", json.RootElement.GetProperty("words").GetString());
        Assert.Equal("harvest", json.RootElement.GetProperty("idea").GetString());
        Assert.Equal("highlife", json.RootElement.GetProperty("style").GetString());
    }

    [Theory]
    [InlineData("idea", "")]
    [InlineData("idea", "ab")]
    [InlineData("language", "fr")]
    [InlineData("style", "dubstep")]
    [InlineData("voice", "child")]
    [InlineData("pace", "frantic")]
    [InlineData("length", "epic")]
    [InlineData("meter", "6/8")]
    [InlineData("custom", "no text")]
    [InlineData("bigIdea", "x")]
    [InlineData("bigWords", "x")]
    [InlineData("bigStyleText", "x")]
    public async Task A_request_outside_the_limits_is_refused_and_nothing_is_queued(string field, string value)
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var request = field switch
        {
            "idea" => Song(value),
            "language" => Song() with { Language = value },
            "style" => Song() with { Style = value },
            "voice" => Song() with { Voice = value },
            "pace" => Song() with { Pace = value },
            "length" => Song() with { Length = value },
            "meter" => Song() with { Meter = value },
            "custom" => Song() with { Style = "custom", StyleText = null },
            "bigIdea" => Song(new string('x', 501)),
            "bigWords" => Song() with { Words = new string('x', 2001) },
            _ => Song() with { Style = "custom", StyleText = new string('x', 201) },
        };

        var refused = await rig.As(ada).SongAsync(request);

        Assert.True(refused.IsFailure);
        Assert.Equal(ErrorType.Validation, refused.Error.Type);
        Assert.Empty(rig.H.Db.MusicSongs);
    }

    [Fact]
    public async Task A_custom_style_with_its_words_is_taken()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);

        Assert.True((await rig.As(ada).SongAsync(Song() with { Style = "custom", StyleText = "slow calypso with steel pans" })).IsSuccess);
        Assert.True((await rig.As(ada).SongAsync(Song() with { Language = "yo", Voice = "male", Pace = "lively", Length = "full", Meter = "3/4" })).IsSuccess);
    }

    // ── Pro's month ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Pro_gets_ten_songs_a_month_then_MUSIC_MONTH_USED_and_the_next_month_is_fresh()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada, until: Now.AddDays(90));
        // Rows already done, so only the month's count (and not the two-in-flight limit) is at work.
        for (var i = 0; i < 10; i++)
            rig.Song(ada, MusicStatus.Done, Now.AddDays(-5 + i * 0.1));

        var used = await rig.As(ada).SongAsync(Song());
        Assert.Equal("MUSIC_MONTH_USED", used.Error.Code);

        // A song asked last month is not this month's.
        rig.H.Clock.UtcNow = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var january = await rig.As(ada).SongAsync(Song());
        Assert.True(january.IsSuccess, january.IsFailure ? january.Error.Code : null);
    }

    [Fact]
    public async Task A_failed_song_frees_its_place_and_a_running_one_holds_it()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        for (var i = 0; i < 9; i++)
            rig.Song(ada, MusicStatus.Done, Now.AddHours(-3));
        var failed = rig.Song(ada, MusicStatus.Failed, Now.AddHours(-2));

        // Nine done and a failed one: one is left.
        Assert.True((await rig.As(ada).SongAsync(Song())).IsSuccess);
        Assert.Equal("MUSIC_MONTH_USED", (await rig.As(ada).SongAsync(Song())).Error.Code);

        // The one in flight fails: its place is back.
        var running = await rig.H.Db.MusicSongs.SingleAsync(s => s.Status == MusicStatus.Queued);
        running.Fail("MUSIC_FAILED", Now);
        await rig.H.Db.SaveChangesAsync();
        Assert.True((await rig.As(ada).SongAsync(Song())).IsSuccess);
        Assert.Equal(MusicStatus.Failed, failed.Status);
    }

    [Fact]
    public async Task A_free_request_is_stamped_Trial_and_a_Pro_one_is_not()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var bola = rig.Member("bola@example.com");
        rig.GoPro(bola);
        var freeSheet = rig.Sheet(ada, whole: true);
        var proSheet = rig.Sheet(bola, whole: true);

        var song = await rig.As(ada).SongAsync(Song());
        var groove = await rig.As(ada).GrooveAsync(freeSheet.Id, "highlife");
        var proSong = await rig.As(bola).SongAsync(Song());
        var proGroove = await rig.As(bola).GrooveAsync(proSheet.Id, "highlife");

        Assert.True(rig.H.Db.MusicSongs.Single(s => s.Id == song.Value).Trial);
        Assert.True(rig.H.Db.MusicGrooves.Single(g => g.Id == groove.Value).Trial);
        Assert.False(rig.H.Db.MusicSongs.Single(s => s.Id == proSong.Value).Trial);
        Assert.False(rig.H.Db.MusicGrooves.Single(g => g.Id == proGroove.Value).Trial);
        // The stamp is the request's: going Pro later changes nothing.
        rig.GoPro(ada);
        Assert.True(rig.H.Db.MusicSongs.Single(s => s.Id == song.Value).Trial);
    }

    // ── A free account's one try ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_free_account_gets_one_song_then_MUSIC_PRO_ONLY()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");

        Assert.True((await rig.As(ada).SongAsync(Song())).IsSuccess);
        rig.SettleAll();
        var second = await rig.As(ada).SongAsync(Song());
        Assert.Equal("MUSIC_PRO_ONLY", second.Error.Code);
        Assert.Equal(ErrorType.Forbidden, second.Error.Type);

        // Once ever: a new month brings nothing back.
        rig.H.Clock.UtcNow = Now.AddDays(90);
        Assert.Equal("MUSIC_PRO_ONLY", (await rig.As(ada).SongAsync(Song())).Error.Code);
    }

    [Fact]
    public async Task The_free_try_is_shared_by_the_inbox_and_the_phone()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@gmail.com");
        var alias = rig.Member("a.da+hymns@gmail.com");   // the same inbox, another phone
        var chi = rig.Member("chi@example.com");           // another inbox, on Ada's phone
        var tolu = rig.Member("tolu@example.com");         // nothing in common

        Assert.True((await rig.As(ada, device: "phone-1").SongAsync(Song())).IsSuccess);
        rig.SettleAll();

        Assert.Equal("MUSIC_PRO_ONLY", (await rig.As(alias, device: "phone-2").SongAsync(Song())).Error.Code);
        Assert.Equal("MUSIC_PRO_ONLY", (await rig.As(chi, device: "phone-1").SongAsync(Song())).Error.Code);
        Assert.True((await rig.As(tolu, device: "phone-3").SongAsync(Song())).IsSuccess);
    }

    [Fact]
    public async Task A_free_request_with_no_phone_named_is_MUSIC_DEVICE_REQUIRED_but_Pro_needs_none()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var femi = rig.Member("femi@example.com");
        rig.GoPro(femi);

        Assert.Equal("MUSIC_DEVICE_REQUIRED", (await rig.As(ada, device: null).SongAsync(Song())).Error.Code);
        Assert.True((await rig.As(femi, device: null).SongAsync(Song())).IsSuccess);
        Assert.Single(rig.H.Db.MusicSongs);
    }

    [Fact]
    public async Task A_request_holds_the_accounts_own_keys_and_a_free_one_its_phone_and_inbox_too()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var femi = rig.Member("femi@example.com");
        rig.GoPro(femi);

        await rig.As(ada).SongAsync(Song());
        Assert.Contains($"music-user:{ada.Id}", rig.Gate.Keys);
        Assert.Contains("music-device:" + StubDeviceFingerprint.OwnPhone(ada.Id), rig.Gate.Keys);
        Assert.Contains("music-mailbox:ada@example.com", rig.Gate.Keys);
        Assert.DoesNotContain(rig.Gate.Keys, k => k.StartsWith("user:", StringComparison.Ordinal));

        rig.Gate.Keys.Clear();
        await rig.As(femi).SongAsync(Song());
        Assert.DoesNotContain(rig.Gate.Keys, k => k.StartsWith("music-device:", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Gate.Keys, k => k.StartsWith("music-mailbox:", StringComparison.Ordinal));
    }

    // ── Busy ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Two_in_flight_is_MUSIC_BUSY_and_one_finishing_makes_room()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        rig.Song(ada, MusicStatus.Queued, Now.AddMinutes(-5));
        var composing = rig.Song(ada, MusicStatus.Planned, Now.AddMinutes(-4));

        Assert.Equal("MUSIC_BUSY", (await rig.As(ada).SongAsync(Song())).Error.Code);

        // A groove in flight counts with the songs.
        composing.Compose("backing/x/a.mp3", "[]", null);
        composing.Read("job-1");
        composing.Finish(Guid.NewGuid(), Now);
        await rig.H.Db.SaveChangesAsync();
        Assert.True((await rig.As(ada).SongAsync(Song())).IsSuccess);
        Assert.Equal("MUSIC_BUSY", (await rig.As(ada).SongAsync(Song())).Error.Code);
    }

    [Fact]
    public async Task The_days_cap_across_every_account_is_MUSIC_BUSY_and_failed_rows_count_toward_it()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var chi = rig.Member("chi@example.com");
        rig.GoPro(ada);
        rig.Song(chi, MusicStatus.Done, Now.AddHours(-2));
        rig.Song(chi, MusicStatus.Failed, Now.AddHours(-1));
        var settings = new MusicSettings { Enabled = true, SongsPerDay = 2 };

        Assert.Equal("MUSIC_BUSY", (await rig.As(ada, settings).SongAsync(Song())).Error.Code);

        // Yesterday's do not count; nor does 0 (no cap).
        rig.H.Clock.UtcNow = Now.AddDays(1);
        Assert.True((await rig.As(ada, settings).SongAsync(Song())).IsSuccess);
        Assert.True((await rig.As(ada, new MusicSettings { Enabled = true, SongsPerDay = 0 }).SongAsync(Song())).IsSuccess);
    }

    // ── Grooves ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_groove_queues_a_row_for_the_sheet_at_its_tempo_and_meter()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var sheet = rig.Sheet(ada, bpm: 96, meter: "3/4");

        var asked = await rig.As(ada).GrooveAsync(sheet.Id, "church-3-4");

        Assert.True(asked.IsSuccess, asked.IsFailure ? asked.Error.Message : null);
        var row = await rig.H.Db.MusicGrooves.AsNoTracking().SingleAsync();
        Assert.Equal(
            (asked.Value, ada.Id, sheet.Id, "church-3-4", (string?)null, 96, "3/4", MusicStatus.Queued, StubDeviceFingerprint.OwnPhone(ada.Id)),
            (row.Id, row.UserId, row.TranscriptionId, row.Feel, row.FeelText, row.Bpm, row.Meter, row.Status, row.DeviceFingerprint));
    }

    [Fact]
    public async Task A_groove_asked_again_while_one_is_being_made_for_the_sheet_is_that_one_and_no_second_row()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var sheet = rig.Sheet(ada);
        var other = rig.Sheet(ada);

        var first = await rig.As(ada).GrooveAsync(sheet.Id, "highlife");
        // A dropped answer, a reload, another feel: the groove on its way is the answer, and nothing more is written.
        var again = await rig.As(ada).GrooveAsync(sheet.Id, "afrobeats");

        Assert.True(first.IsSuccess && again.IsSuccess);
        Assert.Equal(first.Value, again.Value);
        Assert.Equal(1, await rig.H.Db.MusicGrooves.CountAsync(g => g.TranscriptionId == sheet.Id));
        // Another sheet gets its own; once the first is done (or failed), the sheet may have a new one.
        Assert.NotEqual(first.Value, (await rig.As(ada).GrooveAsync(other.Id, "highlife")).Value);
        rig.SettleAll();
        var next = await rig.As(ada).GrooveAsync(sheet.Id, "afrobeats");
        Assert.True(next.IsSuccess);
        Assert.NotEqual(first.Value, next.Value);
        Assert.Equal(2, await rig.H.Db.MusicGrooves.CountAsync(g => g.TranscriptionId == sheet.Id));
    }

    [Fact]
    public async Task A_groove_has_its_own_count_Pro_thirty_a_month_and_a_free_account_one_ever()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var chi = rig.Member("chi@example.com");
        rig.GoPro(ada);
        var adaSheet = rig.Sheet(ada);
        var chiSheet = rig.Sheet(chi, whole: true);
        // Ada's songs are used up; her grooves are another count.
        for (var i = 0; i < 10; i++)
            rig.Song(ada, MusicStatus.Done, Now.AddDays(-3));
        for (var i = 0; i < 30; i++)
            rig.Groove(ada, adaSheet.Id, MusicStatus.Done, Now.AddDays(-2));

        Assert.Equal("MUSIC_MONTH_USED", (await rig.As(ada).GrooveAsync(adaSheet.Id, "highlife")).Error.Code);

        // A free account: one groove ever, whatever songs it has made.
        rig.Song(chi, MusicStatus.Done, Now.AddDays(-3));
        Assert.True((await rig.As(chi).GrooveAsync(chiSheet.Id, "highlife")).IsSuccess);
        rig.SettleAll();
        Assert.Equal("MUSIC_PRO_ONLY", (await rig.As(chi).GrooveAsync(chiSheet.Id, "highlife")).Error.Code);
    }

    [Fact]
    public async Task A_groove_made_for_a_sheet_that_was_deleted_still_counts()
    {
        using var rig = new Rig();
        var chi = rig.Member("chi@example.com");
        var sheet = rig.Sheet(chi, whole: true);
        Assert.True((await rig.As(chi).GrooveAsync(sheet.Id, "highlife")).IsSuccess);
        rig.SettleAll();

        rig.H.Db.Transcriptions.Remove(sheet);
        await rig.H.Db.SaveChangesAsync();
        var other = rig.Sheet(chi, whole: true);

        Assert.Equal("MUSIC_PRO_ONLY", (await rig.As(chi).GrooveAsync(other.Id, "highlife")).Error.Code);
    }

    [Fact]
    public async Task A_groove_wants_the_owners_own_sheet_with_playback_open()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var chi = rig.Member("chi@example.com");
        var locked = rig.Sheet(ada, access: SongAccess.Locked);
        var legacyLocked = rig.Sheet(ada);                          // made before pay per song, never unlocked
        var legacyUnlocked = rig.Sheet(ada, unlocked: true);        // a trial's or a bought one
        var whole = rig.Sheet(ada, whole: true);                    // a written song, or one opened with a credit
        var chis = rig.Sheet(chi, whole: true);

        Assert.Equal("MUSIC_GROOVE_LOCKED", (await rig.As(ada).GrooveAsync(locked.Id, "highlife")).Error.Code);
        Assert.Equal("MUSIC_GROOVE_LOCKED", (await rig.As(ada).GrooveAsync(legacyLocked.Id, "highlife")).Error.Code);
        Assert.Equal(ErrorType.Forbidden, (await rig.As(ada).GrooveAsync(locked.Id, "highlife")).Error.Type);
        Assert.Equal("LIBRARY_NOT_FOUND", (await rig.As(ada).GrooveAsync(chis.Id, "highlife")).Error.Code);
        Assert.Equal("LIBRARY_NOT_FOUND", (await rig.As(ada).GrooveAsync(Guid.NewGuid(), "highlife")).Error.Code);
        Assert.Empty(rig.H.Db.MusicGrooves);

        Assert.True((await rig.As(ada).GrooveAsync(legacyUnlocked.Id, "highlife")).IsSuccess);
        rig.SettleAll();
        rig.GoPro(ada);
        Assert.True((await rig.As(ada).GrooveAsync(whole.Id, "highlife")).IsSuccess);
        rig.SettleAll();
        // Pro opens every sheet's playback.
        Assert.True((await rig.As(ada).GrooveAsync(legacyLocked.Id, "afrobeats")).IsSuccess);
    }

    [Theory]
    [InlineData("6/8")]
    [InlineData("2/4")]
    public async Task A_groove_is_only_for_4_4_and_3_4(string meter)
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var sheet = rig.Sheet(ada, meter: meter);

        var refused = await rig.As(ada).GrooveAsync(sheet.Id, "highlife");

        Assert.Equal("MUSIC_GROOVE_METER", refused.Error.Code);
        Assert.Empty(rig.H.Db.MusicGrooves);
    }

    [Fact]
    public async Task A_groove_feel_is_a_preset_or_custom_with_words_and_a_free_one_needs_a_phone()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var chi = rig.Member("chi@example.com");
        rig.GoPro(ada);
        var sheet = rig.Sheet(ada);
        var chis = rig.Sheet(chi, whole: true);
        var calls = rig.As(ada);

        Assert.Equal(ErrorType.Validation, (await calls.GrooveAsync(sheet.Id, "polka")).Error.Type);
        Assert.Equal(ErrorType.Validation, (await calls.GrooveAsync(sheet.Id, "custom")).Error.Type);
        Assert.Equal(ErrorType.Validation, (await calls.GrooveAsync(sheet.Id, "custom", new string('x', 201))).Error.Type);
        Assert.Empty(rig.H.Db.MusicGrooves);

        Assert.True((await calls.GrooveAsync(sheet.Id, "custom", "  slow reggae with rim clicks ")).IsSuccess);
        Assert.Equal("slow reggae with rim clicks", (await rig.H.Db.MusicGrooves.AsNoTracking().SingleAsync()).FeelText);
        // A preset's own words are never taken from the request (the first made, so the sheet may have another).
        rig.SettleAll();
        Assert.True((await calls.GrooveAsync(sheet.Id, "highlife", "ignored")).IsSuccess);
        Assert.Null((await rig.H.Db.MusicGrooves.AsNoTracking().SingleAsync(g => g.Feel == "highlife")).FeelText);

        Assert.Equal("MUSIC_DEVICE_REQUIRED", (await rig.As(chi, device: null).GrooveAsync(chis.Id, "highlife")).Error.Code);
    }

    // ── What a written song is to the old rules ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_written_songs_job_is_never_charged_and_never_counted_as_a_song_credit()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);

        // As the worker's submit makes it: a song job, Pro, running.
        var job = TranscriptionJob.RecordSong("job-written", ada.Id, Now.AddMinutes(-3), StubDeviceFingerprint.OwnPhone(ada.Id));
        job.MarkMusicSong(Guid.NewGuid());
        rig.H.Db.TranscriptionJobs.Add(job);
        // And an ordinary song of the same account, running beside it.
        var ordinary = TranscriptionJob.RecordSong("job-ordinary", ada.Id, Now.AddMinutes(-2), StubDeviceFingerprint.OwnPhone(ada.Id));
        rig.H.Db.TranscriptionJobs.Add(ordinary);
        await rig.H.Db.SaveChangesAsync();

        Assert.Equal(1, await NoteFusion.Application.Common.SongCredits.CountInProgressAsync(rig.H.Db, ada.Id, Now));
        Assert.Equal(1, await NoteFusion.Application.Common.SongCredits.CountHeldThisMonthAsync(rig.H.Db, ada.Id, Now));

        var charged = await NoteFusion.Application.Transcriptions.JobCharge.ApplyAsync(rig.H.Db, job, null, isPro: true, Now);
        Assert.False(charged);
        Assert.Null(job.SongCreditConsumedAtUtc);
        Assert.Null(job.TrialConsumedAtUtc);
        Assert.Null(job.LowAccuracyWaivedAtUtc);
        Assert.Equal(0, await NoteFusion.Application.Common.SongCredits.CountUsedThisMonthAsync(rig.H.Db, ada.Id, Now));

        // The same rule for a free account's written song: no trial, no free week, no credit.
        var free = TranscriptionJob.RecordSong("job-free", ada.Id, Now, "phone-1", wasPro: false);
        free.MarkMusicSong(Guid.NewGuid());
        Assert.False(await NoteFusion.Application.Transcriptions.JobCharge.ApplyAsync(rig.H.Db, free, null, isPro: false, Now));
        Assert.Null(free.TrialConsumedAtUtc);
        Assert.Null(free.SongCreditConsumedAtUtc);
    }

    [Fact]
    public void A_written_songs_sheet_is_named_by_its_title_before_any_hymn_it_matched()
    {
        var job = TranscriptionJob.Record("job-1", Guid.NewGuid(), Now);
        job.MarkMusicSong(Guid.NewGuid());
        job.NameFromPage("Harvest Joy");
        var hymn = new HymnMatchDto("amazing-grace", "Amazing Grace", "NEW BRITAIN", "https://notefusion.studio/hymns/amazing-grace", "NoteFusion", "Public domain.", "Newton", "incipit", 0.9);
        var result = new TranscriptionResultDto("C major", 0.9, 100, "4/4", "<score/>", "", [], [], 0.9, HymnMatch: hymn);

        Assert.Equal("Harvest Joy", LibraryFiling.TitleFor(job, result, TimeZoneInfo.Utc));
        // Any other job still names the hymn it recognised.
        var other = TranscriptionJob.Record("job-2", Guid.NewGuid(), Now);
        other.NameFromPage("Harvest Joy");
        Assert.Equal("Amazing Grace", LibraryFiling.TitleFor(other, result, TimeZoneInfo.Utc));
    }

    // ── The rig ────────────────────────────────────────────────────────────────────────────────────────────────

    // ── Words or an idea; reads that outlive the key ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Words_alone_or_an_idea_alone_is_enough_and_neither_is_refused()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);

        var wordsOnly = await rig.As(ada).SongAsync(Song() with { Words = "Praise Him", Idea = null! });
        Assert.True(wordsOnly.IsSuccess, wordsOnly.IsFailure ? wordsOnly.Error.Message : null);
        Assert.True((await rig.As(ada).SongAsync(Song("a harvest thanksgiving"))).IsSuccess);

        var neither = await rig.As(ada).SongAsync(Song() with { Words = "  ", Idea = "" });
        Assert.Equal(ErrorType.Validation, neither.Error.Type);
        Assert.Equal(2, await rig.H.Db.MusicSongs.CountAsync());
        // An idea that is given keeps its length, words or not.
        Assert.Equal(ErrorType.Validation, (await rig.As(ada).SongAsync(Song("ab") with { Words = "Praise Him" })).Error.Type);
    }

    [Fact]
    public async Task A_groove_keeps_playing_only_while_the_sheets_playback_is_open()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");   // Pro has lapsed: no subscription
        var locked = rig.WithGroove(rig.Sheet(ada, access: SongAccess.Locked));
        var freePart = rig.WithGroove(rig.Sheet(ada, access: SongAccess.FreePart));
        var whole = rig.WithGroove(rig.Sheet(ada, whole: true));
        var none = rig.Sheet(ada, whole: true);
        var storage = rig.Storage;

        Task<Result<MusicAudio>> Play(Guid id, User? who = null) => new GetSheetGrooveQueryHandler(
            rig.H.Db, new StubCurrentUser((who ?? ada).Id, (who ?? ada).Role, (who ?? ada).Email, (who ?? ada).FullName), rig.H.Clock, storage,
            new MusicSettings { Enabled = true }).Handle(new GetSheetGrooveQuery(id, false), default);

        Assert.Equal("MUSIC_GROOVE_LOCKED", (await Play(locked.Id)).Error.Code);
        Assert.Equal("MUSIC_GROOVE_LOCKED", (await Play(freePart.Id)).Error.Code);
        Assert.Equal(new byte[] { 1, 2, 3 }, (await Play(whole.Id)).Value.Mp3);
        Assert.Equal("MUSIC_GROOVE_NOT_FOUND", (await Play(none.Id)).Error.Code);

        rig.GoPro(ada);
        Assert.True((await Play(locked.Id)).IsSuccess);
    }

    [Fact]
    public async Task A_groove_is_followed_by_its_owner_alone_from_making_to_ready_or_failed()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var chi = rig.Member("chi@example.com");
        var sheet = rig.Sheet(ada, whole: true);
        var making = rig.Groove(ada, sheet.Id, MusicStatus.Queued, Now);
        var done = rig.Groove(ada, sheet.Id, MusicStatus.Done, Now);
        var failed = rig.Groove(ada, sheet.Id, MusicStatus.Failed, Now);
        var on = new MusicSettings { Enabled = true };

        Task<Result<MusicGrooveDto>> Read(Guid id, User who, MusicSettings? settings = null) => new GetMusicGrooveQueryHandler(
            rig.H.Db, new StubCurrentUser(who.Id, who.Role, who.Email, who.FullName), settings ?? on).Handle(new GetMusicGrooveQuery(id), default);

        var first = (await Read(making.Id, ada)).Value;
        Assert.Equal((making.Id, "queued", "making", (string?)null), (first.Id, first.Status, first.Stage, first.Error));
        var ready = (await Read(done.Id, ada)).Value;
        Assert.Equal(("done", "ready"), (ready.Status, ready.Stage));
        var lost = (await Read(failed.Id, ada)).Value;
        Assert.Equal(("failed", "failed", "MUSIC_FAILED"), (lost.Status, lost.Stage, lost.Error));

        // Anyone else's groove is as missing as none, and the switch off says so.
        Assert.Equal("MUSIC_NOT_FOUND", (await Read(making.Id, chi)).Error.Code);
        Assert.Equal("MUSIC_NOT_FOUND", (await Read(Guid.NewGuid(), ada)).Error.Code);
        Assert.Equal("MUSIC_OFF", (await Read(making.Id, ada, new MusicSettings())).Error.Code);
    }

    [Fact]
    public async Task With_the_key_missing_what_was_made_still_plays_and_only_a_new_request_is_MUSIC_OFF()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        rig.GoPro(ada);
        var sheet = rig.WithGroove(rig.Sheet(ada, whole: true));
        var song = rig.Song(ada, MusicStatus.Done, Now.AddDays(-1));
        var on = new MusicSettings { Enabled = true };
        var me = new StubCurrentUser(ada.Id, ada.Role, ada.Email, ada.FullName);

        // No generator is handed to a read at all; only the request below is held to the key.
        var audio = await new GetMusicAudioQueryHandler(rig.H.Db, me, rig.Storage, on).Handle(new GetMusicAudioQuery(song.Id, false), default);
        Assert.Equal(new byte[] { 1, 2, 3 }, audio.Value.Mp3);
        Assert.True((await new GetMusicSongQueryHandler(rig.H.Db, me, on).Handle(new GetMusicSongQuery(song.Id), default)).IsSuccess);
        Assert.Single((await new ListMusicSongsQueryHandler(rig.H.Db, me, on).Handle(new ListMusicSongsQuery(), default)).Value);
        Assert.True((await new GetSheetGrooveQueryHandler(rig.H.Db, me, rig.H.Clock, rig.Storage, on).Handle(new GetSheetGrooveQuery(sheet.Id, false), default)).IsSuccess);

        var calls = rig.As(ada, generatorReady: false);
        Assert.Equal("MUSIC_OFF", (await calls.SongAsync(Song())).Error.Code);
        Assert.Equal("MUSIC_OFF", (await calls.GrooveAsync(sheet.Id, "highlife")).Error.Code);

        // The home says it is not open, so the clients say Coming soon rather than show a form Send would refuse.
        Task<Result<MusicHomeDto>> Home(bool ready) => new GetMusicHomeQueryHandler(
                rig.H.Db, me, rig.H.Clock, new StubDeviceFingerprint("own"), on, new FakeGenerator(ready))
            .Handle(new GetMusicHomeQuery(), default);
        Assert.False((await Home(ready: false)).Value.Enabled);
        Assert.Null((await Home(ready: false)).Value.SongsLeft);
        Assert.True((await Home(ready: true)).Value.Enabled);

        // Switched off, every read says so too.
        var off = new MusicSettings();
        Assert.Equal("MUSIC_OFF", (await new GetMusicAudioQueryHandler(rig.H.Db, me, rig.Storage, off).Handle(new GetMusicAudioQuery(song.Id, false), default)).Error.Code);
        Assert.Equal("MUSIC_OFF", (await new GetSheetGrooveQueryHandler(rig.H.Db, me, rig.H.Clock, rig.Storage, off).Handle(new GetSheetGrooveQuery(sheet.Id, false), default)).Error.Code);
    }

    [Fact]
    public async Task While_Music_is_off_a_sheets_groove_is_null_in_every_library_answer()
    {
        using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var sheet = rig.WithGroove(rig.Sheet(ada, whole: true));
        var dto = SavedTranscriptionMapper.ToDto(sheet, includeNotes: false);
        Assert.NotNull(dto.Groove);

        static Task<Result<T>> Through<T>(MusicSettings? settings, T value) => new GrooveHiddenWhileOffBehavior<object, Result<T>>(settings)
            .Handle(new object(), () => Task.FromResult(Result.Success(value)), default);

        Assert.Null((await Through(new MusicSettings(), dto)).Value.Groove);
        Assert.Null((await Through(null, dto)).Value.Groove);
        Assert.Null((await Through<IReadOnlyList<SavedTranscriptionDto>>(new MusicSettings(), [dto])).Value.Single().Groove);
        Assert.NotNull((await Through(new MusicSettings { Enabled = true }, dto)).Value.Groove);
        Assert.NotNull((await Through<IReadOnlyList<SavedTranscriptionDto>>(new MusicSettings { Enabled = true }, [dto])).Value.Single().Groove);
    }

    private sealed class Rig : IDisposable
    {
        public Rig() => Gate = new KeyRecordingGate(H.QuotaGate);

        public RecordingBackingStorage Storage { get; } = new();

        /// <summary>Keeps a groove with the sheet and its file in the store (bytes 1, 2, 3).</summary>
        public Transcription WithGroove(Transcription sheet)
        {
            Storage.SaveAsync(sheet.UserId, [1, 2, 3], default).GetAwaiter().GetResult();
            var stored = Storage.Files.Keys.Last();
            sheet.KeepGroove(stored, "highlife", 8, 96);
            H.Db.SaveChanges();
            return sheet;
        }

        public TestHarness H { get; } = new(Now);
        public KeyRecordingGate Gate { get; }

        public Calls As(User user, MusicSettings? settings = null, string? device = "own", bool generatorReady = true)
            => new(H.Db, user, settings ?? new MusicSettings { Enabled = true }, Resolve(user, device), H.Clock, Gate, generatorReady);

        private static string? Resolve(User user, string? device) => device == "own" ? StubDeviceFingerprint.OwnPhone(user.Id) : device;

        public User Member(string email)
        {
            var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-30));
            H.Db.Users.Add(user);
            H.Db.SaveChanges();
            return user;
        }

        public void GoPro(User user, DateTime? until = null)
        {
            var start = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
            var plan = Plan.Create(Guid.NewGuid(), $"pro_monthly_usd_{user.Id:N}", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
            H.Db.Plans.Add(plan);
            H.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, start, until ?? Now.AddDays(30), null, start));
            H.Db.SaveChanges();
        }

        public Transcription Sheet(User owner, int bpm = 96, string meter = "4/4", bool whole = false, bool unlocked = false, SongAccess? access = null)
        {
            var sheet = new Transcription(owner.Id, "Song", new MusicalKey(7, KeyMode.Major), bpm, meter, "<score/>",
                [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8);
            if (whole)
                sheet.StampFreePart(SongAccess.Whole, null);
            else if (access is { } stamped)
                sheet.StampFreePart(stamped, null);
            if (unlocked)
                sheet.Unlock();
            H.Db.Transcriptions.Add(sheet);
            H.Db.SaveChanges();
            return sheet;
        }

        /// <summary>A row in the state asked, made at <paramref name="at"/>.</summary>
        public MusicSong Song(User user, MusicStatus status, DateTime at)
        {
            var song = MusicSong.Queue(user.Id, "{}", StubDeviceFingerprint.OwnPhone(user.Id), at);
            if (status >= MusicStatus.Planned && status != MusicStatus.Failed)
                song.Plan("{}", "A song");
            if (status >= MusicStatus.Composed && status != MusicStatus.Failed)
                song.Compose(Storage.SaveAsync(user.Id, [1, 2, 3], default).GetAwaiter().GetResult().Value, "[]", null);
            if (status >= MusicStatus.Reading && status != MusicStatus.Failed)
                song.Read("job-1");
            if (status == MusicStatus.Done)
                song.Finish(Guid.NewGuid(), at);
            if (status == MusicStatus.Failed)
                song.Fail("MUSIC_FAILED", at);
            H.Db.MusicSongs.Add(song);
            H.Db.SaveChanges();
            return song;
        }

        public MusicGroove Groove(User user, Guid sheetId, MusicStatus status, DateTime at)
        {
            var groove = MusicGroove.Queue(user.Id, sheetId, "highlife", null, 96, "4/4", StubDeviceFingerprint.OwnPhone(user.Id), at);
            if (status == MusicStatus.Done)
                groove.Finish("backing/x/g.mp3", 8, at);
            if (status == MusicStatus.Failed)
                groove.Fail("MUSIC_FAILED", at);
            H.Db.MusicGrooves.Add(groove);
            H.Db.SaveChanges();
            return groove;
        }

        /// <summary>What the worker does with every request: finishes it, so only the allowance, not the two-in-flight limit, is at work.</summary>
        public void SettleAll()
        {
            foreach (var song in H.Db.MusicSongs.Where(s => s.Status == MusicStatus.Queued).ToList())
            {
                song.Plan("{}", "A song");
                song.Compose("backing/x/a.mp3", "[]", null);
                song.Read("job-1");
                song.Finish(Guid.NewGuid(), Now);
            }
            foreach (var groove in H.Db.MusicGrooves.Where(g => g.Status == MusicStatus.Queued).ToList())
                groove.Finish("backing/x/g.mp3", 8, Now);
            H.Db.SaveChanges();
        }

        public void Dispose() => H.Dispose();
    }

    private sealed class Calls(
        IApplicationDbContext db, User user, MusicSettings settings, string? device, FixedClock clock, IQuotaGate gate, bool generatorReady)
    {
        private readonly StubCurrentUser _current = new(user.Id, user.Role, user.Email, user.FullName);
        private readonly StubDeviceFingerprint _device = new(device);
        private readonly FakeGenerator _generator = new(generatorReady);

        public Task<Result<Guid>> SongAsync(SongRequestDto request)
            => new RequestSongCommandHandler(db, _current, clock, _device, gate, settings, _generator)
                .Handle(new RequestSongCommand(request), default);

        public Task<Result<Guid>> GrooveAsync(Guid sheetId, string feel, string? feelText = null)
            => new RequestGrooveCommandHandler(db, _current, clock, _device, gate, settings, _generator)
                .Handle(new RequestGrooveCommand(sheetId, feel, feelText), default);
    }

    private sealed class FakeGenerator(bool ready) : IMusicGenerator
    {
        public bool Ready => ready;

        public Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>The handlers' gate, recording every key taken, over the harness's own.</summary>
    internal sealed class KeyRecordingGate(IQuotaGate inner) : IQuotaGate
    {
        public ConcurrentBag<string> Keys { get; } = new();

        public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken ct = default)
        {
            Keys.Add(key);
            return await inner.AcquireAsync(key, ct);
        }
    }
}

/// <summary>
/// Review Focus 1: requests sent together, each on its own context against one database as each HTTP request has, count the
/// same rows and used to all pass. The lease (<c>music-user</c>, <c>music-device</c>, <c>music-mailbox</c>) makes them take turns.
/// </summary>
public sealed class MusicConcurrentRequestTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"nf-music-{Guid.NewGuid():N}.db");
    private readonly FixedClock _clock = new(Now);
    private readonly InProcessQuotaGate _gate = new();
    private readonly User _ada, _alias, _chi;
    private readonly Guid _sheet, _otherSheet;

    public MusicConcurrentRequestTests()
    {
        using var db = Open();
        db.Database.EnsureCreated();
        _ada = Add(db, "ada@gmail.com");
        _alias = Add(db, "a.da+two@gmail.com"); // the same inbox
        _chi = Add(db, "chi@example.com");
        var sheet = new Transcription(_ada.Id, "Song", new MusicalKey(7, KeyMode.Major), 96, "4/4", "<score/>",
            [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8);
        sheet.StampFreePart(SongAccess.Whole, null);
        var other = new Transcription(_ada.Id, "Another song", new MusicalKey(0, KeyMode.Major), 80, "3/4", "<score/>",
            [new NoteEvent { PitchMidi = 60, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8);
        other.StampFreePart(SongAccess.Whole, null);
        db.Transcriptions.AddRange(sheet, other);
        db.SaveChanges();
        _sheet = sheet.Id;
        _otherSheet = other.Id;
    }

    private static User Add(ApplicationDbContext db, string email)
    {
        var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-30));
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    private ApplicationDbContext Open()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite($"Data Source={_path};Default Timeout=30").Options);

    private static SongRequestDto Song() => new(null, "a harvest thanksgiving", "en", "highlife", null, "female", "medium", "short", "4/4");

    private async Task<Result<Guid>> SongAsync(User user, string device)
    {
        await using var db = Open();
        return await new RequestSongCommandHandler(db, new StubCurrentUser(user.Id), _clock, new StubDeviceFingerprint(device), _gate,
            new MusicSettings { Enabled = true }, new ReadyGenerator()).Handle(new RequestSongCommand(Song()), default);
    }

    private async Task<Result<Guid>> GrooveAsync(User user, string device, Guid? sheet = null)
    {
        await using var db = Open();
        return await new RequestGrooveCommandHandler(db, new StubCurrentUser(user.Id), _clock, new StubDeviceFingerprint(device), _gate,
            new MusicSettings { Enabled = true }, new ReadyGenerator()).Handle(new RequestGrooveCommand(sheet ?? _sheet, "highlife", null), default);
    }

    private static async Task<Result<Guid>[]> Together(params Func<Task<Result<Guid>>>[] requests)
    {
        using var start = new ManualResetEventSlim();
        var tasks = requests.Select(r => Task.Run(async () =>
        {
            start.Wait();
            return await r();
        })).ToArray();
        start.Set();
        return await Task.WhenAll(tasks);
    }

    private static void AssertOneWinner(Result<Guid>[] results)
    {
        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.Equal("MUSIC_PRO_ONLY", results.Single(r => r.IsFailure).Error.Code);
    }

    [Fact]
    public async Task Two_simultaneous_free_songs_from_one_account_leave_one_winner()
    {
        AssertOneWinner(await Together(() => SongAsync(_ada, "phone-a"), () => SongAsync(_ada, "phone-a")));
        await using var db = Open();
        Assert.Equal(1, await db.MusicSongs.CountAsync());
    }

    [Fact]
    public async Task Two_simultaneous_free_songs_from_one_inbox_leave_one_winner()
    {
        AssertOneWinner(await Together(() => SongAsync(_ada, "phone-b"), () => SongAsync(_alias, "phone-c")));
        await using var db = Open();
        Assert.Equal(1, await db.MusicSongs.CountAsync());
    }

    [Fact]
    public async Task Two_simultaneous_free_songs_from_one_phone_leave_one_winner()
    {
        AssertOneWinner(await Together(() => SongAsync(_ada, "phone-d"), () => SongAsync(_chi, "phone-d")));
        await using var db = Open();
        Assert.Equal(1, await db.MusicSongs.CountAsync());
    }

    /// <summary>
    /// The same sheet asked for twice at once: the one in flight is handed to the second ask (the same id), or the
    /// second is refused if it looked before the first was saved; either way one groove is made.
    /// </summary>
    [Fact]
    public async Task Two_simultaneous_free_grooves_on_one_sheet_make_one_groove()
    {
        var results = await Together(() => GrooveAsync(_ada, "phone-e"), () => GrooveAsync(_ada, "phone-e"));
        var won = results.Where(r => r.IsSuccess).Select(r => r.Value).ToArray();
        Assert.NotEmpty(won);
        if (won.Length == 2)
            Assert.Equal(won[0], won[1]);
        else
            Assert.Equal("MUSIC_PRO_ONLY", results.Single(r => r.IsFailure).Error.Code);
        await using var db = Open();
        Assert.Equal(1, await db.MusicGrooves.CountAsync());
    }

    [Fact]
    public async Task Two_simultaneous_free_grooves_on_two_sheets_leave_one_winner()
    {
        AssertOneWinner(await Together(() => GrooveAsync(_ada, "phone-f", _sheet), () => GrooveAsync(_ada, "phone-f", _otherSheet)));
        await using var db = Open();
        Assert.Equal(1, await db.MusicGrooves.CountAsync());
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            if (File.Exists(file))
                File.Delete(file);
    }

    private sealed class ReadyGenerator : IMusicGenerator
    {
        public bool Ready => true;

        public Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct) => throw new NotSupportedException();
    }
}
