using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Queries;

/// <summary>Lists the current user's saved transcriptions, newest first.</summary>
public sealed record GetLibraryQuery : IRequest<Result<IReadOnlyList<SavedTranscriptionDto>>>;

public sealed class GetLibraryQueryHandler : IRequestHandler<GetLibraryQuery, Result<IReadOnlyList<SavedTranscriptionDto>>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    // Who reads the sheet (SongView): null in a test that does not care, which reads it as not Pro.
    private readonly IDateTimeProvider? _clock;

    public GetLibraryQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider? clock = null)
    {
        _clock = clock;
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<IReadOnlyList<SavedTranscriptionDto>>> Handle(GetLibraryQuery request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        // Only what a list row shows: the scores and the parts stay in the database. The owned notes joined to the
        // whole row used to send each sheet's MusicXML once per note.
        var rows = await _db.Transcriptions
            .AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAtUtc)
            .Select(t => new
            {
                t.Id,
                t.Title,
                t.Key,
                t.TempoBpm,
                t.TimeSignature,
                t.OverallConfidence,
                t.CreatedAtUtc,
                t.Lyrics,
                t.ShareToken,
                t.Folder,
                InChoir = t.ChoirId != null,
                t.HymnSlug,
                t.HymnTitle,
                t.HymnUrl,
                t.HymnCredit,
                t.SavedAutomatically,
                t.OpenedAtUtc,
                HasBacking = t.BackingKey != null,
                t.FromLink,
                t.BeatOriginSec,
                t.TransposedBy,
                t.Unlocked,
                t.Artist,
                t.Access,
                t.SourceJobId,
                t.GrooveKey,
                t.GrooveFeel,
                t.GrooveBars,
                t.GrooveBpm,
            })
            .ToListAsync(cancellationToken);

        // The notes on their own, as four numbers each, for the opening of every sheet. All of the account's rather
        // than the first eight of each: cutting them in the database (a row number per sheet) is written over the
        // whole notes table, every account's, before it is joined to this one's sheets.
        var notes = rows.Count == 0
            ? []
            : await _db.Transcriptions
                .AsNoTracking()
                .Where(t => t.UserId == userId)
                .SelectMany(t => t.Notes, (t, n) => new
                {
                    SheetId = t.Id,
                    NoteId = EF.Property<int>(n, "Id"),
                    n.PitchMidi,
                    n.StartBeat,
                    n.DurationBeats,
                    n.Confidence,
                })
                .ToListAsync(cancellationToken);
        // Each sheet's opening is its first notes in the order they were saved (their own row ids).
        var openings = notes.ToLookup(n => n.SheetId);

        // A sheet that shows only part of itself (pay per song) is cut as its owner may see it now (SongView), from what
        // the gate reads alone: its banked free part and clock (one query for all such rows), its job's few columns and
        // the owner's plan (one each, SongView.OwnerAsync), and where its last note ends (the notes read above). The
        // rows' scores and the jobs' results stay in the database, so the reads do not grow with the rows.
        var viewers = await SongView.OwnerAsync(_db, _clock, userId,
            [.. rows.Select(r => (r.Id, r.Access, r.Unlocked, r.SourceJobId))], cancellationToken);
        var cutIds = rows.Where(r => SongView.MayBeCut(r.Access, r.Unlocked)).Select(r => r.Id).ToList();
        var cutFacts = cutIds.Count == 0
            ? []
            : await _db.Transcriptions
                .AsNoTracking()
                .Where(t => cutIds.Contains(t.Id))
                .Select(t => new { t.Id, t.FreePartJson, t.BeatTimesSec })
                .ToDictionaryAsync(t => t.Id, cancellationToken);

        // The same row SavedTranscriptionMapper.ToDto(t, includeNotes: false) makes of the sheet.
        return rows.Select(r =>
        {
            var banked = cutFacts.GetValueOrDefault(r.Id);
            var facts = new SheetFacts(r.Access, r.Unlocked, banked?.FreePartJson, banked?.BeatTimesSec, r.BeatOriginSec, r.TempoBpm,
                banked is null || !openings[r.Id].Any() ? null : openings[r.Id].Max(n => n.StartBeat + n.DurationBeats));
            var access = SongView.OfSheet(facts, viewers.GetValueOrDefault(r.Id));
            var row = new SavedTranscriptionDto(
                r.Id,
                r.Title,
                r.Key.ToString(),
                r.TempoBpm,
                r.TimeSignature,
                r.OverallConfidence,
                r.CreatedAtUtc,
                Notes: null,
                Lyrics: r.Lyrics,
                ShareToken: r.ShareToken,
                Folder: r.Folder,
                Preview: SolfaLabels.Label(
                    [.. openings[r.Id].OrderBy(n => n.NoteId).Take(SavedTranscriptionMapper.PreviewNotes).Select(n => new NoteEvent
                    {
                        PitchMidi = n.PitchMidi,
                        StartBeat = n.StartBeat,
                        DurationBeats = n.DurationBeats,
                        Confidence = n.Confidence,
                    })],
                    r.Key),
                SharedWithChoir: r.InChoir,
                Hymn: r.HymnSlug is null ? null : new HymnCreditDto(r.HymnSlug, r.HymnTitle ?? "", r.HymnUrl ?? "", r.HymnCredit ?? ""),
                SavedAutomatically: r.SavedAutomatically,
                OpenedAtUtc: r.OpenedAtUtc,
                HasBacking: r.HasBacking,
                FromLink: r.FromLink,
                BeatOriginSec: r.BeatOriginSec,
                TransposedBy: r.TransposedBy,
                ProFeatures: SongView.OldClientsPlay(access),
                Artist: r.Artist,
                Access: access,
                Groove: SavedTranscriptionMapper.GrooveOf(r.GrooveKey, r.GrooveFeel, r.GrooveBars, r.GrooveBpm));
            return SavedTranscriptionMapper.Shape(row, facts, includeNotes: false);
        }).ToList();
    }
}
