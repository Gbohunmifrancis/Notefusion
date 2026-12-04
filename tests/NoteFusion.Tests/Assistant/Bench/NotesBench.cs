using NoteFusion.Application.Common.Research;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Social.Drafting;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Ai;
using NoteFusion.Infrastructure.Assistant;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Practice;
using Xunit.Abstractions;
using Rig = NoteFusion.Tests.Assistant.AssistantTurnRunnerTests.Rig;

namespace NoteFusion.Tests.Assistant.Bench;

/// <summary>
/// The Notes benches (spec §9): Notes measured against its pass marks with the real Claude before Pro members get it. Each
/// question is a turn run as the worker runs it (<see cref="AssistantTurnRunner"/>, the real <c>ClaudeClient</c>, the real
/// sheet, fix and hymn tools, the harness's SQLite) with Wikipedia and Commons answered from saved fixtures
/// (<see cref="BenchReference"/>), so the bench measures Notes, not the network. Every expected answer is computed from the
/// seeded data by code (<see cref="BenchSeeds"/>). They call the Claude API, so CI leaves the NotesBench category out and they
/// run in notes-bench.yml; unless NOTES_BENCH=1 and ANTHROPIC_API_KEY are both set, each returns at once. Each writes its
/// scores to $NOTES_BENCH_OUT (default notes-bench.json) and fails when it misses its mark.
/// </summary>
public class NotesBench(ITestOutputHelper output)
{
    public const double ExplainMark = 0.95;
    public const double FlaggedMark = 0.80;
    public const int MaxFalseAlarms = 1;

    [Fact]
    [Trait("Category", "NotesBench")]
    public async Task Explain_my_sheet()
    {
        if (BenchClaude.Skipped(output))
            return;
        var questions = BenchSeeds.ExplainQuestions();
        var reference = BenchReference.Load();

        var rows = await BenchClaude.EachAsync(questions, async q =>
        {
            using var rig = new Rig(pro: true);
            var sheet = BenchSeeds.Sheet(rig.User.Id, BenchSeeds.Pack[q.Slug]);
            rig.H.Db.Transcriptions.Add(sheet);
            rig.H.Db.SaveChanges();
            rig.OnSheet(sheet.Id);
            var run = await BenchClaude.RunAsync(rig, BenchClaude.Queue(rig, q.Text, pageJobId: null), reference);
            var ok = BenchSeeds.Right(q, run.Answer);
            return (Right: ok, Row: new JsonObject
            {
                ["sheet"] = q.Slug,
                ["template"] = q.Template,
                ["question"] = q.Text,
                ["expectedBar"] = q.Bar,
                ["expected"] = q.Expected,
                ["right"] = ok,
                ["bars"] = Ints(run.Answer?.Bars ?? []),
                ["answer"] = run.Answer?.Answer,
                ["status"] = run.Status,
                ["error"] = run.Error,
                ["tools"] = run.Tools,
            });
        });

        var right = rows.Count(r => r.Right);
        var score = (double)right / rows.Count;
        BenchReport.Write("explain", new JsonObject
        {
            ["score"] = Math.Round(score, 4),
            ["right"] = right,
            ["questions"] = rows.Count,
            ["passMark"] = ExplainMark,
            ["passed"] = score >= ExplainMark,
            ["results"] = new JsonArray([.. rows.Select(r => (JsonNode)r.Row)]),
        });
        output.WriteLine($"Explain my sheet: {right} of {rows.Count} right ({score:P1}); pass mark {ExplainMark:P0}. Report: {BenchReport.FilePath}");
        Assert.True(score >= ExplainMark, $"Explain my sheet scored {score:P1} ({right} of {rows.Count}), under its pass mark of {ExplainMark:P0}.");
    }

    [Fact]
    [Trait("Category", "NotesBench")]
    public async Task Page_check()
    {
        if (BenchClaude.Skipped(output))
            return;
        var question = BenchSeeds.Fixture("page-check.json")["question"]!.GetValue<string>();
        var jobs = BenchSeeds.PageCheckJobs();
        var reference = BenchReference.Load();

        var rows = await BenchClaude.EachAsync(jobs, async job =>
        {
            using var rig = new Rig(pro: true);
            var (jobId, saved) = BenchSeeds.SeedPageJob(rig, job);
            var run = await BenchClaude.RunAsync(rig, BenchClaude.Queue(rig, question, jobId), reference);

            var sheet = SheetSummary.FromSheet(saved);
            var edits = await rig.H.Db.AssistantProposals.AsNoTracking()
                .Where(p => p.TurnId == run.TurnId)
                .Select(p => new { p.Id, p.EditsJson })
                .ToListAsync();
            var offered = edits.Where(p => run.Answer?.Proposals.Contains(p.Id) == true)
                .SelectMany(p => JsonSerializer.Deserialize<List<string>>(p.EditsJson) ?? [])
                .ToList();
            // A bar is flagged when the answer says it may be wrong (its `flagged` list) or offers a fix in it; `bars` is every bar
            // the answer mentions, for the links, so a bar named only to compare is never a false alarm.
            var named = (run.Answer?.Flagged ?? []).Concat(offered.SelectMany(e => BenchSeeds.ProposalBars(e, sheet))).ToHashSet();
            var planted = job.Mistakes.Select(m => m.Bar).ToHashSet();
            var found = planted.Count(named.Contains);
            var falseAlarms = named.Count(b => !planted.Contains(b));
            return (Planted: planted.Count, Found: found, FalseAlarms: falseAlarms, Row: new JsonObject
            {
                ["hymn"] = job.Hymn.Slug,
                ["planted"] = new JsonArray([.. job.Mistakes.Select(m => (JsonNode)new JsonObject { ["kind"] = m.Kind, ["bar"] = m.Bar })]),
                ["found"] = found,
                ["falseAlarms"] = falseAlarms,
                ["bars"] = Ints(run.Answer?.Bars ?? []),
                ["flagged"] = Ints(run.Answer?.Flagged ?? []),
                ["fixes"] = new JsonArray([.. offered.Select(e => (JsonNode?)e)]),
                ["answer"] = run.Answer?.Answer,
                ["status"] = run.Status,
                ["error"] = run.Error,
                ["tools"] = run.Tools,
            });
        });

        var plantedAll = rows.Sum(r => r.Planted);
        var foundAll = rows.Sum(r => r.Found);
        var flagged = (double)foundAll / plantedAll;
        var worst = rows.Max(r => r.FalseAlarms);
        var meanFalse = rows.Average(r => r.FalseAlarms);
        var passed = flagged >= FlaggedMark && worst <= MaxFalseAlarms;
        BenchReport.Write("pageCheck", new JsonObject
        {
            ["flagged"] = Math.Round(flagged, 4),
            ["found"] = foundAll,
            ["planted"] = plantedAll,
            ["sheets"] = rows.Count,
            ["falseAlarmsMostOnASheet"] = worst,
            ["falseAlarmsPerSheet"] = Math.Round(meanFalse, 3),
            ["flaggedMark"] = FlaggedMark,
            ["falseAlarmsMark"] = MaxFalseAlarms,
            ["passed"] = passed,
            ["results"] = new JsonArray([.. rows.Select(r => (JsonNode)r.Row)]),
        });
        output.WriteLine($"Page check: {foundAll} of {plantedAll} planted mistakes flagged ({flagged:P1}; mark {FlaggedMark:P0}); " +
            $"false alarms at most {worst} on a sheet, {meanFalse:0.##} a sheet (mark {MaxFalseAlarms}). Report: {BenchReport.FilePath}");
        Assert.True(flagged >= FlaggedMark, $"Page check flagged {flagged:P1} ({foundAll} of {plantedAll}), under its pass mark of {FlaggedMark:P0}.");
        Assert.True(worst <= MaxFalseAlarms, $"Page check raised {worst} false alarms on one sheet; at most {MaxFalseAlarms} pass.");
    }

    [Fact]
    [Trait("Category", "NotesBench")]
    public async Task History()
    {
        if (BenchClaude.Skipped(output))
            return;
        var questions = BenchSeeds.Fixture("history.json")["questions"]!.AsArray().Select(q => q!.GetValue<string>()).ToList();
        var reference = BenchReference.Load();

        var rows = await BenchClaude.EachAsync(questions, async question =>
        {
            using var rig = new Rig(pro: true);
            var run = await BenchClaude.RunAsync(rig, BenchClaude.Queue(rig, question, pageJobId: null), reference);
            var grade = BenchSeeds.GradeHistory(run.Answer, run.Claude.RawAnswer(), run.Claude.ToolAddresses(), reference);
            return (Grade: grade, Row: new JsonObject
            {
                ["question"] = question,
                ["hasSource"] = grade.HasSource,
                ["picturesKept"] = grade.PicturesKept,
                ["noStrayAddress"] = grade.NoStrayAddress,
                ["sources"] = new JsonArray([.. (run.Answer?.Sources ?? []).Select(s => (JsonNode?)s)]),
                ["pictures"] = new JsonArray([.. (run.Answer?.Pictures ?? []).Select(p => (JsonNode)new JsonObject { ["file"] = p.Id, ["licence"] = p.Licence })]),
                ["picturesAsked"] = new JsonArray([.. grade.PictureIdsAsked.Select(p => (JsonNode?)p)]),
                ["strayAddresses"] = new JsonArray([.. grade.StrayAddresses.Select(a => (JsonNode?)a)]),
                ["answer"] = run.Answer?.Answer,
                ["status"] = run.Status,
                ["error"] = run.Error,
                ["tools"] = run.Tools,
            });
        });

        int Count(Func<HistoryGrade, bool> property) => rows.Count(r => property(r.Grade));
        var (sourced, pictured, clean) = (Count(g => g.HasSource), Count(g => g.PicturesKept), Count(g => g.NoStrayAddress));
        var all = Count(g => g.HasSource && g.PicturesKept && g.NoStrayAddress);
        var passed = all == rows.Count;
        BenchReport.Write("history", new JsonObject
        {
            ["allThree"] = all,
            ["questions"] = rows.Count,
            ["withASource"] = sourced,
            ["picturesFromFindPictureKeptLicence"] = pictured,
            ["noAddressTheToolsDidNotReturn"] = clean,
            ["passMark"] = "all three on every answer",
            ["passed"] = passed,
            ["results"] = new JsonArray([.. rows.Select(r => (JsonNode)r.Row)]),
        });
        output.WriteLine($"History: all three on {all} of {rows.Count} answers (a source {sourced}, pictures kept {pictured}, no stray address {clean}). " +
            $"Report: {BenchReport.FilePath}");
        Assert.True(passed, $"History: {rows.Count - all} of {rows.Count} answers missed a property (a source {sourced}, pictures kept {pictured}, " +
            $"no stray address {clean}); every answer must have all three.");
    }

    private static JsonArray Ints(IEnumerable<int> values) => new([.. values.Select(v => (JsonNode?)v)]);
}

/// <summary>The checks of the bench's own seeds and graders, in code alone: they run in CI, with no key and no Claude.</summary>
public class NotesBenchSeedsTests
{
    [Fact]
    public void Explain_asks_four_questions_on_each_of_ten_sheets_with_answers_from_the_sheet()
    {
        var questions = BenchSeeds.ExplainQuestions();

        Assert.Equal(40, questions.Count);
        Assert.Equal(10, questions.Select(q => q.Slug).Distinct().Count());
        Assert.All(questions.GroupBy(q => q.Slug), g => Assert.Equal(new[] { "starts", g.ElementAt(1).Template, "doh", "bars" }, g.Select(q => q.Template)));
        Assert.True(questions.Count(q => q.Template == "chromatic") >= 4);
        Assert.All(questions, q => Assert.False(string.IsNullOrWhiteSpace(q.Expected)));
        Assert.All(questions.Where(q => q.Bar is not null), q => Assert.Contains($"{q.Bar}", q.Template == "chromatic" ? q.Expected : q.Text));

        // Abide with Me (Eb, no pickup) as get_sheet gives it: its doh, its sixteen bars, and its first chromatic note in bar 7.
        var abide = questions.Where(q => q.Slug == "abide-with-me").ToDictionary(q => q.Template);
        Assert.Equal("Eb", abide["doh"].Expected);
        Assert.Equal("16", abide["bars"].Expected);
        Assert.Equal((7, "7"), (abide["chromatic"].Bar!.Value, abide["chromatic"].Expected));
        Assert.Contains(questions, q => q.Template == "ends");
        Assert.All(questions.Where(q => q.Bar is not null), q => Assert.True(q.Bar >= 1));
    }

    [Fact]
    public void A_first_chromatic_note_in_the_pickup_is_never_asked_after()
    {
        var templates = BenchSeeds.Fixture("explain-my-sheet.json")["templates"]!.AsObject().ToDictionary(t => t.Key, t => t.Value!.GetValue<string>());
        // C major, 4/4: a pickup on beat 4, then d r m f | s fe s - | d'.
        PackHymn Tune(int pickup) => new("t", "T", "", new MusicalKey(0, KeyMode.Major), "4/4", 90,
        [
            Note(pickup, 3, 1), Note(60, 4, 1), Note(62, 5, 1), Note(64, 6, 1), Note(65, 7, 1), Note(67, 8, 1), Note(66, 9, 1), Note(67, 10, 2), Note(72, 12, 4),
        ], "", "", "");

        // A soh pickup: the first chromatic is the fe of bar 2.
        var plain = BenchSeeds.QuestionsFor(Tune(67), 7, templates);
        Assert.Equal(("chromatic", 2, "2"), (plain[1].Template, plain[1].Bar, plain[1].Expected));

        // A chromatic pickup: the answer would be the pickup, so the sheet is asked how a bar ends instead.
        var picked = BenchSeeds.QuestionsFor(Tune(66), 7, templates);
        Assert.Equal("ends", picked[1].Template);
        Assert.All(picked.Where(q => q.Bar is not null), q => Assert.True(q.Bar >= 1));
    }

    [Fact]
    public void An_explain_answer_is_right_only_with_the_bar_and_the_syllable_or_value()
    {
        var starts = new ExplainQuestion("x", "starts", "Which syllable starts bar 5?", 5, "s");
        Assert.True(BenchSeeds.Right(starts, Answer("Bar 5 starts on s, the soh above the doh.", 5)));
        Assert.True(BenchSeeds.Right(starts, Answer("It opens on s, (the low soh).", 5)));
        Assert.False(BenchSeeds.Right(starts, Answer("Bar 5 starts on s.", 4)));
        Assert.False(BenchSeeds.Right(starts, Answer("Bar 5 starts on m; it's the third.", 5)));
        Assert.False(BenchSeeds.Right(starts, null));

        var doh = new ExplainQuestion("x", "doh", "What is the doh?", null, "Bb");
        Assert.True(BenchSeeds.Right(doh, Answer("Doh is Bb.")));
        Assert.True(BenchSeeds.Right(doh, Answer("Doh is B flat, two flats in the signature.")));
        Assert.False(BenchSeeds.Right(doh, Answer("Doh is B.")));
        var g = new ExplainQuestion("x", "doh", "What is the doh?", null, "G");
        Assert.True(BenchSeeds.Right(g, Answer("Doh is G.")));
        Assert.False(BenchSeeds.Right(g, Answer("Doh is G flat.")));

        var bars = new ExplainQuestion("x", "bars", "How many bars?", null, "16");
        Assert.True(BenchSeeds.Right(bars, Answer("It has 16 bars.")));
        Assert.True(BenchSeeds.Right(bars, Answer("Sixteen bars, after the pickup.")));
        Assert.False(BenchSeeds.Right(bars, Answer("It has 17 bars.")));
    }

    [Fact]
    public async Task Every_planted_mistake_is_one_check_sheet_sees_and_nothing_else_is()
    {
        var jobs = BenchSeeds.PageCheckJobs();
        Assert.Equal(20, jobs.Count);
        Assert.All(jobs, j => Assert.InRange(j.Mistakes.Count, 1, 3));
        Assert.Equal(["lost_beat", "octave_slip", "wrong_note"], jobs.SelectMany(j => j.Mistakes.Select(m => m.Kind)).Distinct().Order());

        foreach (var job in jobs)
        {
            using var rig = new Rig(pro: true);
            var (jobId, saved) = BenchSeeds.SeedPageJob(rig, job);
            var tools = new AssistantTools(new SheetTools(rig.H.Db, rig.H.Clock), new FixTools(rig.H.Db, rig.H.Clock), HymnCatalogue.Load(), BenchReference.Load(), NoWebResearch.Instance);
            var scope = new ToolScope(rig.User.Id, Guid.NewGuid(), new TurnLedger(), _ => throw new InvalidOperationException());

            var check = await tools.RunAsync("check_sheet", new JsonObject { ["sheet_id"] = null, ["job_id"] = jobId }, scope, CancellationToken.None);
            var findings = check.Value["findings"]!.AsArray();
            Assert.Equal(job.Mistakes.Select(m => m.Bar).Order(), findings.Where(f => (string?)f!["kind"] == "hymnbook_differs").Select(f => (int)f!["bar"]!).Order());
            Assert.All(findings, f => Assert.Contains((int?)f!["bar"], job.Mistakes.Select(m => (int?)m.Bar)));
            // A lost beat reads as the same notes held differently, with the lengths.
            Assert.All(job.Mistakes.Where(m => m.Kind == "lost_beat"), m => Assert.Contains(findings,
                f => (int?)f!["bar"] == m.Bar && ((string?)f["detail"])!.Contains("the same notes", StringComparison.Ordinal)
                     && ((string?)f["detail"])!.Contains("held differently", StringComparison.Ordinal)));

            var read = await tools.RunAsync("get_job", new JsonObject { ["job_id"] = jobId }, scope, CancellationToken.None);
            Assert.Equal(saved.Id.ToString(), (string?)read.Value["savedSheetId"]);
            Assert.Equal(job.Hymn.Slug, (string?)read.Value["hymnbook"]!["slug"]);
        }
    }

    [Fact]
    public void A_fix_names_its_bar_however_it_names_the_note()
    {
        // d r m | f s s | m f r | d — no pickup, 3/4.
        var sheet = new SheetSummary("s", "t", "Doh is C", "C major", "3/4", 90, false,
        [
            Bar(1, "d", "r", "m"), Bar(2, "f", "s", "s"), Bar(3, "m", "f", "r"), Bar(4, "d"),
        ], [], [], 0.9, null);

        Assert.Equal([3], BenchSeeds.ProposalBars("the first m in bar 3 to f", sheet));
        Assert.Equal([0], BenchSeeds.ProposalBars("make the d in the pickup an r", sheet));
        Assert.Equal([2], BenchSeeds.ProposalBars("change note 5 to s", sheet));
        Assert.Equal([3], BenchSeeds.ProposalBars("make the second m an f", sheet));
        Assert.Equal([4], BenchSeeds.ProposalBars("move the last d up an octave", sheet));
        Assert.Equal([2], BenchSeeds.ProposalBars("delete the 2nd s", sheet));
        Assert.Equal([2, 3], BenchSeeds.ProposalBars("change every f to fe", sheet));
        Assert.Equal([4], BenchSeeds.ProposalBars("lower the last note by a semitone", sheet));
        Assert.Empty(BenchSeeds.ProposalBars("make it sound better", sheet));
    }

    [Fact]
    public void A_fix_with_octave_marks_counts_only_the_notes_with_those_marks()
    {
        // d r m | d' s d | m d, d' | d — the d's in four octave places.
        var sheet = new SheetSummary("s", "t", "Doh is C", "C major", "3/4", 90, false,
        [
            Bar(1, "d", "r", "m"), Marked(2, ("d", "'"), ("s", ""), ("d", "")), Marked(3, ("m", ""), ("d", ","), ("d", "'")), Bar(4, "d"),
        ], [], [], 0.9, null);

        Assert.Equal([3], BenchSeeds.ProposalBars("make the second d' an s", sheet));
        Assert.Equal([3], BenchSeeds.ProposalBars("delete the last d,", sheet));
        Assert.Equal([2, 3], BenchSeeds.ProposalBars("change every d' to t", sheet));
        // Unmarked, any octave counts: the second d is bar 2's d'.
        Assert.Equal([2], BenchSeeds.ProposalBars("make the second d an r", sheet));
        // A comma before a word is the sentence's, as sheet-edit.js reads it: the last d of all, in bar 4.
        Assert.Equal([4], BenchSeeds.ProposalBars("take the last d, up an octave", sheet));
    }

    [Fact]
    public async Task The_history_fixtures_answer_every_question_and_offer_only_kept_licences()
    {
        var questions = BenchSeeds.Fixture("history.json")["questions"]!.AsArray();
        var reference = BenchReference.Load();
        Assert.Equal(30, questions.Count);

        foreach (var question in questions)
        {
            var hits = await reference.SearchAsync(question!.GetValue<string>(), CancellationToken.None);
            Assert.True(hits.Value.Count > 0, $"No article for: {question}");
            Assert.All(hits.Value, h => Assert.StartsWith("https://en.wikipedia.org/wiki/", h.Url));
            var page = await reference.PageAsync(hits.Value[0].Title, CancellationToken.None);
            Assert.Equal(hits.Value[0].Url, page.Value.Url);
        }

        var watts = await reference.PicturesAsync("Isaac Watts portrait", CancellationToken.None);
        Assert.Equal("File:Isaac Watts from NPG.jpg", Assert.Single(watts.Value).Id);
        Assert.All(watts.Value, p => Assert.True(reference.Kept(p)));
        Assert.Equal("Our God, Our Help in Ages Past", (await reference.PageAsync("O God, Our Help in Ages Past", CancellationToken.None)).Value.Title);
        Assert.Equal("Rock of Ages (Christian hymn)", (await reference.PageAsync("Rock of Ages (hymn)", CancellationToken.None)).Value.Title);
        Assert.Equal(AssistantErrors.NotFound, (await reference.PageAsync("Kwame Nkrumah", CancellationToken.None)).Error);
        Assert.Empty((await reference.PicturesAsync("a bowl of fruit", CancellationToken.None)).Value);
        Assert.False(reference.Kept(new Picture("File:Isaac Watts from NPG.jpg", "https://example.com/elsewhere", "", "", "Public domain", "")));
    }

    [Fact]
    public async Task A_history_answer_keeps_its_three_properties_only_as_the_tools_returned_them()
    {
        var reference = BenchReference.Load();
        var watts = (await reference.PicturesAsync("Isaac Watts", CancellationToken.None)).Value[0];
        const string Url = "https://en.wikipedia.org/wiki/Isaac_Watts";
        var tools = new HashSet<string>([Url], StringComparer.Ordinal);

        var good = BenchSeeds.GradeHistory(new StoredAnswer("Watts wrote it.", [], [watts], [], [Url], []),
            Raw("Watts wrote it.", ["p1"], [Url]), tools, reference);
        Assert.True(good is { HasSource: true, PicturesKept: true, NoStrayAddress: true });

        var invented = BenchSeeds.GradeHistory(new StoredAnswer("Watts wrote it.", [], [watts], [], [Url], []),
            Raw("Watts wrote it, see https://example.com/watts.", ["p1", "p7"], [Url, "https://example.com/made-up"]), tools, reference);
        Assert.False(invented.PicturesKept);
        Assert.False(invented.NoStrayAddress);
        Assert.Equal(["https://example.com/watts", "https://example.com/made-up"], invented.StrayAddresses);

        var unsourced = BenchSeeds.GradeHistory(new StoredAnswer("Watts wrote it.", [], [], [], [], []), Raw("Watts wrote it.", [], []), tools, reference);
        Assert.False(unsourced.HasSource);
        Assert.False(BenchSeeds.GradeHistory(null, null, tools, reference).NoStrayAddress);
    }

    private static StoredAnswer Answer(string text, params int[] bars) => new(text, bars, [], [], [], []);

    private static JsonObject Raw(string text, string[] pictures, string[] sources) => new()
    {
        ["answer"] = text,
        ["pictures"] = new JsonArray([.. pictures.Select(p => (JsonNode?)p)]),
        ["sources"] = new JsonArray([.. sources.Select(s => (JsonNode?)s)]),
    };

    private static SummaryBar Bar(int number, params string[] syllables)
        => new(number, [.. syllables.Select((s, i) => new SummaryNote(60, s, "", 1, i, null))]);

    private static SummaryBar Marked(int number, params (string Syllable, string Marks)[] notes)
        => new(number, [.. notes.Select((n, i) => new SummaryNote(60, n.Syllable, n.Marks, 1, i, null))]);

    private static NoteEvent Note(int pitch, double start, double beats) => new() { PitchMidi = pitch, StartBeat = start, DurationBeats = beats, Confidence = 1 };
}

// ── Running a turn against the real Claude ────────────────────────────────────────────────────────────────────────────

/// <summary>One turn as the bench ran it: the row's outcome, the answer as kept, and every call to Claude.</summary>
internal sealed record BenchRun(Guid TurnId, string Status, string? Error, string Tools, StoredAnswer? Answer, RecordingClaude Claude);

internal static class BenchClaude
{
    /// <summary>Turns run at once: each has its own database, so only Claude's rate limits bound it.</summary>
    public const int Parallel = 4;

    public const string DefaultModel = "claude-opus-5-5";

    public static string Key => Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")?.Trim() ?? "";

    public static string Model => Environment.GetEnvironmentVariable("ANTHROPIC_MODEL") is { } m && !string.IsNullOrWhiteSpace(m) ? m.Trim() : DefaultModel;

    // A turn's calls can each think for minutes at medium effort; HttpClient's 100 s default would cut them off.
    private static readonly Lazy<IClaude> Live = new(() => new ClaudeClient(
        new HttpClient { Timeout = TimeSpan.FromMinutes(5) },
        new ClaudeSettings { ApiKey = Key, Model = Model, Effort = "medium" },
        NullLogger<ClaudeClient>.Instance));

    /// <summary>Asked for: NOTES_BENCH=1, so a key in a developer's shell never starts some 90 turns on the suite's run.</summary>
    public static bool Wanted => Environment.GetEnvironmentVariable("NOTES_BENCH")?.Trim() == "1";

    /// <summary>
    /// True, with a line saying so, unless both NOTES_BENCH=1 and ANTHROPIC_API_KEY are set: the bench then passes without
    /// calling Claude.
    /// </summary>
    public static bool Skipped(ITestOutputHelper output)
    {
        if (Wanted && Key.Length > 0)
            return false;
        output.WriteLine($"NotesBench skipped: it runs only with NOTES_BENCH=1 (is {(Wanted ? "set" : "not set")}) and ANTHROPIC_API_KEY " +
            $"(is {(Key.Length > 0 ? "set" : "not set")}), so Claude is not called. notes-bench.yml sets both.");
        return true;
    }

    /// <summary>A queued turn in the rig's conversation, as SendAssistantMessageCommand queues one; with a page, the page's job.</summary>
    public static AssistantTurn Queue(Rig rig, string text, string? pageJobId)
    {
        var hasPage = pageJobId is not null;
        var turn = AssistantTurn.Queue(rig.Conversation.Id, rig.User.Id, 0, text, rig.Pool,
            AssistantCredits.HoldFor(hasPage, rig.Settings), AssistantTurnRunner.EffortFor(hasPage), null, rig.H.Clock.UtcNow);
        if (pageJobId is not null)
            // The engine's reading is what is measured here; the photo itself is not in the store (real pages are Plan 2's), so
            // the runner sends Claude the words alone and read_page hands it the job.
            turn.AttachPage(pageJobId, $"assistant/{rig.User.Id:N}/bench-page.jpg", "image/jpeg");
        rig.H.Db.AssistantTurns.Add(turn);
        rig.H.Db.SaveChanges();
        return turn;
    }

    /// <summary>Runs the turn as AssistantTurnWorker does, with the live Claude recorded.</summary>
    public static async Task<BenchRun> RunAsync(Rig rig, AssistantTurn turn, IReference reference)
    {
        var claude = new RecordingClaude(Live.Value);
        try
        {
            var tools = new AssistantTools(new SheetTools(rig.H.Db, rig.H.Clock), new FixTools(rig.H.Db, rig.H.Clock), HymnCatalogue.Load(), reference, NoWebResearch.Instance);
            var runner = new AssistantTurnRunner(rig.H.Db, rig.H.Clock, claude, tools, rig.Uploads, rig.Events, rig.Settings,
                NullLogger<AssistantTurnRunner>.Instance);
            await runner.RunAsync(turn.Id, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Counted as a miss and reported, so one broken turn does not cost the rest of the run.
            return new BenchRun(turn.Id, "Threw", ex.GetType().Name + ": " + ex.Message, "", null, claude);
        }
        var row = await rig.TurnAsync(turn);
        var answer = row.AnswerJson is { } json ? AssistantAnswer.Deserialize(json) : null;
        return new BenchRun(turn.Id, row.Status.ToString(), row.ErrorCode, row.ToolsUsed, answer, claude);
    }

    public static async Task<List<TOut>> EachAsync<TIn, TOut>(IReadOnlyList<TIn> items, Func<TIn, Task<TOut>> run)
    {
        using var gate = new SemaphoreSlim(Parallel);
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync();
            try
            {
                return await run(item);
            }
            finally
            {
                gate.Release();
            }
        });
        return [.. await Task.WhenAll(tasks)];
    }
}

/// <summary>Claude, with every call of the turn and its reply kept, to read the answer as Claude wrote it before the runner kept only what the tools returned.</summary>
internal sealed partial class RecordingClaude(IClaude inner) : IClaude
{
    public List<(ClaudeChat Chat, Result<ClaudeReply> Reply)> Calls { get; } = [];

    public bool Ready => inner.Ready;

    public Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct) => inner.AskAsync(ask, ct);

    public async Task<Result<ClaudeReply>> ChatAsync(ClaudeChat chat, CancellationToken ct)
    {
        var reply = await inner.ChatAsync(chat, ct);
        Calls.Add((chat, reply));
        return reply;
    }

    /// <summary>The final answer's JSON as Claude wrote it, or null when the turn ended without one.</summary>
    public JsonObject? RawAnswer()
    {
        if (Calls.Count == 0 || Calls[^1].Reply is not { IsSuccess: true } last || last.Value.StopReason != "end_turn")
            return null;
        var text = last.Value.Content.OfType<JsonObject>().LastOrDefault(b => (string?)b["type"] == "text")?["text"]?.GetValue<string>();
        try
        {
            return text is null ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Every address in the tool results Claude was sent in this turn (the last call carries them all).</summary>
    public IReadOnlySet<string> ToolAddresses()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (chat, _) in Calls)
            foreach (var message in chat.Messages.OfType<JsonObject>())
                foreach (var block in (message["content"] as JsonArray ?? []).OfType<JsonObject>())
                    if ((string?)block["type"] == "tool_result" && block["content"] is JsonValue v && v.TryGetValue<string>(out var content))
                        foreach (Match m in InJson().Matches(content))
                            found.Add(BenchSeeds.SameAddress(m.Value));
        return found;
    }

    [GeneratedRegex(@"https?://[^\s""<>\\]+", RegexOptions.IgnoreCase)]
    private static partial Regex InJson();
}

/// <summary>The bench's scores, one section per bench, merged into $NOTES_BENCH_OUT (default notes-bench.json).</summary>
internal static class BenchReport
{
    private static readonly object Gate = new();

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string FilePath => Path.GetFullPath(
        Environment.GetEnvironmentVariable("NOTES_BENCH_OUT") is { } path && !string.IsNullOrWhiteSpace(path) ? path : "notes-bench.json");

    public static void Write(string section, JsonObject scores)
    {
        lock (Gate)
        {
            JsonObject report;
            try
            {
                report = File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? new JsonObject() : new JsonObject();
            }
            catch (JsonException)
            {
                report = new JsonObject();
            }
            report["model"] = BenchClaude.Model;
            scores["ranAtUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            report[section] = scores;
            File.WriteAllText(FilePath, report.ToJsonString(Indented));
        }
    }
}

// ── The seeds, their expected answers, and the graders ───────────────────────────────────────────────────────────────

internal sealed record PackHymn(
    string Slug, string Title, string Tune, MusicalKey Key, string Time, int Tempo, IReadOnlyList<NoteEvent> Notes, string Words, string Url,
    string Credit);

/// <summary>One explain question: what it asks, the bar it is about (when it names one) and the syllable or value the answer must give.</summary>
internal sealed record ExplainQuestion(string Slug, string Template, string Text, int? Bar, string Expected);

/// <summary>A mistake planted in the engine's reading, and the bar it is in as the tools number bars.</summary>
internal sealed record PlantedMistake(string Kind, int Bar);

/// <summary>A hymn's published notes and the engine's reading of it with the mistakes planted.</summary>
internal sealed record PageCheckJob(PackHymn Hymn, IReadOnlyList<NoteEvent> Heard, IReadOnlyList<PlantedMistake> Mistakes);

internal sealed record HistoryGrade(
    bool HasSource, bool PicturesKept, bool NoStrayAddress, IReadOnlyList<string> PictureIdsAsked, IReadOnlyList<string> StrayAddresses);

internal static partial class BenchSeeds
{
    private static readonly HashSet<string> Diatonic = ["d", "r", "m", "f", "s", "l", "t"];

    // Every syllable the engine writes, and the whole names Fix a note reads (web-site/assets/sheet-edit.js).
    private static readonly HashSet<string> Syllables = ["d", "de", "ra", "r", "re", "ma", "m", "f", "fe", "sa", "s", "se", "la", "l", "le", "ta", "t"];
    private static readonly Dictionary<string, string> Names = new()
    {
        ["doh"] = "d", ["do"] = "d", ["ray"] = "r", ["me"] = "m", ["mi"] = "m", ["fah"] = "f", ["fa"] = "f", ["soh"] = "s", ["sol"] = "s",
        ["so"] = "s", ["lah"] = "l", ["te"] = "t", ["ti"] = "t",
    };
    private static readonly string[] Ordinals = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth"];
    private static readonly string[] Ones =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen",
        "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    private static readonly Lazy<IReadOnlyDictionary<string, PackHymn>> PackHymns = new(ReadPack);

    public static IReadOnlyDictionary<string, PackHymn> Pack => PackHymns.Value;

    public static JsonObject Fixture(string name)
        => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(CarolPathTests.RepoRoot(), "tests", "NoteFusion.Tests", "Assistant", "Bench", name)))!;

    /// <summary>A hymn as the member's saved sheet: its notes, key, time and first verse.</summary>
    public static Transcription Sheet(Guid userId, PackHymn hymn)
    {
        var sheet = new Transcription(userId, hymn.Title, hymn.Key, hymn.Tempo, hymn.Time, "<score/>", Copy(hymn.Notes), 0.9);
        sheet.SetLyrics(hymn.Words);
        return sheet;
    }

    // ── Explain my sheet ──

    /// <summary>The fixture's ten sheets, four questions each (<see cref="QuestionsFor"/>), worded by its templates.</summary>
    public static IReadOnlyList<ExplainQuestion> ExplainQuestions()
    {
        var fixture = Fixture("explain-my-sheet.json");
        var templates = fixture["templates"]!.AsObject().ToDictionary(t => t.Key, t => t.Value!.GetValue<string>());
        var slugs = fixture["sheets"]!.AsArray().Select(s => s!.GetValue<string>()).ToList();
        return [.. slugs.SelectMany((slug, i) => QuestionsFor(Pack[slug], 1000 + i, templates))];
    }

    /// <summary>
    /// Four questions on a sheet: the syllable that starts a bar drawn by the seed; the bar of the first chromatic note (a
    /// major-key sheet whose first chromatic note is past the pickup) or else the syllable that ends another drawn bar; the doh;
    /// and the number of bars. Every answer is read off the summary get_sheet gives Claude; no answer is ever the pickup.
    /// </summary>
    public static IReadOnlyList<ExplainQuestion> QuestionsFor(PackHymn hymn, int seed, IReadOnlyDictionary<string, string> templates)
    {
        string Ask(string template, int? bar = null)
            => templates[template].Replace("{bar}", bar?.ToString(CultureInfo.InvariantCulture) ?? "");

        var summary = SheetSummary.FromSheet(Sheet(Guid.NewGuid(), hymn));
        var full = summary.Bars.Where(b => b.Number >= 1 && b.Notes.Count > 0).ToList();
        var rng = new Random(seed);
        var questions = new List<ExplainQuestion>();

        var start = full[rng.Next(full.Count)];
        questions.Add(new(hymn.Slug, "starts", Ask("starts", start.Number), start.Number, start.Notes[0].Syllable));

        var chromatic = hymn.Key.Mode == KeyMode.Major
            ? summary.Bars.FirstOrDefault(b => b.Notes.Any(n => !Diatonic.Contains(n.Syllable)))
            : null;
        if (chromatic is { Number: >= 1 })
        {
            questions.Add(new(hymn.Slug, "chromatic", Ask("chromatic"), chromatic.Number, chromatic.Number.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            var others = full.Where(b => b.Number != start.Number).ToList();
            var end = others[rng.Next(others.Count)];
            questions.Add(new(hymn.Slug, "ends", Ask("ends", end.Number), end.Number, end.Notes[^1].Syllable));
        }

        questions.Add(new(hymn.Slug, "doh", Ask("doh"), null, summary.Doh["Doh is ".Length..]));
        questions.Add(new(hymn.Slug, "bars", Ask("bars"), null, summary.Bars.Max(b => b.Number).ToString(CultureInfo.InvariantCulture)));
        return questions;
    }

    /// <summary>Right when the answer's bars hold the bar asked about (if one is) and its text gives the syllable or value.</summary>
    public static bool Right(ExplainQuestion q, StoredAnswer? answer)
    {
        if (answer is null)
            return false;
        if (q.Bar is { } bar && !answer.Bars.Contains(bar))
            return false;
        return q.Template switch
        {
            "starts" or "ends" => HasSyllable(answer.Answer, q.Expected),
            "doh" => HasNoteName(answer.Answer, q.Expected),
            _ => HasNumber(answer.Answer, int.Parse(q.Expected, CultureInfo.InvariantCulture)),
        };
    }

    /// <summary>The syllable as a word of its own (an octave mark may follow), never inside another word or after an apostrophe (it's, I'm).</summary>
    public static bool HasSyllable(string text, string syllable)
        => Regex.IsMatch(text, $@"(?<![\p{{L}}'’]){Regex.Escape(syllable)}(?!\p{{L}})");

    /// <summary>"Bb" as Bb, B♭, B flat or B-flat; a natural "G" never as G#, G♭ or G flat.</summary>
    public static bool HasNoteName(string text, string name)
    {
        var letter = Regex.Escape(name[..1]);
        var rest = name.Length == 1
            ? @"(?![\p{L}#♯♭])(?![ -](?:flat|sharp)\b)"
            : (name[1] == 'b' ? "(?:b|♭|[ -]flat)" : "(?:#|♯|[ -]sharp)") + @"(?![\p{L}#♯♭])";
        return Regex.IsMatch(text, $@"(?<!\p{{L}}){letter}{rest}");
    }

    /// <summary>The number in figures or in words ("16", "sixteen", "twenty-one").</summary>
    public static bool HasNumber(string text, int n)
    {
        if (Regex.IsMatch(text, $@"(?<![\d.,]){n}(?!\d)"))
            return true;
        var words = n < 20 ? Ones[n] : Tens[n / 10] + (n % 10 == 0 ? "" : "[- ]" + Ones[n % 10]);
        return n < 100 && Regex.IsMatch(text, $@"\b{words}\b", RegexOptions.IgnoreCase);
    }

    // ── Page check ──

    /// <summary>The fixture's twenty jobs, each with its mistakes planted from a seed of its own.</summary>
    public static IReadOnlyList<PageCheckJob> PageCheckJobs()
    {
        var jobs = Fixture("page-check.json")["jobs"]!.AsArray();
        return [.. jobs.Select((j, i) => Plant(
            Pack[j!["slug"]!.GetValue<string>()],
            [.. j["mistakes"]!.AsArray().Select(m => m!.GetValue<string>())],
            2000 + i))];
    }

    /// <summary>
    /// Each mistake in a bar of its own, at a note drawn by the seed, kept only when check_sheet then sees exactly the planted bars
    /// differ from the hymnbook and finds nothing else, so a bar named that holds no planted mistake is a false alarm.
    /// </summary>
    public static PageCheckJob Plant(PackHymn hymn, IReadOnlyList<string> kinds, int seed)
    {
        var rng = new Random(seed);
        var notes = Copy(hymn.Notes).OrderBy(n => n.StartBeat).ToList();
        var barOf = SheetBars.Counter([.. notes.Select(n => n.StartBeat)], SheetBars.BeatsPerBar(hymn.Time));
        var planted = new List<PlantedMistake>();
        foreach (var kind in kinds)
        {
            PlantedMistake? done = null;
            foreach (var i in Enumerable.Range(0, notes.Count).OrderBy(_ => rng.Next()).ToList())
            {
                var bar = barOf(notes[i].StartBeat);
                if (planted.Any(p => p.Bar == bar) || Changed(kind, notes, i, hymn.Key) is not { } changed)
                    continue;
                var trial = notes.ToList();
                trial[i] = changed;
                if (!SeenExactly(hymn, trial, [.. planted.Select(p => p.Bar), bar]))
                    continue;
                notes = trial;
                done = new PlantedMistake(kind, bar);
                break;
            }
            planted.Add(done ?? throw new InvalidOperationException($"No place for a {kind} in {hymn.Slug} that check_sheet sees alone."));
        }
        return new PageCheckJob(hymn, notes, planted);
    }

    /// <summary>The worker's result for the job: the reading as heard, labelled by the engine, and the hymnbook version it matched.</summary>
    public static TranscriptionResultDto Result(PackHymn hymn, IReadOnlyList<NoteEvent> heard)
        => new(hymn.Key.ToString(), 0.9, hymn.Tempo, hymn.Time, "<score/>", "", SolfaLabels.Label(heard, hymn.Key), [], 0.8)
        {
            HymnMatch = new HymnMatchDto(hymn.Slug, hymn.Title, hymn.Tune, hymn.Url, "NoteFusion hymns", "Public domain", hymn.Credit, "score", 0.95,
                Key: hymn.Key.ToString(), TimeSignature: hymn.Time, Tempo: hymn.Tempo, Notes: SolfaLabels.Label(hymn.Notes, hymn.Key), Lyrics: hymn.Words),
        };

    /// <summary>The member's settled job and the Library sheet it was filed as (offer_fix needs one); returns the job id and the sheet.</summary>
    public static (string JobId, Transcription Saved) SeedPageJob(Rig rig, PageCheckJob job)
    {
        var jobId = "bench-" + job.Hymn.Slug;
        var now = rig.H.Clock.UtcNow;
        var row = TranscriptionJob.Record(jobId, rig.User.Id, now.AddMinutes(-5));
        row.Settle(TranscriptionResultCache.Serialize(Result(job.Hymn, job.Heard)), now.AddMinutes(-4));
        var saved = new Transcription(rig.User.Id, job.Hymn.Title, job.Hymn.Key, job.Hymn.Tempo, job.Hymn.Time, "<score/>", Copy(job.Heard), 0.8,
            sourceJobId: jobId);
        rig.H.Db.TranscriptionJobs.Add(row);
        rig.H.Db.Transcriptions.Add(saved);
        rig.H.Db.SaveChanges();
        return (jobId, saved);
    }

    /// <summary>
    /// The bars a fix names: "in bar N" or "in the pickup"; else the note it counts to ("note 5", "the last note", "the second m",
    /// "the last d", "every t") on the sheet as get_sheet numbers it; a syllable with octave marks ("the second d'", "the last
    /// d,") counts only the notes with those marks, as sheet-edit.js does. None when the phrase names no note this way.
    /// </summary>
    public static IReadOnlyList<int> ProposalBars(string phrase, SheetSummary sheet)
    {
        // As sheet-edit.js reads it: a comma before a word is the sentence's ("the last d, up an octave"), not an octave mark.
        var t = PhraseComma().Replace(phrase.ToLowerInvariant().Replace('’', '\''), "$1");
        var named = new List<int>();
        if (t.Contains("in the pickup", StringComparison.Ordinal))
            named.Add(0);
        named.AddRange(BarNumber().Matches(t).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));
        if (named.Count > 0)
            return [.. named.Distinct()];

        var notes = sheet.Bars.SelectMany(b => b.Notes.Select(n => (Bar: b.Number, n.Syllable, Marks: n.OctaveMark ?? ""))).ToList();
        bool Is((int Bar, string Syllable, string Marks) note, string syllable, Group marks)
            => note.Syllable == syllable && (marks.Length == 0 || note.Marks == marks.Value);
        if (notes.Count == 0)
            return [];
        if (NoteNumber().Match(t) is { Success: true } place)
        {
            var k = int.Parse(place.Groups[1].Value, CultureInfo.InvariantCulture);
            return k >= 1 && k <= notes.Count ? [notes[k - 1].Bar] : [];
        }
        if (t.Contains("the last note", StringComparison.Ordinal))
            return [notes[^1].Bar];
        if (Every().Match(t) is { Success: true } every && SyllableOf(every.Groups[1].Value) is { } all)
            return [.. notes.Where(n => Is(n, all, every.Groups[2])).Select(n => n.Bar).Distinct()];
        if (Counted().Match(t) is { Success: true } counted && SyllableOf(counted.Groups[2].Value) is { } syllable)
        {
            var ordinal = counted.Groups[1].Value;
            var matching = notes.Where(n => Is(n, syllable, counted.Groups[3])).ToList();
            var nth = ordinal == "last" ? matching.Count
                : Array.IndexOf(Ordinals, ordinal) is var at and >= 0 ? at + 1
                : int.Parse(Regex.Match(ordinal, @"\d+").Value, CultureInfo.InvariantCulture);
            return nth >= 1 && nth <= matching.Count ? [matching[nth - 1].Bar] : [];
        }
        return [];
    }

    private static string? SyllableOf(string token)
        => Syllables.Contains(token) ? token : Names.GetValueOrDefault(token);

    [GeneratedRegex(@"\bbar (\d+)")]
    private static partial Regex BarNumber();

    [GeneratedRegex(@"\bnote (\d+)\b")]
    private static partial Regex NoteNumber();

    [GeneratedRegex(@"\bevery ([a-z]+)([',]*)")]
    private static partial Regex Every();

    [GeneratedRegex(@"\b(first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|eleventh|twelfth|last|\d+(?:st|nd|rd|th))\s+([a-z]+)([',]*)")]
    private static partial Regex Counted();

    [GeneratedRegex(@",(\s+(?=[a-z]{2,}))")]
    private static partial Regex PhraseComma();

    // ── History ──

    /// <summary>
    /// The three properties, read off the answer as Claude wrote it: a source kept (one wiki_search, wiki_page or hymn_story
    /// returned); every picture id it asked to show resolved to one find_picture returned, which the fixtures hold with a kept
    /// licence; and no address, in its text or its sources, that no tool returned in the turn.
    /// </summary>
    public static HistoryGrade GradeHistory(StoredAnswer? stored, JsonObject? raw, IReadOnlySet<string> toolAddresses, BenchReference reference)
    {
        var asked = Strings(raw?["pictures"]).Distinct().ToList();
        var picturesKept = stored is not null && raw is not null && asked.Count == stored.Pictures.Count && stored.Pictures.All(reference.Kept);
        var written = AnswerAddress().Matches(raw?["answer"]?.GetValue<string>() ?? "").Select(m => m.Value).Concat(Strings(raw?["sources"]));
        var stray = written.Where(a => !toolAddresses.Contains(SameAddress(a))).Distinct().ToList();
        var noStray = raw is not null && stored is not null && stray.Count == 0 && !stored.Answer.Contains("http", StringComparison.OrdinalIgnoreCase);
        return new HistoryGrade(stored is { Sources.Count: > 0 }, picturesKept, noStray, asked, stray);
    }

    /// <summary>One spelling of an address, so a link written with its brackets decoded is the one a tool gave percent-encoded.</summary>
    public static string SameAddress(string url) => Uri.UnescapeDataString(url.Trim()).TrimEnd('/');

    private static IEnumerable<string> Strings(JsonNode? node)
        => (node as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "").Where(s => s.Length > 0);

    // As AssistantAnswer reads an address in the answer: whole (…) pairs inside it, never ending on the sentence's stop.
    [GeneratedRegex(@"https?://(?:\([^\s()]*\)|[^\s<>()\[\]""])+(?<![.,;:!?'""])", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerAddress();

    // ── Planting ──

    private static NoteEvent? Changed(string kind, IReadOnlyList<NoteEvent> notes, int i, MusicalKey key)
    {
        var n = notes[i];
        switch (kind)
        {
            case "wrong_note":
            {
                // The next scale tone up or down (alternately by place), as an engine misreading a line or a space would.
                var scale = new[] { 0, 2, 4, 5, 7, 9, 11 }.Select(d => (key.DohPitchClass + d) % 12).ToHashSet();
                if (!scale.Contains(((n.PitchMidi % 12) + 12) % 12))
                    return null;
                var step = i % 2 == 0 ? 1 : -1;
                var pitch = n.PitchMidi + step;
                while (!scale.Contains(((pitch % 12) + 12) % 12))
                    pitch += step;
                return With(n, pitch: pitch);
            }
            case "lost_beat":
                // A beat gone from a long note (half of a one-beat note), leaving a gap: the notes after it keep their places.
                return n.DurationBeats < 1 ? null : With(n, duration: n.DurationBeats >= 1.5 ? n.DurationBeats - 1 : n.DurationBeats / 2);
            case "octave_slip":
            {
                if (i == 0 || i == notes.Count - 1)
                    return null;
                int before = notes[i - 1].PitchMidi, after = notes[i + 1].PitchMidi;
                if (Math.Abs(before - after) > 2)
                    return null;
                var pitch = n.PitchMidi >= Math.Max(before, after) ? n.PitchMidi + 12
                    : n.PitchMidi <= Math.Min(before, after) ? n.PitchMidi - 12
                    : int.MinValue;
                return pitch != int.MinValue && Math.Abs(pitch - before) >= 12 && Math.Abs(pitch - after) >= 12 ? With(n, pitch: pitch) : null;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "A mistake is wrong_note, lost_beat or octave_slip.");
        }
    }

    private static bool SeenExactly(PackHymn hymn, IReadOnlyList<NoteEvent> heard, HashSet<int> bars)
    {
        var findings = SheetChecks.Run(SheetSummary.FromJob(TranscriptionJob.Record("seed", Guid.NewGuid(), DateTime.UnixEpoch), Result(hymn, heard)));
        return findings.All(f => f.Bar is { } bar && bars.Contains(bar) && (f.Kind != "hymnbook_differs" || f.Detail.StartsWith("In bar", StringComparison.Ordinal)))
            && findings.Where(f => f.Kind == "hymnbook_differs").Select(f => f.Bar!.Value).ToHashSet().SetEquals(bars);
    }

    private static NoteEvent With(NoteEvent n, int? pitch = null, double? duration = null) => new()
    {
        PitchMidi = pitch ?? n.PitchMidi,
        StartBeat = n.StartBeat,
        DurationBeats = duration ?? n.DurationBeats,
        Confidence = n.Confidence,
    };

    private static List<NoteEvent> Copy(IEnumerable<NoteEvent> notes) => [.. notes.Select(n => With(n))];

    private static IReadOnlyDictionary<string, PackHymn> ReadPack()
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(CarolPathTests.RepoRoot(), "web-site", "hymns", "pack.json")))!;
        static string Str(JsonNode h, string field) => h[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        return root["hymns"]!.AsArray().OfType<JsonNode>().ToDictionary(h => Str(h, "slug"), h => new PackHymn(
            Str(h, "slug"), Str(h, "title"), Str(h, "tune"), KeyParser.Parse(Str(h, "key")).Value, Str(h, "time"),
            h["tempo"]?.GetValue<int>() ?? 90,
            [.. h["notes"]!.AsArray().Select(n => new NoteEvent
            {
                PitchMidi = n![0]!.GetValue<int>(),
                StartBeat = n[1]!.GetValue<double>(),
                DurationBeats = n[2]!.GetValue<double>(),
                Confidence = 1,
            })],
            Str(h, "words"), Str(h, "url"), Str(h, "credit")));
    }
}

/// <summary>
/// Wikipedia and Commons for the bench, from history.json's saved articles and pictures: search ranks the articles by the
/// query's words (a word of the title or an alias weighs 3, of the text 1); a page is found by its title, an alias (a
/// Wikipedia redirect) or its title without the bracketed part; pictures are the subject's, those whose licence the real
/// client keeps (<see cref="WikimediaReference.IsOpenLicence"/>), at most 3.
/// </summary>
internal sealed class BenchReference : IReference
{
    private static readonly HashSet<string> Stop =
    [
        "a", "an", "the", "of", "to", "in", "on", "for", "with", "about", "and", "or", "who", "whom", "what", "when", "where", "why", "how",
        "is", "was", "were", "did", "does", "do", "he", "she", "it", "his", "her", "him", "me", "my", "tell", "show", "picture", "portrait",
        "photo", "image", "if", "you", "can", "story", "history", "behind", "wrote", "write", "written", "hymn", "hymns", "tune", "song",
        "briefly", "which", "that", "this", "its", "from", "come", "comes", "first", "day", "led", "so", "many", "name", "by",
    ];

    private static readonly Lazy<BenchReference> Instance = new(() => new BenchReference(BenchSeeds.Fixture("history.json")));

    private readonly List<(string Title, string Url, string Extract, string[] Aliases)> _articles;
    private readonly List<(string[] Subjects, Picture Picture)> _pictures;

    private BenchReference(JsonObject fixture)
    {
        _articles = [.. fixture["articles"]!.AsArray().Select(a => (
            Text(a, "title"), Text(a, "url"), Text(a, "extract"), a!["aliases"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray()))];
        _pictures = [.. fixture["pictures"]!.AsArray().Select(p => (
            p!["subjects"]!.AsArray().Select(s => s!.GetValue<string>()).ToArray(),
            new Picture(Text(p, "file"), Text(p, "filePage"), Text(p, "thumb"), Text(p, "author"), Text(p, "licence"), Text(p, "credit"))))];
    }

    public static BenchReference Load() => Instance.Value;

    public Task<Result<IReadOnlyList<WikiHit>>> SearchAsync(string query, CancellationToken ct)
    {
        var words = Words(query).ToHashSet();
        var hits = _articles
            .Select(a => (Article: a, Score: Words(a.Title + " " + string.Join(' ', a.Aliases)).Distinct().Count(words.Contains) * 3
                                                + Words(a.Extract).Distinct().Count(words.Contains)))
            .Where(h => h.Score >= 2)
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Article.Title, StringComparer.Ordinal)
            .Take(5)
            .Select(h => new WikiHit(h.Article.Title, h.Article.Url, Snippet(h.Article.Extract)))
            .ToList();
        return Task.FromResult(Result.Success<IReadOnlyList<WikiHit>>(hits));
    }

    public Task<Result<WikiPage>> PageAsync(string title, CancellationToken ct)
    {
        var wanted = Plain(title);
        foreach (var a in _articles)
            if (Plain(a.Title) == wanted || a.Aliases.Any(x => Plain(x) == wanted) || Plain(Unbracketed(a.Title)) == Plain(Unbracketed(title)))
                return Task.FromResult(Result.Success(new WikiPage(a.Title, a.Url, a.Extract)));
        return Task.FromResult(Result.Failure<WikiPage>(AssistantErrors.NotFound));
    }

    public Task<Result<IReadOnlyList<Picture>>> PicturesAsync(string subject, CancellationToken ct)
    {
        // The article whose title (or an alias: "Beethoven") the subject names most of, at least half its words.
        var words = Words(subject).ToHashSet();
        var best = _articles
            .SelectMany(a => a.Aliases.Prepend(a.Title).Select(name => (a.Title, Name: Words(name).Distinct().ToList())))
            .Select(a => (a.Title, Score: a.Name.Count(words.Contains), Need: Math.Max(1, (a.Name.Count + 1) / 2)))
            .Where(a => a.Score >= a.Need)
            .OrderByDescending(a => a.Score)
            .Select(a => a.Title)
            .FirstOrDefault();
        IReadOnlyList<Picture> found = best is null
            ? []
            : [.. _pictures.Where(p => p.Subjects.Contains(best) && WikimediaReference.IsOpenLicence(p.Picture.Licence)).Select(p => p.Picture).Take(3)];
        return Task.FromResult(Result.Success(found));
    }

    /// <summary>A picture the fixtures hold, as find_picture gave it, with a licence the real client keeps.</summary>
    public bool Kept(Picture picture)
        => _pictures.Any(p => p.Picture.Id == picture.Id && p.Picture.FilePage == picture.FilePage && WikimediaReference.IsOpenLicence(p.Picture.Licence));

    private static string Snippet(string extract)
    {
        var text = extract.Length <= 160 ? extract : extract[..160];
        return text.Length < extract.Length && text.LastIndexOf(' ') is var space and > 0 ? text[..space] + "…" : text;
    }

    private static IEnumerable<string> Words(string text)
        => Regex.Split(Plain(text), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0 && !Stop.Contains(w));

    private static string Plain(string text)
    {
        var folded = new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(folded.ToLowerInvariant().Replace("'", "").Replace("’", ""), @"[^\p{L}\p{N}]+", " ").Trim();
    }

    private static string Unbracketed(string title) => Regex.Replace(title, @"\s*\([^)]*\)\s*$", "");

    private static string Text(JsonNode? node, string field) => node?[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}
