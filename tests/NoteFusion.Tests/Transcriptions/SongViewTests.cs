using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Choirs.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Library.Queries;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NoteFusion.Tests.WhatsApp;
using NSubstitute;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// One view of a song for its owner (pay per song): a free part shows only the notes that start in its first 30 seconds,
/// a locked take none, a rough take every note without playback or parts, and nothing past the cut leaves the server on
/// any route that hands out notes. A job made before the change reads exactly as it did.
/// </summary>
public class SongViewTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;

    /// <summary>Notes every 4 beats at 60 BPM from beat 0: one every 4 seconds over 120 seconds.</summary>
    private const int WholeNotes = 30;

    /// <summary>Those that start before 30 seconds: beats 0, 4, … 28.</summary>
    private const int FreeNotes = 8;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // ---------------------------------------------------------------- the leak sweep

    [Theory]
    [InlineData(SongAccess.FreePart)]
    [InlineData(SongAccess.Locked)]
    public async Task Nothing_past_the_cut_leaves_on_any_route(SongAccess access)
    {
        using var w = new WhatsAppWorld();
        var h = w.H;
        var user = w.Account();
        var locked = access == SongAccess.Locked;
        var api = Api();

        // The completion: settled, filed, and the owner told over the live connection.
        TranscriptionJobDto? told = null;
        var notifier = Substitute.For<ITranscriptionNotifier>();
        notifier.When(n => n.NotifyJobCompletedAsync(Arg.Any<Guid>(), Arg.Any<TranscriptionJobDto>(), Arg.Any<CancellationToken>()))
            .Do(c => told = c.Arg<TranscriptionJobDto>());
        var job = AddJob(h, user, "job-cut", access);
        await new NotifyTranscriptionReadyCommandHandler(h.Db, api, h.Clock, h.Push, notifier, h.WebPush, h.QuotaGate, h.Backing)
            .Handle(new NotifyTranscriptionReadyCommand(job.Id, Reported("job-cut")), default);
        AssertCut(told!, locked, "completion");

        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-cut");
        var owner = new StubCurrentUser(user.Id);

        // The job GET, answered from our copy, fresh and long settled.
        var read = await JobGet(h, api, owner, "job-cut");
        AssertCut(read, locked, "job GET");
        h.Clock.UtcNow = Now.AddHours(1);
        AssertCut(await JobGet(h, api, owner, "job-cut"), locked, "job GET from the row");
        h.Clock.UtcNow = Now;

        // The job GET's live path: the worker's answer, with its free part beside the whole result, before anything banks it.
        var live = AddJob(h, user, "job-live", access, settle: false);
        AssertCut(await JobGet(h, Api("job-live"), owner, "job-live"), locked, "job GET live");

        // The library: the sheet, the list.
        var one = await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheet.Id), default);
        AssertCut(one.Value, locked, "library GET");
        var list = await new GetLibraryQueryHandler(h.Db, owner, h.Clock).Handle(new GetLibraryQuery(), default);
        foreach (var row in list.Value)
            AssertCut(row, locked, "library list");

        // A share link and a folder share.
        var tracked = h.Db.Transcriptions.Single(t => t.Id == sheet.Id);
        tracked.Share("share-token-1", Now);
        tracked.FileIn("Sunday");
        h.Db.FolderShares.Add(FolderShare.Create(user.Id, "Sunday", "folder-token-1", Now));
        h.Db.SaveChanges();
        AssertCut((await new GetSharedTranscriptionQueryHandler(h.Db).Handle(new GetSharedTranscriptionQuery("share-token-1"), default)).Value,
            locked, "share link");
        AssertCut((await new GetSharedFolderSheetQueryHandler(h.Db).Handle(new GetSharedFolderSheetQuery("folder-token-1", sheet.Id), default)).Value,
            locked, "folder share");

        // Notes' tools.
        var tools = new SheetTools(h.Db, h.Clock);
        AssertCut((await tools.GetSheetAsync(user.Id, sheet.Id)).Value, locked, "get_sheet");
        AssertCut((await tools.GetJobAsync(user.Id, "job-cut")).Value, locked, "get_job");
        var listed = (await tools.ListAsync(user.Id, null, 10)).ToJsonString();
        Assert.DoesNotContain("s'", listed); // the high doh past 30 s
        if (locked)
            Assert.DoesNotContain("\"opening\":\"d", listed);

        // The backing routes: the sheet's and the job's (the worker still holds it).
        h.Backing.Refuse = false;
        Assert.Equal("BACKING_NOT_FOUND",
            (await new GetSheetBackingQueryHandler(h.Db, owner, h.Backing).Handle(new GetSheetBackingQuery(sheet.Id), default)).Error.Code);
        Assert.Equal("BACKING_NOT_FOUND",
            (await new GetJobBackingQueryHandler(h.Db, owner, h.Clock, api, h.Backing).Handle(new GetJobBackingQuery("job-cut"), default)).Error.Code);
        Assert.Equal("BACKING_NOT_FOUND",
            (await new GetJobBackingQueryHandler(h.Db, owner, h.Clock, Api("job-live"), h.Backing).Handle(new GetJobBackingQuery("job-live"), default)).Error.Code);

        // WhatsApp's follow-up.
        var contact = w.Contact(linkedTo: user.Id);
        var row2 = NoteFusion.Core.Entities.WhatsAppMessage.Inbound(contact.Id, "wamid.job-cut", "audio", null, "media", "audio/ogg", null, true, Now.AddMinutes(-3));
        row2.Begin(Now.AddMinutes(-3));
        row2.WaitFor("job-cut", false, Now.AddMinutes(-3));
        h.Db.WhatsAppMessages.Add(row2);
        h.Db.SaveChanges();
        await w.FollowAsync();
        var texts = string.Join("\n", w.Client.Texts.Select(t => t.Body));
        Assert.DoesNotContain("whole-line", texts);
        Assert.DoesNotContain("Amazing Grace", texts);
        Assert.Empty(w.Client.Audios);
        if (locked)
        {
            Assert.Equal("This song is ready. Unlock it in the app: https://notefusion.studio/app?job=job-cut", w.Client.Texts.Single().Body);
            Assert.Empty(w.Client.Documents);
        }
        else
        {
            Assert.Contains("part-line", texts);
            Assert.Empty(w.Client.Documents); // the text of the free part alone: no PDF, the unlock's
        }

        // The choir: its library row and the sheet, read by a singer. The owner directs the choir, so is Pro by it, and
        // the choir still sees the cut (only the owner's own view is lifted by their plan).
        var plan = Plan.Create(Guid.NewGuid(), "choir_monthly_ngn", "NoteFusion Choir (Monthly)", 2_500_000, "NGN", BillingInterval.Monthly, 25);
        h.Db.Plans.Add(plan);
        var choir = Choir.Start(user.Id, "St Anne's", "CHOIR123", plan.Id, 25, PaymentProvider.Paystack, Now.AddDays(-1), Now.AddDays(29), Now);
        h.Db.Choirs.Add(choir);
        var singer = User.Create("Bola Singer", "bola@example.com", "hash", Now.AddDays(-30));
        h.Db.Users.Add(singer);
        h.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer.Id, Now));
        h.Db.Transcriptions.Single(t => t.Id == sheet.Id).ShareWithChoir(choir.Id);
        h.Db.SaveChanges();
        var reader = new StubCurrentUser(singer.Id);
        var choirSheet = (await new GetChoirSheetQueryHandler(h.Db, reader, h.Clock).Handle(new GetChoirSheetQuery(sheet.Id), default)).Value;
        AssertCut(choirSheet, locked, "choir sheet");
        var choirJson = Json(choirSheet);
        Assert.DoesNotContain("<whole/>", choirJson);
        Assert.DoesNotContain("\"freePart\":", choirJson);
        Assert.DoesNotContain("Amazing", choirJson);
        Assert.DoesNotContain("\"hymnMatch\":", choirJson);
        Assert.DoesNotContain("\"keyAlternatives\":", choirJson);
        var choirRow = (await new GetChoirSheetsQueryHandler(h.Db, reader, h.Clock).Handle(new GetChoirSheetsQuery(), default)).Value.Single();
        Assert.Equal(locked ? 0 : FreeNotes, choirRow.Preview.Count);
        Assert.All(choirRow.Preview, n => Assert.True(n.StartBeat < 30, "choir list"));
        Assert.DoesNotContain("\"freePart\":", Json(choirRow));
        _ = live;
    }

    // ---------------------------------------------------------------- the states

    [Fact]
    public async Task Rough_shows_every_note_without_playback_or_parts()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        var job = AddJob(h, user, "job-rough", SongAccess.FreePart);
        job.WaiveLowAccuracy(Now);
        h.Db.SaveChanges();

        var dto = await JobGet(h, Api(), new StubCurrentUser(user.Id), "job-rough");

        Assert.Equal("rough", dto.Access!.State);
        Assert.False(dto.ProFeatures);
        var r = dto.Result!;
        Assert.Equal(WholeNotes, r.Notes.Count);
        Assert.True(r.NotCounted);
        Assert.Equal(("", null, ""), (r.MidiBase64, r.Parts, r.PartsMusicXml));
        Assert.False(r.HasBacking);
        Assert.Equal("", r.BackingAudioBase64);
        Assert.NotNull(r.KeyAlternatives);
        Assert.NotNull(r.HymnMatch);

        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-rough");
        var saved = (await new GetTranscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock)
            .Handle(new GetTranscriptionQuery(sheet.Id), default)).Value;
        Assert.Equal("rough", saved.Access!.State);
        Assert.Equal(WholeNotes, saved.Notes!.Count);
        Assert.Null(saved.Parts);
        Assert.False(saved.HasBacking);
        Assert.False(saved.ProFeatures);
    }

    [Theory]
    [InlineData(SongAccess.FreePart)]
    [InlineData(SongAccess.Locked)]
    public async Task Rough_with_an_ad_plays_only_its_first_30_seconds_on_every_route(SongAccess access)
    {
        using var w = new WhatsAppWorld();
        var h = w.H;
        var user = w.Account();
        var job = AddJob(h, user, "job-rough", access);
        job.WaiveLowAccuracy(Now);
        job.UnlockByReward(Now);
        h.Db.SaveChanges();
        Assert.True(job.PlaybackOpen);
        var owner = new StubCurrentUser(user.Id);

        // The job: every note shown, playback open for its first 30 seconds only, and nothing an old phone would play whole.
        var read = await JobGet(h, Api(), owner, "job-rough");
        Assert.Equal(new SongAccessDto("rough", 30, 90, true), read.Access);
        Assert.False(read.ProFeatures);
        Assert.Equal(WholeNotes, read.Result!.Notes.Count);
        AssertPlaysOnlyTheFreeSeconds(read.Result.Notes, read.Access!, read.ProFeatures, "job GET");

        // The sheet, alone and in the list.
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-rough");
        var one = (await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheet.Id), default)).Value;
        Assert.Equal(new SongAccessDto("rough", 30, 90, true), one.Access);
        Assert.Equal(WholeNotes, one.Notes!.Count);
        AssertPlaysOnlyTheFreeSeconds(one.Notes, one.Access!, one.ProFeatures, "library GET");
        var row = (await new GetLibraryQueryHandler(h.Db, owner, h.Clock).Handle(new GetLibraryQuery(), default)).Value.Single();
        Assert.Equal(new SongAccessDto("rough", 30, 90, true), row.Access);
        Assert.False(row.ProFeatures);

        // WhatsApp: the whole rough text, no PDF of it, and a tune that stops before 30 seconds.
        var contact = w.Contact(linkedTo: user.Id);
        var inbound = NoteFusion.Core.Entities.WhatsAppMessage.Inbound(contact.Id, "wamid.job-rough", "audio", null, "media", "audio/ogg", null, true, Now.AddMinutes(-3));
        inbound.Begin(Now.AddMinutes(-3));
        inbound.WaitFor("job-rough", false, Now.AddMinutes(-3));
        h.Db.WhatsAppMessages.Add(inbound);
        h.Db.SaveChanges();
        await w.FollowAsync();
        Assert.Contains("whole-line", string.Join("\n", w.Client.Texts.Select(t => t.Body)));
        Assert.DoesNotContain(w.Client.Documents, d => d.Document.Link is null); // no solfa PDF of the sheet
        var render = Assert.Single(w.Worker.Renders);
        var played = render.Parts.Values.SelectMany(rows => rows).ToList();
        Assert.Equal(FreeNotes, played.Count);
        Assert.All(played, r => Assert.True(r[1] < 30, $"WhatsApp played a note at beat {r[1]}"));
    }

    [Fact]
    public async Task Library_list_reads_neither_scores_nor_job_results_and_its_reads_do_not_grow_with_the_rows()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        var owner = new StubCurrentUser(user.Id);
        async Task<List<string>> ListedWith(int sheets)
        {
            for (var i = h.Db.Transcriptions.Count(); i < sheets; i++)
            {
                AddJob(h, user, $"job-{i}", i % 2 == 0 ? SongAccess.FreePart : SongAccess.Locked);
                await JobGet(h, Api(), owner, $"job-{i}");
            }
            var commands = new CommandLog();
            using var db = new NoteFusion.Infrastructure.Persistence.ApplicationDbContext(
                new DbContextOptionsBuilder<NoteFusion.Infrastructure.Persistence.ApplicationDbContext>(h.Options).AddInterceptors(commands).Options);
            var list = await new GetLibraryQueryHandler(db, owner, h.Clock).Handle(new GetLibraryQuery(), default);
            Assert.Equal(sheets, list.Value.Count);
            foreach (var row in list.Value)
                AssertCut(row, row.Access!.State == "locked", "library list");
            return commands.Sql;
        }

        var two = await ListedWith(2);
        var six = await ListedWith(6);

        Assert.Equal(two.Count, six.Count);
        Assert.All(six, sql => Assert.DoesNotContain("ResultJson", sql));
        Assert.All(six, sql => Assert.DoesNotContain("MusicXml", sql));
    }

    private sealed class CommandLog : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public List<string> Sql { get; } = [];

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Sql.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>
    /// What a client plays of <paramref name="notes"/>: an old phone every note when <c>proFeatures</c> says so, a new one
    /// those starting inside the access's free seconds when its playback is open (60 BPM from 0: a beat is a second).
    /// </summary>
    private static void AssertPlaysOnlyTheFreeSeconds(IReadOnlyList<NoteEventDto> notes, SongAccessDto access, bool proFeatures, string route)
    {
        Assert.False(proFeatures, route);
        var played = access.PlaybackOpen ? notes.Where(n => n.StartBeat < access.FreeSeconds).ToList() : [];
        Assert.Equal(FreeNotes, played.Count);
        Assert.All(played, n => Assert.True(n.StartBeat < 30, route));
    }

    [Fact]
    public void Legacy_job_reads_exactly_as_before()
    {
        var whole = Whole() with { FreePart = null };
        var envelope = new TranscriptionJobDto("job-old", TranscriptionStatus.Done, 1, whole);

        var free = TranscriptionJob.Record("job-old", Guid.NewGuid(), Now, "phone-a");
        var shown = ProGate.For(envelope, free, isPro: false);
        Assert.Equal(
            Json(envelope with
            {
                Result = whole with { MidiBase64 = "", Parts = null, PartsMusicXml = "" },
                ProFeatures = false,
                Access = new SongAccessDto("legacy", 0, 0, false),
            }),
            Json(shown));

        var trial = TranscriptionJob.Record("job-old", Guid.NewGuid(), Now, "phone-a");
        trial.StartTrial(null);
        Assert.Equal(
            Json(envelope with { ProFeatures = true, Access = new SongAccessDto("legacy", 0, 0, true) }),
            Json(ProGate.For(envelope, trial, isPro: false)));
        Assert.Equal(
            Json(envelope with { ProFeatures = true, Access = new SongAccessDto("legacy", 0, 0, true) }),
            Json(ProGate.For(envelope, free, isPro: true)));

        // A legacy sheet's view is the mapper's as it was.
        var sheet = new Transcription(Guid.NewGuid(), "Old", NoteFusion.Core.Solfa.KeyParser.Parse("C major").Value, 60, "4/4", "<s/>",
            [new NoteEvent { PitchMidi = 60, StartBeat = 0, DurationBeats = 1 }, new NoteEvent { PitchMidi = 62, StartBeat = 100, DurationBeats = 1 }], 0.9);
        var dto = SavedTranscriptionMapper.ToDto(sheet, includeNotes: true);
        Assert.Equal(2, dto.Notes!.Count);
        Assert.Equal(new SongAccessDto("legacy", 0, 0, false), dto.Access);
    }

    [Fact]
    public async Task A_saved_sheet_names_its_job_to_its_owner_so_it_can_be_unlocked_from_the_Library()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        AddJob(h, user, "job-from-library", SongAccess.FreePart);
        await JobGet(h, Api(), new StubCurrentUser(user.Id), "job-from-library"); // filed as it is read settled
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-from-library");

        var saved = (await new GetTranscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock)
            .Handle(new GetTranscriptionQuery(sheet.Id), default)).Value;

        Assert.Equal("freePart", saved.Access!.State);
        Assert.Equal("job-from-library", saved.SourceJobId);
    }

    [Fact]
    public async Task Pro_reads_a_locked_job_whole_and_it_locks_again_after_the_membership_ends()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 750_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-5), Now.AddDays(1), "sub_1", Now));
        h.Db.SaveChanges();
        AddJob(h, user, "job-locked", SongAccess.Locked);
        var owner = new StubCurrentUser(user.Id);

        var pro = await JobGet(h, Api(), owner, "job-locked");
        Assert.Equal("whole", pro.Access!.State);
        Assert.True(pro.ProFeatures);
        Assert.Equal(WholeNotes, pro.Result!.Notes.Count);
        Assert.NotEqual("", pro.Result.MidiBase64);

        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-locked");
        Assert.Equal(WholeNotes, (await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock)
            .Handle(new GetTranscriptionQuery(sheet.Id), default)).Value.Notes!.Count);

        h.Clock.UtcNow = Now.AddDays(2);
        var lapsed = await JobGet(h, Api(), owner, "job-locked");
        Assert.Equal("locked", lapsed.Access!.State);
        Assert.Empty(lapsed.Result!.Notes);
        var after = (await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheet.Id), default)).Value;
        Assert.Empty(after.Notes!);
        Assert.Equal("locked", after.Access!.State);
    }

    [Fact]
    public async Task Job_made_while_Pro_stays_whole_after()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        AddJob(h, user, "job-pro", SongAccess.Whole);

        var dto = await JobGet(h, Api(), new StubCurrentUser(user.Id), "job-pro");

        Assert.Equal("whole", dto.Access!.State);
        Assert.True(dto.ProFeatures);
        Assert.Equal(WholeNotes, dto.Result!.Notes.Count);
        Assert.NotNull(dto.Result.Parts);
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-pro");
        var saved = (await new GetTranscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock)
            .Handle(new GetTranscriptionQuery(sheet.Id), default)).Value;
        Assert.Equal(WholeNotes, saved.Notes!.Count);
        Assert.True(saved.ProFeatures);
        Assert.Equal("whole", saved.Access!.State);
    }

    [Fact]
    public async Task Old_client_fields_still_present()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        AddJob(h, user, "job-locked", SongAccess.Locked);

        var dto = await JobGet(h, Api(), new StubCurrentUser(user.Id), "job-locked");
        var json = JsonNode.Parse(JsonSerializer.Serialize(dto, Web))!;

        Assert.Equal(JsonValueKind.False, json["proFeatures"]!.GetValueKind());
        Assert.Equal(JsonValueKind.Array, json["result"]!["notes"]!.GetValueKind());
        Assert.Equal(JsonValueKind.Array, json["result"]!["solfaLines"]!.GetValueKind());
        Assert.Equal("Doh is C  4/4", json["result"]!["solfaLines"]![0]!.GetValue<string>());
        Assert.Null(json["result"]!["freePart"]);
        Assert.Equal("locked", json["access"]!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Locked_sheet_refuses_transpose_with_SONG_LOCKED()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        AddJob(h, user, "job-locked", SongAccess.Locked);
        await JobGet(h, Api(), new StubCurrentUser(user.Id), "job-locked");
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-locked");
        var owner = new StubCurrentUser(user.Id);

        var moved = await new TransposeTranscriptionCommandHandler(h.Db, owner, h.Clock)
            .Handle(new TransposeTranscriptionCommand(sheet.Id, 2), default);
        Assert.Equal("SONG_LOCKED", moved.Error.Code);
        var keyed = await new UpdateTranscriptionKeyCommandHandler(h.Db, owner, h.Clock)
            .Handle(new UpdateTranscriptionKeyCommand(sheet.Id, "D major"), default);
        Assert.Equal("SONG_LOCKED", keyed.Error.Code);
        var fixedNotes = await new UpdateTranscriptionNotesCommandHandler(h.Db, owner, h.Clock)
            .Handle(new UpdateTranscriptionNotesCommand(sheet.Id, [new NoteEventDto(60, 0, 1, 1, "d", "", 1)]), default);
        Assert.Equal("SONG_LOCKED", fixedNotes.Error.Code);

        // Its title stays its own to change.
        var renamed = await new RenameTranscriptionCommandHandler(h.Db, owner, h.Clock)
            .Handle(new RenameTranscriptionCommand(sheet.Id, "Sunday song"), default);
        Assert.True(renamed.IsSuccess);
        Assert.Empty(renamed.Value.Preview!);
    }

    [Fact]
    public async Task Unlocked_sheet_may_fix_notes_without_Pro()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        var job = AddJob(h, user, "job-bought", SongAccess.FreePart);
        job.UnlockWithCredit(Now);
        h.Db.SaveChanges();
        await JobGet(h, Api(), new StubCurrentUser(user.Id), "job-bought");
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-bought");
        Assert.Equal(SongAccess.Whole, sheet.Access);

        var fixedNotes = await new UpdateTranscriptionNotesCommandHandler(h.Db, new StubCurrentUser(user.Id), h.Clock)
            .Handle(new UpdateTranscriptionNotesCommand(sheet.Id, [new NoteEventDto(61, 0, 4, 1, "de", "", 1)]), default);

        Assert.True(fixedNotes.IsSuccess, fixedNotes.IsFailure ? fixedNotes.Error.Code : "");
    }

    // ---------------------------------------------------------------- the song's extras and its one Trim (R19)

    [Fact]
    public async Task A_song_unlocked_with_a_credit_tells_its_owner_its_extras_and_its_trim_are_open()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        var job = AddJob(h, user, "job-bought", SongAccess.FreePart);
        job.UnlockWithCredit(Now);
        h.Db.SaveChanges();
        var owner = new StubCurrentUser(user.Id);

        var read = await JobGet(h, Api(), owner, "job-bought");
        Assert.Equal(SongView.Whole, read.Access!.State);
        Assert.True(read.Access.ExtrasOpen);
        Assert.True(read.Access.TrimAvailable);

        // Its saved sheet says the same to its owner.
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-bought");
        var saved = await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheet.Id), default);
        Assert.True(saved.Value.Access!.ExtrasOpen);
        Assert.True(saved.Value.Access.TrimAvailable);
        var wire = JsonNode.Parse(Json(saved.Value))!["access"]!;
        Assert.True(wire["extrasOpen"]!.GetValue<bool>());
        Assert.True(wire["trimAvailable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_songs_one_trim_keeps_the_extras_and_spends_the_trim()
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        var source = AddJob(h, user, "job-bought", SongAccess.FreePart);
        source.UnlockWithCredit(Now);
        var trimmed = TranscriptionJob.Record("job-trimmed", user.Id, Now.AddMinutes(-2), "phone-a");
        trimmed.StampAccess(SongAccess.Locked);
        trimmed.TrimOf(source, Now.AddMinutes(-2));
        trimmed.Settle(TranscriptionResultCache.Serialize(Whole()), Now.AddMinutes(-1));
        h.Db.TranscriptionJobs.Add(trimmed);
        h.Db.SaveChanges();
        var owner = new StubCurrentUser(user.Id);

        var trim = await JobGet(h, Api(), owner, "job-trimmed");
        Assert.Equal(SongView.Whole, trim.Access!.State);
        Assert.True(trim.Access.ExtrasOpen);
        Assert.False(trim.Access.TrimAvailable);
        var trimSheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-trimmed");
        var trimSaved = await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(trimSheet.Id), default);
        Assert.True(trimSaved.Value.Access!.ExtrasOpen);
        Assert.False(trimSaved.Value.Access.TrimAvailable);

        // The source's Trim is spent; its extras stay.
        var song = await JobGet(h, Api(), owner, "job-bought");
        Assert.True(song.Access!.ExtrasOpen);
        Assert.False(song.Access.TrimAvailable);
    }

    [Fact]
    public async Task A_sheet_made_while_pro_keeps_todays_rules_once_the_member_lapsed()
    {
        using var h = new TestHarness(Now);
        var user = Account(h); // free now: the membership that made it whole has ended
        AddJob(h, user, "job-pro-made", SongAccess.Whole);
        var owner = new StubCurrentUser(user.Id);

        var read = await JobGet(h, Api(), owner, "job-pro-made");
        Assert.Equal(SongView.Whole, read.Access!.State);
        Assert.False(read.Access.ExtrasOpen);
        Assert.False(read.Access.TrimAvailable);
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-pro-made");
        var saved = await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheet.Id), default);
        Assert.False(saved.Value.Access!.ExtrasOpen);
        Assert.False(saved.Value.Access.TrimAvailable);
    }

    [Theory]
    [InlineData(SongAccess.FreePart)]
    [InlineData(SongAccess.Locked)]
    [InlineData(SongAccess.Legacy)]
    public async Task A_song_not_unlocked_has_neither(SongAccess access)
    {
        using var h = new TestHarness(Now);
        var user = Account(h);
        AddJob(h, user, "job-cut", access);
        var owner = new StubCurrentUser(user.Id);

        var read = await JobGet(h, Api(), owner, "job-cut");
        Assert.False(read.Access!.ExtrasOpen);
        Assert.False(read.Access.TrimAvailable);
        var sheet = h.Db.Transcriptions.AsNoTracking().SingleOrDefault(t => t.SourceJobId == "job-cut");
        if (sheet is not null)
        {
            var saved = await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheet.Id), default);
            Assert.False(saved.Value.Access!.ExtrasOpen);
            Assert.False(saved.Value.Access.TrimAvailable);
        }
    }

    // ---------------------------------------------------------------- assertions

    private static void AssertCut(TranscriptionJobDto dto, bool locked, string route)
    {
        Assert.True(dto.Access is not null, route);
        Assert.Equal(locked ? "locked" : "freePart", dto.Access!.State);
        Assert.False(dto.ProFeatures, route);
        var r = dto.Result!;
        Assert.Equal(locked ? 0 : FreeNotes, r.Notes.Count);
        Assert.All(r.Notes, n => Assert.True(n.StartBeat < 30, $"{route}: a note at beat {n.StartBeat}"));
        Assert.Equal("", r.MidiBase64);
        Assert.Null(r.Parts);
        Assert.Equal("", r.PartsMusicXml);
        Assert.Null(r.KeyAlternatives);
        Assert.Null(r.HymnMatch);
        Assert.False(r.HasBacking, route);
        Assert.Equal("", r.BackingAudioBase64);
        Assert.Equal("", r.AudioPreviewBase64);
        Assert.Null(r.FreePart);
        Assert.DoesNotContain(r.SolfaLines, l => l.Contains("whole-line"));
        Assert.NotEqual("<whole/>", r.MusicXml);
        Assert.Equal(locked ? "" : "<part/>", r.MusicXml);
        Assert.Equal(locked ? null : "d d d d d d d d", r.Words?.Underlay);
        Assert.All(r.BeatTimesSec ?? [], t => Assert.True(t < 30, route));
        Assert.All(r.Chords ?? [], c => Assert.True(c.StartBeat < 30, route));
        Assert.DoesNotContain("\"freePart\":", JsonSerializer.Serialize(dto, Web));
    }

    private static void AssertCut(SavedTranscriptionDto dto, bool locked, string route)
    {
        Assert.Equal(locked ? "locked" : "freePart", dto.Access!.State);
        Assert.False(dto.ProFeatures, route);
        if (dto.Notes is { } notes)
        {
            Assert.Equal(locked ? 0 : FreeNotes, notes.Count);
            Assert.All(notes, n => Assert.True(n.StartBeat < 30, route));
            Assert.Null(dto.Parts);
            Assert.True(string.IsNullOrEmpty(dto.PartsMusicXml), route);
            Assert.Equal(locked ? "" : "<part/>", dto.MusicXml);
            Assert.All(dto.BeatTimesSec ?? [], t => Assert.True(t < 30, route));
            Assert.All(dto.Chords ?? [], c => Assert.True(c.StartBeat < 30, route));
        }
        Assert.All(dto.Preview!, n => Assert.True(n.StartBeat < 30, route));
        Assert.Equal(locked ? 0 : FreeNotes, dto.Preview!.Count);
        Assert.False(dto.HasBacking, route);
        Assert.Equal(locked ? "" : "d d d d d d d d", dto.Lyrics);
    }

    private static void AssertCut(SharedSheetDto dto, bool locked, string route)
    {
        Assert.Equal(locked ? 0 : FreeNotes, dto.Notes.Count);
        Assert.All(dto.Notes, n => Assert.True(n.StartBeat < 30, route));
        Assert.Null(dto.Parts);
        Assert.True(string.IsNullOrEmpty(dto.PartsMusicXml), route);
        Assert.Equal(locked ? "" : "<part/>", dto.MusicXml);
        Assert.Equal(locked ? "" : "d d d d d d d d", dto.Lyrics);
        Assert.All(dto.Chords ?? [], c => Assert.True(c.StartBeat < 30, route));
    }

    private static void AssertCut(JsonNode tool, bool locked, string route)
    {
        var json = tool.ToJsonString();
        var notes = tool["bars"]!.AsArray().Sum(b => b!["notes"]!.AsArray().Count);
        Assert.True(notes == (locked ? 0 : FreeNotes), $"{route}: {notes} notes");
        Assert.Empty(tool["parts"]!.AsArray());
        Assert.Empty(tool["keyAlternatives"]!.AsArray());
        Assert.Null(tool["hymnbook"]);
        Assert.DoesNotContain("Amazing", json);
    }

    // ---------------------------------------------------------------- fixtures

    private static User Account(TestHarness h)
    {
        var user = User.Create("Ada Singer", "ada@example.com", "hash", Now.AddDays(-30));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    /// <summary>A free account's finished upload of a sung song, settled with its free part banked beside it.</summary>
    private static TranscriptionJob AddJob(TestHarness h, User user, string jobId, SongAccess access, bool settle = true)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-5), "phone-a");
        job.StampAccess(access);
        if (settle)
        {
            var whole = Whole();
            job.Settle(TranscriptionResultCache.Serialize(whole), Now.AddMinutes(-1),
                freePartJson: TranscriptionResultCache.SerializeFreePart(whole));
        }
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    private static async Task<TranscriptionJobDto> JobGet(TestHarness h, ITranscriptionApi api, ICurrentUser owner, string jobId)
    {
        var read = await new GetTranscriptionJobQueryHandler(api, h.Db, owner, h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(jobId), default);
        Assert.True(read.IsSuccess, read.IsFailure ? read.Error.Code : "");
        return read.Value;
    }

    /// <summary>The worker: answers every job as done with the whole result, its free part and its backing.</summary>
    private static ITranscriptionApi Api(string? jobId = null)
    {
        var api = Substitute.For<ITranscriptionApi>();
        api.GetJobAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => Result.Success(Reported(c.Arg<string>())));
        return api;
    }

    private static TranscriptionJobDto Reported(string jobId) => new(jobId, TranscriptionStatus.Done, 1, Whole());

    private static NoteEventDto Note(int i)
        => new(i == WholeNotes - 1 ? 72 : 60, i * 4, 4, 1, "d", i == WholeNotes - 1 ? "'" : "", 0.9);

    /// <summary>A two-minute song at 60 BPM, a note every 4 seconds, with everything a whole sheet carries.</summary>
    private static TranscriptionResultDto Whole()
    {
        var notes = Enumerable.Range(0, WholeNotes).Select(Note).ToList();
        var lines = new List<string> { "Doh is C  4/4" };
        lines.AddRange(Enumerable.Range(1, 8).Select(i => $"| whole-line-{i} |"));
        var chords = Enumerable.Range(0, WholeNotes).Select(i => new ChordSymbolDto(i * 4, 4, 0, "maj", null, "C", "d")).ToList();
        var part = new FreePartDto(
            30, notes.Take(FreeNotes).ToList(), ["Doh is C  4/4", "| part-line-1 |", "| part-line-2 |"], "<part/>",
            new SongLyricsDto("d d d d d d d d", [], []), chords.Take(FreeNotes).ToList(), 90);
        return new TranscriptionResultDto(
            "C major", 0.9, 60, "4/4", "<whole/>", "TUlESQ==", notes, lines, 0.9,
            AudioPreviewBase64: "UkVWSUVX",
            Separated: true,
            Parts: new Dictionary<string, PartDto> { ["soprano"] = new(notes, ["| s |"]) },
            PartsMusicXml: "<parts/>",
            BackingAudioBase64: "QkFDSw==",
            Chords: chords,
            KeyAlternatives: [new KeyAlternativeDto("G major", [55, 57])],
            HymnMatch: new HymnMatchDto("amazing-grace", "Amazing Grace", "NEW BRITAIN", "https://notefusion.studio/hymns/amazing-grace",
                "book", "Public domain", "Words by John Newton", "score", 0.9),
            BeatTimesSec: Enumerable.Range(0, 121).Select(i => (double)i).ToList(),
            HasBacking: true,
            Words: new SongLyricsDto(string.Join(' ', Enumerable.Repeat("d", WholeNotes)), [], []),
            FreePart: part);
    }

    private static string Json(object o) => JsonSerializer.Serialize(o, Web);
}
