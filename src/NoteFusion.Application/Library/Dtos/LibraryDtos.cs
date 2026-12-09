using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Music;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;

namespace NoteFusion.Application.Library.Dtos;

/// <summary>A saved transcription as exposed to clients (library list + detail).</summary>
/// <param name="MusicXml">
/// MusicXML for staff engraving and export. Sent on detail reads only — a list of
/// scores would dominate the payload — so it is null wherever Notes is null.
/// </param>
/// <param name="Preview">
/// The opening notes, labelled, on every read: enough for a list row to show how the
/// song starts ("d r m f │ s") so a sheet is recognisable at a glance, at a fraction of
/// the full note list.
/// </param>
/// <param name="SharedWithChoir">The sheet is in its owner's choir library ("Share with my choir").</param>
/// <param name="SavedAutomatically">
/// Filed by the server the moment its job finished, not saved by hand: with no <paramref name="OpenedAtUtc"/> the
/// clients mark it unopened ("Saved automatically", a blue dot).
/// </param>
/// <param name="OpenedAtUtc">When its owner first opened or renamed it; null until then.</param>
/// <param name="HasBacking">
/// The song's own instrumental is kept with the sheet (<c>GET api/library/{id}/backing</c>): only the owner's own
/// upload of a song whose voice was separated, never a pasted link's.
/// </param>
/// <param name="FromLink">The sheet came from a pasted song link, so it never keeps the backing.</param>
/// <param name="BeatOriginSec">Where beat 0 falls in the recording, in seconds; null on sheets filed before it was kept.</param>
/// <param name="BeatTimesSec">
/// The recording's time of each notated beat (entry i is beat i): the worker's when it tracked them, and always present
/// for a sheet with a backing (written out from the tempo it was heard at), so a tempo edit never moves the backing.
/// On detail reads only.
/// </param>
/// <param name="TransposedBy">
/// Semitones "Transpose for my choir" has moved the sheet from the key it was heard in (0: as heard; the backing
/// plays only then, and transposing by minus this goes back).
/// </param>
public sealed record SavedTranscriptionDto(
    Guid Id,
    string Title,
    string Key,
    int TempoBpm,
    string TimeSignature,
    double OverallConfidence,
    DateTime CreatedAtUtc,
    IReadOnlyList<NoteEventDto>? Notes,
    string? MusicXml = null,
    string Lyrics = "",
    IReadOnlyDictionary<string, PartDto>? Parts = null,
    string? PartsMusicXml = null,
    string? ShareToken = null,
    string? Folder = null,
    IReadOnlyList<ChordSymbolDto>? Chords = null,
    IReadOnlyList<NoteEventDto>? Preview = null,
    bool SharedWithChoir = false,
    HymnCreditDto? Hymn = null,
    bool SavedAutomatically = false,
    DateTime? OpenedAtUtc = null,
    bool HasBacking = false,
    bool FromLink = false,
    double? BeatOriginSec = null,
    IReadOnlyList<double>? BeatTimesSec = null,
    int TransposedBy = 0,
    /// <summary>
    /// Playback and Learn my part on this sheet for a free owner: it was a trial transcription or a bought one. A Pro
    /// owner has them on every sheet; the clients lock them when neither holds.
    /// </summary>
    bool ProFeatures = false,
    /// <summary>Who sang or wrote the song, as the sheet's PDF credits them; null when it names nobody.</summary>
    string? Artist = null,
    /// <summary>What of this sheet its owner may see now (pay per song, <c>SongView.OfSheet</c>).</summary>
    SongAccessDto? Access = null,
    /// <summary>
    /// The job the sheet was filed from, on its owner's detail read: Unlock this song on a sheet opened from the Library
    /// unlocks that job (<c>POST /api/transcriptions/jobs/{id}/unlock</c>). Null on list rows and hand-made sheets.
    /// </summary>
    string? SourceJobId = null,
    /// <summary>The practice groove kept with the sheet (<c>GET api/library/{id}/groove</c>), or null.</summary>
    GrooveDto? Groove = null,
    /// <summary>
    /// The sheet was read from a song NoteFusion wrote (Write a song: its job's <c>MusicSongId</c>), on its owner's detail
    /// read: its recording and band are the music partner's, never offered as files unless <c>GET /api/music</c> says
    /// <c>allowDownload</c>. <see cref="MusicSongId"/> names the song, for its recording.
    /// </summary>
    bool WrittenSong = false,
    Guid? MusicSongId = null);

/// <summary>
/// The hymn a sheet is the hymnbook version of: its title, its page and the credit line that page shows
/// (where the melody and words came from, and who wrote them). Null on a sheet that is a transcription.
/// </summary>
public sealed record HymnCreditDto(string Slug, string Title, string Url, string Credit)
{
    public static HymnCreditDto? Of(Transcription t)
        => t.HymnSlug is null ? null : new HymnCreditDto(t.HymnSlug, t.HymnTitle ?? "", t.HymnUrl ?? "", t.HymnCredit ?? "");
}

/// <summary>A sheet behind a public link: what a chorister who follows it sees, with no account.</summary>
public sealed record SharedSheetDto(
    string Title,
    string SharedBy,
    string Key,
    int TempoBpm,
    string TimeSignature,
    string Lyrics,
    IReadOnlyList<NoteEventDto> Notes,
    string MusicXml,
    IReadOnlyDictionary<string, PartDto>? Parts,
    string? PartsMusicXml,
    IReadOnlyList<ChordSymbolDto>? Chords = null,
    HymnCreditDto? Hymn = null);

/// <summary>The public link for a saved transcription.</summary>
public sealed record ShareLinkDto(string Token);

/// <summary>
/// One song in a shared folder: enough to list it and open it through the folder's link
/// (<c>GET api/shared/folders/{token}/sheets/{id}</c>). <paramref name="Token"/> is the sheet's own public
/// link, present only when the sheet is shared in its own right; the folder never mints one.
/// </summary>
public sealed record SharedFolderItemDto(string Title, string Key, Guid Id, string? Token);

/// <summary>A shared folder as anyone with the link sees it: its name, who shared it, and its songs.</summary>
public sealed record SharedFolderDto(string Folder, string SharedBy, IReadOnlyList<SharedFolderItemDto> Items);

public static class SavedTranscriptionMapper
{
    /// <summary>How many opening notes a list row gets: about two bars of a hymn tune.</summary>
    public const int PreviewNotes = 8;

    /// <summary>
    /// The sheet as <paramref name="viewer"/> may see it (<see cref="SongView"/>): whole, or cut to its free part, or to
    /// nothing, or rough. A sheet made before pay per song, or opened, reads as it always did. With no viewer named, a
    /// FreePart or Locked sheet is read by a stranger: cut.
    /// </summary>
    public static SavedTranscriptionDto ToDto(Transcription t, bool includeNotes, SheetViewer? viewer = null)
    {
        var facts = SheetFacts.Of(t);
        var access = SongView.OfSheet(facts, viewer);
        var dto = new SavedTranscriptionDto(
            t.Id,
            t.Title,
            t.Key.ToString(),
            t.TempoBpm,
            t.TimeSignature,
            t.OverallConfidence,
            t.CreatedAtUtc,
            includeNotes ? SolfaLabels.Label(t.Notes, t.Key) : null,
            includeNotes ? t.MusicXml : null,
            t.Lyrics,
            includeNotes ? SolfaLabels.LabelParts(t.Parts, t.Key, t.Notes) : null,
            includeNotes ? t.PartsMusicXml : null,
            t.ShareToken,
            t.Folder,
            includeNotes ? ChordLabels.Label(t.Chords, t.Key) : null,
            SolfaLabels.Label(t.Notes.Take(PreviewNotes).ToList(), t.Key),
            t.ChoirId is not null,
            HymnCreditDto.Of(t),
            t.SavedAutomatically,
            t.OpenedAtUtc,
            t.HasBacking,
            t.FromLink,
            t.BeatOriginSec,
            includeNotes ? t.BeatTimesSec : null,
            t.TransposedBy,
            SongView.OldClientsPlay(access),
            t.Artist,
            access,
            includeNotes ? t.SourceJobId : null,
            GrooveOf(t.GrooveKey, t.GrooveFeel, t.GrooveBars, t.GrooveBpm));
        return Shape(dto, facts, includeNotes);
    }

    /// <summary>The sheet's groove for the wire: null while it keeps none.</summary>
    public static GrooveDto? GrooveOf(string? key, string? feel, int? bars, double? bpm)
        => key is null || feel is null || bars is null || bpm is null ? null : new GrooveDto(feel, bars.Value, bpm.Value);

    /// <summary>
    /// <paramref name="dto"/> (the whole sheet's row, its <see cref="SavedTranscriptionDto.Access"/> set) cut to what that
    /// says: a rough sheet without parts or backing, a free part's own notes, nothing of a locked one. The library list
    /// builds its rows without the sheet's scores and cuts them here, from <paramref name="facts"/> alone.
    /// </summary>
    public static SavedTranscriptionDto Shape(SavedTranscriptionDto dto, SheetFacts facts, bool includeNotes)
        => dto.Access?.State switch
        {
            SongView.Rough => dto with
            {
                Parts = null,
                PartsMusicXml = null,
                HasBacking = false,
            },
            SongView.FreePart or SongView.Locked => Cut(dto, facts, dto.Access.State == SongView.Locked, includeNotes),
            _ => dto,
        };

    /// <summary>A cut sheet's own row: the free part's notes, staff, words and chords, or none of them for a locked one.</summary>
    private static SavedTranscriptionDto Cut(SavedTranscriptionDto dto, SheetFacts t, bool locked, bool includeNotes)
    {
        var part = locked ? null : SongView.SheetPart(t);
        IReadOnlyList<NoteEventDto> notes = part?.Notes ?? [];
        var seconds = part?.Seconds ?? 0;
        return dto with
        {
            Notes = includeNotes ? notes : null,
            MusicXml = includeNotes ? part?.MusicXml ?? "" : null,
            Lyrics = part?.Words?.Underlay ?? "",
            Parts = null,
            PartsMusicXml = null,
            Chords = includeNotes ? part?.Chords : null,
            Preview = [.. notes.Take(PreviewNotes)],
            HasBacking = false,
            BeatTimesSec = includeNotes && t.BeatTimesSec is { } beats && !locked ? [.. beats.Where(b => b < seconds)] : null,
        };
    }

    /// <summary>A sheet behind a public link or in the choir, cut as its owner's own view is for <paramref name="viewer"/>.</summary>
    public static SharedSheetDto ToShared(Transcription t, string sharedBy, SheetViewer? viewer = null)
    {
        var own = ToDto(t, includeNotes: true, viewer);
        return new(
            t.Title,
            sharedBy,
            own.Key,
            own.TempoBpm,
            own.TimeSignature,
            own.Lyrics,
            own.Notes ?? [],
            own.MusicXml ?? "",
            own.Parts,
            own.PartsMusicXml,
            own.Chords,
            own.Hymn);
    }
}

/// <summary>
/// Names stored chords for a key. Like the solfa, a chord's symbol and syllable are never persisted:
/// a key override re-labels them and a transpose respells the symbols, with the same rules the worker
/// named them by (<see cref="ChordSpeller"/>).
/// </summary>
public static class ChordLabels
{
    public static List<ChordSymbolDto>? Label(IReadOnlyList<ChordEvent>? chords, MusicalKey key)
    {
        if (chords is null || chords.Count == 0) return null;
        return [.. chords.Select(c =>
        {
            var (symbol, solfa) = ChordSpeller.Label(c.Root, c.Quality, c.Bass, key);
            return new ChordSymbolDto(c.StartBeat, c.DurationBeats, c.Root, c.Quality, c.Bass, symbol, solfa);
        })];
    }
}

/// <summary>
/// Labels stored notes with solfa for a key. Solfa is never persisted (a key override is a
/// re-label, F-03), so every read derives it — which is why the octave marks come from the whole
/// note list's reference doh rather than from each note in isolation, and the chromatic spelling
/// from where each note goes next in the tune.
/// </summary>
public static class SolfaLabels
{
    public static List<NoteEventDto> Label(IReadOnlyList<NoteEvent> notes, MusicalKey key)
        => Label(notes, key, SolfaMapper.ReferenceDoh([.. notes.Select(n => n.PitchMidi)], key.DohPitchClass, key.Mode));

    /// <summary>
    /// The parts, each labelled against the soprano's reference doh (the melody's when there is no
    /// soprano) so a bass "d," sits where the tune's "d" does — the same convention the worker uses.
    /// The soprano is the tune as the parts write it: for written parts a man's tune is moved up to
    /// a soprano's octave, and marking from it keeps the soprano reading exactly as the tune does.
    /// Heard choir parts carry the tune itself as their soprano, so nothing changes for them.
    /// </summary>
    public static IReadOnlyDictionary<string, PartDto>? LabelParts(
        IReadOnlyDictionary<string, List<NoteEvent>>? parts, MusicalKey key, IReadOnlyList<NoteEvent> melody)
    {
        if (parts is null || parts.Count == 0) return null;
        IReadOnlyList<NoteEvent> reference = parts.TryGetValue("soprano", out var soprano) && soprano.Count > 0 ? soprano : melody;
        int referenceDoh = SolfaMapper.ReferenceDoh([.. reference.Select(n => n.PitchMidi)], key.DohPitchClass, key.Mode);
        return parts.ToDictionary(kv => kv.Key, kv => new PartDto(Label(kv.Value, key, referenceDoh), []));
    }

    private static List<NoteEventDto> Label(IReadOnlyList<NoteEvent> source, MusicalKey key, int referenceDoh)
    {
        NoteEvent[] notes = [.. source];

        // A chromatic's spelling is a property of its position in the tune (the note it moves
        // to), and this list arrives in whatever order the database returned the owned
        // collection in — not necessarily start-beat order. So the flags are computed over a time-ordered view and scattered
        // back to storage position; the DTO's own order is part of the contract and stays put.
        // OrderBy is stable, so notes sharing a start beat keep their relative order.
        int[] melodic = [.. Enumerable.Range(0, notes.Length).OrderBy(i => notes[i].StartBeat)];
        bool[] inMelodicOrder = SolfaMapper.AscendingFlags([.. melodic.Select(i => notes[i].PitchMidi)], key.DohPitchClass);
        bool[] ascending = new bool[notes.Length];
        for (int k = 0; k < melodic.Length; k++)
            ascending[melodic[k]] = inMelodicOrder[k];

        return [.. notes.Select((n, i) =>
        {
            var syllable = SolfaMapper.Map(
                n.PitchMidi,
                key,
                referenceDoh,
                ascending[i] ? ChromaticSpelling.Ascending : ChromaticSpelling.Descending);
            return new NoteEventDto(
                n.PitchMidi,
                n.StartBeat,
                n.DurationBeats,
                SolfaMapper.Degree(n.PitchMidi, key),
                syllable.Text,
                syllable.OctaveMark,
                n.Confidence);
        })];
    }
}
