using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Studio;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The publishing studio: a song's catalogue words kept as pasted, the song read once on the engine's studio lane and
/// never as a user's job, arranged from that reading into a sheet whose PDF, MusicXML and checks are kept, admins only.
/// </summary>
public sealed class StudioTests
{
    private static readonly DateTime Now = new(2026, 11, 7, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FakeEngine : IStudioEngine
    {
        public List<string> Links { get; } = [];
        public List<string> Uploads { get; } = [];
        public StudioArrangeRequest? Arranged { get; private set; }
        public Result<StudioReadingStatus> Reading { get; set; } =
            new StudioReadingStatus("pending", "queued", 0, 2, null, null);

        public Task<Result<string>> ReadLinkAsync(string url, CancellationToken ct)
        {
            Links.Add(url);
            return Task.FromResult<Result<string>>("job-link");
        }

        public Task<Result<string>> ReadUploadAsync(Stream audio, string fileName, CancellationToken ct)
        {
            Uploads.Add(fileName);
            return Task.FromResult<Result<string>>("job-upload");
        }

        public Task<Result<StudioReadingStatus>> ReadingAsync(string jobId, CancellationToken ct) => Task.FromResult(Reading);

        public Task<Result<StudioArrangement>> ArrangeAsync(StudioArrangeRequest request, CancellationToken ct)
        {
            Arranged = request;
            return Task.FromResult<Result<StudioArrangement>>(new StudioArrangement(
                [0x25, 0x50, 0x44, 0x46], "<score-partwise/>",
                """[{"id":"letter_portrait","ok":true,"level":"must","label":"US Letter","detail":""},{"id":"lyrics","ok":false,"level":"should","label":"Words","detail":"2 left over"}]""",
                """{"key":"C major","pages":2,"tempo":107}"""));
        }
    }

    private const string ReadingJson =
        """{"notes":[{"pitch":60,"start":0,"dur":1}],"chords":[],"key":{"tonic_pc":0,"mode":"major"},"key_name":"C major","time_signature":"4/4","tempo":107,"duration_sec":185.2}""";

    private static (TestHarness H, User Admin) Setup()
    {
        var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", h.Hasher.Hash("pw"), Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        return (h, admin);
    }

    private static StubCurrentUser As(User u) => new(u.Id, u.Role);

    private static Task<Result<StudioProjectDto>> Save(TestHarness h, User admin, Guid? id = null, string format = "satb") =>
        new SaveStudioProjectCommandHandler(h.Db, As(admin), h.Clock).Handle(new SaveStudioProjectCommand(id,
            " Calm Down ", "Rema", "By Divine Ikubor, Andre Robertson",
            "Copyright © 2022 Mavin Global Publishing Ltd. All Rights Reserved.", "", format, "Ba-by ca-lm down"), default);

    [Fact]
    public async Task A_song_keeps_its_catalogue_words_as_pasted_with_the_house_arranger_by_default()
    {
        var (h, admin) = Setup();
        var saved = await Save(h, admin);

        Assert.True(saved.IsSuccess);
        Assert.Equal("Calm Down", saved.Value.Title);
        Assert.Equal("By Divine Ikubor, Andre Robertson", saved.Value.Writers);
        Assert.Equal(StudioProject.DefaultArranger, saved.Value.Arranger);
        Assert.Equal("Draft", saved.Value.Status);
        Assert.Contains("SATB choir arrangement of Calm Down by Rema", saved.Value.Description);
        Assert.DoesNotContain("http", saved.Value.Description);
    }

    [Fact]
    public async Task Reading_goes_to_the_studio_engine_and_never_makes_a_users_job()
    {
        var (h, admin) = Setup();
        var engine = new FakeEngine();
        var id = (await Save(h, admin)).Value.Id;

        var read = await new ReadStudioSongCommandHandler(h.Db, As(admin), engine, h.Clock)
            .Handle(new ReadStudioSongCommand(id, " https://www.youtube.com/watch?v=abc ", null, null), default);

        Assert.True(read.IsSuccess);
        Assert.Equal(["https://www.youtube.com/watch?v=abc"], engine.Links);
        Assert.Equal("Reading", read.Value.Status);
        Assert.Empty(h.Db.TranscriptionJobs);
        Assert.Empty(h.Db.TranscriptionLogs);

        var none = await new ReadStudioSongCommandHandler(h.Db, As(admin), engine, h.Clock)
            .Handle(new ReadStudioSongCommand(id, "not a link", null, null), default);
        Assert.Equal("STUDIO_NO_SOURCE", none.Error.Code);
    }

    [Fact]
    public async Task The_page_asks_after_a_read_and_keeps_the_reading_when_it_is_done()
    {
        var (h, admin) = Setup();
        var engine = new FakeEngine();
        var id = (await Save(h, admin)).Value.Id;
        await new ReadStudioSongCommandHandler(h.Db, As(admin), engine, h.Clock)
            .Handle(new ReadStudioSongCommand(id, null, new MemoryStream([1, 2, 3]), "calm-down.mp3"), default);
        var get = new GetStudioProjectQueryHandler(h.Db, As(admin), engine, h.Clock);

        var waiting = await get.Handle(new GetStudioProjectQuery(id), default);
        Assert.Equal("Reading", waiting.Value.Status);
        Assert.Equal("Waiting: 2 transcriptions ahead of it", waiting.Value.StatusDetail);
        Assert.Equal(0, waiting.Value.ReadingPercent);

        engine.Reading = new StudioReadingStatus("processing", "separating", 0.347, null, null, null);
        var lifting = await get.Handle(new GetStudioProjectQuery(id), default);
        Assert.Equal(34, lifting.Value.ReadingPercent);
        Assert.Equal("Lifting the voice out of the band", lifting.Value.StatusDetail);

        engine.Reading = new StudioReadingStatus("done", null, 1, null, null, ReadingJson);
        var done = await get.Handle(new GetStudioProjectQuery(id), default);
        Assert.Equal("Read", done.Value.Status);
        Assert.Null(done.Value.ReadingPercent);
        Assert.Equal(new StudioReadingDto("C major", "4/4", 107, 1, 0, 185.2), done.Value.Reading);
        Assert.Equal("calm-down.mp3", done.Value.SourceFileName);
    }

    [Theory]
    [InlineData("pending", null, 0.0, 0, 0, "Next: it starts the moment no one else is being transcribed")]
    [InlineData("pending", null, 0.0, 1, 0, "Waiting: 1 transcription ahead of it")]
    [InlineData("processing", "fetching", 0.05, null, 5, "Fetching the song")]
    [InlineData("processing", "transcribing", 0.30, null, 30, "Lifting the voice out of the band")]  // an upload's stage while its voice is lifted
    [InlineData("processing", "transcribing", 0.80, null, 80, "Reading the tune and the chords")]
    [InlineData("processing", "transcribing", 1.0, null, 99, "Reading the tune and the chords")]  // 100 only once the reading is in hand
    public void The_page_says_how_far_the_read_is_in_the_engines_own_measure(
        string status, string? stage, double progress, int? ahead, int percent, string says)
    {
        var s = new StudioReadingStatus(status, stage, progress, ahead, null, null);
        Assert.Equal(percent, GetStudioProjectQueryHandler.Percent(s));
        Assert.Equal(says, GetStudioProjectQueryHandler.Progress(s));
    }

    [Fact]
    public async Task A_read_ends_and_is_kept_with_the_page_closed()
    {
        var (h, admin) = Setup();
        var engine = new FakeEngine();
        var id = (await Save(h, admin)).Value.Id;
        await new ReadStudioSongCommandHandler(h.Db, As(admin), engine, h.Clock)
            .Handle(new ReadStudioSongCommand(id, "https://youtu.be/abc", null, null), default);
        var follow = new FollowStudioReadsCommandHandler(h.Db, engine, h.Clock);

        Assert.Equal(0, (await follow.Handle(new FollowStudioReadsCommand(), default)).Value);  // still waiting its turn
        engine.Reading = new StudioReadingStatus("done", null, 1, null, null, ReadingJson);
        Assert.Equal(1, (await follow.Handle(new FollowStudioReadsCommand(), default)).Value);

        var kept = await h.Db.StudioProjects.AsNoTracking().FirstAsync(p => p.Id == id);
        Assert.Equal(StudioStatus.Read, kept.Status);
        Assert.Equal(ReadingJson, kept.ReadingJson);
        Assert.Equal(0, (await follow.Handle(new FollowStudioReadsCommand(), default)).Value);  // nothing left to follow
    }

    [Fact]
    public async Task A_read_the_engine_lost_is_failed_with_a_way_on()
    {
        var (h, admin) = Setup();
        var engine = new FakeEngine();
        var id = (await Save(h, admin)).Value.Id;
        await new ReadStudioSongCommandHandler(h.Db, As(admin), engine, h.Clock)
            .Handle(new ReadStudioSongCommand(id, "https://youtu.be/abc", null, null), default);
        engine.Reading = Error.NotFound("STUDIO_JOB_GONE", "gone");

        var got = await new GetStudioProjectQueryHandler(h.Db, As(admin), engine, h.Clock).Handle(new GetStudioProjectQuery(id), default);

        Assert.Equal("Failed", got.Value.Status);
        Assert.Contains("Read the song again", got.Value.StatusDetail);
    }

    [Fact]
    public async Task Arranging_sends_the_reading_and_the_words_and_keeps_the_sheet_and_its_checks()
    {
        var (h, admin) = Setup();
        var engine = new FakeEngine();
        var id = (await Save(h, admin, format: "easy_piano")).Value.Id;
        var arrange = new ArrangeStudioSongCommandHandler(h.Db, As(admin), engine, h.Clock);

        Assert.Equal("STUDIO_NOT_READ", (await arrange.Handle(new ArrangeStudioSongCommand(id), default)).Error.Code);

        var project = await h.Db.StudioProjects.FirstAsync(p => p.Id == id);
        project.StartReading("job", "https://youtu.be/abc", null, Now);
        project.Read(ReadingJson, Now);
        await h.Db.SaveChangesAsync();

        var sheet = await arrange.Handle(new ArrangeStudioSongCommand(id), default);

        Assert.True(sheet.IsSuccess);
        Assert.Equal("easy_piano", engine.Arranged!.Format);
        Assert.Equal("Copyright © 2022 Mavin Global Publishing Ltd. All Rights Reserved.", engine.Arranged.Copyright);
        Assert.Equal(ReadingJson, engine.Arranged.ReadingJson);
        Assert.True(sheet.Value.HasSheet);
        Assert.Equal(JsonValueKind.Array, sheet.Value.Checks!.Value.ValueKind);
        Assert.Contains("in C major", sheet.Value.Description);
        Assert.Contains("2 pages", sheet.Value.Description);

        var list = await new ListStudioProjectsQueryHandler(h.Db, As(admin)).Handle(new ListStudioProjectsQuery(), default);
        Assert.True(Assert.Single(list.Value).PassesRules);  // the "should" check that failed is advice, not a rule

        var pdf = await new GetStudioFileQueryHandler(h.Db, As(admin)).Handle(new GetStudioFileQuery(id, "pdf"), default);
        Assert.Equal("calm-down-easy-piano.pdf", pdf.Value.FileName);
        Assert.Equal("application/pdf", pdf.Value.ContentType);
    }

    [Fact]
    public async Task Only_an_admin_reaches_the_studio()
    {
        var (h, admin) = Setup();
        var id = (await Save(h, admin)).Value.Id;
        var member = new StubCurrentUser(Guid.NewGuid(), UserRole.User);

        Assert.Equal("ADMIN_NOT_AUTHENTICATED",
            (await new ListStudioProjectsQueryHandler(h.Db, member).Handle(new ListStudioProjectsQuery(), default)).Error.Code);
        Assert.Equal("ADMIN_NOT_AUTHENTICATED",
            (await new GetStudioFileQueryHandler(h.Db, member).Handle(new GetStudioFileQuery(id, "pdf"), default)).Error.Code);
        Assert.Equal("ADMIN_NOT_AUTHENTICATED",
            (await new DeleteStudioProjectCommandHandler(h.Db, member).Handle(new DeleteStudioProjectCommand(id), default)).Error.Code);
    }

    [Fact]
    public void The_format_and_the_lengths_are_checked()
    {
        var v = new SaveStudioProjectCommandValidator();
        Assert.False(v.Validate(new SaveStudioProjectCommand(null, "T", "", "", "", "", "string_quartet", "")).IsValid);
        Assert.False(v.Validate(new SaveStudioProjectCommand(null, new string('x', 201), "", "", "", "", "satb", "")).IsValid);
        Assert.True(v.Validate(new SaveStudioProjectCommand(null, "T", "", "", "", "", "easy_piano", "")).IsValid);
    }
}
