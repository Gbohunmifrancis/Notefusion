using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Infrastructure.Ai;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// A solfa page is read by our own reader on the worker first; Claude only when ours is unsure or cannot answer, and
/// Claude is set up. Unsure with no Claude, ours is taken (the job always comes back to be checked).
/// </summary>
public sealed class SolfaPageReaderTests
{
    private const string ClaudeJson =
        """{"notation":"solfa","title":"From Claude","doh":"G","beatsPerBar":3,"pickupBeats":0,"notes":[{"syllable":"d","octave":0,"beats":1}],"words":"","unclear":""}""";

    // A real picture: Claude's reader refuses one it cannot open.
    private static readonly byte[] Png = MakePng();

    private static byte[] MakePng()
    {
        using var bitmap = new SkiaSharp.SKBitmap(40, 30);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        return image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static SolfaPageRead Ours(string title = "Ours") =>
        new("solfa", title, "F", 4, 0, [new("d", 0, 1), new("r", 0, 1)], "", "");

    [Fact]
    public async Task A_sure_reading_of_ours_is_taken_and_Claude_is_not_asked()
    {
        var claude = new FakeClaude(ClaudeJson);
        var read = await Reader(new FakeWorker(Ours(), 0.93), claude).ReadAsync(Png, "page.png", default);

        Assert.Equal("Ours", read.Value.Title);
        Assert.Equal(0.93, read.Value.ReaderConfidence);   // the sheet says how sure our reader was
        Assert.Empty(claude.Asks);
    }

    [Fact]
    public async Task An_unsure_reading_asks_Claude_when_Claude_is_set_up()
    {
        var claude = new FakeClaude(ClaudeJson);
        var read = await Reader(new FakeWorker(Ours(), 0.5), claude).ReadAsync(Png, "page.png", default);

        Assert.Equal("From Claude", read.Value.Title);
        Assert.Null(read.Value.ReaderConfidence);   // Claude gives none
        Assert.Single(claude.Asks);
    }

    [Fact]
    public async Task An_unsure_reading_is_taken_when_Claude_is_off_or_fails()
    {
        var off = await Reader(new FakeWorker(Ours(), 0.5), new FakeClaude(ClaudeJson, ready: false)).ReadAsync(Png, "page.png", default);
        var failing = await Reader(new FakeWorker(Ours(), 0.5), new FakeClaude(_ => AiErrors.Failed("no"))).ReadAsync(Png, "page.png", default);

        Assert.Equal(("Ours", 0.5), (off.Value.Title, off.Value.ReaderConfidence));
        Assert.Equal(("Ours", 0.5), (failing.Value.Title, failing.Value.ReaderConfidence));
    }

    [Fact]
    public async Task A_worker_that_cannot_answer_hands_the_page_to_Claude_or_says_so()
    {
        var claude = new FakeClaude(ClaudeJson);
        var asked = await Reader(new FakeWorker(null, 0), claude).ReadAsync(Png, "page.png", default);
        var off = await Reader(new FakeWorker(null, 0), new FakeClaude(ClaudeJson, ready: false)).ReadAsync(Png, "page.png", default);

        Assert.Equal("From Claude", asked.Value.Title);
        Assert.Equal("TRANS_SOLFA_READER_UNAVAILABLE", off.Error.Code);
    }

    [Fact]
    public async Task The_claude_setting_reads_with_Claude_alone()
    {
        var worker = new FakeWorker(Ours(), 0.99);
        var read = await Reader(worker, new FakeClaude(ClaudeJson), "claude").ReadAsync(Png, "page.png", default);

        Assert.Equal("From Claude", read.Value.Title);
        Assert.Equal(0, worker.Calls);
    }

    [Fact]
    public async Task The_workers_answer_is_read_as_Claudes_with_its_confidence()
    {
        var handler = new StubHttpMessageHandler((request, _) => StubHttpMessageHandler.Respond(HttpStatusCode.OK,
            """{"notation":"solfa","title":"Sweet Hour","doh":"Eb","beatsPerBar":3,"pickupBeats":0,"notes":[{"syllable":"rest","octave":0,"beats":2.5},{"syllable":"d","octave":0,"beats":0.5},{"syllable":"m","octave":1,"beats":1}],"words":"Sweet hour","unclear":"","confidence":0.87}"""));
        ISolfaPageWorker client = new TranscriptionApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        var read = await client.ReadSolfaPageAsync([1, 2, 3], "hymn.png", default);

        Assert.Equal("/v1/solfa/read", handler.Requests[0].Uri!.AbsolutePath);
        Assert.Contains("filename=hymn.png", handler.Requests[0].Body);
        Assert.Equal(0.87, read.Value.Confidence);
        // The blank beats before the pickup are no rests: tidied as Claude's reading is.
        Assert.Equal((0.5, 2), (read.Value.Read.PickupBeats, read.Value.Read.Notes.Count));
        Assert.Equal(("m", 1), (read.Value.Read.Notes[1].Syllable, read.Value.Read.Notes[1].Octave));
    }

    [Fact]
    public async Task A_worker_refusal_is_the_readers_own_sentence()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.ServiceUnavailable, """{"detail":"The page reader's model is not installed."}""");
        ISolfaPageWorker client = new TranscriptionApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        var read = await client.ReadSolfaPageAsync([1], "page.jpg", default);

        Assert.Equal("TRANS_SOLFA_READER_UNAVAILABLE", read.Error.Code);
        Assert.DoesNotContain("model", read.Error.Message);
    }

    private static SolfaPageReader Reader(FakeWorker worker, FakeClaude claude, string mode = "own") => new(
        worker, new ClaudeSolfaPageReader(claude), claude,
        Options.Create(new SolfaPageReaderOptions { Reader = mode }), NullLogger<SolfaPageReader>.Instance);

    private sealed class FakeWorker(SolfaPageRead? read, double confidence) : ISolfaPageWorker
    {
        public int Calls { get; private set; }

        public Task<Result<WorkerSolfaPageRead>> ReadSolfaPageAsync(byte[] file, string fileName, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(read is null
                ? Result.Failure<WorkerSolfaPageRead>(SolfaPageErrors.ReaderUnavailable)
                : Result.Success(new WorkerSolfaPageRead(read, confidence)));
        }
    }
}
