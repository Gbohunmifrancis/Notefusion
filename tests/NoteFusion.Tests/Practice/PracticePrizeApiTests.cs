using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Commands;
using NoteFusion.Application.Practice.Dtos;
using NoteFusion.Application.Practice.Games;
using NoteFusion.Application.Practice.Queries;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>
/// The prizes in the API's answers: a graded take (a drill, a mode's, a game) says what it earned and a progress read
/// shows the reward track; a prize that cannot be granted never fails the take.
/// </summary>
public sealed class PracticePrizeApiTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 18);

    private static User Singer(TestHarness h)
    {
        var user = User.Create("Ada Singer", "ada@example.com", "hash", Now.AddDays(-90));
        h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    /// <summary>One practised take on each of the <paramref name="days"/> days before today.</summary>
    private static void PractisedBefore(TestHarness h, User user, int days)
    {
        for (var i = 1; i <= days; i++)
            h.Db.PracticeSessions.Add(PracticeSession.Record(
                user.Id, PracticeKind.Game, 90, 8, 0, 0, 0, 30, Now.AddDays(-i), Today.AddDays(-i), drillId: "old:" + i));
        h.Db.SaveChanges();
    }

    [Fact]
    public async Task The_take_that_reaches_day_seven_says_so()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        PractisedBefore(h, user, 6);
        var drill = PracticePath.Next(user.Id, null, PracticePath.Read(user.Id, [], _ => 0), 0).Drill;
        var handler = new GradeDrillCommandHandler(new FakeApi(), h.Db, new StubCurrentUser(user.Id), h.Clock,
            new StubClientTimeZone(), h.QuotaGate, new PracticeRecorder(h.Db));

        var result = await handler.Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var reward = result.Value.Reward!;
        Assert.Equal(7, reward.Streak);
        var prize = Assert.Single(reward.Prizes!);
        Assert.Equal(("streak-7", "transcription", 1), (prize.Key, prize.Kind, prize.Amount));
        Assert.False(reward.PrizeWaiting);
    }

    [Fact]
    public async Task A_game_take_collects_too()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        PractisedBefore(h, user, 60);
        h.Db.Plans.Add(NoteFusion.Core.Entities.Billing.Plan.Create(
            Guid.NewGuid(), NoteFusion.Application.Referrals.ReferralRewards.ProGiftPlanCode, "NoteFusion Pro (Monthly)", 750_000, "NGN",
            NoteFusion.Core.Enums.BillingInterval.Monthly));
        h.Db.SaveChanges();

        var result = await Grade(h, user, h.Db).Handle(await AllRight(h, user), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(61, result.Value.Reward!.Streak);
        Assert.Equal(new[] { "streak-14", "streak-30", "streak-60", "streak-7" }, result.Value.Reward.Prizes!.Select(p => p.Key).Order());
            }

    [Fact]
    public async Task A_failing_prize_grant_still_answers_the_take()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        PractisedBefore(h, user, 6);
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>(h.Options).AddInterceptors(new ThrowOnPrize()).Options);

        var result = await Grade(h, user, db).Handle(await AllRight(h, user), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.True(result.Value.Counted);
        Assert.Empty(result.Value.Reward!.Prizes!);
        Assert.Empty(h.Db.PracticePrizes);
    }

    [Fact]
    public async Task Progress_shows_the_track_with_days_to_the_next_prize()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        PractisedBefore(h, user, 4);
        h.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Game, 90, 8, 0, 0, 0, 30, Now, Today, drillId: "today"));
        h.Db.SaveChanges();

        var progress = (await new GetPracticeProgressQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, new StubClientTimeZone())
            .Handle(new GetPracticeProgressQuery(), default)).Value;

        Assert.Equal(5, progress.Streak.Current);
        var track = progress.Prizes!;
        Assert.Equal(2, track.DaysToNext);
        Assert.Equal("transcription", track.NextKind);
        Assert.Equal(0, track.UnusedTranscriptions);
        Assert.Equal(new[] { "next", "ahead", "ahead", "ahead" }, track.Steps.Select(s => s.State));
    }

    [Fact]
    public void The_progress_answer_carries_its_prizes_in_camel_case()
    {
        var track = new PrizeTrackDto([new PrizeStepDto("streak-7", 7, "transcription", 1, "next")], 2, "transcription", 1, false);
        var json = JsonSerializer.Serialize(track, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"steps\":[{\"key\":\"streak-7\",\"day\":7,\"kind\":\"transcription\",\"amount\":1,\"state\":\"next\"}]", json);
        Assert.Contains("\"daysToNext\":2", json);
        Assert.Contains("\"unusedTranscriptions\":1", json);
        Assert.Contains("\"waiting\":false", json);
    }

    private static async Task<GradePracticeGameCommand> AllRight(TestHarness h, User user)
    {
        var deal = (await new GetPracticeGameQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, new StubClientTimeZone())
            .Handle(new GetPracticeGameQuery(PracticeGames.Hymn), default)).Value;
        return new GradePracticeGameCommand(deal.DealId, deal.Rounds.Select(r => (string?)r.Answer).ToList(), 40);
    }

    private static GradePracticeGameCommandHandler Grade(TestHarness h, User user, IApplicationDbContext db)
        => new(db, new StubCurrentUser(user.Id), h.Clock, new StubClientTimeZone(), h.QuotaGate, new PracticeRecorder(db));

    private sealed class ThrowOnPrize : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<PracticePrize>().Any(e => e.State == EntityState.Added))
                throw new InvalidOperationException("prize store down");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class FakeApi : ITranscriptionApi
    {
        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => Task.FromResult(Result.Success(new GradeResultDto(90, target.Notes.Count, 0, 0, 0, 3.0, 0.1, 0, "Good.",
                target.Notes.Select((n, i) => new GradeNoteDto(i, n.PitchMidi, n.PitchMidi, 3.0, "hit")).ToList())));

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result.Success(1));
    }
}
