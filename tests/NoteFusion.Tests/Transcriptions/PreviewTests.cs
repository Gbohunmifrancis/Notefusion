using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Preview;
using NoteFusion.Application.Preview.Commands;
using NoteFusion.Application.Preview.Queries;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// The website's try-it-free preview: anonymous, thirty seconds, one per browser, handed over
/// as a free account would see it, and claimable by the account it turns into.
/// </summary>
public class PreviewTests
{
    private static readonly DateTime Now = new(2026, 8, 19, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_preview_is_capped_at_thirty_seconds_and_recorded_against_the_browser()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var result = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(PreviewLimits.Seconds, api.LastOptions!.MaxSeconds);
        Assert.Equal(TranscribePriority.Preview, api.LastOptions.Priority);   // behind every account's job
        var row = Assert.Single(h.Db.PreviewJobs);
        Assert.Equal(result.Value, row.JobId);
        Assert.Equal("browser-a", row.DeviceFingerprint);
        Assert.Equal("upload", row.Kind);
    }

    [Fact]
    public async Task A_browser_gets_one_preview_ever_then_is_asked_to_sign_up()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        Assert.True((await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);

        var refused = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        var other = await Upload(h, api, "browser-b").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);

        Assert.Equal("PREVIEW_LIMIT_REACHED", refused.Error.Code);
        Assert.True(other.IsSuccess);

        // It does not come back tomorrow: five a day, renewed daily, was a free tier with no end.
        h.Clock.UtcNow = Now.AddDays(30);
        Assert.Equal("PREVIEW_LIMIT_REACHED",
            (await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).Error.Code);
    }

    [Fact]
    public async Task A_preview_that_failed_is_not_the_browsers_one_but_one_still_running_holds_it()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        Assert.True((await Link(h, api).Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ"), default)).IsSuccess);

        // Still running: it holds the browser's preview, so a second cannot start beside it.
        Assert.Equal("PREVIEW_LIMIT_REACHED",
            (await Link(h, api).Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ"), default)).Error.Code);

        // YouTube refused the song: the preview failed, and the browser may try again.
        Assert.True(h.Db.PreviewJobs.Single().Complete(succeeded: false, null, Now));
        await h.Db.SaveChangesAsync();
        Assert.True((await Link(h, api).Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ"), default)).IsSuccess);

        // One that came back is the browser's one, for good.
        Assert.True(h.Db.PreviewJobs.OrderBy(p => p.CreatedAtUtc).ToList()[^1].Complete(succeeded: true, null, Now));
        await h.Db.SaveChangesAsync();
        Assert.Equal("PREVIEW_LIMIT_REACHED",
            (await Link(h, api).Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ"), default)).Error.Code);
    }

    [Fact]
    public async Task A_request_with_no_browser_id_is_refused()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        // The website always sends one; without it the only ceiling left was the address's.
        var result = await new SubmitPreviewCommandHandler(api, h.Db, h.Clock, new StubDeviceFingerprint(null), h.ClientIp, h.Activity(), h.QuotaGate)
            .Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);

        Assert.Equal("PREVIEW_LIMIT_REACHED", result.Error.Code);
        Assert.Null(api.LastOptions);
    }

    [Fact]
    public async Task Signing_out_is_not_a_way_back_to_free_previews()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        var user = User.Create("Ada", "ada@example.com", h.Hasher.Hash("password123"), Now);
        h.Db.Users.Add(user);
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("account-job", user.Id, Now.AddDays(-1), "browser-a"));
        h.Db.SaveChanges();

        var result = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);

        Assert.Equal("PREVIEW_LIMIT_REACHED", result.Error.Code);
        Assert.Contains("Sign in", result.Error.Message);
    }

    [Fact]
    public async Task An_address_is_capped_for_the_day_whatever_browsers_it_claims()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        h.ClientIp.Current = "102.89.1.1";
        for (var i = 0; i < PreviewLimits.PerAddressPerDay; i++)
        {
            Assert.True((await Upload(h, api, $"browser-{i}").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
            await Settle(h);   // one after another, as a row of visitors on one Wi-Fi come
        }

        // A cleared browser id is a new browser; the address it comes from is not.
        var refused = await Upload(h, api, "browser-new").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);

        Assert.Equal("PREVIEW_LIMIT_REACHED", refused.Error.Code);
    }

    [Fact]
    public async Task A_whole_ipv6_block_is_one_address_however_many_addresses_it_sends_from()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        for (var i = 0; i < PreviewLimits.PerAddressPerDay; i++)
        {
            h.ClientIp.Current = $"2001:db8:1:2::{i + 1:x}";
            Assert.True((await Upload(h, api, $"browser-{i}").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
            await Settle(h);
        }

        // One subscriber is handed the whole /64: a new address inside it is the same visitor.
        h.ClientIp.Current = "2001:db8:1:2:ffff::9";
        Assert.Equal("PREVIEW_LIMIT_REACHED",
            (await Upload(h, api, "browser-new").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).Error.Code);
        // The next block along is someone else.
        h.ClientIp.Current = "2001:db8:1:3::1";
        Assert.True((await Upload(h, api, "browser-other").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
    }

    [Fact]
    public async Task Visitors_previews_are_capped_together_so_they_never_crowd_out_the_accounts()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        for (var i = 0; i < PreviewLimits.MaxInFlight; i++)
        {
            h.ClientIp.Current = $"102.89.1.{i}";
            Assert.True((await Upload(h, api, $"browser-{i}").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
        }

        // The next visitor is entitled to a preview, but eight are already waiting or running.
        h.ClientIp.Current = "102.89.2.1";
        var busy = await Upload(h, api, "browser-late").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        Assert.Equal("PREVIEW_BUSY", busy.Error.Code);
        Assert.Equal(ErrorType.Network, busy.Error.Type);   // not had: the client keeps the take and may send it again
        Assert.Contains("free account", busy.Error.Message);
        Assert.Equal(PreviewLimits.MaxInFlight, h.Db.PreviewJobs.Count());   // and nothing was recorded against the browser
        Assert.Equal("PREVIEW_BUSY",
            (await Link(h, api, "browser-late").Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ"), default)).Error.Code);

        // One finishes: there is room again.
        h.Db.PreviewJobs.OrderBy(p => p.CreatedAtUtc).First().Complete(succeeded: true, null, Now);
        await h.Db.SaveChangesAsync();
        Assert.True((await Upload(h, api, "browser-late").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
    }

    [Fact]
    public async Task One_address_may_have_two_previews_going_at_once_and_no_more()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        h.ClientIp.Current = "102.89.1.1";
        for (var i = 0; i < PreviewLimits.MaxInFlightPerAddress; i++)
            Assert.True((await Upload(h, api, $"browser-{i}").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);

        Assert.Equal("PREVIEW_BUSY",
            (await Upload(h, api, "browser-third").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).Error.Code);

        // Another address is untouched by it...
        h.ClientIp.Current = "41.58.7.7";
        Assert.True((await Upload(h, api, "browser-elsewhere").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);

        // ...and a row that somehow never settled stops holding its place after an hour.
        h.ClientIp.Current = "102.89.1.1";
        h.Clock.UtcNow = Now + PreviewLimits.InFlightFor + TimeSpan.FromMinutes(1);
        Assert.True((await Upload(h, api, "browser-third").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
    }

    /// <summary>Marks every preview still running as finished, as the worker's webhook does.</summary>
    private static async Task Settle(TestHarness h)
    {
        foreach (var running in h.Db.PreviewJobs.Where(p => p.CompletedAtUtc == null).ToList())
            running.Complete(succeeded: true, null, h.Clock.UtcNow);
        await h.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_link_preview_goes_through_the_link_route_with_the_same_cap()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var bad = await Link(h, api).Handle(new SubmitPreviewLinkCommand("not a link"), default);
        // A link that is not a song is the worker's to turn away.
        var channel = await Link(h, new FakeApi { RefusesLink = TranscriptionErrors.InvalidLink })
            .Handle(new SubmitPreviewLinkCommand("https://www.youtube.com/@RickAstleyYT"), default);
        var ok = await Link(h, api).Handle(new SubmitPreviewLinkCommand("Check this out https://youtu.be/dQw4w9WgXcQ."), default);

        Assert.Equal("TRANS_INVALID_LINK", bad.Error.Code);
        Assert.Equal("TRANS_INVALID_LINK", channel.Error.Code);
        Assert.True(ok.IsSuccess);
        // Only the link goes to the worker, without the words around it or the sentence's full stop.
        Assert.Equal("https://youtu.be/dQw4w9WgXcQ", api.LastLink);
        Assert.Equal(PreviewLimits.Seconds, api.LastOptions!.MaxSeconds);
        Assert.Equal("link", h.Db.PreviewJobs.Single().Kind);
    }

    [Fact]
    public async Task Polling_strips_the_pro_half_marks_completion_and_refuses_a_job_that_is_not_a_preview()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var submitted = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);

        var poll = await new GetPreviewJobQueryHandler(api, h.Db, h.Clock).Handle(new GetPreviewJobQuery(submitted.Value), default);
        var stranger = await new GetPreviewJobQueryHandler(api, h.Db, h.Clock).Handle(new GetPreviewJobQuery("job-of-someone-else"), default);

        Assert.True(poll.IsSuccess);
        Assert.Equal(string.Empty, poll.Value.Result!.MidiBase64);
        Assert.Null(poll.Value.Result.Parts);
        Assert.Equal(3, poll.Value.Result.Notes.Count); // the notes, solfa and staff are theirs to read
        Assert.Equal("TRANS_JOB_NOT_FOUND", stranger.Error.Code);
        var row = h.Db.PreviewJobs.Single();
        Assert.True(row.Succeeded);
        Assert.Equal(Now, row.CompletedAtUtc);
        Assert.Equal("Way Maker", row.SourceTitle);
    }

    [Fact]
    public async Task A_new_account_claims_its_preview_once()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        var submitted = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        var user = User.Create("Ada", "ada@example.com", h.Hasher.Hash("password123"), Now);
        var other = User.Create("Bob", "bob@example.com", h.Hasher.Hash("password123"), Now);
        h.Db.Users.AddRange(user, other);
        h.Db.SaveChanges();

        var first = await new ClaimPreviewCommandHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing).Handle(new ClaimPreviewCommand(submitted.Value), default);
        var second = await new ClaimPreviewCommandHandler(h.Db, new StubCurrentUser(other.Id), h.Clock, h.QuotaGate, h.Backing).Handle(new ClaimPreviewCommand(submitted.Value), default);
        var unknown = await new ClaimPreviewCommandHandler(h.Db, new StubCurrentUser(other.Id), h.Clock, h.QuotaGate, h.Backing).Handle(new ClaimPreviewCommand("old-tab"), default);

        Assert.True(first.IsSuccess && second.IsSuccess && unknown.IsSuccess);
        Assert.Equal(user.Id, h.Db.PreviewJobs.Single().ClaimedByUserId);
    }

    [Fact]
    public async Task A_previews_mode_and_keyboard_transpose_reach_the_worker()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var upload = await Upload(h, api, "browser-a")
            .Handle(new SubmitPreviewCommand(Stream.Null, "keys.webm", Mode: TranscriptionMode.Chords, KeyboardTranspose: -4), default);
        Assert.True(upload.IsSuccess);
        Assert.Equal(TranscriptionMode.Chords, api.LastOptions!.Mode);
        Assert.Equal(-4, api.LastOptions.KeyboardTranspose);
        Assert.Equal(PreviewLimits.Seconds, api.LastOptions.MaxSeconds);

        var link = await Link(h, api, "browser-b").Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ", KeyboardTranspose: 3), default);
        Assert.True(link.IsSuccess);
        Assert.Equal(3, api.LastOptions!.KeyboardTranspose);

        // A plain hum sends the defaults the worker already assumes.
        await Upload(h, api, "browser-c").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        Assert.Equal(TranscriptionMode.Melody, api.LastOptions!.Mode);
        Assert.Equal(0, api.LastOptions.KeyboardTranspose);
    }

    [Fact]
    public async Task A_transpose_setting_no_keyboard_has_is_refused_before_a_preview_is_spent()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var upload = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "keys.webm", KeyboardTranspose: 12), default);
        var link = await Link(h, api).Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ", KeyboardTranspose: -12), default);

        Assert.Equal("TRANS_INVALID_KEYBOARD_TRANSPOSE", upload.Error.Code);
        Assert.Equal("TRANS_INVALID_KEYBOARD_TRANSPOSE", link.Error.Code);
        Assert.Null(api.LastOptions);
        Assert.Empty(h.Db.PreviewJobs);
    }

    [Fact]
    public async Task A_previews_beats_in_a_bar_reach_the_worker_and_not_sure_sends_none()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        Assert.True((await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hymn.webm", TimeSignature: "3/4"), default)).IsSuccess);
        Assert.Equal("3/4", api.LastOptions!.TimeSignature);

        Assert.True((await Link(h, api, "browser-b").Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ", StartSeconds: 10, EndSeconds: 40, TimeSignature: "6/8"), default)).IsSuccess);
        Assert.Equal("6/8", api.LastOptions!.TimeSignature);
        Assert.Equal(10, api.LastOptions.StartSeconds);

        Assert.True((await Upload(h, api, "browser-c").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default)).IsSuccess);
        Assert.Null(api.LastOptions!.TimeSignature);
    }

    [Fact]
    public async Task A_preview_with_a_meter_outside_the_list_is_refused_before_it_is_spent()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var upload = await Upload(h, api, "browser-a").Handle(new SubmitPreviewCommand(Stream.Null, "hymn.webm", TimeSignature: "7/8"), default);
        var link = await Link(h, api).Handle(new SubmitPreviewLinkCommand("https://youtu.be/dQw4w9WgXcQ", TimeSignature: "waltz"), default);

        Assert.Equal("TRANS_INVALID_TIME_SIGNATURE", upload.Error.Code);
        Assert.Equal("TRANS_INVALID_TIME_SIGNATURE", link.Error.Code);
        Assert.Null(api.LastOptions);
        Assert.Empty(h.Db.PreviewJobs);
    }

    private static SubmitPreviewCommandHandler Upload(TestHarness h, FakeApi api, string device)
        => new(api, h.Db, h.Clock, new StubDeviceFingerprint(device), h.ClientIp, h.Activity(), h.QuotaGate);

    private static SubmitPreviewLinkCommandHandler Link(TestHarness h, FakeApi api, string device = "browser-a")
        => new(api, h.Db, h.Clock, new StubDeviceFingerprint(device), h.ClientIp, h.Activity(), h.QuotaGate);

    private sealed class FakeApi : ITranscriptionApi
    {
        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => Task.FromResult(Result<HarmonyDto>.Success(new HarmonyDto(null, null)));

        private int _next;
        public TranscriptionStatus Status { get; set; } = TranscriptionStatus.Pending;
        public TranscribeOptions? LastOptions { get; private set; }
        public string? LastLink { get; private set; }
        /// <summary>The worker's refusal of the link (its <c>provider_of</c> is the one judge of a song link).</summary>
        public Error? RefusesLink { get; init; }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            LastOptions = options;
            return Task.FromResult(Result<string>.Success($"preview-{++_next}"));
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default) => SubmitAsync(score, fileName, options, ct);

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
        {
            LastLink = url;
            return RefusesLink is { } refusal ? Task.FromResult(Result.Failure<string>(refusal)) : SubmitAsync(Stream.Null, url, options, ct);
        }

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
        {
            var source = new SourceDto("youtube", "https://youtu.be/abc", "Way Maker", "Sinach", null);
            var parts = new Dictionary<string, PartDto> { ["bass"] = new PartDto([], []) };
            var result = Status == TranscriptionStatus.Done
                ? new TranscriptionResultDto("C major", 0.9, 100, "4/4", "<score/>", "TVRoZA==",
                    [new(60, 0, 1, 1, "d", "", 0.9), new(64, 1, 1, 3, "m", "", 0.9), new(67, 2, 1, 5, "s", "", 0.9)],
                    ["Doh is C", "| d m s |"], 0.9, Source: source, Truncated: true, SongDurationSec: 200, Parts: parts, PartsMusicXml: "<satb/>")
                : null;
            return Task.FromResult(Result<TranscriptionJobDto>.Success(new TranscriptionJobDto(jobId, Status, Status == TranscriptionStatus.Done ? 1 : 0.3, result, null, null, source)));
        }

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => Task.FromResult(RefusesLink is { } refusal
                ? Result.Failure<SourceDto>(refusal)
                : Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null)));

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
