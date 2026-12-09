using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Commands;

/// <summary>
/// Saves a completed transcription result to the current user's library (F-08). The client posts the
/// result it received from the job-polling endpoint, along with a chosen title.
/// </summary>
/// <param name="HymnSlug">
/// Set when the user took the hymnbook version the job offered (<see cref="HymnMatchDto"/>), or picked one of the
/// hymns sung to its tune (<see cref="HymnMatchDto.Settings"/>): the sheet then keeps that hymn's credit. The credit
/// is read from the job's own result, never from the request, so it is the line the hymn's page shows; a slug the
/// job did not offer is ignored.
/// </param>
public sealed record SaveTranscriptionCommand(
    string Title,
    string Key,
    int TempoBpm,
    string TimeSignature,
    string MusicXml,
    IReadOnlyList<NoteEventDto> Notes,
    double OverallConfidence,
    string? SourceJobId,
    string Lyrics = "",
    IReadOnlyDictionary<string, PartDto>? Parts = null,
    string? PartsMusicXml = null,
    IReadOnlyList<ChordSymbolDto>? Chords = null,
    string? HymnSlug = null,
    int? TransposedBy = null) : IRequest<Result<SavedTranscriptionDto>>;

public sealed class SaveTranscriptionCommandValidator : AbstractValidator<SaveTranscriptionCommand>
{
    public SaveTranscriptionCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Key).NotEmpty();
        RuleFor(x => x.TempoBpm).InclusiveBetween(20, 300);
        RuleFor(x => x.TimeSignature).NotEmpty().Matches(@"^[1-9][0-9]?/(1|2|4|8|16|32)$");
        RuleFor(x => x.MusicXml).NotEmpty().WithinScoreSize();
        RuleFor(x => x.OverallConfidence).InclusiveBetween(0.0, 1.0);
        RuleFor(x => x.Lyrics).MaximumLength(20_000);
        RuleFor(x => x.Notes).NotNull().WithinNoteCount();
        RuleForEach(x => x.Notes).ChildRules(note =>
        {
            note.RuleFor(n => n.PitchMidi).InclusiveBetween(0, 127);
            note.RuleFor(n => n.Conf).InclusiveBetween(0.0, 1.0);
            note.RuleFor(n => n.StartBeat).Must(b => double.IsFinite(b) && b >= 0).WithMessage("StartBeat must be a finite, non-negative number.");
            note.RuleFor(n => n.DurBeats).Must(d => double.IsFinite(d) && d > 0).WithMessage("DurBeats must be a finite, positive number.");
        }).When(x => x.Notes is not null);
        RuleFor(x => x.Parts).WithinPartsSize();
        RuleFor(x => x.PartsMusicXml).WithinScoreSize();
        RuleForEach(x => x.Chords).SetValidator(new ChordSymbolDtoValidator()).When(x => x.Chords is not null);
        RuleFor(x => x.HymnSlug).MaximumLength(200);
        RuleFor(x => x.TransposedBy).InclusiveBetween(-Transcription.MaxTransposedBy, Transcription.MaxTransposedBy);
    }
}

public sealed class SaveTranscriptionCommandHandler : IRequestHandler<SaveTranscriptionCommand, Result<SavedTranscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IQuotaGate _gate;
    private readonly IDateTimeProvider _clock;

    public SaveTranscriptionCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IQuotaGate gate, IDateTimeProvider clock)
    {
        _db = db;
        _currentUser = currentUser;
        _gate = gate;
        _clock = clock;
    }

    public async Task<Result<SavedTranscriptionDto>> Handle(SaveTranscriptionCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var keyResult = KeyParser.Parse(request.Key);
        if (keyResult.IsFailure)
            return LibraryErrors.InvalidKey;
        // Pay per song: a song its owner may see only part of (or a rough one) is not written over by a Save. Its filed
        // copy keeps the whole sheet the worker read, cut on every read (SongView); the Save names it and opens it.
        var song = string.IsNullOrWhiteSpace(request.SourceJobId) ? null
            : await _db.TranscriptionJobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.JobId == request.SourceJobId && j.UserId == userId, cancellationToken);
        if (song is { Access: not SongAccess.Legacy }
            && SongView.IsCut(SongView.StateOf(song, await ProStatus.IsProAsync(_db, _clock, userId, cancellationToken))))
            return await KeepCutAsync(userId, song, request.Title, cancellationToken);
        // A website visitor's take read for pay per song is filed only by its claim, as its account's take, never by a Save.
        if (song is null && !string.IsNullOrWhiteSpace(request.SourceJobId)
            && await _db.PreviewJobs.AnyAsync(p => p.JobId == request.SourceJobId && p.HiddenUntilClaimed, cancellationToken))
            return LibraryErrors.SongLocked;

        // A fresh result's own fixes travel with its Save: fixing notes by hand is Pro's, the job's own versions free.
        if (!await NoteFixing.MayWriteAsync(_db, _clock, userId, request.SourceJobId, request.Notes, null, cancellationToken))
            return LibraryErrors.FixNotesProRequired;

        var notes = request.Notes.Select(n => new NoteEvent
        {
            PitchMidi = n.PitchMidi,
            StartBeat = n.StartBeat,
            DurationBeats = n.DurBeats,
            Confidence = n.Conf
        });

        var transcription = new Transcription(
            userId,
            request.Title.Trim(),
            keyResult.Value,
            request.TempoBpm,
            request.TimeSignature,
            request.MusicXml,
            notes,
            request.OverallConfidence,
            request.SourceJobId);

        transcription.SetLyrics(request.Lyrics ?? string.Empty);
        transcription.SetParts(PartNotes.FromDtos(request.Parts), request.PartsMusicXml);
        transcription.SetChords(SheetChords.FromDtos(request.Chords));
        if (await OfferedHymnAsync(userId, request, cancellationToken) is { } hymn)
            transcription.CreditHymn(hymn.Slug, hymn.Title, hymn.Url, hymn.Credit);

        // One sheet per job. The library sweep keeps a finished job nobody saved
        // (AutoSaveFinishedTranscriptionsCommand); a Save pressed after that is the user's own version —
        // their title, their doh — so it replaces the kept copy rather than standing beside it. The
        // replace-and-insert runs under the account's save lock, which the sweep takes too: a double tap, or
        // a save landing while the sweep keeps the same job, would otherwise both see "nothing saved yet"
        // and leave two sheets for one job.
        await using var lease = await _gate.AcquireAsync(QuotaGateExtensions.SaveKey(userId), cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.SourceJobId))
        {
            var kept = await _db.Transcriptions
                .Where(t => t.UserId == userId && t.SourceJobId == request.SourceJobId)
                .ToListAsync(cancellationToken);
            // The replaced copy knew the recording: its beat clock, whether it came from a link, how far it has been
            // transposed, and the backing kept with it, which moves to this one rather than going with the old row.
            if (kept.FirstOrDefault() is { } filed)
            {
                transcription.TakePlaybackFrom(filed);
                // The hymnbook version credits its hymn, never the song's artist.
                if (transcription.HymnSlug is not null)
                    transcription.SetArtist(null);
            }
            else
                await KeepRecordingFactsAsync(transcription, userId, request.SourceJobId, cancellationToken);
            _db.Transcriptions.RemoveRange(kept);
            // A groove made (or being made) for the filed copy, and the written song it was filed for, belong to this one now:
            // the groove's step keeps it on this sheet, and deleting this sheet takes the song's recording.
            if (kept.Count > 0)
            {
                var replaced = kept.Select(k => k.Id).ToList();
                foreach (var groove in await _db.MusicGrooves
                             .Where(g => g.UserId == userId && replaced.Contains(g.TranscriptionId)).ToListAsync(cancellationToken))
                    groove.MoveTo(transcription.Id);
                foreach (var written in await _db.MusicSongs
                             .Where(s => s.UserId == userId && s.SavedId != null && replaced.Contains(s.SavedId.Value))
                             .ToListAsync(cancellationToken))
                    written.MoveSaved(transcription.Id);
            }
        }
        // A result transposed in the client before this Save (the stateless transpose) says how far it moved, so the
        // backing knows it no longer matches the notes; a client that does not say keeps what the filed copy knew.
        if (request.TransposedBy is int moved)
            transcription.RecordTransposedBy(moved);
        // Pay per song: a song saved whole (by Pro, or paid for) keeps what its job allows, so it is cut again if the
        // membership that showed it whole ends, and stays whole when a credit opened it or it was made while Pro.
        if (song is { Access: not SongAccess.Legacy })
        {
            transcription.StampFreePart(song.Access, song.FreePartJson);
            if (song.Unlocked)
                transcription.Unlock();
        }
        // A trial's or a bought transcription keeps Pro's features on the sheet saved from it, as on the filed copy.
        else if (!string.IsNullOrWhiteSpace(request.SourceJobId)
            && await _db.TranscriptionJobs.AnyAsync(
                j => j.JobId == request.SourceJobId && j.UserId == userId && (j.IsTrial || j.PaidByCredit), cancellationToken))
            transcription.Unlock();
        // So does a free preview kept at sign-up: it played before the account was made, and it does after. Claimed here if
        // the claim the client sends beside the save has not landed yet (the phone does not wait for it).
        else if (!string.IsNullOrWhiteSpace(request.SourceJobId)
                 && await _db.PreviewJobs.FirstOrDefaultAsync(
                     p => p.JobId == request.SourceJobId && p.Succeeded
                          && (p.ClaimedByUserId == null || p.ClaimedByUserId == userId), cancellationToken) is { } preview)
        {
            preview.Claim(userId, _clock.UtcNow);
            transcription.Unlock();
        }

        _db.Transcriptions.Add(transcription);
        await _db.SaveChangesAsync(cancellationToken);
        // A payment that opened the take while this was written takes no save lease: look again now it is saved.
        await Transcriptions.SongUnlock.OpenIfTakeOpenedAsync(_db, transcription, cancellationToken);

        return SavedTranscriptionMapper.ToDto(transcription, includeNotes: true,
            await SongView.OwnerAsync(_db, _clock, transcription, cancellationToken));
    }

    /// <summary>A Save of a cut song: its filed copy renamed and opened, as its owner may see it; nothing to keep without one.</summary>
    private async Task<Result<SavedTranscriptionDto>> KeepCutAsync(Guid userId, TranscriptionJob song, string title, CancellationToken ct)
    {
        await using var lease = await _gate.AcquireAsync(QuotaGateExtensions.SaveKey(userId), ct);
        var filed = await _db.Transcriptions
            .FirstOrDefaultAsync(t => t.UserId == userId && t.SourceJobId == song.JobId, ct);
        if (filed is null)
            return LibraryErrors.SongLocked;
        if (!string.IsNullOrWhiteSpace(title))
            filed.Rename(title.Trim());
        filed.MarkOpened(_clock.UtcNow);
        await _db.SaveChangesAsync(ct);
        return SavedTranscriptionMapper.ToDto(filed, includeNotes: true, await SongView.OwnerAsync(_db, _clock, filed, ct));
    }

    /// <summary>
    /// For a sheet saved from a job with no filed copy left (its owner deleted it): the beat clock and whether it came
    /// from a link, from the job's banked result. Never the backing: that went with the deleted copy.
    /// </summary>
    private async Task KeepRecordingFactsAsync(Transcription sheet, Guid userId, string jobId, CancellationToken ct)
    {
        var job = await _db.TranscriptionJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.JobId == jobId && j.UserId == userId && j.ResultJson != null, ct);
        if (job is null || TranscriptionResultCache.Deserialize(job.ResultJson!) is not { } result)
            return;
        sheet.KeepTiming(result.BeatOriginSec, result.BeatTimesSec);
        if (LibraryFiling.IsFromLink(job, result))
            sheet.MarkFromLink();
        if (sheet.HymnSlug is null)
            sheet.SetArtist(LibraryFiling.ArtistFor(result));
    }

    /// <summary>
    /// The hymn the request names, when the job it came from offered that hymn's score, or offered it as one of the
    /// hymns sung to the matched tune.
    /// </summary>
    private async Task<HymnSettingDto?> OfferedHymnAsync(Guid userId, SaveTranscriptionCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.HymnSlug) || string.IsNullOrWhiteSpace(request.SourceJobId))
            return null;
        var json = await _db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.JobId == request.SourceJobId && j.UserId == userId && j.ResultJson != null)
            .Select(j => j.ResultJson)
            .FirstOrDefaultAsync(ct);
        var hymn = json is null ? null : TranscriptionResultCache.Deserialize(json)?.HymnMatch;
        if (hymn is not { Kind: "score" })
            return null;
        var slug = request.HymnSlug.Trim();
        if (hymn.Slug == slug)
            return new HymnSettingDto(hymn.Slug, hymn.Title, hymn.Url, hymn.Credit, hymn.Lyrics ?? "");
        return hymn.Settings?.FirstOrDefault(s => s.Slug == slug);
    }
}
