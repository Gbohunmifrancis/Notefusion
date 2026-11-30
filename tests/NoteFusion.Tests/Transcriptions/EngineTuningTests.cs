using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Tuning;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>The engine tuning itself from what owners correct and say: the rules, the rows they read, and the day's run.</summary>
public class EngineTuningTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
    private static readonly int[] Tune = [67, 69, 71, 72, 74, 72, 71, 69, 67];

    private static EngineFeedbackRow Row(double confidence, bool dohChanged, string kind = "upload", string heardMeter = "4/4",
        string? keptMeter = "4/4", bool keyRequested = false)
        => new(kind, "melody", confidence, false, keyRequested, dohChanged, false, heardMeter, keptMeter, false, false, false, false, null, null);

    [Fact]
    public void Wrong_dohs_the_engine_was_sure_of_make_it_ask_more_one_step_a_day()
    {
        // Twenty wrong dohs at 0.55-0.6 confidence (above today's 0.5), and forty right ones at 0.8.
        var rows = Enumerable.Range(0, 20).Select(i => Row(0.55 + i % 2 * 0.05, true))
            .Concat(Enumerable.Range(0, 40).Select(_ => Row(0.8, false))).ToList();
        var step = EngineTuner.KeyAskBelow(rows, 0.5);
        Assert.Equal(0.55, step.Value, 3); // toward 0.65, one step
        Assert.Equal(60, step.Samples);
        Assert.StartsWith("Asking more", step.Reason);
        Assert.Equal(0.6, EngineTuner.KeyAskBelow(rows, 0.55).Value, 3);
        Assert.Equal(0.65, EngineTuner.KeyAskBelow(rows, 0.6).Value, 3);
        Assert.Equal(0.65, EngineTuner.KeyAskBelow(rows, 0.65).Value, 3); // there it stays
    }

    [Fact]
    public void Right_dohs_it_asks_about_make_it_ask_less_and_too_few_or_typed_keys_change_nothing()
    {
        var rows = Enumerable.Range(0, 40).Select(_ => Row(0.45, false)).Concat(Enumerable.Range(0, 5).Select(_ => Row(0.2, true))).ToList();
        Assert.Equal(0.45, EngineTuner.KeyAskBelow(rows, 0.5).Value, 3);
        Assert.Equal(0.35, EngineTuner.KeyAskBelow(rows, 0.35).Value, 3); // never under its floor

        var few = rows.Take(20).ToList();
        Assert.Equal(0.5, EngineTuner.KeyAskBelow(few, 0.5).Value);
        Assert.StartsWith("Holding", EngineTuner.KeyAskBelow(few, 0.5).Reason);
        var typedOrRead = rows.Select(r => r with { KeyRequested = true }).ToList();
        Assert.Equal(0, EngineTuner.KeyAskBelow(typedOrRead, 0.5).Samples);
        Assert.Equal(0, EngineTuner.KeyAskBelow(rows.Select(r => r with { Kind = "score" }).ToList(), 0.5).Samples);
    }

    [Fact]
    public void A_verdict_of_wrong_doh_counts_as_a_wrong_doh_and_spot_on_as_a_right_one()
    {
        var wrong = new EngineFeedbackRow("upload", "melody", 0.9, false, false, null, false, "4/4", null, false, null, null, false, 1, "key");
        var right = wrong with { Verdict = 5, Issue = null };
        var unknown = wrong with { Verdict = 3, Issue = "rhythm" };
        Assert.True(wrong.DohWrong);
        Assert.False(right.DohWrong);
        var rows = Enumerable.Repeat(wrong, 15).Concat(Enumerable.Repeat(right, 15)).Concat(Enumerable.Repeat(unknown, 50)).ToList();
        Assert.Equal(30, EngineTuner.KeyAskBelow(rows, 0.5).Samples); // what the verdict says nothing about is left out
    }

    [Fact]
    public void The_meter_moves_toward_what_owners_change_it_to()
    {
        var toThree = Enumerable.Range(0, 6).Select(_ => Row(0.9, false, heardMeter: "4/4", keptMeter: "3/4"));
        var kept = Enumerable.Range(0, 34).Select(_ => Row(0.9, false));
        var step = EngineTuner.TripleLift(toThree.Concat(kept).ToList(), 1.2);
        Assert.Equal(1.17, step.Value, 3);
        Assert.StartsWith("Writing 3/4 more readily", step.Reason);

        var toFour = Enumerable.Range(0, 6).Select(_ => Row(0.9, false, heardMeter: "3/4", keptMeter: "4/4"));
        Assert.Equal(1.23, EngineTuner.TripleLift(toFour.Concat(kept).ToList(), 1.2).Value, 3);
        Assert.Equal(1.2, EngineTuner.TripleLift(kept.ToList(), 1.2).Value, 3);
        // Songs read their bars from the band: never counted.
        Assert.Equal(0, EngineTuner.TripleLift(toThree.Select(r => r with { Kind = "link" }).ToList(), 1.2).Samples);
    }

    [Fact]
    public async Task The_days_run_reads_looked_at_sheets_and_verdicts_and_hands_the_values_to_the_submits()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Singer", "singer@example.com", h.Hasher.Hash("pass"), Now);
        h.Db.Users.Add(user);
        // 32 sheets the engine was sure of (0.6) where the owner changed the doh, and one filed automatically and never
        // opened (it says nothing), and a verdict of "wrong doh" on a job with no sheet.
        for (var i = 0; i < 32; i++)
            Save(h, user.Id, $"j{i}", Heard("C major", 0.6), new MusicalKey(7, KeyMode.Major), Now.AddDays(-1));
        var unopened = Save(h, user.Id, "j-auto", Heard("C major", 0.6), new MusicalKey(7, KeyMode.Major), Now.AddDays(-1));
        unopened.MarkSavedAutomatically();
        var verdictJob = TranscriptionJob.Record("j-verdict", user.Id, Now.AddDays(-1));
        verdictJob.Settle(TranscriptionResultCache.Serialize(Heard("D major", 0.7)), Now.AddDays(-1));
        h.Db.TranscriptionJobs.Add(verdictJob);
        h.Db.UserFeedback.Add(UserFeedback.JudgeTranscription(user.Id, "j-verdict", 1, "key", null, "web", null, Now));
        await h.Db.SaveChangesAsync();

        var rows = await EngineFeedbackRows.ReadAsync(h.Db, Now.AddDays(-30), default);
        Assert.Equal(33, rows.Count);
        Assert.Equal(32, rows.Count(r => r.DohChanged == true));
        Assert.Single(rows, r => r.Verdict == 1 && r.DohWrong && r.DohChanged is null);

        var state = new EngineTuningState();
        var settings = await new TuneEngineCommandHandler(h.Db, h.Clock, state, NullLogger<TuneEngineCommandHandler>.Instance)
            .Handle(new TuneEngineCommand(), default);
        Assert.Equal(0.55, settings.Single(s => s.Name == "key_ask_below").Value, 3);
        Assert.Equal(1.05, settings.Single(s => s.Name == "triple_lift").Value, 3);
        Assert.Equal(0.55, state.Current["key_ask_below"], 3);

        var feedback = (await new GetEngineFeedbackQueryHandler(h.Db, h.Clock).Handle(new GetEngineFeedbackQuery(), default)).Value;
        Assert.Equal((1, 1), (feedback.Verdicts.Total, feedback.Verdicts.Off));
        Assert.Equal(1, feedback.Verdicts.Issues["key"]);
        Assert.Equal((32, 32), (feedback.Corrections.Looked, feedback.Corrections.DohChanged));
        var ask = feedback.Settings.Single(s => s.Name == "key_ask_below");
        Assert.Equal((0.55, 0.5, 33), (ask.Value, ask.Previous, ask.Samples));

        // Loaded again at the next start.
        var fresh = new EngineTuningState();
        Assert.NotNull(await new LoadEngineTuningCommandHandler(h.Db, fresh).Handle(new LoadEngineTuningCommand(), default));
        Assert.Equal(0.55, fresh.Current["key_ask_below"], 3);
    }

    private static Transcription Save(TestHarness h, Guid userId, string jobId, TranscriptionResultDto heard, MusicalKey kept, DateTime at)
    {
        var job = TranscriptionJob.Record(jobId, userId, at);
        job.Settle(TranscriptionResultCache.Serialize(heard), at);
        h.Db.TranscriptionJobs.Add(job);
        var sheet = new Transcription(userId, "Sheet", kept, 90, "4/4", "<score/>",
            Tune.Select((p, i) => new NoteEvent { PitchMidi = p, StartBeat = i, DurationBeats = 1, Confidence = 0.9 }), 0.8, jobId);
        h.Db.Transcriptions.Add(sheet);
        h.Db.Entry(sheet).Property(t => t.CreatedAtUtc).CurrentValue = at;
        return sheet;
    }

    private static TranscriptionResultDto Heard(string key, double confidence)
        => new(key, confidence, 90, "4/4", "<score/>", "",
            Tune.Select((p, i) => new NoteEventDto(p, i, 1, 1, "d", "", 0.9)).ToList(), [], 0.8);
}
