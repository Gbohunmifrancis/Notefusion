using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Queries;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Tuning;

/// <summary>A setting the engine reads per job (<c>app/pipeline/tuning.py</c> has the same names and limits).</summary>
public sealed record EngineSetting(string Name, string Label, double Default, double Min, double Max, double Step);

public static class EngineSettings
{
    /// <summary>Below this doh confidence the clients ask "which doh is it?" (transcriber.KEY_ALTERNATIVES_BELOW).</summary>
    public static readonly EngineSetting KeyAskBelow = new("key_ask_below", "Ask \"which doh?\" below this confidence", 0.5, 0.35, 0.75, 0.05);

    /// <summary>How much more a 3/4 bar must carry on its downbeats than 4/4 (transcriber.TRIPLE_LIFT).</summary>
    public static readonly EngineSetting TripleLift = new("triple_lift", "3/4 needs this much more downbeat weight than 4/4", 1.05, 1.05, 1.4, 0.03);

    public static readonly IReadOnlyList<EngineSetting> All = [KeyAskBelow, TripleLift];

    /// <summary>Fewer results than this and a setting holds where it is.</summary>
    public const int MinSamples = 30;

    /// <summary>How far back the tuner reads.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    /// <summary>The most results read in one tuning (newest first).</summary>
    public const int MaxRows = 1500;
}

/// <summary>
/// One finished transcription as its owner left it: what the engine heard (from the job's own result) against what was kept
/// on the sheet they looked at, and their verdict on it. Only results a person looked at count: a sheet filed for them and
/// never opened says nothing about the engine.
/// </summary>
public sealed record EngineFeedbackRow(
    string Kind,
    string Mode,
    double KeyConfidence,
    bool Asked,
    bool KeyRequested,
    bool? DohChanged,
    bool DohChangedToOffered,
    string HeardMeter,
    string? KeptMeter,
    bool MeterRequested,
    bool? NotesEdited,
    bool? TempoChanged,
    bool HymnTaken,
    int? Verdict,
    string? Issue,
    bool BarLineMoved = false)
{
    /// <summary>The doh was wrong, in the owner's own words or by their hand.</summary>
    public bool DohWrong => DohChanged == true || (Verdict is <= 3 && Issue == "key");
}

/// <summary>Where a setting goes next and why.</summary>
public sealed record TuneStep(double Value, int Samples, string Reason);

/// <summary>
/// The tuner's rules, pure. Each setting moves at most one <see cref="EngineSetting.Step"/> a day toward where the last
/// <see cref="EngineSettings.Window"/> of results says it belongs, never past its limits, and holds with fewer than
/// <see cref="EngineSettings.MinSamples"/> results.
/// </summary>
public static class EngineTuner
{
    /// <summary>
    /// The doh question: every threshold on a grid is scored on the results, a wrong doh the engine did not ask about
    /// costing three (the owner had to find and fix it) and a right doh it would have asked about costing one (a tap);
    /// the setting moves a step toward the cheapest. Typed keys and pages read off a photo are left out.
    /// </summary>
    public static TuneStep KeyAskBelow(IReadOnlyList<EngineFeedbackRow> rows, double current)
    {
        var s = EngineSettings.KeyAskBelow;
        // What is known of the doh: a sheet's kept doh, a "spot on" (right), or "off/close: wrong doh" (wrong).
        var r = rows.Where(x => x.Kind != "score" && !x.KeyRequested
                                && (x.DohChanged is not null || x.Verdict == 5 || x.DohWrong)).ToList();
        if (r.Count < EngineSettings.MinSamples)
            return new TuneStep(current, r.Count, $"Holding: {r.Count} results read, {EngineSettings.MinSamples} needed.");
        double Cost(double t) => 3 * r.Count(x => x.DohWrong && x.KeyConfidence >= t) + r.Count(x => !x.DohWrong && x.KeyConfidence < t);
        var grid = Enumerable.Range(0, (int)Math.Round((s.Max - s.Min) / 0.05) + 1).Select(i => Math.Round(s.Min + i * 0.05, 2)).ToList();
        var best = grid.OrderBy(Cost).ThenBy(t => Math.Abs(t - current)).First();
        var next = Math.Round(Math.Clamp(current + Math.Clamp(best - current, -s.Step, s.Step), s.Min, s.Max), 3);
        var wrongUnasked = r.Count(x => x.DohWrong && x.KeyConfidence >= current);
        var askedRight = r.Count(x => !x.DohWrong && x.KeyConfidence < current);
        var verb = next > current ? "Asking more" : next < current ? "Asking less" : "Holding";
        return new TuneStep(next, r.Count,
            $"{verb}: of {r.Count} results, {wrongUnasked} had a wrong doh the engine was sure of and {askedRight} would be asked though right; the cheapest threshold is {best:0.00}.");
    }

    /// <summary>
    /// The meter: of plain hummed or sung uploads with no meter asked for, how many owners turned 4/4 into 3/4 and how many
    /// the other way. More of one than the other, by three and 2% of the results, moves the lift a step toward it.
    /// </summary>
    public static TuneStep TripleLift(IReadOnlyList<EngineFeedbackRow> rows, double current)
    {
        var s = EngineSettings.TripleLift;
        var r = rows.Where(x => x.Kind == "upload" && x.Mode == "melody" && !x.MeterRequested && x.KeptMeter is not null
                                && x.HeardMeter is "3/4" or "4/4").ToList();
        if (r.Count < EngineSettings.MinSamples)
            return new TuneStep(current, r.Count, $"Holding: {r.Count} results read, {EngineSettings.MinSamples} needed.");
        var toThree = r.Count(x => x.HeardMeter == "4/4" && x.KeptMeter == "3/4");
        var toFour = r.Count(x => x.HeardMeter == "3/4" && x.KeptMeter == "4/4");
        var margin = Math.Max(3, (int)Math.Ceiling(0.02 * r.Count));
        var next = current;
        if (toThree - toFour >= margin)
            next = current - s.Step; // 3/4 was missed: make it easier
        else if (toFour - toThree >= margin)
            next = current + s.Step; // 3/4 was written for 4/4 tunes: make it harder
        next = Math.Round(Math.Clamp(next, s.Min, s.Max), 3);
        var verb = next < current ? "Writing 3/4 more readily" : next > current ? "Writing 3/4 less readily" : "Holding";
        return new TuneStep(next, r.Count, $"{verb}: of {r.Count} sung uploads, {toThree} were changed to 3/4 and {toFour} to 4/4.");
    }
}

/// <summary>The rows the tuner and the console read: looked-at sheets against their jobs, then verdicts on jobs with no such sheet.</summary>
public static class EngineFeedbackRows
{
    public static async Task<IReadOnlyList<EngineFeedbackRow>> ReadAsync(IApplicationDbContext db, DateTime since, CancellationToken ct)
    {
        var sheets = await (
                from t in db.Transcriptions.AsNoTracking()
                join j in db.TranscriptionJobs.AsNoTracking() on t.SourceJobId equals j.JobId
                where t.CreatedAtUtc >= since && j.UserId == t.UserId && j.ResultJson != null
                      && (!t.SavedAutomatically || t.OpenedAtUtc != null)
                orderby t.CreatedAtUtc descending
                select new { t.Id, t.Key, t.TimeSignature, t.TempoBpm, t.HymnSlug, j.JobId, j.ResultJson })
            .Take(EngineSettings.MaxRows)
            .ToListAsync(ct);
        // The notes in a query of their own (SheetNotes): with the sheets, every note row repeated the job's whole result.
        var keptNotes = await Library.SheetNotes.ReadAsync(db, sheets.Select(s => s.Id).ToList(), ct);
        var verdicts = await db.UserFeedback.AsNoTracking()
            .Where(f => f.Kind == UserFeedback.TranscriptionKind && f.CreatedAtUtc >= since && f.JobId != null)
            .OrderByDescending(f => f.CreatedAtUtc)
            .Select(f => new { JobId = f.JobId!, f.Rating, f.Category })
            .Take(EngineSettings.MaxRows)
            .ToListAsync(ct);
        var verdictByJob = verdicts.GroupBy(v => v.JobId).ToDictionary(g => g.Key, g => g.First());

        var sheetJobs = sheets.Select(s => s.JobId).ToHashSet();
        var verdictOnly = verdictByJob.Keys.Where(id => !sheetJobs.Contains(id)).ToList();
        var verdictJobs = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => verdictOnly.Contains(j.JobId) && j.ResultJson != null)
            .Select(j => new { j.JobId, j.ResultJson })
            .ToListAsync(ct);

        var jobIds = sheetJobs.Concat(verdictJobs.Select(j => j.JobId)).ToList();
        var logs = (await db.TranscriptionLogs.AsNoTracking()
                .Where(l => l.JobId != null && jobIds.Contains(l.JobId))
                .Select(l => new { l.JobId, l.Kind, l.Mode, l.KeyRequested, l.TimeSignatureRequested })
                .ToListAsync(ct))
            .GroupBy(l => l.JobId!).ToDictionary(g => g.Key, g => g.First());

        var rows = new List<EngineFeedbackRow>();
        foreach (var s in sheets)
        {
            var heard = TranscriptionResultCache.Deserialize(s.ResultJson!);
            if (heard is null)
                continue;
            logs.TryGetValue(s.JobId, out var log);
            verdictByJob.TryGetValue(s.JobId, out var verdict);
            var heardPitches = heard.Notes.Select(n => n.PitchMidi).ToList();
            var keptPitches = keptNotes.TryGetValue(s.Id, out var kept) ? kept.Select(n => n.PitchMidi).ToList() : [];
            var shift = GetKeyCorrectionsQueryHandler.Transposition(heardPitches, keptPitches);
            bool? dohChanged = null;
            var toOffered = false;
            if (KeyParser.Parse(heard.Key) is { IsSuccess: true } detected)
            {
                var keptDoh = Mod12(s.Key.DohPitchClass - shift);
                dohChanged = keptDoh != detected.Value.DohPitchClass;
                toOffered = dohChanged == true && (heard.KeyAlternatives ?? [])
                    .Select(a => KeyParser.Parse(a.Key)).Any(k => k.IsSuccess && k.Value.DohPitchClass == keptDoh);
            }
            var notesEdited = heardPitches.Count != keptPitches.Count
                              || heardPitches.Zip(keptPitches).Any(p => p.Second - p.First != shift);
            // Move the bar line: the same notes, all of them starting elsewhere (counted, nothing tuned from it yet).
            var barLineMoved = !notesEdited && kept is { Count: > 0 } && heard.Notes.Count > 0
                               && Math.Abs(kept.Min(n => n.StartBeat) - heard.Notes.Min(n => n.StartBeat)) > 1e-3;
            rows.Add(new EngineFeedbackRow(
                log?.Kind ?? "upload", log?.Mode ?? "melody", heard.KeyConfidence, heard.KeyAlternatives is { Count: > 0 },
                Requested(log?.KeyRequested), dohChanged, toOffered, heard.TimeSignature, s.TimeSignature,
                Requested(log?.TimeSignatureRequested), notesEdited, s.TempoBpm != heard.Tempo, s.HymnSlug is not null,
                verdict?.Rating, verdict?.Category, barLineMoved));
        }
        foreach (var j in verdictJobs)
        {
            var heard = TranscriptionResultCache.Deserialize(j.ResultJson!);
            if (heard is null)
                continue;
            logs.TryGetValue(j.JobId, out var log);
            var verdict = verdictByJob[j.JobId];
            rows.Add(new EngineFeedbackRow(
                log?.Kind ?? "upload", log?.Mode ?? "melody", heard.KeyConfidence, heard.KeyAlternatives is { Count: > 0 },
                Requested(log?.KeyRequested), null, false, heard.TimeSignature, null, Requested(log?.TimeSignatureRequested),
                null, null, false, verdict.Rating, verdict.Category));
        }
        return rows;
    }

    private static bool Requested(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Equals("Auto", StringComparison.OrdinalIgnoreCase);

    private static int Mod12(int value) => ((value % 12) + 12) % 12;
}

/// <summary>
/// The tuned values as the submits send them (kept in memory, loaded at start and after every tuning), so a submit never
/// reads the database for them. Empty until the first load: the worker then uses its own constants.
/// </summary>
public sealed class EngineTuningState
{
    private volatile IReadOnlyDictionary<string, double> _values = new Dictionary<string, double>();

    public IReadOnlyDictionary<string, double> Current => _values;

    public void Set(IEnumerable<EngineTuning> rows)
        => _values = rows.Where(r => EngineSettings.All.Any(s => s.Name == r.Name)).ToDictionary(r => r.Name, r => r.Value);

    public void Clear() => _values = new Dictionary<string, double>();
}

/// <summary>
/// The day's tuning (the <c>EngineTuningWorker</c>): reads the last 30 days of what owners corrected and said, moves each
/// setting by the tuner's rules, saves it and hands the new values to the submits. Returns the settings as they stand.
/// </summary>
public sealed record TuneEngineCommand : IRequest<IReadOnlyList<EngineTuning>>;

public sealed class TuneEngineCommandHandler : IRequestHandler<TuneEngineCommand, IReadOnlyList<EngineTuning>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly EngineTuningState _state;
    private readonly ILogger<TuneEngineCommandHandler> _logger;

    public TuneEngineCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, EngineTuningState state, ILogger<TuneEngineCommandHandler> logger)
    {
        _db = db;
        _clock = clock;
        _state = state;
        _logger = logger;
    }

    public async Task<IReadOnlyList<EngineTuning>> Handle(TuneEngineCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var rows = await EngineFeedbackRows.ReadAsync(_db, now - EngineSettings.Window, ct);
        var saved = await _db.EngineTunings.ToDictionaryAsync(t => t.Name, ct);
        foreach (var setting in EngineSettings.All)
        {
            if (!saved.TryGetValue(setting.Name, out var row))
            {
                row = EngineTuning.Start(setting.Name, setting.Default, now);
                _db.EngineTunings.Add(row);
                saved[setting.Name] = row;
            }
            var current = Math.Clamp(row.Value, setting.Min, setting.Max);
            var step = setting.Name == EngineSettings.KeyAskBelow.Name
                ? EngineTuner.KeyAskBelow(rows, current)
                : EngineTuner.TripleLift(rows, current);
            row.Record(step.Value, step.Samples, step.Reason, now);
            if (Math.Abs(step.Value - current) > 1e-9)
                _logger.LogInformation("Engine tuning: {Setting} {From} -> {To}. {Reason}", setting.Name, current, step.Value, step.Reason);
        }
        await _db.SaveChangesAsync(ct);
        var all = saved.Values.ToList();
        _state.Set(all);
        return all;
    }
}

/// <summary>Loads the saved values into <see cref="EngineTuningState"/> (at start).</summary>
public sealed record LoadEngineTuningCommand : IRequest<DateTime?>;

public sealed class LoadEngineTuningCommandHandler : IRequestHandler<LoadEngineTuningCommand, DateTime?>
{
    private readonly IApplicationDbContext _db;
    private readonly EngineTuningState _state;

    public LoadEngineTuningCommandHandler(IApplicationDbContext db, EngineTuningState state)
    {
        _db = db;
        _state = state;
    }

    /// <summary>When the values were last tuned (null: never).</summary>
    public async Task<DateTime?> Handle(LoadEngineTuningCommand request, CancellationToken ct)
    {
        var rows = await _db.EngineTunings.AsNoTracking().ToListAsync(ct);
        _state.Set(rows);
        return rows.Count == 0 ? null : rows.Min(r => r.UpdatedAtUtc);
    }
}

public sealed record EngineSettingDto(string Name, string Label, double Value, double Previous, double Default, double Min, double Max,
    int Samples, string? Reason, DateTime? UpdatedAtUtc);

public sealed record EngineVerdictsDto(int Total, int SpotOn, int Close, int Off, IReadOnlyDictionary<string, int> Issues);

public sealed record EngineCorrectionsDto(int Looked, int DohChanged, int DohChangedToOffered, int DohAsked, int MeterChanged,
    int TempoChanged, int NotesEdited, int HymnTaken, int BarLineMoved = 0);

public sealed record EngineFeedbackDto(int Days, EngineVerdictsDto Verdicts, EngineCorrectionsDto Corrections, IReadOnlyList<EngineSettingDto> Settings);

/// <summary>
/// <c>GET /api/admin/engine/feedback</c>: what owners said of their results and what they corrected over the last
/// <paramref name="Days"/> days, and where the tuned settings stand and why.
/// </summary>
public sealed record GetEngineFeedbackQuery(int Days = 30) : IRequest<Result<EngineFeedbackDto>>;

public sealed class GetEngineFeedbackQueryHandler : IRequestHandler<GetEngineFeedbackQuery, Result<EngineFeedbackDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;

    public GetEngineFeedbackQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<EngineFeedbackDto>> Handle(GetEngineFeedbackQuery request, CancellationToken ct)
    {
        var days = Math.Clamp(request.Days, 1, 90);
        var rows = await EngineFeedbackRows.ReadAsync(_db, _clock.UtcNow.AddDays(-days), ct);
        var judged = rows.Where(r => r.Verdict is not null).ToList();
        var verdicts = new EngineVerdictsDto(judged.Count, judged.Count(r => r.Verdict == 5), judged.Count(r => r.Verdict == 3),
            judged.Count(r => r.Verdict == 1),
            judged.Where(r => r.Verdict <= 3 && r.Issue is not null).GroupBy(r => r.Issue!).ToDictionary(g => g.Key, g => g.Count()));
        var looked = rows.Where(r => r.DohChanged is not null || r.NotesEdited is not null).ToList();
        var corrections = new EngineCorrectionsDto(looked.Count, looked.Count(r => r.DohChanged == true),
            looked.Count(r => r.DohChangedToOffered), looked.Count(r => r.Asked),
            looked.Count(r => r.KeptMeter is not null && r.KeptMeter != r.HeardMeter), looked.Count(r => r.TempoChanged == true),
            looked.Count(r => r.NotesEdited == true), looked.Count(r => r.HymnTaken), looked.Count(r => r.BarLineMoved));

        var saved = await _db.EngineTunings.AsNoTracking().ToDictionaryAsync(t => t.Name, ct);
        var settings = EngineSettings.All.Select(s => saved.TryGetValue(s.Name, out var t)
                ? new EngineSettingDto(s.Name, s.Label, t.Value, t.Previous, s.Default, s.Min, s.Max, t.Samples, t.Reason, t.UpdatedAtUtc)
                : new EngineSettingDto(s.Name, s.Label, s.Default, s.Default, s.Default, s.Min, s.Max, 0, null, null))
            .ToList();
        return new EngineFeedbackDto(days, verdicts, corrections, settings);
    }
}
