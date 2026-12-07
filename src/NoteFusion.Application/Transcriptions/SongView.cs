using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Transcriptions;

/// <summary>
/// What of a song its owner may see now (pay per song). <c>State</c>: "whole" (paid for, made while Pro, or read by Pro
/// now), "freePart" (the month's take: its first <see cref="FreeSeconds"/> of the recording), "locked" (nothing past the
/// solfa header until unlocked), "rough" (read too unsure to charge: every note, no playback, parts or backing) or
/// "legacy" (made before pay per song, read by the old rules). <see cref="HiddenSeconds"/> is how much of the recording
/// the cut leaves out; <see cref="PlaybackOpen"/> is what the clients read as <c>proFeatures</c>.
/// </summary>
public sealed record SongAccessDto(string State, double FreeSeconds, double HiddenSeconds, bool PlaybackOpen);

/// <summary>
/// Who reads a saved sheet, as far as its cut goes: its owner Pro now, its job rough, its job's playback open (an ad
/// watched for its free part). <see cref="None"/> is a stranger, or a reader nothing is known of: it sees the cut.
/// </summary>
public sealed record SheetViewer(bool IsPro, bool Rough, bool PlaybackOpen)
{
    public static readonly SheetViewer None = new(false, false, false);
}

/// <summary>
/// The one gate for what an owner may see of a song (pay per song): a job's answer and a saved sheet alike are cut here
/// and nowhere else, and every route that hands out notes reads through it (the job's GET and its push, the library,
/// share links, the choir, Notes' tools, WhatsApp, the backing). A free part is the worker's own cut
/// (<see cref="TranscriptionJob.FreePartJson"/>, <c>server/app/pipeline/free_part.py</c>), never made here, and a
/// FreePart or Locked song with none shows none: what is not paid for never leaves the server. A job made before pay
/// per song (<see cref="SongAccess.Legacy"/>) reads as it always did (<see cref="ProGate"/>).
/// </summary>
public static class SongView
{
    public const string Whole = "whole";
    public const string FreePart = "freePart";
    public const string Locked = "locked";
    public const string Rough = "rough";
    public const string Legacy = "legacy";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>A job's state for its owner: Pro now (a choir seat or a gift too) reads every job whole while it runs.</summary>
    public static string StateOf(TranscriptionJob job, bool isPro) => job.Access switch
    {
        SongAccess.Legacy => Legacy,
        _ when isPro || job.Unlocked => Whole,
        _ when job.Rough => Rough,
        SongAccess.FreePart => FreePart,
        _ => Locked,
    };

    /// <summary>
    /// What of <paramref name="job"/> its owner may see now. <paramref name="whole"/> (the job's whole result, when in
    /// hand) is read only for how long a locked take is; without it the banked copy is.
    /// </summary>
    public static SongAccessDto Of(TranscriptionJob job, bool isPro, TranscriptionResultDto? whole = null)
    {
        var state = StateOf(job, isPro);
        switch (state)
        {
            case Legacy:
                return new(Legacy, 0, 0, ProGate.Full(job, isPro));
            case Whole:
                return new(Whole, 0, 0, true);
            case Rough:
                return new(Rough, 0, 0, job.PlaybackOpen);
        }

        whole ??= job.ResultJson is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson);
        var length = whole is null ? 0 : Length(whole);
        if (state == FreePart)
        {
            var part = whole is null ? null : Trusted(PartOf(job.FreePartJson), beat => TimeOfBeat(whole, beat));
            return new(FreePart, part?.Seconds ?? PayPerSong.FreeSeconds,
                part?.HiddenSeconds ?? Math.Max(0, length - PayPerSong.FreeSeconds), job.PlaybackOpen);
        }
        return new(Locked, 0, length, job.PlaybackOpen);
    }

    /// <summary>The job's whole result as its owner may see it now (see <see cref="Of"/>); never carries the free part.</summary>
    public static TranscriptionResultDto Result(TranscriptionResultDto whole, TranscriptionJob job, bool isPro)
    {
        var shown = StateOf(job, isPro) switch
        {
            Legacy => ProGate.Full(job, isPro) ? whole : ProGate.ForFree(whole),
            Whole => whole,
            Rough => ForRough(whole),
            FreePart => Cut(whole, Trusted(PartOf(job.FreePartJson), beat => TimeOfBeat(whole, beat)), locked: false),
            _ => Cut(whole, null, locked: true),
        };
        // A low-accuracy pass is said on the sheet itself (audit M36): "this one didn't count".
        if (job.LowAccuracyWaivedAtUtc is not null)
            shown = shown with { NotCounted = true };
        return shown with { FreePart = null };
    }

    /// <summary>The cut states: the free part, a locked take and a rough one show neither backing nor its bytes.</summary>
    public static bool IsCut(string state) => state is FreePart or Locked or Rough;

    // ---------------------------------------------------------------- sheets

    /// <summary>What of a saved sheet its owner may see now, given who reads it (<see cref="SheetViewer.None"/> by default).</summary>
    public static SongAccessDto OfSheet(Transcription sheet, SheetViewer? viewer = null)
    {
        var state = SheetStateOf(sheet, viewer);
        return state switch
        {
            Legacy => new(Legacy, 0, 0, sheet.Unlocked),
            Whole => new(Whole, 0, 0, true),
            Rough => new(Rough, 0, 0, (viewer ?? SheetViewer.None).PlaybackOpen),
            FreePart => SheetPart(sheet) is { } part
                ? new(FreePart, part.Seconds, part.HiddenSeconds, (viewer ?? SheetViewer.None).PlaybackOpen)
                : new(FreePart, PayPerSong.FreeSeconds, Math.Max(0, SheetLength(sheet) - PayPerSong.FreeSeconds), (viewer ?? SheetViewer.None).PlaybackOpen),
            _ => new(Locked, 0, SheetLength(sheet), (viewer ?? SheetViewer.None).PlaybackOpen),
        };
    }

    /// <summary>A sheet's state for <paramref name="viewer"/> (see <see cref="StateOf"/>).</summary>
    public static string SheetStateOf(Transcription sheet, SheetViewer? viewer = null)
    {
        var v = viewer ?? SheetViewer.None;
        return sheet.Access switch
        {
            SongAccess.Legacy => Legacy,
            SongAccess.Whole => Whole,
            _ when sheet.Unlocked || v.IsPro => Whole,
            _ when v.Rough => Rough,
            SongAccess.FreePart => FreePart,
            _ => Locked,
        };
    }

    /// <summary>A sheet that shows only part of itself, or is rough: its notes, key, tempo, meter, lyrics and parts stay put.</summary>
    public static bool SheetIsCut(Transcription sheet, SheetViewer? viewer = null) => IsCut(SheetStateOf(sheet, viewer));

    /// <summary>The sheet's free part as banked, its notes checked against the sheet's own clock; null when there is none.</summary>
    public static FreePartDto? SheetPart(Transcription sheet)
        => Trusted(PartOf(sheet.FreePartJson), beat => SheetTimeOfBeat(sheet, beat));

    /// <summary>
    /// Who reads <paramref name="sheet"/> when its owner does: Pro now, and its job rough or its playback open. Only a
    /// FreePart or Locked sheet asks anything; with no clock (a handler built without one) the owner is not Pro.
    /// </summary>
    public static async Task<SheetViewer> OwnerAsync(
        IApplicationDbContext db, IDateTimeProvider? clock, Transcription sheet, CancellationToken ct)
    {
        if (sheet.Access is not (SongAccess.FreePart or SongAccess.Locked) || sheet.Unlocked)
            return SheetViewer.None;
        var isPro = clock is not null && await ProStatus.IsProAsync(db, clock, sheet.UserId, ct);
        var job = sheet.SourceJobId is null ? null
            : await db.TranscriptionJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == sheet.SourceJobId && j.UserId == sheet.UserId, ct);
        return new SheetViewer(isPro, job?.Rough == true, job?.PlaybackOpen == true);
    }

    /// <summary><see cref="OwnerAsync"/> for many of one owner's sheets at once (the library list): one Pro read, one job read.</summary>
    public static async Task<IReadOnlyDictionary<Guid, SheetViewer>> OwnerAsync(
        IApplicationDbContext db, IDateTimeProvider? clock, Guid ownerId,
        IReadOnlyCollection<(Guid Id, SongAccess Access, bool Unlocked, string? SourceJobId)> sheets, CancellationToken ct)
    {
        var cut = sheets.Where(s => s.Access is SongAccess.FreePart or SongAccess.Locked && !s.Unlocked).ToList();
        if (cut.Count == 0)
            return new Dictionary<Guid, SheetViewer>();
        var isPro = clock is not null && await ProStatus.IsProAsync(db, clock, ownerId, ct);
        var jobIds = cut.Where(s => s.SourceJobId is not null).Select(s => s.SourceJobId!).ToList();
        var jobs = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.UserId == ownerId && jobIds.Contains(j.JobId))
            .ToDictionaryAsync(j => j.JobId, ct);
        return cut.ToDictionary(s => s.Id, s =>
        {
            var job = s.SourceJobId is not null && jobs.TryGetValue(s.SourceJobId, out var j) ? j : null;
            return new SheetViewer(isPro, job?.Rough == true, job?.PlaybackOpen == true);
        });
    }

    // ---------------------------------------------------------------- the cut

    /// <summary>A rough take: every note, without MIDI, parts, playback's preview or the backing.</summary>
    private static TranscriptionResultDto ForRough(TranscriptionResultDto whole)
        => ProGate.ForFree(whole) with
        {
            PartsSource = null,
            AudioPreviewBase64 = "",
            BackingAudioBase64 = "",
            HasBacking = false,
        };

    /// <summary>
    /// The whole result cut to <paramref name="part"/> (an empty part when null), or to nothing past the solfa header for a
    /// locked take: no MIDI, parts, staff of the whole, key alternatives, hymn match, preview or backing.
    /// </summary>
    private static TranscriptionResultDto Cut(TranscriptionResultDto whole, FreePartDto? part, bool locked)
    {
        var header = whole.SolfaLines.Count > 0 ? whole.SolfaLines[0] : "";
        var seconds = locked ? 0 : part?.Seconds ?? PayPerSong.FreeSeconds;
        return whole with
        {
            MusicXml = locked ? "" : part?.MusicXml ?? "",
            MidiBase64 = "",
            Notes = locked ? [] : part?.Notes ?? [],
            SolfaLines = locked || part is null || part.SolfaLines.Count == 0 ? [header] : part.SolfaLines,
            AudioPreviewBase64 = "",
            Parts = null,
            PartsMusicXml = "",
            PartsSource = null,
            BackingAudioBase64 = "",
            HasBacking = false,
            Chords = locked ? null : part?.Chords,
            ChordsSource = locked || part?.Chords is null ? null : whole.ChordsSource,
            KeyAlternatives = null,
            HymnMatch = null,
            BeatTimesSec = locked || whole.BeatTimesSec is null ? null : [.. whole.BeatTimesSec.Where(t => t < seconds)],
            Words = locked ? null : part?.Words,
        };
    }

    /// <summary>The banked free part, or null when there is none or it cannot be read (an empty part, never the whole).</summary>
    public static FreePartDto? PartOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<FreePartDto>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The part, only when every note in it starts inside <see cref="PayPerSong.FreeSeconds"/> by the song's own clock: a
    /// part that says otherwise is read as none, so a mistake in it can only show less.
    /// </summary>
    private static FreePartDto? Trusted(FreePartDto? part, Func<double, double> timeOfBeat)
    {
        if (part is null)
            return null;
        var limit = Math.Min(part.Seconds, PayPerSong.FreeSeconds) + 1e-6;
        return part.Notes.All(n => timeOfBeat(n.StartBeat) < limit) ? part : null;
    }

    /// <summary>How long the whole take is, in seconds: the song's length, or its last note's end (the worker's <c>cut</c>).</summary>
    private static double Length(TranscriptionResultDto whole)
        => Math.Max(whole.SongDurationSec,
            whole.Notes.Count == 0 ? 0 : whole.Notes.Max(n => TimeOfBeat(whole, n.StartBeat + n.DurBeats)));

    private static double SheetLength(Transcription sheet)
        => sheet.Notes.Count == 0 ? 0 : sheet.Notes.Max(n => SheetTimeOfBeat(sheet, n.StartBeat + n.DurationBeats));

    /// <summary>Where notation beat <paramref name="beat"/> falls in the recording (the worker's <c>time_of_beat</c>).</summary>
    public static double TimeOfBeat(TranscriptionResultDto result, double beat)
        => TimeOfBeat(result.BeatTimesSec, result.BeatOriginSec, result.Tempo, beat);

    private static double SheetTimeOfBeat(Transcription sheet, double beat)
        => TimeOfBeat(sheet.BeatTimesSec, sheet.BeatOriginSec ?? 0, sheet.TempoBpm, beat);

    private static double TimeOfBeat(IReadOnlyList<double>? times, double origin, double tempo, double beat)
    {
        var spb = 60.0 / (double.IsFinite(tempo) && tempo > 0 ? tempo : 120.0);
        var t = Usable(times);
        if (t is null)
            return origin + beat * spb;
        if (t.Count == 1)
            return t[0] + beat * spb;
        var last = t.Count - 1;
        if (beat <= 0)
            return t[0] + beat * (t[1] - t[0]);
        if (beat >= last)
            return t[last] + (beat - last) * (t[last] - t[last - 1]);
        var i = (int)Math.Floor(beat);
        return t[i] + (beat - i) * (t[i + 1] - t[i]);
    }

    /// <summary>A beat map the clients would use: finite and increasing.</summary>
    private static IReadOnlyList<double>? Usable(IReadOnlyList<double>? times)
    {
        if (times is null || times.Count == 0 || times.Any(t => !double.IsFinite(t)))
            return null;
        for (var i = 1; i < times.Count; i++)
            if (times[i] <= times[i - 1])
                return null;
        return times;
    }
}
