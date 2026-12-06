using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// Pro's Trim: an upload or a mic take sent again with only its clean part read (<c>startSeconds</c>/<c>endSeconds</c> on
/// <c>POST /api/transcriptions</c>). Pro's alone (<c>PRO_REQUIRED_TRIM</c>, 403), checked like the worker checks it
/// (<see cref="TrimWindow"/>), passed on as <c>start_seconds</c>/<c>end_seconds</c>, and a new job like any other: its own
/// Idempotency-Key, and charged as its kind is (a hummed take free on Pro, a song a song credit).
/// </summary>
public class TrimTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(0d, 30d, true)]
    [InlineData(12.5d, 40d, true)]
    [InlineData(null, 30d, true)]
    [InlineData(0d, 900d, true)]
    [InlineData(5d, 7d, false)]   // two seconds is not enough
    [InlineData(10d, 5d, false)]  // ends before it starts
    [InlineData(-1d, 10d, false)] // before the recording
    [InlineData(5d, null, false)] // a start needs an end
    [InlineData(0d, 901d, false)] // longer than fifteen minutes
    [InlineData(double.NaN, 10d, false)]
    public void The_window_rule_is_the_workers(double? start, double? end, bool ok)
        => Assert.Equal(ok, TrimWindow.Problem(start, end) is null);

    [Fact]
    public async Task A_free_account_is_refused_trim_with_its_own_code_and_nothing_is_sent()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h);
        var api = new Worker();

        var refused = await Submit(h, ada, api, 2, 9);

        Assert.True(refused.IsFailure);
        Assert.Equal("PRO_REQUIRED_TRIM", refused.Error.Code);
        Assert.Equal(ErrorType.Forbidden, refused.Error.Type);
        Assert.Equal(0, api.Submits);
        Assert.Empty(h.Db.TranscriptionJobs.Where(j => !j.IsTrial));
    }

    [Fact]
    public async Task A_pro_members_trim_goes_to_the_worker_with_its_window_as_a_new_free_job()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h);
        GoPro(h, ada);
        var api = new Worker();

        var first = await Submit(h, ada, api, null, null, sendAs: "take-1");
        var trimmed = await Submit(h, ada, api, 2.5, 9, sendAs: "take-1.trim-2.5-9");

        Assert.True(trimmed.IsSuccess);
        Assert.NotEqual(first.Value, trimmed.Value);
        Assert.Equal(2, api.Submits);
        Assert.Null(api.Options[0].StartSeconds);
        Assert.Equal(2.5, api.Options[1].StartSeconds);
        Assert.Equal(9, api.Options[1].EndSeconds);
        Assert.Equal(TranscribePriority.High, api.Options[1].Priority);
        var row = h.Db.TranscriptionJobs.Single(j => j.JobId == trimmed.Value);
        Assert.Equal("take-1.trim-2.5-9", row.IdempotencyKey);
        Assert.False(row.PaidByCredit);
        Assert.Equal(TranscriptionJobKind.Upload, row.Kind);

        // Sent again under the same key (the answer was lost): the same job, never a second.
        var repeat = await Submit(h, ada, api, 2.5, 9, sendAs: "take-1.trim-2.5-9");
        Assert.Equal(trimmed.Value, repeat.Value);
        Assert.Equal(2, api.Submits);
    }

    [Fact]
    public async Task A_trimmed_song_is_a_song_and_spends_a_song_credit()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h);
        GoPro(h, ada);
        var api = new Worker();

        var trimmed = await Submit(h, ada, api, 0, 30, separate: true);

        Assert.True(trimmed.IsSuccess);
        Assert.Equal(TranscriptionJobKind.Song, h.Db.TranscriptionJobs.Single(j => j.JobId == trimmed.Value).Kind);
        Assert.Equal(0, api.Options[0].StartSeconds);
        Assert.Equal(30, api.Options[0].EndSeconds);
    }

    [Fact]
    public async Task A_bad_window_or_a_page_is_refused_before_anything_is_counted()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h);
        GoPro(h, ada);
        var api = new Worker();

        Assert.Equal("TRANS_INVALID_TRIM", (await Submit(h, ada, api, 4, 5)).Error.Code);
        Assert.Equal("TRANS_INVALID_TRIM", (await Submit(h, ada, api, 0, 1000)).Error.Code);
        Assert.Equal("TRANS_INVALID_TRIM", (await Submit(h, ada, api, 0, 10, file: "page.jpg")).Error.Code);
        Assert.Equal(0, api.Submits);
    }

    [Fact]
    public async Task The_client_sends_the_window_to_the_upload_endpoint()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.Accepted, """{"jobId":"j-1"}""");
        var client = new TranscriptionApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://worker/") },
            new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        var sent = await client.SubmitAsync(new MemoryStream([1, 2, 3]), "take.m4a",
            new TranscribeOptions { StartSeconds = 2.5, EndSeconds = 9, MaxSeconds = 360 });

        Assert.Equal("j-1", sent.Value);
        var body = handler.Requests.Single().Body;
        Assert.Contains("name=start_seconds", body);
        Assert.Contains("2.5", body);
        Assert.Contains("name=end_seconds", body);
    }

    private static User Seed(TestHarness h)
    {
        var user = User.Create("Ada Obi", "ada@example.com", h.Hasher.Hash("password123"), Now.AddDays(-30));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        TrialFixtures.SpendTrial(h, user.Id);
        return user;
    }

    private static void GoPro(TestHarness h, User user)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "NoteFusion Pro", 499, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(
            user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-3), Now.AddDays(27), "prov-sub-1", Now.AddDays(-3)));
        h.Db.SaveChanges();
    }

    private static Task<Result<string>> Submit(TestHarness h, User user, Worker api, double? start, double? end,
        string? sendAs = null, bool separate = false, string file = "take.m4a")
        => new SubmitTranscriptionCommandHandler(
                api, h.Db, new StubCurrentUser(user.Id), h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                h.DeviceRegister, h.Activity(user.Id), h.QuotaGate)
            .Handle(new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), file, TranscriptionMode.Melody, null, null,
                Separate: separate, IdempotencyKey: sendAs, StartSeconds: start, EndSeconds: end), CancellationToken.None);

    private sealed class Worker : ITranscriptionApi
    {
        public int Submits { get; private set; }
        public List<TranscribeOptions> Options { get; } = [];

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            Submits++;
            Options.Add(options);
            return Task.FromResult(Result<string>.Success($"job-{Submits}"));
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(score, fileName, options, ct);

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
