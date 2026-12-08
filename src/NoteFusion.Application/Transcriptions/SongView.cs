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
/// the cut leaves out. <see cref="PlaybackOpen"/>: the owner may hear what is shown of it (an ad opens a free part's, and
/// a rough song's first <see cref="FreeSeconds"/> only: a rough song shows every note, and playback stops at
/// <see cref="FreeSeconds"/>). The old <c>proFeatures</c> is <see cref="SongView.OldClientsPlay"/>.
/// Owner reads only (a job's answer and its push, the owner's own sheet; false everywhere else):
/// <see cref="ExtrasOpen"/>, a free account's song unlocked with a credit, or the sheet its one Trim made, opens the four
/// parts, the rehearsal kit, the backing, MIDI and MusicXML (<see cref="SongView.ExtrasOpenOf"/>); a sheet whole for any
/// other reason (made while Pro, a trial, a bought take) keeps today's rules. <see cref="TrimAvailable"/>: that song's one
/// Trim is still to be had (<see cref="SongView.TrimAvailableOf"/>).
/// </summary>
public sealed record SongAccessDto(
    string State, double FreeSeconds, double HiddenSeconds, bool PlaybackOpen, bool ExtrasOpen = false, bool TrimAvailable = false);

/// <summary>
/// What a saved sheet's cut reads, without its notes or scores (the library list projects these): its access, unlock,
/// banked free part and clock, and where its last note ends in beats (null with none).
/// </summary>
public sealed record SheetFacts(
    SongAccess Access, bool Unlocked, string? FreePartJson, IReadOnlyList<double>? BeatTimesSec, double? BeatOriginSec,
    double TempoBpm, double? LastBeat)
{
    public static SheetFacts Of(Transcription sheet) => new(
        sheet.Access, sheet.Unlocked, sheet.FreePartJson, sheet.BeatTimesSec, sheet.BeatOriginSec, sheet.TempoBpm,
        sheet.Notes.Count == 0 ? null : sheet.Notes.Max(n => n.StartBeat + n.DurationBeats));
}

/// <summary>
/// Who reads a saved sheet, as far as its cut goes: its owner Pro now, its job rough, its job's playback open (an ad
/// watched for its free part), its job opened (a song credit, though the filed row missed it: a payment and the filing
/// crossing, <see cref="SongUnlock"/>). <see cref="None"/> is a stranger, or a reader nothing is known of: it sees the cut.
/// </summary>
public sealed record SheetViewer(
    bool IsPro, bool Rough, bool PlaybackOpen, bool TakeOpened = false, bool ExtrasOpen = false, bool TrimAvailable = false)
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
        }

        whole ??= job.ResultJson is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson);
        var length = whole is null ? 0 : Length(whole);
        // Every note is shown, but an ad plays only the free seconds of them.
        if (state == Rough)
            return new(Rough, PayPerSong.FreeSeconds, Math.Max(0, length - PayPerSong.FreeSeconds), job.PlaybackOpen);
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

    /// <summary>
    /// A song whose extras a free account has (<see cref="SongAccessDto.ExtrasOpen"/>): opened with a song credit, or the
    /// one Trim of such a song. <see cref="TranscriptionJob.TrimOf"/> sets <c>TrimOfJobId</c> only from a credit-unlocked
    /// job of the same owner (the submit reads it owner-scoped), and a credit unlock is never taken back, so the trimmed
    /// job's own column follows it to its source.
    /// </summary>
    public static bool ExtrasOpenOf(DateTime? creditUnlockedAtUtc, string? trimOfJobId)
        => creditUnlockedAtUtc is not null || trimOfJobId is not null;

    /// <summary>The song's one Trim is still to be had: opened with a credit, its Trim unsent (as the submit checks it).</summary>
    public static bool TrimAvailableOf(DateTime? creditUnlockedAtUtc, DateTime? trimUsedAtUtc)
        => creditUnlockedAtUtc is not null && trimUsedAtUtc is null;

    /// <summary><paramref name="access"/> with the owner's two flags read off <paramref name="job"/>.</summary>
    public static SongAccessDto ForOwner(SongAccessDto access, TranscriptionJob job) => access with
    {
        ExtrasOpen = ExtrasOpenOf(job.CreditUnlockedAtUtc, job.TrimOfJobId),
        TrimAvailable = TrimAvailableOf(job.CreditUnlockedAtUtc, job.TrimUsedAtUtc),
    };

    /// <summary>The cut states: the free part, a locked take and a rough one show neither backing nor its bytes.</summary>
    public static bool IsCut(string state) => state is FreePart or Locked or Rough;

    /// <summary>
    /// The old <c>proFeatures</c>: a phone from before pay per song plays every note it was sent when it is true. A rough
    /// song is sent every note, so it is never true for one, an ad watched or not (the ad plays its free seconds only,
    /// which only a client that reads <see cref="SongAccessDto"/> can keep to).
    /// </summary>
    public static bool OldClientsPlay(SongAccessDto access) => access.PlaybackOpen && access.State != Rough;

    /// <summary>
    /// What playback may play of <paramref name="shown"/> (the cut result) for <paramref name="access"/>: a rough song's
    /// notes and chords that start inside its <see cref="SongAccessDto.FreeSeconds"/>, otherwise what is shown.
    /// </summary>
    public static TranscriptionResultDto Playable(TranscriptionResultDto shown, SongAccessDto access)
        => access.State != Rough ? shown : shown with
        {
            Notes = [.. shown.Notes.Where(n => TimeOfBeat(shown, n.StartBeat) < access.FreeSeconds)],
            Chords = shown.Chords is null ? null : [.. shown.Chords.Where(c => TimeOfBeat(shown, c.StartBeat) < access.FreeSeconds)],
            Parts = null,
        };

    // ---------------------------------------------------------------- sheets

    /// <summary>What of a saved sheet its owner may see now, given who reads it (<see cref="SheetViewer.None"/> by default).</summary>
    public static SongAccessDto OfSheet(Transcription sheet, SheetViewer? viewer = null) => OfSheet(SheetFacts.Of(sheet), viewer);

    /// <summary><see cref="OfSheet(Transcription, SheetViewer?)"/> from the sheet's facts alone (the library list's rows).</summary>
    public static SongAccessDto OfSheet(SheetFacts sheet, SheetViewer? viewer = null)
    {
        var v = viewer ?? SheetViewer.None;
        var length = SheetLength(sheet);
        SongAccessDto access = SheetStateOf(sheet.Access, sheet.Unlocked, v) switch
        {
            Legacy => new(Legacy, 0, 0, sheet.Unlocked),
            Whole => new(Whole, 0, 0, true),
            Rough => new(Rough, PayPerSong.FreeSeconds, Math.Max(0, length - PayPerSong.FreeSeconds), v.PlaybackOpen),
            FreePart => SheetPart(sheet) is { } part
                ? new(FreePart, part.Seconds, part.HiddenSeconds, v.PlaybackOpen)
                : new(FreePart, PayPerSong.FreeSeconds, Math.Max(0, length - PayPerSong.FreeSeconds), v.PlaybackOpen),
            _ => new(Locked, 0, length, v.PlaybackOpen),
        };
        return access with { ExtrasOpen = v.ExtrasOpen, TrimAvailable = v.TrimAvailable };
    }

    /// <summary>A sheet's state for <paramref name="viewer"/> (see <see cref="StateOf"/>).</summary>
    public static string SheetStateOf(Transcription sheet, SheetViewer? viewer = null)
        => SheetStateOf(sheet.Access, sheet.Unlocked, viewer ?? SheetViewer.None);

    private static string SheetStateOf(SongAccess access, bool unlocked, SheetViewer v) => access switch
    {
        SongAccess.Legacy => Legacy,
        SongAccess.Whole => Whole,
        _ when unlocked || v.IsPro || v.TakeOpened => Whole,
        _ when v.Rough => Rough,
        SongAccess.FreePart => FreePart,
        _ => Locked,
    };

    /// <summary>A sheet that shows only part of itself, or is rough: its notes, key, tempo, meter, lyrics and parts stay put.</summary>
    public static bool SheetIsCut(Transcription sheet, SheetViewer? viewer = null) => IsCut(SheetStateOf(sheet, viewer));

    /// <summary>A sheet whose reader needs <see cref="OwnerAsync(IApplicationDbContext, IDateTimeProvider?, Transcription, CancellationToken)"/>: FreePart or Locked and not unlocked.</summary>
    public static bool MayBeCut(SongAccess access, bool unlocked) => access is SongAccess.FreePart or SongAccess.Locked && !unlocked;

    /// <summary>The sheet's free part as banked, its notes checked against the sheet's own clock; null when there is none.</summary>
    public static FreePartDto? SheetPart(Transcription sheet) => SheetPart(SheetFacts.Of(sheet));

    /// <inheritdoc cref="SheetPart(Transcription)"/>
    public static FreePartDto? SheetPart(SheetFacts sheet)
        => Trusted(PartOf(sheet.FreePartJson), beat => SheetTimeOfBeat(sheet, beat));

    /// <summary>
    /// Who reads <paramref name="sheet"/> when its owner does: Pro now, and its job rough or its playback open. Only a
    /// FreePart or Locked sheet asks anything, and of its job only the columns those read; with no clock (a handler built
    /// without one) the owner is not Pro. The one sheet also carries its song's extras and Trim
    /// (<see cref="SongAccessDto.ExtrasOpen"/>), read off its job; the library list does not (a sheet is opened before
    /// either is used).
    /// </summary>
    public static async Task<SheetViewer> OwnerAsync(
        IApplicationDbContext db, IDateTimeProvider? clock, Transcription sheet, CancellationToken ct)
    {
        var viewer = (await OwnerAsync(db, clock, sheet.UserId, [(sheet.Id, sheet.Access, sheet.Unlocked, sheet.SourceJobId)], ct))
            .GetValueOrDefault(sheet.Id) ?? SheetViewer.None;
        if (sheet.Access == SongAccess.Legacy || sheet.SourceJobId is null)
            return viewer;
        var job = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.UserId == sheet.UserId && j.JobId == sheet.SourceJobId)
            .Select(j => new { j.CreditUnlockedAtUtc, j.TrimOfJobId, j.TrimUsedAtUtc })
            .FirstOrDefaultAsync(ct);
        return job is null ? viewer : viewer with
        {
            ExtrasOpen = ExtrasOpenOf(job.CreditUnlockedAtUtc, job.TrimOfJobId),
            TrimAvailable = TrimAvailableOf(job.CreditUnlockedAtUtc, job.TrimUsedAtUtc),
        };
    }

    /// <summary><see cref="OwnerAsync"/> for many of one owner's sheets at once (the library list): one Pro read, one job read.</summary>
    public static async Task<IReadOnlyDictionary<Guid, SheetViewer>> OwnerAsync(
        IApplicationDbContext db, IDateTimeProvider? clock, Guid ownerId,
        IReadOnlyCollection<(Guid Id, SongAccess Access, bool Unlocked, string? SourceJobId)> sheets, CancellationToken ct)
    {
        var cut = sheets.Where(s => MayBeCut(s.Access, s.Unlocked)).ToList();
        if (cut.Count == 0)
            return new Dictionary<Guid, SheetViewer>();
        var isPro = clock is not null && await ProStatus.IsProAsync(db, clock, ownerId, ct);
        var jobIds = cut.Where(s => s.SourceJobId is not null).Select(s => s.SourceJobId!).Distinct().ToList();
        // The columns the two flags read, never the row (its result is a whole transcription).
        var jobs = jobIds.Count == 0 ? [] : await db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.UserId == ownerId && jobIds.Contains(j.JobId))
            .Select(j => new
            {
                j.JobId, j.Access, j.LowAccuracyWaivedAtUtc, j.CreditUnlockedAtUtc, j.IsTrial, j.PaidByCredit, j.RewardUnlockedAtUtc,
            })
            .ToListAsync(ct);
        var flags = jobs.ToDictionary(j => j.JobId, j => (
            Rough: j.LowAccuracyWaivedAtUtc is not null,
            Playback: TranscriptionJob.PlaybackOpenOf(j.Access, j.LowAccuracyWaivedAtUtc, j.CreditUnlockedAtUtc, j.IsTrial,
                j.PaidByCredit, j.RewardUnlockedAtUtc),
            Opened: TranscriptionJob.UnlockedOf(j.Access, j.CreditUnlockedAtUtc, j.IsTrial, j.PaidByCredit, j.RewardUnlockedAtUtc)));
        return cut.ToDictionary(s => s.Id, s =>
        {
            var f = s.SourceJobId is not null && flags.TryGetValue(s.SourceJobId, out var found)
                ? found
                : (Rough: false, Playback: false, Opened: false);
            return new SheetViewer(isPro, f.Rough, f.Playback, f.Opened);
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

    /// <summary>
    /// <paramref name="job"/>'s free part as banked, its notes checked against <paramref name="whole"/>'s clock (as
    /// <see cref="Result"/> cuts it); null when there is none.
    /// </summary>
    public static FreePartDto? JobPart(TranscriptionJob job, TranscriptionResultDto whole)
        => Trusted(PartOf(job.FreePartJson), beat => TimeOfBeat(whole, beat));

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

    // The clock only grows with the beat (a usable map is increasing), so the last note's end is the latest time.
    private static double SheetLength(SheetFacts sheet) => sheet.LastBeat is { } beat ? SheetTimeOfBeat(sheet, beat) : 0;

    /// <summary>Where notation beat <paramref name="beat"/> falls in the recording (the worker's <c>time_of_beat</c>).</summary>
    public static double TimeOfBeat(TranscriptionResultDto result, double beat)
        => TimeOfBeat(result.BeatTimesSec, result.BeatOriginSec, result.Tempo, beat);

    private static double SheetTimeOfBeat(SheetFacts sheet, double beat)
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
