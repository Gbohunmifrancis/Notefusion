using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Flags;
using NoteFusion.Application.Practice.Coach;
using NoteFusion.Application.Practice.Prizes;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Practice.Commands;

/// <summary>
/// A practice drill sung and marked: free for every signed-in account, a session's worth a day
/// (<see cref="PracticeRules.MarkedTakesPerDay"/>, shared with the practice modes' takes). The notes are the server's own drill, rebuilt from its id; the
/// take goes to the worker's grader (cut at the drill's length plus a few seconds) and the marked take is recorded
/// as practice, with what it earned — and any path milestone it reached — returned beside the marks. Which drill
/// comes next is read off the recorded takes (<see cref="PracticePath"/>). <see cref="LeadInSec"/> is the count-in the
/// app played before beat one: current apps send it (five seconds at most); a take without one comes from an older app,
/// which played <see cref="DrillCatalogue.LegacyLeadInBeats"/>. A season path's drill (<see cref="SeasonPaths"/>: the
/// carols, the Midnight path) is marked the same way and counts like any drill; it never moves the path, and while its
/// season is on the sixth pass earns the season's badge (Carol singer, Night Singer). A free singer's take under 50 spends a
/// heart (<see cref="PracticeHearts"/>) and at none left the take is refused before it is marked; the answer carries the
/// hearts after the take and the recorded session's id.
/// </summary>
public sealed record GradeDrillCommand(Stream Audio, string FileName, string DrillId, double? LeadInSec = null) : IRequest<Result<GradeResultDto>>;

public sealed class GradeDrillCommandHandler : IRequestHandler<GradeDrillCommand, Result<GradeResultDto>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IClientTimeZone _timeZone;
    private readonly IQuotaGate _gate;
    private readonly PracticeRecorder _recorder;
    private readonly PracticeCoaching? _coach;
    private readonly ILogger<GradeDrillCommandHandler>? _logger;

    public GradeDrillCommandHandler(
        ITranscriptionApi api, IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock,
        IClientTimeZone timeZone, IQuotaGate gate, PracticeRecorder recorder, PracticeCoaching? coach = null,
        ILogger<GradeDrillCommandHandler>? logger = null)
    {
        _coach = coach;
        _logger = logger;
        _api = api;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _timeZone = timeZone;
        _gate = gate;
        _recorder = recorder;
    }

    public async Task<Result<GradeResultDto>> Handle(GradeDrillCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        if (DrillCatalogue.Find(request.DrillId) is not { } drill)
            return PracticeErrors.DrillNotFound;
        // No app counts in for longer than the older apps' two bars, so nothing past them is a count-in.
        var leadIn = request.LeadInSec ?? drill.LegacyLeadInSeconds;
        if (!double.IsFinite(leadIn) || leadIn < 0 || leadIn > drill.LegacyLeadInSeconds + 1e-6)
            return PracticeErrors.LeadIn;

        var today = PracticeTime.LocalDate(_clock.UtcNow, PracticeTime.Resolve(_timeZone.Current));

        // Read the hearts, count, grade and record under one lock, so two takes sent at once cannot both fit under the
        // limit or both spend the last heart.
        await using var lease = await _gate.AcquireAsync(PracticeRecorder.GateKey(userId), cancellationToken);

        var (pro, created) = await PracticeHearts.AccountAsync(_db, _clock, userId, cancellationToken);
        var hearts = await PracticeHearts.ReadAsync(_db, userId, pro, created, _clock.UtcNow, cancellationToken);
        if (PracticeHearts.Refuses(hearts))
            return PracticeErrors.NoHearts(hearts.NextHeartAtUtc, _timeZone.Current);

        var used = await _db.PracticeSessions.CountAsync(
            s => s.UserId == userId && PracticeRules.DrillAllowanceKinds.Contains(s.Kind) && s.LocalDate == today, cancellationToken);
        var limit = PracticeRules.MarkedTakesPerDay;
        if (used >= limit)
            return PracticeErrors.DailyDrillLimit(limit);

        var graded = await _api.GradeAsync(
            request.Audio, request.FileName, drill.Target(leadIn), drill.MaxTakeSecondsAfter(leadIn), cancellationToken);
        if (graded.IsFailure)
            return graded.Error;

        var grade = graded.Value;
        var session = PracticeSession.Record(
            userId, PracticeKind.Drill, grade.Score, grade.Hits, grade.Near, grade.Wrong, grade.Missed,
            drill.PassageSeconds, _clock.UtcNow, today, drillId: drill.Id);
        if (PracticeHearts.Costs(session.Kind, session.Score, pro, session.CreatedAtUtc, created))
            session.MarkHeartSpent();
        var season = (await FeatureFlags.SeasonForCallerAsync(_db, _clock.UtcNow, _currentUser, cancellationToken))?.Key;
        var reward = await _recorder.RecordAsync(session, season, cancellationToken);

        // The path read again with this take on it: a milestone it reached is reported by this take alone.
        var facts = await PracticeRecorder.FactsAsync(_db, userId, cancellationToken);
        var reading = await PracticePathReader.ReadAsync(_db, userId, facts, cancellationToken);
        var reachedMilestone = reading.ReachedBy(session.Id);
        var milestone = reachedMilestone is { } reached ? PracticePathReader.Describe(reached) : null;
        var prizes = await PracticePrizeGrant.TryAsync(_db, userId, reward.Streak, reachedMilestone, _clock.UtcNow, _logger, cancellationToken);
        reward = reward with { Prizes = prizes.Granted, PrizeWaiting = prizes.Waiting };
        var coachId = _coach is null ? null
            : await _coach.KeepAsync(userId, drill.Pattern.Title, drill.Key.DohHeader(), grade, drill.Notes, cancellationToken);
        hearts = await PracticeHearts.ReadAsync(_db, userId, pro, created, _clock.UtcNow, cancellationToken);
        return grade with { Reward = reward, Milestone = milestone, CoachId = coachId, Hearts = hearts, SessionId = session.Id,
            DoubleXp = PracticeRules.DoubleXpFor(session.Kind, session.Score) };
    }
}
