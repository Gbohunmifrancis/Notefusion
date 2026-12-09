using Microsoft.EntityFrameworkCore;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Music;

/// <summary>The rows behind Write a song and Practice grooves: their moves, their files and the bell they ring.</summary>
public class MusicEntityTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private static MusicSong NewSong() => MusicSong.Queue(Guid.NewGuid(), "{\"idea\":\"harvest\"}", "dev-1", Now);

    private static Transcription NewSheet(Guid userId)
        => new(userId, "Song", new MusicalKey(7, KeyMode.Major), 96, "4/4", "<s/>",
            [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 1 }], 0.9, "job-1");

    [Fact]
    public void A_song_moves_queued_planned_composed_reading_done_in_order()
    {
        var song = NewSong();
        Assert.Equal(MusicStatus.Queued, song.Status);

        song.Plan("{\"p\":1}", "Harvest Joy");
        Assert.Equal(MusicStatus.Planned, song.Status);
        Assert.Equal("Harvest Joy", song.Title);

        song.Compose("backing/x/a.mp3", "[\"words\"]", "el-1");
        Assert.Equal(MusicStatus.Composed, song.Status);
        Assert.Equal("backing/x/a.mp3", song.AudioKey);

        song.Read("job-9");
        Assert.Equal(MusicStatus.Reading, song.Status);
        Assert.Equal("job-9", song.JobId);

        var saved = Guid.NewGuid();
        song.Finish(saved, Now);
        Assert.Equal(MusicStatus.Done, song.Status);
        Assert.Equal(saved, song.SavedId);
        Assert.Equal(Now, song.CompletedAtUtc);
    }

    [Fact]
    public void A_song_refuses_out_of_order_moves_and_a_finished_one_cannot_fail()
    {
        var song = NewSong();
        Assert.Throws<InvalidOperationException>(() => song.Compose("k", "[]", null));
        Assert.Throws<InvalidOperationException>(() => song.Read("job"));
        Assert.Throws<InvalidOperationException>(() => song.Finish(Guid.NewGuid(), Now));
        song.Plan("{}", "T");
        Assert.Throws<InvalidOperationException>(() => song.Plan("{}", "T"));

        song.Fail("MUSIC_FAILED", Now);
        Assert.Equal(MusicStatus.Failed, song.Status);
        Assert.Equal("MUSIC_FAILED", song.FailureCode);
        Assert.Throws<InvalidOperationException>(() => song.Plan("{}", "T"));

        var done = NewSong();
        done.Plan("{}", "T");
        done.Compose("k", "[]", null);
        done.Read("job");
        done.Finish(Guid.NewGuid(), Now);
        Assert.Throws<InvalidOperationException>(() => done.Fail("X", Now));
        Assert.Throws<InvalidOperationException>(() => done.Claim(Now));
    }

    [Fact]
    public void A_claim_counts_an_attempt_and_a_release_lets_it_go()
    {
        var song = NewSong();
        song.Claim(Now);
        Assert.Equal(Now, song.ClaimedAtUtc);
        Assert.Equal(1, song.Attempts);
        song.Release();
        Assert.Null(song.ClaimedAtUtc);
        song.Claim(Now);
        Assert.Equal(2, song.Attempts);
    }

    [Fact]
    public void A_groove_is_one_step_and_refuses_a_second()
    {
        var groove = MusicGroove.Queue(Guid.NewGuid(), Guid.NewGuid(), "highlife", null, 100, "4/4", "dev-1", Now);
        Assert.Equal(MusicStatus.Queued, groove.Status);
        groove.Claim(Now);
        Assert.Equal(1, groove.Attempts);

        groove.Finish("backing/x/g.mp3", 4, Now);
        Assert.Throws<InvalidOperationException>(() => groove.Claim(Now));
        Assert.Equal(MusicStatus.Done, groove.Status);
        Assert.Equal(4, groove.Bars);
        Assert.Equal("backing/x/g.mp3", groove.AudioKey);
        Assert.Throws<InvalidOperationException>(() => groove.Finish("k", 4, Now));
        Assert.Throws<InvalidOperationException>(() => groove.Fail("X", Now));

        var failed = MusicGroove.Queue(Guid.NewGuid(), Guid.NewGuid(), "custom", "slow drums", 80, "3/4", null, Now);
        failed.Fail("groove_off_tempo", Now);
        Assert.Equal(MusicStatus.Failed, failed.Status);
        Assert.Throws<InvalidOperationException>(() => failed.Finish("k", 4, Now));
    }

    [Fact]
    public void Keeping_a_groove_returns_the_key_it_replaced()
    {
        var sheet = NewSheet(Guid.NewGuid());
        Assert.Null(sheet.KeepGroove("backing/a.mp3", "highlife", 4, 100));
        Assert.Equal("backing/a.mp3", sheet.GrooveKey);
        Assert.Equal("highlife", sheet.GrooveFeel);
        Assert.Equal(4, sheet.GrooveBars);
        Assert.Equal(100, sheet.GrooveBpm);
        Assert.Equal("backing/a.mp3", sheet.KeepGroove("backing/b.mp3", "afrobeat", 8, 96));
        Assert.Equal("backing/b.mp3", sheet.GrooveKey);
    }

    [Fact]
    public async Task Deleting_a_sheet_deletes_its_groove_file_once_and_keeps_the_groove_row()
    {
        using var h = new TestHarness();
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now);
        h.Db.Users.Add(user);
        var sheet = NewSheet(user.Id);
        sheet.KeepGroove($"backing/{user.Id:N}/g.mp3", "highlife", 4, 100);
        h.Db.Transcriptions.Add(sheet);
        var groove = MusicGroove.Queue(user.Id, sheet.Id, "highlife", null, 100, "4/4", null, Now);
        groove.Finish($"backing/{user.Id:N}/g.mp3", 4, Now);
        h.Db.MusicGrooves.Add(groove);
        await h.Db.SaveChangesAsync();

        h.Db.Transcriptions.Remove(sheet);
        await h.Db.SaveChangesAsync();

        Assert.Equal([$"backing/{user.Id:N}/g.mp3"], h.Backing.Deleted);
        Assert.True(await h.Db.MusicGrooves.AnyAsync(g => g.Id == groove.Id));
    }

    [Fact]
    public async Task Deleting_a_song_deletes_its_audio_and_an_account_takes_its_music_with_it()
    {
        using var h = new TestHarness();
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now);
        h.Db.Users.Add(user);
        var song = MusicSong.Queue(user.Id, "{}", null, Now);
        song.Plan("{}", "T");
        song.Compose($"backing/{user.Id:N}/s.mp3", "[]", null);
        h.Db.MusicSongs.Add(song);
        await h.Db.SaveChangesAsync();

        h.Db.MusicSongs.Remove(song);
        await h.Db.SaveChangesAsync();
        Assert.Contains($"backing/{user.Id:N}/s.mp3", h.Backing.Deleted);

        h.Db.MusicSongs.Add(MusicSong.Queue(user.Id, "{}", null, Now));
        await h.Db.SaveChangesAsync();
        h.Db.Users.Remove(user);
        await h.Db.SaveChangesAsync();
        Assert.False(await h.Db.MusicSongs.AnyAsync());
        Assert.Contains(user.Id, h.Backing.SweptAccounts);
    }

    [Fact]
    public async Task A_new_song_or_groove_rings_the_music_worker_and_an_edit_does_not()
    {
        using var h = new TestHarness();
        var signals = new WorkSignals();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>(h.Options)
            .AddInterceptors(new WorkSignalInterceptor(signals, new InMemoryJobEvents())).Options);
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        Assert.False(await signals.WaitAsync(Work.Music, TimeSpan.FromMilliseconds(50), default));

        var song = MusicSong.Queue(user.Id, "{}", null, Now);
        db.MusicSongs.Add(song);
        await db.SaveChangesAsync();
        Assert.True(await signals.WaitAsync(Work.Music, TimeSpan.FromSeconds(1), default));

        song.Plan("{}", "T");
        await db.SaveChangesAsync();
        Assert.False(await signals.WaitAsync(Work.Music, TimeSpan.FromMilliseconds(50), default));

        var sheet = NewSheet(user.Id);
        db.Transcriptions.Add(sheet);
        await db.SaveChangesAsync();
        db.MusicGrooves.Add(MusicGroove.Queue(user.Id, sheet.Id, "highlife", null, 100, "4/4", null, Now));
        await db.SaveChangesAsync();
        Assert.True(await signals.WaitAsync(Work.Music, TimeSpan.FromSeconds(1), default));
    }
}
