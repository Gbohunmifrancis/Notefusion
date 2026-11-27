using NoteFusion.Application.Library;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Ai;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>A photo of tonic solfa: Claude's reading written as a score, and what the worker is sent.</summary>
public sealed class SolfaPageTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);

    // Amazing Grace's opening as a hymn book prints it: Doh is G, 3/4, a one-beat pickup.
    private static SolfaPageRead Grace(string notation = "solfa", string doh = "G") => new(
        notation, "Amazing Grace", doh, 3, 1,
        [
            new("s", -1, 1), new("d", 0, 2), new("m", 0, 0.5), new("d", 0, 0.5), new("m", 0, 2), new("r", 0, 1),
            new("d", 0, 2), new("l", -1, 1), new("s", -1, 2), new("rest", 0, 1),
        ],
        "Amazing grace, how sweet the sound", "");

    [Fact]
    public void A_page_is_written_on_its_doh_with_its_pickup_its_lengths_and_every_accidental_its_own()
    {
        var file = SolfaScore.Write(Grace()).Value;

        Assert.Equal(("G", "3/4", 9), (file.Doh, file.TimeSignature, file.Notes));
        Assert.Equal("Amazing grace, how sweet the sound", file.Words);
        // s, (D4) | d (G4) m d m r | d l, s, : around middle C, a quarter a beat, the pickup a two-beat rest before it.
        Assert.Contains("M:3/4\nL:1/4\nK:C\n", file.Abc);
        Assert.Contains("z2 =D =G2 =B1/2 =G1/2 =B2 =A =G2 =E =D2 z |]", file.Abc);
        Assert.StartsWith("X:1\nT:Amazing Grace\n", file.Abc);
    }

    [Theory]
    [InlineData("G", "G", 7)]
    [InlineData("Bb", "Bb", 10)]
    [InlineData("B♭", "Bb", 10)]
    [InlineData("E flat", "Eb", 3)]
    [InlineData("F♯", "F#", 6)]
    [InlineData("Doh is D", "D", 2)]
    [InlineData("c", "C", 0)]
    public void The_doh_is_read_as_the_key_signature_spells_it(string text, string name, int pc)
        => Assert.Equal((name, pc), SolfaScore.DohKey(text));

    [Theory]
    [InlineData("")]
    [InlineData("H")]
    [InlineData("?")]
    public void A_page_without_a_doh_has_none(string text) => Assert.Null(SolfaScore.DohKey(text));

    [Fact]
    public void Chromatics_are_named_for_where_they_go_and_octaves_and_lengths_are_written_as_abc_has_them()
    {
        Assert.Equal((1, 1, 6, 6, 8, 8, 10, 10), (SolfaScore.Semitones["de"], SolfaScore.Semitones["ra"], SolfaScore.Semitones["fe"],
            SolfaScore.Semitones["sa"], SolfaScore.Semitones["se"], SolfaScore.Semitones["la"], SolfaScore.Semitones["ta"], SolfaScore.Semitones["le"]));
        Assert.Equal(("=C", "=c", "^c'", "=B,", "^G,,"), (SolfaScore.Note(60), SolfaScore.Note(72), SolfaScore.Note(85), SolfaScore.Note(59), SolfaScore.Note(44)));
        Assert.Equal(("", "2", "1/2", "3/4", "1/3", "3/2"), (SolfaScore.Length(1), SolfaScore.Length(2), SolfaScore.Length(0.5), SolfaScore.Length(0.75),
            SolfaScore.Length(1.0 / 3), SolfaScore.Length(1.5)));
    }

    [Fact]
    public void A_page_that_is_not_solfa_has_no_doh_or_almost_no_notes_is_refused_in_plain_words()
    {
        Assert.Equal("TRANS_NOT_SOLFA", SolfaScore.Write(Grace("none")).Error.Code);
        Assert.Equal("TRANS_SOLFA_NO_DOH", SolfaScore.Write(Grace(doh: "")).Error.Code);
        Assert.Equal("TRANS_SOLFA_TOO_FEW", SolfaScore.Write(Grace() with { Notes = [new("d", 0, 1), new("r", 0, 1), new("x", 0, 1)] }).Error.Code);
        // A title cannot add an ABC field.
        Assert.DoesNotContain("\nK:G", SolfaScore.Write(Grace() with { Title = "Grace\nK:G % sneaky" }).Value.Abc);
    }

    [Fact]
    public void Claudes_answer_is_read_as_a_page()
    {
        var read = SolfaPageRead.Parse("""{"notation":"solfa","title":"T","doh":"F","beatsPerBar":4,"pickupBeats":0,"notes":[{"syllable":"d","octave":0,"beats":1}],"words":"","unclear":""}""");
        Assert.Equal(("solfa", "F", 4, 1), (read!.Notation, read.Doh, read.BeatsPerBar, read.Notes.Count));
        Assert.Null(SolfaPageRead.Parse("not json"));
        var schema = SolfaReaderPrompt.Schema();
        Assert.False((bool)schema["additionalProperties"]!);
        Assert.Contains("Curwen", SolfaReaderPrompt.System);
    }

    private static string Page(int beatsPerBar, double pickup, string notes)
        => $$"""{"notation":"solfa","title":"T","doh":"D","beatsPerBar":{{beatsPerBar}},"pickupBeats":{{pickup}},"notes":[{{notes}}],"words":"","unclear":""}""";

    private static string N(string syllable, double beats) => $$"""{"syllable":"{{syllable}}","octave":0,"beats":{{beats}}}""";

    [Theory]
    // |   :   :   : m . f | s ...   in 4/4, the blanks read as three rests and no pickup: a one-beat pickup.
    [InlineData(4, 0, 3, 1)]
    // The blanks read as rests and also counted as the pickup (3): still a one-beat pickup.
    [InlineData(4, 3, 3, 1)]
    // |   :   :   :   : d : - | d ...   in 6/4, four beats of blanks as one rest: a two-beat pickup.
    [InlineData(6, 0, 4, 2)]
    // A whole bar of rest before the tune is no pickup.
    [InlineData(4, 0, 4, 0)]
    public void Blank_beats_before_the_first_note_are_the_pickup_not_rests(int bar, double pickup, double blanks, double expected)
    {
        var read = SolfaPageRead.Parse(Page(bar, pickup, string.Join(',', N("rest", blanks), N("m", 0.5), N("f", 0.5), N("s", 1), N("d", 2), N("rest", 1))))!;

        Assert.Equal(expected, read.PickupBeats);
        Assert.Equal(["m", "f", "s", "d"], read.Notes.Select(n => n.Syllable));   // and the last bar's blank is no rest either
    }

    [Fact]
    public void A_reading_with_its_pickup_and_rests_only_between_notes_is_left_as_it_is()
    {
        var read = SolfaPageRead.Parse(Page(4, 1, string.Join(',', N("d", 1), N("m", 1), N("rest", 1), N("s", 2))))!;

        Assert.Equal(1, read.PickupBeats);
        Assert.Equal(["d", "m", "rest", "s"], read.Notes.Select(n => n.Syllable));
    }

    [Fact]
    public void The_rules_say_blank_beats_before_the_first_note_are_a_pickup()
    {
        Assert.Contains("the blank space before the first note is not a\n  rest", SolfaReaderPrompt.System.Replace("\r", ""));
        Assert.Contains("A rest is a blank beat between notes.", SolfaReaderPrompt.System);
    }

    [Fact]
    public async Task The_reader_sends_a_photo_upright_and_small_and_a_pdf_as_it_is()
    {
        var claude = new FakeClaude("""{"notation":"solfa","title":"","doh":"G","beatsPerBar":3,"pickupBeats":0,"notes":[],"words":"","unclear":""}""");
        using var bitmap = new SkiaSharp.SKBitmap(4000, 3000);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        var photo = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray();

        var read = await new ClaudeSolfaPageReader(claude).ReadAsync(photo, "page.png", default);
        await new ClaudeSolfaPageReader(claude).ReadAsync([1, 2, 3], "hymns.PDF", default);

        Assert.True(read.IsSuccess);
        var sent = claude.Asks[0].Files![0];
        Assert.Equal("image/jpeg", sent.MediaType);
        using var back = SkiaSharp.SKBitmap.Decode(sent.Data);
        Assert.Equal((2000, 1500), (back.Width, back.Height));
        Assert.Equal(("application/pdf", 3), (claude.Asks[1].Files![0].MediaType, claude.Asks[1].Files![0].Data.Length));
        Assert.Equal("medium", claude.Asks[0].Effort);
        Assert.Equal("TRANS_NOT_SOLFA", (await new ClaudeSolfaPageReader(claude).ReadAsync([1, 2, 3], "page.jpg", default)).Error.Code);
    }

    [Fact]
    public async Task A_solfa_page_goes_to_the_worker_as_its_score_on_its_doh_with_its_words_and_a_staff_page_as_the_photo()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Obi", "ada@example.com", h.Hasher.Hash("pw"), Now.AddDays(-5));
        h.Db.Users.Add(user);
        // Three pages are sent below: the trial's one, the week's one, and a song bought for the third.
        var tx = PaymentTransaction.Create(user.Id, Guid.NewGuid(), PaymentProvider.Paystack, "checkout:x", "NF_x", 300_000, "NGN", Now.AddDays(-2));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 300_000, "NGN", "One song", Now.AddDays(-2)));
        h.Db.SaveChanges();
        var api = new RecordingApi();

        var sent = await Submit(h, user, api, new FakeReader(Grace() with { ReaderConfidence = 0.91 }));

        Assert.True(sent.IsSuccess, sent.IsFailure ? sent.Error.Message : null);
        Assert.Equal("page.abc", api.FileName);
        Assert.StartsWith("X:1\nT:Amazing Grace", api.Score);
        Assert.Equal(("G", "3/4", true), (api.Options!.Key, api.Options.TimeSignature, api.Options.FromPage));
        Assert.Equal("Amazing Grace\nAmazing grace, how sweet the sound", api.Options.PageWords);
        Assert.Equal(0.91, api.Options.PageConfidence);   // how sure the reader was: the sheet's confidence
        var job = Assert.Single(h.Db.TranscriptionJobs);   // a job like any other, counted and charged as one
        Assert.Equal("Amazing Grace", job.TitleHint);       // the sheet is named after the printed title

        // A page that turns out to be staff notation goes to the worker's own reader, as any photo, with the title and
        // verse Claude read off it, which name its hymn better than the worker's own reading of a photo's words.
        var staff = new RecordingApi();
        await Submit(h, user, staff, new FakeReader(Grace("staff")));
        Assert.Equal(("hymn.jpg", true), (staff.FileName, staff.Options!.FromPage));
        Assert.Equal("Amazing Grace\nAmazing grace, how sweet the sound", staff.Options.PageWords);
        Assert.Equal([1, 2, 3], staff.Bytes);
        Assert.Null(staff.Options.PageConfidence);   // homr reads it, and the worker measures its own reading

        // Without the reader set up, or for a page that is no solfa, nothing is sent.
        var none = new RecordingApi();
        Assert.Equal("AI_OFF", (await Submit(h, user, none, null)).Error.Code);
        Assert.Equal("TRANS_NOT_SOLFA", (await Submit(h, user, none, new FakeReader(Grace("none")))).Error.Code);
        Assert.Null(none.FileName);

        // A staff page with nothing printed beside its music is the photo as before.
        var bare = new RecordingApi();
        await Submit(h, user, bare, new FakeReader(Grace("staff") with { Title = "", Words = "" }));
        Assert.Equal((false, null), (bare.Options!.FromPage, bare.Options.PageWords));
    }

    [Fact]
    public void A_page_names_its_sheet_by_its_title_else_its_opening_words()
    {
        Assert.Equal("Abide with Me", LibraryFiling.PageTitle(" Abide with Me ", "Abide with me"));
        Assert.Equal("Abide with me, fast falls the…", LibraryFiling.PageTitle("", "Abide with me, fast falls the eventide"));
        Assert.Equal("Jesus loves me", LibraryFiling.PageTitle(null, "Jesus loves me"));
        Assert.Null(LibraryFiling.PageTitle(" ", "  "));
    }

    [Fact]
    public void A_filed_sheet_takes_the_page_title_when_no_hymn_or_song_names_it()
    {
        var job = TranscriptionJob.Record("job-1", Guid.NewGuid(), Now);
        var plain = new TranscriptionResultDto("G major", 0.8, 84, "3/4", "<s/>", "", [], ["Doh is G"], 0.7);
        Assert.StartsWith("Recording · ", LibraryFiling.TitleFor(job, plain, TimeZoneInfo.Utc));

        job.NameFromPage("  Ise Oluwa  ");
        Assert.Equal("Ise Oluwa", LibraryFiling.TitleFor(job, plain, TimeZoneInfo.Utc));
        job.NameFromPage(new string('x', 300));
        Assert.Equal(TranscriptionJob.TitleHintMaxLength, job.TitleHint!.Length);
        job.NameFromPage("  ");
        Assert.Null(job.TitleHint);
    }

    private static Task<Result<string>> Submit(TestHarness h, User user, RecordingApi api, ISolfaPageReader? reader)
        => new SubmitTranscriptionCommandHandler(
                api, h.Db, new StubCurrentUser(user.Id), h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                h.DeviceRegister, h.Activity(user.Id), h.QuotaGate, reader)
            .Handle(new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), "hymn.jpg", TranscriptionMode.Melody, null, null, SolfaPage: true), default);

    private sealed class FakeReader(SolfaPageRead read) : ISolfaPageReader
    {
        public Task<Result<SolfaPageRead>> ReadAsync(byte[] file, string fileName, CancellationToken ct) => Task.FromResult(Result.Success(read));
    }

    private sealed class RecordingApi : ITranscriptionApi
    {
        public string? FileName { get; private set; }
        public string? Score { get; private set; }
        public byte[]? Bytes { get; private set; }
        public TranscribeOptions? Options { get; private set; }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            using var copy = new MemoryStream();
            score.CopyTo(copy);
            (FileName, Bytes, Score, Options) = (fileName, copy.ToArray(), System.Text.Encoding.UTF8.GetString(copy.ToArray()), options);
            return Task.FromResult(Result.Success($"job-{Guid.NewGuid():N}"));
        }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<int>> PingAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
