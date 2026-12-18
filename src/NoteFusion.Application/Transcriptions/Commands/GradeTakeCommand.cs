using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Prizes;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Commands;

/// <summary>
/// Sing-along grading: a chorister's recorded take, judged against the part they were singing.
/// Pro only — it is the feature that makes the app a rehearsal tool rather than a transcriber.
/// The take goes to the worker, which deletes it; what is kept is the mark, as a part practice
/// (<see cref="PracticeSession"/>) that counts toward the singer's XP and streak, returned as the grade's reward with any
/// practice prize the streak reached.
/// <paramref name="TranscriptionId"/> and <paramref name="Part"/> name what was practised when the client knows:
/// a saved sheet the singer can open, and "soprano"/"alto"/"tenor"/"bass" (or S/A/T/B).
/// </summary>
public sealed record GradeTakeCommand(
    Stream Audio,
    string FileName,
    GradeTargetDto Target,
    Guid? TranscriptionId = null,
    string? Part = null) : IRequest<Result<GradeResultDto>>;

public sealed class GradeTakeCommandValidator : AbstractValidator<GradeTakeCommand>
{
    public GradeTakeCommandValidator()
    {
        RuleFor(x => x.Target).NotNull();
        RuleFor(x => x.Target.Notes).NotEmpty().When(x => x.Target is not null);
        RuleFor(x => x.Target.TempoBpm).InclusiveBetween(20, 300).When(x => x.Target is not null);
        RuleFor(x => x.Target.LeadInSec).InclusiveBetween(0, 60).When(x => x.Target is not null);
        RuleForEach(x => x.Target.Notes)
            .Must(n => n is not null && double.IsFinite(n.StartBeat) && double.IsFinite(n.DurBeats)
                       && n.StartBeat >= 0 && n.StartBeat <= 100_000 && n.DurBeats <= 10_000)
            .When(x => x.Target?.Notes is not null)
            .WithMessage("A target note's timing is out of range.");
    }
}

public sealed class GradeTakeCommandHandler : IRequestHandler<GradeTakeCommand, Result<GradeResultDto>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IClientTimeZone _timeZone;
    private readonly IQuotaGate _gate;
    private readonly PracticeRecorder _recorder;
    private readonly ILogger<GradeTakeCommandHandler>? _logger;

    public GradeTakeCommandHandler(
        ITranscriptionApi api, IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock,
        IClientTimeZone timeZone, IQuotaGate gate, PracticeRecorder recorder,
        ILogger<GradeTakeCommandHandler>? logger = null)
    {
        _logger = logger;
        _api = api;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _timeZone = timeZone;
        _gate = gate;
        _recorder = recorder;
    }

    public async Task<Result<GradeResultDto>> Handle(GradeTakeCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        // Pro, or one free Learn my part session a week on the weekly free sheet (FreeLearnMyPart).
        if (!await ProStatus.IsProAsync(_db, _clock, userId, cancellationToken)
            && !await FreeLearnMyPart.AllowedAsync(_db, userId, request.TranscriptionId, _clock.UtcNow, cancellationToken))
            return TranscriptionErrors.ProRequired;
        if (request.Target.Notes.Count == 0)
            return TranscriptionErrors.InvalidAudio;

        var graded = await _api.GradeAsync(request.Audio, request.FileName, request.Target, cancellationToken: cancellationToken);
        if (graded.IsFailure)
            return graded;

        var grade = graded.Value;
        var part = PartLetter(request.Part);
        var (sheetId, wholePart) = await SheetAsync(userId, request.TranscriptionId, part, request.Target.Notes, cancellationToken);
        var end = request.Target.Notes.Max(n => n.StartBeat + Math.Max(0, n.DurBeats));
        var session = PracticeSession.Record(
            userId, PracticeKind.Part, grade.Score, grade.Hits, grade.Near, grade.Wrong, grade.Missed,
            end * 60.0 / request.Target.TempoBpm,
            _clock.UtcNow,
            PracticeTime.LocalDate(_clock.UtcNow, PracticeTime.Resolve(_timeZone.Current)),
            transcriptionId: sheetId,
            part: part,
            wholePart: wholePart);

        await using (await _gate.AcquireAsync(PracticeRecorder.GateKey(userId), cancellationToken))
        {
            var season = (await Flags.FeatureFlags.SeasonForCallerAsync(_db, _clock.UtcNow, _currentUser, cancellationToken))?.Key;
            var reward = await _recorder.RecordAsync(session, season, cancellationToken);
            // A part sung counts toward the streak like any take, so the prizes it reaches come with it.
            var prizes = await PracticePrizeGrant.TryAsync(_db, userId, reward.Streak, null, _clock.UtcNow, _logger, cancellationToken);
            return grade with { Reward = reward with { Prizes = prizes.Granted, PrizeWaiting = prizes.Waiting } };
        }
    }

    /// <summary>"soprano"/"S" → "S", and so on; anything else is no part named.</summary>
    public static string? PartLetter(string? part) => part?.Trim().ToLowerInvariant() switch
    {
        "s" or "soprano" => "S",
        "a" or "alto" => "A",
        "t" or "tenor" => "T",
        "b" or "bass" => "B",
        _ => null
    };

    /// <summary>
    /// The saved sheet practised, when the singer may open it (their own, or one shared with their choir), and
    /// whether the take covered every note of the part: the tune for S, else that harmony part. A sheet they
    /// cannot open is not recorded at all, rather than recorded under an id that is not theirs.
    /// </summary>
    private async Task<(Guid? SheetId, bool WholePart)> SheetAsync(
        Guid userId, Guid? transcriptionId, string? part, IReadOnlyList<GradeTargetNoteDto> target, CancellationToken ct)
    {
        if (transcriptionId is not { } id)
            return (null, false);

        var choirId = (await ChoirAccess.FindAsync(_db, userId, _clock.UtcNow, ct))?.Choir.Id;
        var sheet = await _db.Transcriptions
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id && (t.UserId == userId || (choirId != null && t.ChoirId == choirId)), ct);
        if (sheet is null)
            return (null, false);

        IReadOnlyList<NoteEvent>? notes = part switch
        {
            "S" => sheet.Notes,
            "A" => sheet.Parts?.GetValueOrDefault("alto"),
            "T" => sheet.Parts?.GetValueOrDefault("tenor"),
            "B" => sheet.Parts?.GetValueOrDefault("bass"),
            _ => null
        };
        var inPart = notes?.Where(n => n.PitchMidi > 0).ToList() ?? [];
        return (sheet.Id, CoversWholePart(inPart, target));
    }

    /// <summary>Beat tolerance when matching a target note to a sheet note.</summary>
    private const double BeatTolerance = 1e-3;

    /// <summary>
    /// Whether the client's target really is the whole part of the saved sheet: every sheet note has a target note at
    /// the same start and length, and every matched pitch is moved by one shared interval (a part sung in another key
    /// or in the singer's range is still that part). A target padded with extra or made-up notes no longer counts.
    /// </summary>
    internal static bool CoversWholePart(IReadOnlyList<NoteEvent> part, IReadOnlyList<GradeTargetNoteDto> target)
    {
        if (part.Count == 0 || target.Count != part.Count)
            return false;

        int? shift = null;
        foreach (var n in part)
        {
            var match = target.FirstOrDefault(t => Math.Abs(t.StartBeat - n.StartBeat) < BeatTolerance
                                                   && Math.Abs(t.DurBeats - n.DurationBeats) < BeatTolerance);
            if (match is null)
                return false;
            var d = match.PitchMidi - n.PitchMidi;
            shift ??= d;
            if (d != shift)
                return false;
        }
        return true;
    }
}
