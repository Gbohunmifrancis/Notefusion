using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Library;

/// <summary>
/// Fixing notes by hand (a note tapped and moved or deleted, Fix a note in words, its Undo, a change Notes offered) is
/// Pro's. A free account may still write a sheet's notes when they are a version its transcription already offered: the
/// notes as heard, another doh ("which doh is it?", its <c>keyAlternatives</c>, written in that key's scale), the
/// hymnbook version (<c>hymnMatch</c>), or any of those moved as a whole by whole semitones (a transposition, which is
/// free) or every note by the same beats (its bar line moved, also free), or the sheet's notes as they already stand (a repeat). Anything else is a hand correction, which a song paid for
/// with a song credit, or made while Pro, also allows (pay per song).
/// </summary>
/// <remarks>
/// Read off the job's own banked result, never the request. A sheet whose job has no result with notes left to read (an
/// old row, a preview's sheet) is not refused here: there is nothing to tell a version from a correction by, and the clients lock
/// the tools anyway.
/// </remarks>
public static class NoteFixing
{
    /// <summary>How far a note's onset or length may sit from the version's and still be that note (JSON round trips).</summary>
    private const double BeatTolerance = 1e-3;

    /// <summary>
    /// Whether <paramref name="userId"/> may store <paramref name="sent"/> as the notes of a sheet from job
    /// <paramref name="sourceJobId"/> whose notes are now <paramref name="current"/> (none for a new save).
    /// </summary>
    public static async Task<bool> MayWriteAsync(
        IApplicationDbContext db, IDateTimeProvider clock, Guid userId, string? sourceJobId,
        IReadOnlyList<NoteEventDto> sent, IReadOnlyList<NoteEvent>? current, CancellationToken ct)
    {
        if (await ProStatus.IsProAsync(db, clock, userId, ct))
            return true;

        // Pay per song: a song paid for (a song credit spent on it) or made while Pro is its owner's to fix, Pro or not.
        if (!string.IsNullOrWhiteSpace(sourceJobId)
            && await db.TranscriptionJobs.AsNoTracking()
                .Where(j => j.JobId == sourceJobId && j.UserId == userId)
                .Select(j => new { j.Access, j.CreditUnlockedAtUtc })
                .FirstOrDefaultAsync(ct) is { } song
            && (song.Access == SongAccess.Whole
                || (song.Access is SongAccess.FreePart or SongAccess.Locked && song.CreditUnlockedAtUtc != null)))
            return true;

        if (current is not null && Matches(sent, current.Select(n => (n.PitchMidi, n.StartBeat, n.DurationBeats)).ToList()))
            return true;

        if (string.IsNullOrWhiteSpace(sourceJobId))
            return true;
        var json = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.JobId == sourceJobId && j.UserId == userId && j.ResultJson != null)
            .Select(j => j.ResultJson)
            .FirstOrDefaultAsync(ct);
        var result = json is null ? null : TranscriptionResultCache.Deserialize(json);
        if (result?.Notes is not { Count: > 0 })
            return true;

        return OfferedVersions(result).Any(version => Matches(sent, version));
    }

    /// <summary>The note lists a result offers as itself: as heard, in each other doh, and the hymnbook's.</summary>
    public static IEnumerable<IReadOnlyList<(int Pitch, double Start, double Dur)>> OfferedVersions(TranscriptionResultDto result)
    {
        var heard = result.Notes.Select(n => (n.PitchMidi, n.StartBeat, n.DurBeats)).ToList();
        yield return heard;
        foreach (var alt in result.KeyAlternatives ?? [])
        {
            if (alt.Pitches is null || alt.Pitches.Count != heard.Count)
                continue;
            yield return heard.Select((n, i) => (alt.Pitches[i], n.StartBeat, n.DurBeats)).ToList();
        }
        if (result.HymnMatch?.Notes is { Count: > 0 } hymn)
            yield return hymn.Select(n => (n.PitchMidi, n.StartBeat, n.DurBeats)).ToList();
    }

    /// <summary>
    /// The same notes with the same lengths, every pitch moved by one and the same number of semitones (0 included) and
    /// every onset by one and the same number of beats (0 included): a version, or that version transposed, or with its
    /// bar line moved (<c>PUT api/library/{id}/bar-line</c>, free), so another doh or a transposition stays free after it.
    /// </summary>
    public static bool Matches(IReadOnlyList<NoteEventDto> sent, IReadOnlyList<(int Pitch, double Start, double Dur)> version)
    {
        if (sent.Count != version.Count || sent.Count == 0)
            return false;
        var shift = sent[0].PitchMidi - version[0].Pitch;
        var moved = sent[0].StartBeat - version[0].Start;
        for (var i = 0; i < sent.Count; i++)
        {
            var (pitch, start, dur) = version[i];
            if (sent[i].PitchMidi - pitch != shift
                || Math.Abs(sent[i].StartBeat - start - moved) > BeatTolerance
                || Math.Abs(sent[i].DurBeats - dur) > BeatTolerance)
                return false;
        }
        return true;
    }
}
