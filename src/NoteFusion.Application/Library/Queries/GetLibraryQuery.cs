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

        // A sheet that shows only part of itself (pay per song) is made by the mapper itself, as its owner may see it now:
        // the few such rows are read whole, their free part and their jobs with them (SongView).
        var cutRows = rows.Where(r => r.Access is SongAccess.FreePart or SongAccess.Locked && !r.Unlocked).ToList();
        var cut = new Dictionary<Guid, SavedTranscriptionDto>();
        if (cutRows.Count > 0)
        {
            var viewers = await SongView.OwnerAsync(_db, _clock, userId,
                [.. cutRows.Select(r => (r.Id, r.Access, r.Unlocked, r.SourceJobId))], cancellationToken);
            var ids = cutRows.Select(r => r.Id).ToList();
            foreach (var sheet in await _db.Transcriptions.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(cancellationToken))
                cut[sheet.Id] = SavedTranscriptionMapper.ToDto(sheet, includeNotes: false, viewers.GetValueOrDefault(sheet.Id));
        }

        // The same row SavedTranscriptionMapper.ToDto(t, includeNotes: false) makes of the whole sheet.
        return rows.Select(r => cut.TryGetValue(r.Id, out var shown) ? shown : new SavedTranscriptionDto(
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
            ProFeatures: r.Access == SongAccess.Legacy ? r.Unlocked : true,
            Artist: r.Artist,
            Access: r.Access == SongAccess.Legacy
                ? new SongAccessDto(SongView.Legacy, 0, 0, r.Unlocked)
                : new SongAccessDto(SongView.Whole, 0, 0, true))).ToList();
    }
}
