using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Commands;

/// <summary>
/// Writes alto, tenor and bass under a melody the client already holds — a fresh transcription or a
/// saved sheet. Pro only, and only on request: a hummed or sung line is one voice, and parts composed
/// under it are an arrangement the user asks for, never something a transcription carries unasked.
/// Nothing is stored here; a saved sheet keeps its parts through <c>PUT api/library/{id}/parts</c>.
/// </summary>
/// <param name="JobId">
/// Pay per song: the job of the song the parts are for (wire <c>jobId</c>). A free account's own song unlocked with a credit
/// is harmonised from its own notes, key and meter as the server holds them (its saved sheet, else the job's banked
/// result), never the notes sent, and the one free harmony is not spent. Anything else, or none, keeps today's rules.
/// </param>
public sealed record HarmoniseSheetCommand(
    string Key,
    int TempoBpm,
    string TimeSignature,
    IReadOnlyList<NoteEventDto> Notes,
    string? JobId = null) : IRequest<Result<HarmonyDto>>;

public sealed class HarmoniseSheetCommandValidator : AbstractValidator<HarmoniseSheetCommand>
{
    public HarmoniseSheetCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty();
        RuleFor(x => x.TempoBpm).InclusiveBetween(20, 400);
        RuleFor(x => x.TimeSignature).NotEmpty().Matches(@"^[1-9][0-9]?/(1|2|4|8|16|32)$");
        // The harmoniser's cost is beats × notes: a six-minute song at 400 BPM is 2400 beats.
        RuleFor(x => x.Notes).NotEmpty().Must(n => n.Count <= 5000).WithMessage("At most 5000 notes can be harmonised at once.");
        RuleForEach(x => x.Notes).Must(n => n.StartBeat >= 0 && n.DurBeats > 0 && n.StartBeat + n.DurBeats <= 2400)
            .WithMessage("Notes must start at or after beat 0, last longer than nothing and end by beat 2400.");
    }
}

public sealed class HarmoniseSheetCommandHandler : IRequestHandler<HarmoniseSheetCommand, Result<HarmonyDto>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IQuotaGate _gate;

    public HarmoniseSheetCommandHandler(ITranscriptionApi api, IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IQuotaGate gate)
    {
        _api = api;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _gate = gate;
    }

    public async Task<Result<HarmonyDto>> Handle(HarmoniseSheetCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        if (KeyParser.Parse(request.Key).IsFailure)
            return LibraryErrors.InvalidKey;

        // Pro writes parts as often as it likes; a free account gets one, so the feature that sends
        // people to the plans is felt before it is priced. Spent only on success: parts the worker
        // could not write must not use up the one try.
        var isPro = await ProStatus.IsProAsync(_db, _clock, userId, cancellationToken);

        // A song this free account unlocked with a credit carries its parts (the spec's split): written from the song the
        // server holds, so the path harmonises nothing else, and the free harmony is left for another sheet.
        if (!isPro && await UnlockedSongAsync(userId, request.JobId, cancellationToken) is { } song)
            return await _api.HarmoniseAsync(song.Key, song.TempoBpm, song.TimeSignature, song.Notes, cancellationToken);

        // The month's free take comes with its parts, to read (they are never played): written under the free part the
        // server holds, never the rest of the song, and the free harmony is left for another sheet.
        if (!isPro && await FreeTakeAsync(userId, request.JobId, cancellationToken) is { } take)
            return await _api.HarmoniseAsync(take.Key, take.TempoBpm, take.TimeSignature, take.Notes, cancellationToken);

        // A free account's one try is read here and spent after the worker answers, so two requests at
        // once would both find it unspent. Held until the spend is saved (see IQuotaGate).
        await using var lease = isPro ? null : await _gate.AcquireAsync(QuotaGateExtensions.UserKey(userId), cancellationToken);
        var user = isPro ? null : await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (!isPro && (user is null || user.FreeHarmonyUsedAtUtc is not null))
            return TranscriptionErrors.HarmonyProRequired;

        var written = await _api.HarmoniseAsync(request.Key, request.TempoBpm, request.TimeSignature, request.Notes, cancellationToken);
        if (written.IsSuccess && user is not null && (written.Value.Parts is not null || !string.IsNullOrEmpty(written.Value.PartsMusicXml)))
        {
            user.UseFreeHarmony(_clock.UtcNow);
            await _db.SaveChangesAsync(cancellationToken);
        }
        return written;
    }

    /// <summary>
    /// The caller's own month's free take (pay per song's free part, not unlocked, not rough) as its free part: the
    /// banked part's notes in the song's key, tempo and meter. Null for anything else, or a take with no free part banked.
    /// </summary>
    private async Task<Song?> FreeTakeAsync(Guid userId, string? jobId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jobId))
            return null;
        var job = await _db.TranscriptionJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.JobId == jobId && j.UserId == userId, ct);
        if (job is null || SongView.StateOf(job, isPro: false) != SongView.FreePart || job.ResultJson is null)
            return null;
        var whole = TranscriptionResultCache.Deserialize(job.ResultJson);
        var part = whole is null ? null : SongView.JobPart(job, whole);
        return part is null || part.Notes.Count == 0 ? null : new Song(whole!.Key, whole.Tempo, whole.TimeSignature, part.Notes);
    }

    private sealed record Song(string Key, int TempoBpm, string TimeSignature, IReadOnlyList<NoteEventDto> Notes);

    /// <summary>
    /// The caller's own new-model song opened with a song credit, or the one Trim of such a song, as the server holds it: its
    /// saved sheet (edited, transposed) when there is one, else the job's banked whole result. Null for anything else:
    /// another account's, a free part, a locked or rough take not unlocked, a sheet whole for another reason (made while
    /// Pro, a trial, a bought take), a legacy job, or one with no notes.
    /// </summary>
    private async Task<Song?> UnlockedSongAsync(Guid userId, string? jobId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jobId))
            return null;
        var job = await _db.TranscriptionJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.JobId == jobId && j.UserId == userId, ct);
        if (job is null || job.Access == SongAccess.Legacy || !SongView.ExtrasOpenOf(job.CreditUnlockedAtUtc, job.TrimOfJobId))
            return null;
        // The sheet a song's one Trim made is harmonised from its own notes, as that song's: its source, the caller's own,
        // opened with a credit (as TranscriptionJob.TrimOf required when it was sent).
        if (job.CreditUnlockedAtUtc is null)
        {
            var source = job.TrimOfJobId!;
            var opened = await _db.TranscriptionJobs.AsNoTracking()
                .AnyAsync(j => j.JobId == source && j.UserId == userId && j.CreditUnlockedAtUtc != null, ct);
            if (!opened)
                return null;
        }

        var sheet = await _db.Transcriptions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.SourceJobId == jobId && t.UserId == userId, ct);
        if (sheet is not null && sheet.Notes.Count > 0)
            return new Song(sheet.Key.ToString(), sheet.TempoBpm, sheet.TimeSignature, SolfaLabels.Label(sheet.Notes, sheet.Key));

        var whole = job.ResultJson is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson);
        return whole is null || whole.Notes.Count == 0 ? null : new Song(whole.Key, whole.Tempo, whole.TimeSignature, whole.Notes);
    }
}
