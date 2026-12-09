using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Hymns.Dtos;
using NoteFusion.Application.Music;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Music;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Music;

/// <summary>
/// The music worker's steps: a written song from Queued to Done, a groove in one step, and the money rule (a compose that may have
/// landed is never sent again), against fakes for Claude, ElevenLabs, the store and the engine.
/// </summary>
public sealed class MusicStepsTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private const string Suggestion = """{"chunks":[{"text":"","duration_ms":60000,"positive_styles":["gentle highlife","clean guitar"],"negative_styles":["heavy drums"]}]}""";

    // ── A song, Queued to Done ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_free_accounts_song_goes_from_queued_to_done_and_its_sheet_plays_whole()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var id = rig.Song(ada);

        Assert.Equal(MusicStepOutcome.Moved, await rig.Step(id));
        var planned = rig.Row(id);
        Assert.Equal(MusicStatus.Planned, planned.Status);
        Assert.Equal("Harvest", planned.Title);
        Assert.Null(planned.ClaimedAtUtc);
        Assert.Empty(rig.Generator.Plans);

        Assert.Equal(MusicStepOutcome.Moved, await rig.Step(id));
        var composed = rig.Row(id);
        Assert.Equal(MusicStatus.Composed, composed.Status);
        Assert.StartsWith($"backing/{ada.Id:N}/", composed.AudioKey);
        Assert.Equal(Rig.Mp3, rig.Backing.Files[composed.AudioKey!]);
        Assert.Equal(0, planned.Generations);
        Assert.Equal(1, composed.Generations);
        Assert.Equal("el-song-1", composed.ProviderSongId);
        Assert.Null(composed.ClaimedAtUtc);
        var plan = Assert.Single(rig.Generator.Plans);
        Assert.Contains("Thank you Lord", plan.Chunks[0].Text);

        Assert.Equal(MusicStepOutcome.Moved, await rig.Step(id));
        var reading = rig.Row(id);
        Assert.Equal(MusicStatus.Reading, reading.Status);
        Assert.Equal("w-1", reading.JobId);
        Assert.Null(reading.ClaimedAtUtc);

        // The submit: a Pro song, whole, never charged, named by the title, the words known.
        var options = Assert.Single(rig.Api.Submits);
        Assert.True(options.Separate);
        Assert.True(options.Harmony);
        Assert.False(options.AudioPreview);
        Assert.Equal(TranscribePriority.High, options.Priority);
        Assert.Equal("4/4", options.TimeSignature);
        Assert.Equal(TranscriptionMode.Melody, options.Mode);
        using (var words = JsonDocument.Parse(options.KnownWords!))
        {
            var first = words.RootElement[0];
            Assert.Equal("Thank", first.GetProperty("word").GetString());
            Assert.Equal(0, first.GetProperty("start_ms").GetInt32());
            Assert.Equal(400, first.GetProperty("end_ms").GetInt32());
        }
        Assert.Equal(Rig.Mp3, Assert.Single(rig.Api.Audio));
        using (var db = rig.Db())
        {
            var job = await db.TranscriptionJobs.SingleAsync();
            Assert.Equal(id, job.MusicSongId);
            Assert.Equal(SongAccess.Whole, job.Access);
            Assert.Equal(TranscriptionJobKind.Song, job.Kind);
            Assert.Equal("music:" + id, job.IdempotencyKey);
            Assert.Equal("Harvest", job.TitleHint);
            Assert.Equal(ada.Id, job.UserId);
        }

        // The engine finishes: the completion path files the sheet and the song is done with it.
        Assert.True((await rig.CompleteAsync("w-1", Done())).IsSuccess);
        var done = rig.Row(id);
        Assert.Equal(MusicStatus.Done, done.Status);
        using (var db = rig.Db())
        {
            var sheet = await db.Transcriptions.SingleAsync();
            Assert.Equal(sheet.Id, done.SavedId);
            Assert.Equal("Harvest", sheet.Title);
            var job = await db.TranscriptionJobs.SingleAsync();
            Assert.Null(job.SongCreditConsumedAtUtc);
            Assert.Null(job.TrialConsumedAtUtc);
            // Read through SongView, as every route reads a sheet: whole, and playback open for a free account.
            var viewer = await SongView.OwnerAsync(db, rig.Clock, sheet, default);
            var access = SongView.OfSheet(sheet, viewer);
            Assert.Equal(SongView.Whole, access.State);
            Assert.True(access.PlaybackOpen);
        }

        // Told live on music:{id}: each stage, then ended.
        var told = rig.Events.On(MusicEvents.Key(id));
        Assert.Equal(["composing", "reading", "reading", "ready"], told.Where(e => e.Name == MusicEvents.Stage).Select(Stage));
        Assert.Equal(JobEvent.Ended, told[^1].Name);
    }

    [Fact]
    public async Task The_job_failing_fails_the_song_with_its_code()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Reading);

        Assert.True((await rig.CompleteAsync("w-1", new TranscriptionJobDto("w-1", TranscriptionStatus.Failed, 1, null,
            "No notes.", ErrorCode: "TRANS_NO_NOTES"))).IsSuccess);

        var song = rig.Row(id);
        Assert.Equal(MusicStatus.Failed, song.Status);
        Assert.Equal("TRANS_NO_NOTES", song.FailureCode);
        var told = rig.Events.On(MusicEvents.Key(id));
        Assert.Equal("failed", Stage(told[^2]));
        Assert.Equal(JobEvent.Ended, told[^1].Name);
    }

    [Fact]
    public async Task A_settled_job_the_completion_path_missed_is_followed_by_the_sweep()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Reading);
        using (var db = rig.Db())
        {
            var job = await db.TranscriptionJobs.SingleAsync();
            job.Settle(null, Now, TranscriptionJob.LostCode);
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await rig.SweepAsync());

        Assert.Equal(MusicStatus.Failed, rig.Row(id).Status);
        Assert.Equal(TranscriptionJob.LostCode, rig.Row(id).FailureCode);
    }

    [Fact]
    public async Task Submitting_a_written_song_twice_hands_back_the_one_job()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Composed);

        var first = await rig.SubmitAsync(id);
        var again = await rig.SubmitAsync(id);

        Assert.Equal("w-1", first.Value);
        Assert.Equal("w-1", again.Value);
        Assert.Single(rig.Api.Submits);
        using var db = rig.Db();
        Assert.Equal(1, await db.TranscriptionJobs.CountAsync());
        Assert.Equal(MusicStatus.Reading, rig.Row(id).Status);
    }

    [Fact]
    public async Task A_job_under_the_songs_key_that_is_not_the_songs_is_never_taken_as_its_reading()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var unmarked = rig.Song(ada);
        var others = rig.Song(ada);
        await rig.StepTo(unmarked, MusicStatus.Composed);
        await rig.StepTo(others, MusicStatus.Composed);
        using (var db = rig.Db())
        {
            // A job under "music:"+id that no song marked, and one marked as another song's.
            var stray = TranscriptionJob.Record("w-stray", ada.Id, Now, "device-1");
            stray.KeyBy(WrittenSongs.IdempotencyKey(unmarked));
            var foreign = TranscriptionJob.Record("w-foreign", ada.Id, Now, "device-1");
            foreign.MarkMusicSong(Guid.NewGuid());
            foreign.KeyBy(WrittenSongs.IdempotencyKey(others));
            db.TranscriptionJobs.AddRange(stray, foreign);
            await db.SaveChangesAsync();
        }

        foreach (var id in new[] { unmarked, others })
        {
            Assert.Equal(MusicStepOutcome.Ended, await rig.Step(id));
            var failed = rig.Row(id);
            Assert.Equal(MusicStatus.Failed, failed.Status);
            Assert.Equal("MUSIC_JOB_MISMATCH", failed.FailureCode);
            Assert.Null(failed.JobId);
        }
        Assert.Empty(rig.Api.Submits);
    }

    [Fact]
    public async Task The_sung_words_are_made_safe_for_the_workers_check_before_they_are_sent()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"), planned: true);
        var words = new List<SungWord>
        {
            new("", 0, 100),
            new("   ", 100, 200),
            new("Lord", -50, 300),
            new("backwards", 500, 400),
        };
        words.AddRange(Enumerable.Range(0, 2005).Select(i => new SungWord($"w{i}", 1000 + i * 10, 1005 + i * 10)));
        rig.Generator.Then(_ => new ComposedMusic(Rig.Mp3, words, "el-song-1", null));

        await rig.StepTo(id, MusicStatus.Reading);

        using var sent = JsonDocument.Parse(Assert.Single(rig.Api.Submits).KnownWords!);
        var list = sent.RootElement.EnumerateArray().ToList();
        Assert.Equal(2000, list.Count);
        Assert.Equal(("Lord", 0, 300), (list[0].GetProperty("word").GetString(), list[0].GetProperty("start_ms").GetInt32(), list[0].GetProperty("end_ms").GetInt32()));
        Assert.Equal(["w0", "w1", "w1997", "w1998"], new[] { list[1], list[2], list[^2], list[^1] }.Select(w => w.GetProperty("word").GetString()));
        Assert.All(list, w =>
        {
            Assert.False(string.IsNullOrWhiteSpace(w.GetProperty("word").GetString()));
            Assert.True(w.GetProperty("start_ms").GetInt32() >= 0);
            Assert.True(w.GetProperty("end_ms").GetInt32() >= w.GetProperty("start_ms").GetInt32());
        });
    }

    [Fact]
    public async Task Two_workers_on_one_planned_song_compose_it_once()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"), planned: true);
        rig.Generator.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(() => rig.Step(id));
        await rig.Generator.WaitForInFlight(1);
        // The second reads the row as it stood before the claim showed (Planned) and goes on to claim it: the claim is the gate.
        var second = Task.Run(() => rig.Step(id));
        await Task.WhenAny(second, Task.Delay(500));
        rig.Generator.Hold.SetResult();

        Assert.Equal(MusicStepOutcome.None, await second);
        Assert.Equal(MusicStepOutcome.Moved, await first);
        Assert.Single(rig.Generator.Plans);
        Assert.Equal(MusicStatus.Composed, rig.Row(id).Status);
    }

    // ── Review Focus 3: the money rule ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Refused_once_is_composed_again_with_the_suggestion_then_fails_refused()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => MusicErrors.Refused(Suggestion)).Then(_ => MusicErrors.Refused(Suggestion));

        Assert.Equal(MusicStepOutcome.Ended, await rig.Step(id));

        Assert.Equal(MusicStatus.Failed, rig.Row(id).Status);
        Assert.Equal("MUSIC_REFUSED", rig.Row(id).FailureCode);
        Assert.Equal(2, rig.Generator.Plans.Count);
        Assert.Equal(2, rig.Row(id).Generations);
        var (ours, theirs) = (rig.Generator.Plans[0], rig.Generator.Plans[1]);
        // The suggestion's styles, then our fixed ones (one lead voice, its meter, tempo and key; no choir, no harmonies, no
        // extra lyrics), our words and lengths.
        Assert.Equal(["gentle highlife", "clean guitar"], theirs.Chunks[0].Positive.Take(2));
        Assert.Equal(["heavy drums"], theirs.Chunks[0].Negative.Take(1));
        foreach (var chunk in theirs.Chunks)
        {
            Assert.Contains("solo female vocalist", chunk.Positive);
            Assert.Contains("one syllable per note", chunk.Positive);
            Assert.Contains("straight 4/4 at 95 BPM", chunk.Positive);
            Assert.Contains("G major", chunk.Positive);
            Assert.DoesNotContain("warm band", chunk.Positive);
            Assert.All(MusicPlanner.SongNegatives, n => Assert.Contains(n, chunk.Negative));
        }
        Assert.Equal(ours.Chunks.Select(c => c.Text), theirs.Chunks.Select(c => c.Text));
        Assert.Equal(ours.Chunks.Select(c => c.DurationMs), theirs.Chunks.Select(c => c.DurationMs));
        Assert.Equal(MusicStepOutcome.None, await rig.Step(id));
        Assert.Equal(2, rig.Generator.Plans.Count);
    }

    [Fact]
    public async Task Refused_then_made_with_the_suggestion_is_composed()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => MusicErrors.Refused(Suggestion));

        Assert.Equal(MusicStepOutcome.Moved, await rig.Step(id));

        Assert.Equal(MusicStatus.Composed, rig.Row(id).Status);
        Assert.Equal(2, rig.Generator.Plans.Count);
        Assert.Equal(2, rig.Row(id).Generations);
    }

    [Fact]
    public async Task A_refusal_with_no_usable_suggestion_fails_at_once()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => MusicErrors.Refused("a calm song about rain"));

        Assert.Equal(MusicStepOutcome.Ended, await rig.Step(id));

        Assert.Equal("MUSIC_REFUSED", rig.Row(id).FailureCode);
        Assert.Single(rig.Generator.Plans);
        Assert.Equal(1, rig.Row(id).Generations);
    }

    [Fact]
    public async Task A_refused_groove_is_composed_again_still_percussion_only_at_the_sheets_tempo()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var id = rig.Groove(ada, rig.Sheet(ada));
        // The suggestion repeats a fixed style in other case, asks for what a groove leaves out, and leans away from its tempo.
        const string suggestion = """{"chunks":[{"positive_styles":["gentle highlife","Percussion Only","bass"],"negative_styles":["heavy drums","exactly 96 BPM"]}]}""";
        rig.Generator.Then(_ => MusicErrors.Refused(suggestion));

        Assert.Equal(MusicStepOutcome.Ended, await rig.GrooveStep(id));

        Assert.Equal(2, rig.Generator.Plans.Count);
        var retry = Assert.Single(rig.Generator.Plans[1].Chunks);
        Assert.Equal("gentle highlife", retry.Positive[0]);
        foreach (var fixedStyle in new[] { "instrumental only", "percussion only", "no bass", "no chords", "no vocals", "exactly 96 BPM", "4/4" })
            Assert.Contains(fixedStyle, retry.Positive, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, retry.Positive.Count(p => p.Equals("percussion only", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain("bass", retry.Positive);
        Assert.Contains("heavy drums", retry.Negative);
        Assert.DoesNotContain("exactly 96 BPM", retry.Negative);
        Assert.All(MusicPlanner.GrooveNegatives, n => Assert.Contains(n, retry.Negative));
        Assert.True(rig.Generator.Plans[1].Instrumental);
    }

    [Fact]
    public async Task Busy_leaves_the_song_planned_for_the_next_run()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => MusicErrors.Busy);

        Assert.Equal(MusicStepOutcome.Waiting, await rig.Step(id));
        var waiting = rig.Row(id);
        Assert.Equal(MusicStatus.Planned, waiting.Status);
        Assert.Null(waiting.ClaimedAtUtc);
        Assert.Equal(0, waiting.Generations); // busy before the send: nothing counted

        Assert.Equal(MusicStepOutcome.Moved, await rig.Step(id));
        Assert.Equal(MusicStatus.Composed, rig.Row(id).Status);
        Assert.Equal(2, rig.Generator.Plans.Count);
        Assert.Equal(1, rig.Row(id).Generations);
    }

    [Fact]
    public async Task Failed_after_sending_fails_the_song_and_it_is_never_sent_again()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => MusicErrors.Failed);

        Assert.Equal(MusicStepOutcome.Ended, await rig.Step(id));
        Assert.Equal(MusicStatus.Failed, rig.Row(id).Status);
        Assert.Equal("MUSIC_FAILED", rig.Row(id).FailureCode);

        Assert.Equal(MusicStepOutcome.None, await rig.Step(id));
        await rig.SweepAsync();
        Assert.Single(rig.Generator.Plans);
    }

    [Fact]
    public async Task A_composed_song_is_never_composed_again_even_while_the_engine_is_down()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Composed);
        rig.Api.SubmitScript.Enqueue(TranscriptionErrors.ServiceUnavailable);

        Assert.Equal(MusicStepOutcome.Waiting, await rig.Step(id));
        Assert.Equal(MusicStatus.Composed, rig.Row(id).Status);
        Assert.Null(rig.Row(id).ClaimedAtUtc);

        Assert.Equal(MusicStepOutcome.Moved, await rig.Step(id));
        Assert.Equal(MusicStatus.Reading, rig.Row(id).Status);
        Assert.Single(rig.Generator.Plans);
    }

    [Fact]
    public async Task A_claimed_planned_song_left_behind_is_failed_and_never_sent_again()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var planned = rig.Song(ada);
        var queued = rig.Song(ada);
        var composed = rig.Song(ada);
        await rig.StepTo(planned, MusicStatus.Planned);
        await rig.StepTo(composed, MusicStatus.Composed);
        var sentBefore = rig.Generator.Plans.Count;
        // A step stopped mid-way (a crash after the claim was saved): its claim goes stale.
        foreach (var id in new[] { planned, queued, composed })
            await rig.ClaimAsync(id, Now.AddMinutes(-16));
        // A fresh claim is a step still running: left alone.
        var running = rig.Song(ada);
        await rig.StepTo(running, MusicStatus.Planned);
        await rig.ClaimAsync(running, Now.AddMinutes(-5));

        await rig.SweepAsync();

        Assert.Equal(MusicStatus.Failed, rig.Row(planned).Status);
        Assert.Equal("MUSIC_STALLED", rig.Row(planned).FailureCode);
        Assert.Equal(MusicStatus.Queued, rig.Row(queued).Status);
        Assert.Null(rig.Row(queued).ClaimedAtUtc);
        Assert.Equal(MusicStatus.Composed, rig.Row(composed).Status);
        Assert.Null(rig.Row(composed).ClaimedAtUtc);
        Assert.Equal(MusicStatus.Planned, rig.Row(running).Status);
        Assert.NotNull(rig.Row(running).ClaimedAtUtc);
        Assert.Equal(MusicStepOutcome.None, await rig.Step(planned));
        Assert.Equal(MusicStepOutcome.None, await rig.Step(running));
        Assert.Equal(sentBefore, rig.Generator.Plans.Count);
    }

    [Fact]
    public async Task A_compose_that_throws_fails_the_song_and_the_worker_never_sends_it_again()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => throw new HttpRequestException("connection reset"));

        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);

        Assert.Equal(MusicStatus.Failed, rig.Row(id).Status);
        Assert.Equal("MUSIC_STALLED", rig.Row(id).FailureCode);
        Assert.Single(rig.Generator.Plans);
        // A crash after the count was saved but with no answer still shows the send.
        Assert.Equal(1, rig.Row(id).Generations);
    }

    [Fact]
    public async Task A_step_that_keeps_throwing_after_its_paid_call_waits_longer_each_time_then_fails_uncounted()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        // Claude is asked (and paid), then the step stops on an error, as a save failing after the draft would.
        rig.ClaudeAnswer = _ => throw new InvalidOperationException("the database went away");

        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Single(rig.Claude.Asks);
        var first = rig.Row(id);
        Assert.Equal(MusicStatus.Queued, first.Status);
        Assert.Null(first.ClaimedAtUtc);
        Assert.Equal(1, first.StepErrors);

        // Not again at once, nor on the next run before its wait is up.
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Equal(MusicStepOutcome.None, await rig.Step(id));
        Assert.Single(rig.Claude.Asks);

        rig.Clock.UtcNow = first.RetryAtUtc!.Value;
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Equal(2, rig.Claude.Asks.Count);
        var second = rig.Row(id);
        Assert.True(second.RetryAtUtc - rig.Clock.UtcNow > first.RetryAtUtc - Now);

        rig.Clock.UtcNow = second.RetryAtUtc!.Value;
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Equal(MusicSteps.MaxStepErrors, rig.Claude.Asks.Count);
        var failed = rig.Row(id);
        Assert.Equal(MusicStatus.Failed, failed.Status);
        Assert.Equal("MUSIC_FAILED", failed.FailureCode);
        Assert.Equal(0, failed.Generations);

        rig.Clock.UtcNow += TimeSpan.FromHours(1);
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Equal(MusicSteps.MaxStepErrors, rig.Claude.Asks.Count);
    }

    [Fact]
    public async Task A_planned_songs_step_that_throws_is_still_failed_stalled_never_sent_again()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Generator.Then(_ => throw new HttpRequestException("connection reset"));

        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        rig.Clock.UtcNow += TimeSpan.FromHours(1);
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);

        Assert.Equal("MUSIC_STALLED", rig.Row(id).FailureCode);
        Assert.Single(rig.Generator.Plans);
    }

    [Fact]
    public async Task Claude_busy_leaves_the_song_queued_and_a_declined_one_fails()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com");
        var busy = rig.Song(ada);
        rig.ClaudeAnswer = _ => AiErrors.Busy;

        Assert.Equal(MusicStepOutcome.Waiting, await rig.Step(busy));
        Assert.Equal(MusicStatus.Queued, rig.Row(busy).Status);
        Assert.Null(rig.Row(busy).ClaimedAtUtc);

        rig.ClaudeAnswer = _ => AiErrors.Declined;
        Assert.Equal(MusicStepOutcome.Ended, await rig.Step(busy));
        Assert.Equal("AI_DECLINED", rig.Row(busy).FailureCode);
        Assert.Empty(rig.Generator.Plans);
    }

    [Fact]
    public async Task A_song_waiting_hours_for_a_busy_maker_is_given_up_uncounted()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));
        await rig.StepTo(id, MusicStatus.Planned);
        rig.Clock.UtcNow = Now + MusicSteps.GiveUpAfter + TimeSpan.FromMinutes(1);

        await rig.SweepAsync();

        Assert.Equal(MusicStatus.Failed, rig.Row(id).Status);
        Assert.Equal("MUSIC_TIMED_OUT", rig.Row(id).FailureCode);
        Assert.Empty(rig.Generator.Plans);
    }

    // ── Grooves ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_groove_is_composed_fitted_and_kept_on_its_sheet_in_one_step()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var sheet = rig.Sheet(ada, oldGroove: true);
        var id = rig.Groove(ada, sheet);
        rig.Api.Fits.Enqueue(new FittedGroove([7, 7, 7], 8, 20.0));

        Assert.Equal(MusicStepOutcome.Ended, await rig.GrooveStep(id));

        using var db = rig.Db();
        var groove = await db.MusicGrooves.SingleAsync();
        var kept = await db.Transcriptions.SingleAsync();
        Assert.Equal(MusicStatus.Done, groove.Status);
        Assert.Equal(1, groove.Generations);
        Assert.Equal(8, groove.Bars);
        Assert.StartsWith($"backing/{ada.Id:N}/", groove.AudioKey);
        Assert.Equal(groove.AudioKey, kept.GrooveKey);
        Assert.Equal(8, kept.GrooveBars);
        Assert.Equal(new byte[] { 7, 7, 7 }, rig.Backing.Files[groove.AudioKey!]);
        // The replaced groove's file is deleted.
        Assert.Contains(Rig.OldGrooveKey(ada), rig.Backing.Deleted);
        Assert.Single(rig.Generator.Plans);
        Assert.True(rig.Generator.Plans[0].Instrumental);
        Assert.Equal((96, "4/4"), Assert.Single(rig.Api.FitCalls));
    }

    [Fact]
    public async Task An_off_tempo_first_loop_gets_exactly_one_more_compose()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var once = rig.Groove(ada, rig.Sheet(ada));
        rig.Api.Fits.Enqueue(MusicErrors.GrooveOffTempo);
        rig.Api.Fits.Enqueue(new FittedGroove([1], 8, 20.0));

        Assert.Equal(MusicStepOutcome.Ended, await rig.GrooveStep(once));
        Assert.Equal(2, rig.Generator.Plans.Count);
        using (var db = rig.Db())
        {
            var done = await db.MusicGrooves.SingleAsync(g => g.Id == once);
            Assert.Equal(MusicStatus.Done, done.Status);
            Assert.Equal(2, done.Generations);
        }

        var twice = rig.Groove(ada, rig.Sheet(ada));
        rig.Api.Fits.Enqueue(MusicErrors.GrooveOffTempo);
        rig.Api.Fits.Enqueue(MusicErrors.GrooveOffTempo);

        Assert.Equal(MusicStepOutcome.Ended, await rig.GrooveStep(twice));
        Assert.Equal(4, rig.Generator.Plans.Count);
        using (var db = rig.Db())
        {
            var failed = await db.MusicGrooves.SingleAsync(g => g.Id == twice);
            Assert.Equal(MusicStatus.Failed, failed.Status);
            Assert.Equal("MUSIC_GROOVE_OFF_TEMPO", failed.FailureCode);
            Assert.Equal(2, failed.Generations);
        }
        Assert.Equal(MusicStepOutcome.None, await rig.GrooveStep(twice));
        Assert.Equal(4, rig.Generator.Plans.Count);
    }

    [Fact]
    public async Task A_busy_answer_to_the_second_loop_fails_the_groove_and_it_is_never_composed_again()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var id = rig.Groove(ada, rig.Sheet(ada));
        rig.Generator.Then(_ => new ComposedMusic(Rig.Mp3, [], "el-loop-1", null)).Then(_ => MusicErrors.Busy);
        rig.Api.Fits.Enqueue(MusicErrors.GrooveOffTempo);

        Assert.Equal(MusicStepOutcome.Ended, await rig.GrooveStep(id));
        Assert.Equal(2, rig.Generator.Plans.Count);
        using (var db = rig.Db())
        {
            var failed = await db.MusicGrooves.SingleAsync(g => g.Id == id);
            Assert.Equal(MusicStatus.Failed, failed.Status);
            Assert.Null(failed.ClaimedAtUtc);
            Assert.Equal(1, failed.Generations); // the busy second loop never left
        }

        Assert.Equal(MusicStepOutcome.None, await rig.GrooveStep(id));
        await rig.SweepAsync();
        Assert.Equal(MusicStepOutcome.None, await rig.GrooveStep(id));
        Assert.Equal(2, rig.Generator.Plans.Count);
    }

    [Fact]
    public async Task Two_workers_on_one_groove_compose_it_once()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var id = rig.Groove(ada, rig.Sheet(ada));
        rig.Generator.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(() => rig.GrooveStep(id));
        await rig.Generator.WaitForInFlight(1);
        var second = Task.Run(() => rig.GrooveStep(id));
        await Task.WhenAny(second, Task.Delay(500));
        rig.Generator.Hold.SetResult();

        Assert.Equal(MusicStepOutcome.None, await second);
        Assert.Equal(MusicStepOutcome.Ended, await first);
        Assert.Single(rig.Generator.Plans);
    }

    [Fact]
    public async Task A_groove_whose_sheet_a_save_replaced_while_it_was_made_is_kept_on_the_new_sheet()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var filed = rig.Sheet(ada);
        var id = rig.Groove(ada, filed);
        rig.Generator.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var step = Task.Run(() => rig.GrooveStep(id));
        await rig.Generator.WaitForInFlight(1);
        // The owner's Save replaces the filed copy and hands its groove row to the kept sheet (SaveTranscriptionCommand).
        var kept = rig.Sheet(ada);
        using (var db = rig.Db())
        {
            db.Transcriptions.Remove(await db.Transcriptions.SingleAsync(t => t.Id == filed.Id));
            (await db.MusicGrooves.SingleAsync(g => g.Id == id)).MoveTo(kept.Id);
            await db.SaveChangesAsync();
        }
        rig.Generator.Hold.SetResult();

        Assert.Equal(MusicStepOutcome.Ended, await step);
        using (var db = rig.Db())
        {
            var groove = await db.MusicGrooves.SingleAsync();
            Assert.Equal(MusicStatus.Done, groove.Status);
            Assert.Equal(kept.Id, groove.TranscriptionId);
            var sheet = await db.Transcriptions.SingleAsync();
            Assert.Equal(groove.AudioKey, sheet.GrooveKey);
            Assert.True(rig.Backing.Files.ContainsKey(groove.AudioKey!));
        }
    }

    [Fact]
    public async Task A_busy_maker_leaves_the_groove_queued_and_a_stale_groove_claim_fails_it()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var id = rig.Groove(ada, rig.Sheet(ada));
        rig.Generator.Then(_ => MusicErrors.Busy);

        Assert.Equal(MusicStepOutcome.Waiting, await rig.GrooveStep(id));
        using (var db = rig.Db())
        {
            var waiting = await db.MusicGrooves.SingleAsync();
            Assert.Equal(MusicStatus.Queued, waiting.Status);
            Assert.Null(waiting.ClaimedAtUtc);
        }

        await rig.ClaimGrooveAsync(id, Now.AddMinutes(-16));
        await rig.SweepAsync();

        using (var db = rig.Db())
        {
            var stalled = await db.MusicGrooves.SingleAsync();
            Assert.Equal(MusicStatus.Failed, stalled.Status);
            Assert.Equal("MUSIC_STALLED", stalled.FailureCode);
        }
        Assert.Equal(MusicStepOutcome.None, await rig.GrooveStep(id));
        Assert.Single(rig.Generator.Plans);
    }

    // ── The worker ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_music_off_no_step_runs()
    {
        await using var rig = new Rig(enabled: false);
        var ada = rig.Member("ada@example.com", pro: true);
        var song = rig.Song(ada);
        rig.Groove(ada, rig.Sheet(ada));

        var run = await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);

        Assert.Equal(0, run.Ran);
        Assert.Equal(MusicStatus.Queued, rig.Row(song).Status);
        Assert.Empty(rig.Claude.Asks);
        Assert.Empty(rig.Generator.Plans);
        Assert.Empty(rig.Api.FitCalls);
    }

    [Fact]
    public async Task The_worker_takes_a_song_one_step_a_run_through_to_reading()
    {
        await using var rig = new Rig();
        var id = rig.Song(rig.Member("ada@example.com"));

        Assert.Equal(1, (await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default)).Ran);
        Assert.Equal(MusicStatus.Planned, rig.Row(id).Status);
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Equal(MusicStatus.Composed, rig.Row(id).Status);
        await MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        Assert.Equal(MusicStatus.Reading, rig.Row(id).Status);
        Assert.Single(rig.Generator.Plans);
    }

    [Fact]
    public async Task At_most_AtOnce_rows_compose_at_once()
    {
        await using var rig = new Rig(atOnce: 2);
        var ada = rig.Member("ada@example.com", pro: true);
        var songs = Enumerable.Range(0, 4).Select(_ => rig.Song(ada, planned: true)).ToList();
        rig.Generator.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = MusicWork.RunDueAsync(rig.Scopes, rig.Settings, default);
        await rig.Generator.WaitForInFlight(2);
        await Task.Delay(300);
        Assert.Equal(2, rig.Generator.InFlight);
        rig.Generator.Hold.SetResult();
        var done = await run;

        Assert.Equal(4, done.Ran);
        Assert.Equal(2, rig.Generator.MaxInFlight);
        Assert.Equal(4, rig.Generator.Plans.Count);
        Assert.All(songs, id => Assert.Equal(MusicStatus.Composed, rig.Row(id).Status));
    }

    [Fact]
    public async Task Stopping_the_worker_lets_a_compose_on_the_wire_land_and_takes_no_new_row()
    {
        await using var rig = new Rig(atOnce: 1);
        var ada = rig.Member("ada@example.com", pro: true);
        var onTheWire = rig.Song(ada, planned: true);
        var next = rig.Song(ada, planned: true);
        rig.Generator.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stopping = new CancellationTokenSource();

        var run = MusicWork.RunDueAsync(rig.Scopes, rig.Settings, stopping.Token);
        await rig.Generator.WaitForInFlight(1);
        stopping.Cancel();
        await Task.Delay(200);
        rig.Generator.Hold.SetResult();
        var done = await run;

        Assert.Equal(1, done.Ran);
        Assert.Equal(MusicStatus.Composed, rig.Row(onTheWire).Status);
        Assert.Null(rig.Row(onTheWire).ClaimedAtUtc);
        var waiting = rig.Row(next);
        Assert.Equal((MusicStatus.Planned, (DateTime?)null, 0), (waiting.Status, waiting.ClaimedAtUtc, waiting.Attempts));
        Assert.Single(rig.Generator.Plans);
    }

    // ── The engine's client ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_written_songs_submit_sends_harmony_the_meter_and_the_known_words()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.Accepted, """{"job_id":"w-9"}""");
        var client = new TranscriptionApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);
        var words = """[{"word":"Thank","start_ms":0,"end_ms":400}]""";

        var sent = await client.SubmitAsync(new MemoryStream([1, 2, 3]), "song.mp3", new TranscribeOptions
        {
            Separate = true, Harmony = true, Priority = TranscribePriority.High, TimeSignature = "3/4", KnownWords = words, AudioPreview = false,
        });

        Assert.True(sent.IsSuccess);
        var body = Assert.Single(handler.Requests).Body!;
        Assert.Contains("name=harmony", body);
        Assert.Contains("name=time_signature", body);
        Assert.Contains("3/4", body);
        Assert.Contains("name=known_words", body);
        Assert.Contains(words, body);
    }

    [Fact]
    public async Task The_fitter_answers_a_loop_its_bars_or_its_refusal()
    {
        var fitted = new StubHttpMessageHandler((_, _) =>
        {
            var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([9, 9]) };
            ok.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mpeg");
            ok.Headers.Add("X-Groove-Bars", "8");
            ok.Headers.Add("X-Groove-Seconds", "20.0000");
            return ok;
        });
        var fit = await Client(fitted).FitGrooveAsync([1, 2], 96, "4/4", default);
        Assert.True(fit.IsSuccess);
        Assert.Equal(new byte[] { 9, 9 }, fit.Value.Mp3);
        Assert.Equal(8, fit.Value.Bars);
        Assert.Equal(20.0, fit.Value.Seconds);
        var asked = Assert.Single(fitted.Requests);
        Assert.EndsWith("/v1/groove/fit", asked.Uri!.AbsolutePath);
        Assert.Contains("name=tempo", asked.Body);
        Assert.Contains("96", asked.Body);

        var off = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity,
            """{"code":"groove_off_tempo","measured":104.2}""")).FitGrooveAsync([1], 96, "4/4", default);
        Assert.Equal("MUSIC_GROOVE_OFF_TEMPO", off.Error.Code);
        var unreadable = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity,
            """{"code":"groove_unreadable","message":"no beat"}""")).FitGrooveAsync([1], 96, "4/4", default);
        Assert.Equal("MUSIC_GROOVE_UNREADABLE", unreadable.Error.Code);
        var busy = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.ServiceUnavailable, """{"detail":"busy"}"""))
            .FitGrooveAsync([1], 96, "4/4", default);
        Assert.Equal(ErrorType.Network, busy.Error.Type);

        static TranscriptionApiClient Client(StubHttpMessageHandler handler) => new(
            new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);
    }

    [Fact]
    public async Task A_fitter_that_does_not_answer_is_tried_again_then_the_groove_fails()
    {
        await using var rig = new Rig();
        var ada = rig.Member("ada@example.com", pro: true);
        var id = rig.Groove(ada, rig.Sheet(ada));
        for (var i = 0; i < 4; i++)
            rig.Api.Fits.Enqueue(TranscriptionErrors.ServiceUnavailable);

        Assert.Equal(MusicStepOutcome.Ended, await rig.GrooveStep(id, retries: 3));

        Assert.Equal(4, rig.Api.FitCalls.Count);
        Assert.Single(rig.Generator.Plans);
        using var db = rig.Db();
        Assert.Equal("MUSIC_GROOVE_NOT_FITTED", (await db.MusicGrooves.SingleAsync()).FailureCode);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static string? Stage(JobEvent e)
        => e.Data is null ? null : JsonSerializer.SerializeToElement(e.Data, Web).GetProperty("stage").GetString();

    private static TranscriptionJobDto Done() => new("w-1", TranscriptionStatus.Done, 1, new TranscriptionResultDto(
        "G major", 0.91, 96, "4/4",
        "<score-partwise version=\"4.0\" />", "TVRoZAAAAAY=",
        [new NoteEventDto(67, 0, 1, 5, "s", "", 0.95), new NoteEventDto(69, 1, 1, 6, "l", "", 0.88)],
        ["s l s"], 0.9, "UklGRiQAAABXQVZF"));

    /// <summary>
    /// The worker's world over a shared in-memory database (each scope its own connection): the steps as production composes
    /// them, with Claude, ElevenLabs, the engine, the store and the event stream as fakes.
    /// </summary>
    private sealed class Rig : IAsyncDisposable
    {
        public static readonly byte[] Mp3 = [1, 2, 3, 4];

        private readonly string _database = $"Data Source=music-steps-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        private readonly SqliteConnection _keeper;
        private readonly ServiceProvider _services;

        public Rig(bool enabled = true, int atOnce = 2)
        {
            _keeper = new SqliteConnection(_database);
            _keeper.Open();
            Claude = new FakeClaude(ask => ClaudeAnswer(ask));
            Settings = new MusicSettings { Enabled = enabled, AtOnce = atOnce };
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(_database).AddInterceptors(new BackingCleanupInterceptor(Backing)));
            services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
            services.AddSingleton<IDateTimeProvider>(Clock);
            services.AddSingleton<IMusicGenerator>(Generator);
            services.AddSingleton<IClaude>(Claude);
            services.AddSingleton<ITranscriptionApi>(Api);
            services.AddSingleton<IBackingStorage>(Backing);
            services.AddSingleton<IJobEvents>(Events);
            services.AddSingleton(Settings);
            services.AddScoped<MusicWriter>();
            services.AddScoped(sp => new MusicSteps(
                sp.GetRequiredService<IApplicationDbContext>(), sp.GetRequiredService<IMusicGenerator>(),
                sp.GetRequiredService<MusicWriter>(), sp.GetRequiredService<ITranscriptionApi>(),
                sp.GetRequiredService<IBackingStorage>(), sp.GetRequiredService<IDateTimeProvider>(),
                NullLogger<MusicSteps>.Instance, sp.GetRequiredService<IJobEvents>()) { FitRetryDelays = [] });
            _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            using var db = Db();
            db.Database.EnsureCreated();
        }

        public FixedClock Clock { get; } = new(Now);
        public FakeGenerator Generator { get; } = new();
        public FakeClaude Claude { get; }
        public Func<ClaudeAsk, Result<string>> ClaudeAnswer { get; set; } = _ => Result<string>.Success(Draft);
        public FakeApi Api { get; } = new();
        public RecordingBackingStorage Backing { get; } = new();
        public RecordingEvents Events { get; } = new();
        public MusicSettings Settings { get; }
        public IServiceScopeFactory Scopes => _services.GetRequiredService<IServiceScopeFactory>();

        private static readonly string Draft = JsonSerializer.Serialize(new
        {
            title = "Harvest",
            sections = new[] { new { name = "Verse 1", lines = new[] { "Thank you Lord", "for the rain" } } },
            bpm = 95,
            key = "G major",
            styles = new[] { "warm band" },
        });

        public ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_database).Options);

        public User Member(string email, bool pro = false)
        {
            using var db = Db();
            var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-10));
            db.Users.Add(user);
            if (pro)
            {
                var plan = Plan.Create(Guid.NewGuid(), $"pro_monthly_usd_{user.Id:N}", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
                db.Plans.Add(plan);
                db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-3), Now.AddDays(27), null, Now.AddDays(-3)));
            }
            db.SaveChanges();
            return user;
        }

        public Guid Song(User owner, bool planned = false)
        {
            using var db = Db();
            var request = new SongRequestDto(null, "a harvest thanksgiving", "en", "highlife", null, "female", "medium", "short", "4/4");
            var song = MusicSong.Queue(owner.Id, JsonSerializer.Serialize(request, Web), "device-1", Clock.UtcNow);
            if (planned)
            {
                var plan = new MusicPlan([new MusicChunk("Thank you Lord", 60_000, ["warm band"], ["choir"])], false);
                song.Plan(JsonSerializer.Serialize(plan, Web), "Harvest");
            }
            db.MusicSongs.Add(song);
            db.SaveChanges();
            return song.Id;
        }

        public static string OldGrooveKey(User owner) => $"backing/{owner.Id:N}/old-groove.mp3";

        public Transcription Sheet(User owner, bool oldGroove = false)
        {
            using var db = Db();
            var sheet = new Transcription(owner.Id, "Song", new NoteFusion.Core.Solfa.MusicalKey(7, NoteFusion.Core.Solfa.KeyMode.Major), 96, "4/4",
                "<score/>", [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8);
            if (oldGroove)
                sheet.KeepGroove(OldGrooveKey(owner), "highlife", 4, 96);
            db.Transcriptions.Add(sheet);
            db.SaveChanges();
            return sheet;
        }

        public Guid Groove(User owner, Transcription sheet)
        {
            using var db = Db();
            var groove = MusicGroove.Queue(owner.Id, sheet.Id, MusicPresets.GrooveFeels[0].Id, null, 96, "4/4", "device-1", Clock.UtcNow);
            db.MusicGrooves.Add(groove);
            db.SaveChanges();
            return groove.Id;
        }

        public MusicSong Row(Guid id)
        {
            using var db = Db();
            return db.MusicSongs.AsNoTracking().Single(s => s.Id == id);
        }

        public async Task<MusicStepOutcome> Step(Guid id)
        {
            await using var scope = Scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MusicSteps>().RunSongStepAsync(id, default);
        }

        public async Task<MusicStepOutcome> GrooveStep(Guid id, int retries = 0)
        {
            await using var scope = Scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var steps = retries == 0 ? sp.GetRequiredService<MusicSteps>() : new MusicSteps(
                sp.GetRequiredService<IApplicationDbContext>(), Generator, sp.GetRequiredService<MusicWriter>(), Api, Backing, Clock,
                NullLogger<MusicSteps>.Instance, Events) { FitRetryDelays = Enumerable.Repeat(TimeSpan.Zero, retries).ToList() };
            return await steps.RunGrooveStepAsync(id, default);
        }

        public async Task<int> SweepAsync()
        {
            await using var scope = Scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MusicSteps>().SweepAsync(default);
        }

        public async Task StepTo(Guid id, MusicStatus status)
        {
            for (var i = 0; i < 5 && Row(id).Status != status; i++)
                await Step(id);
            Assert.Equal(status, Row(id).Status);
        }

        public async Task<Result<string>> SubmitAsync(Guid id)
        {
            await using var db = Db();
            return await new SubmitWrittenSongCommandHandler(db, Api, Backing, Clock, Events).Handle(new SubmitWrittenSongCommand(id), default);
        }

        /// <summary>The engine's answer reaching the completion path (the worker's webhook), as production settles a job.</summary>
        public async Task<Result> CompleteAsync(string jobId, TranscriptionJobDto answer)
        {
            Api.Answer = answer;
            await using var db = Db();
            var row = await db.TranscriptionJobs.AsNoTracking().SingleAsync(j => j.JobId == jobId);
            return await new NotifyTranscriptionReadyCommandHandler(
                    db, Api, Clock, new RecordingPushSender(), new Notifier(), new RecordingWebPushSender(), new InProcessQuotaGate(),
                    Backing, Events)
                .Handle(new NotifyTranscriptionReadyCommand(row.Id), default);
        }

        public async Task ClaimAsync(Guid id, DateTime at)
        {
            await using var db = Db();
            var song = await db.MusicSongs.SingleAsync(s => s.Id == id);
            song.Claim(at);
            await db.SaveChangesAsync();
        }

        public async Task ClaimGrooveAsync(Guid id, DateTime at)
        {
            await using var db = Db();
            var groove = await db.MusicGrooves.SingleAsync(g => g.Id == id);
            groove.Claim(at);
            await db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _keeper.DisposeAsync();
        }
    }

    /// <summary>ElevenLabs: answers each compose with the next scripted answer (else a made song), and keeps every plan it was sent.</summary>
    private sealed class FakeGenerator : IMusicGenerator
    {
        private readonly ConcurrentQueue<Func<MusicPlan, Result<ComposedMusic>>> _script = new();
        private readonly object _lock = new();
        private readonly List<MusicPlan> _plans = [];
        private int _inFlight, _max;

        public bool Ready { get; set; } = true;
        public TaskCompletionSource? Hold { get; set; }
        public int InFlight => Volatile.Read(ref _inFlight);
        public int MaxInFlight => Volatile.Read(ref _max);

        public List<MusicPlan> Plans
        {
            get
            {
                lock (_lock)
                    return [.. _plans];
            }
        }

        public FakeGenerator Then(Func<MusicPlan, Result<ComposedMusic>> answer)
        {
            _script.Enqueue(answer);
            return this;
        }

        public async Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct)
        {
            lock (_lock)
                _plans.Add(plan);
            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            while ((seen = Volatile.Read(ref _max)) < now && Interlocked.CompareExchange(ref _max, now, seen) != seen)
            {
            }
            try
            {
                if (Hold is { } hold)
                    await hold.Task.WaitAsync(ct);
                return _script.TryDequeue(out var next)
                    ? next(plan)
                    : new ComposedMusic(Rig.Mp3, [new SungWord("Thank", 0, 400), new SungWord("you", 400, 800)], "el-song-1", null);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public async Task WaitForInFlight(int count)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (InFlight < count && DateTime.UtcNow < until)
                await Task.Delay(10);
            Assert.Equal(count, InFlight);
        }
    }

    /// <summary>The engine: submits answered w-1, w-2…, jobs answered with <see cref="Answer"/>, fits with the next scripted one.</summary>
    private sealed class FakeApi : ITranscriptionApi
    {
        private int _jobs;

        public ConcurrentQueue<TranscribeOptions> Submits { get; } = new();
        public ConcurrentQueue<byte[]> Audio { get; } = new();
        public ConcurrentQueue<Result<string>> SubmitScript { get; } = new();
        public TranscriptionJobDto? Answer { get; set; }
        public ConcurrentQueue<Result<FittedGroove>> Fits { get; } = new();
        public ConcurrentQueue<(int Bpm, string Meter)> FitCalls { get; } = new();

        public async Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            if (SubmitScript.TryDequeue(out var scripted))
                return scripted;
            using var copy = new MemoryStream();
            await audio.CopyToAsync(copy, ct);
            Audio.Enqueue(copy.ToArray());
            Submits.Enqueue(options);
            return $"w-{Interlocked.Increment(ref _jobs)}";
        }

        public Task<Result<FittedGroove>> FitGrooveAsync(byte[] mp3, int bpm, string meter, CancellationToken ct)
        {
            FitCalls.Enqueue((bpm, meter));
            return Task.FromResult(Fits.TryDequeue(out var next) ? next : new FittedGroove(mp3, 8, 20.0));
        }

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
            => Task.FromResult<Result<TranscriptionJobDto>>(Answer ?? new TranscriptionJobDto(jobId, TranscriptionStatus.Processing, 0.4, null));

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }

    /// <summary>Every event published, by key.</summary>
    private sealed class RecordingEvents : IJobEvents
    {
        private readonly InMemoryJobEvents _inner = new();
        private readonly ConcurrentQueue<(string Key, JobEvent Event)> _published = new();

        public List<JobEvent> On(string key) => _published.Where(p => p.Key == key).Select(p => p.Event).ToList();

        public JobWatch? Watch(string jobId, string watcher, bool away = false) => _inner.Watch(jobId, watcher, away);

        public bool IsWatched(string jobId) => _inner.IsWatched(jobId);

        public int Publish(string jobId, JobEvent jobEvent)
        {
            _published.Enqueue((jobId, jobEvent));
            return _inner.Publish(jobId, jobEvent);
        }
    }

    private sealed class Notifier : ITranscriptionNotifier
    {
        public Task NotifyJobCompletedAsync(Guid userId, TranscriptionJobDto job, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
