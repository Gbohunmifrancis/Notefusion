using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// Four-part harmony is written on request and is Pro: the API gates and forwards, and nothing is
/// stored here. A transcription itself never asks the worker for parts.
/// </summary>
public class HarmoniseSheetTests
{
    private static readonly DateTime Now = new(2026, 8, 19, 12, 0, 0, DateTimeKind.Utc);
    private static readonly List<NoteEventDto> Twinkle =
        [new(60, 0, 1, 1, "d", "", 1), new(60, 1, 1, 1, "d", "", 1), new(67, 2, 1, 5, "s", "", 1), new(67, 3, 1, 5, "s", "", 1)];

    [Fact]
    public async Task A_free_account_gets_one_harmony_and_is_then_told_it_is_pro()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi();

        var first = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle), default);
        Assert.True(first.IsSuccess);
        Assert.NotNull(first.Value.Parts);
        Assert.Equal(Now, h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);

        api.Reset();
        var second = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle), default);
        Assert.True(second.IsFailure);
        Assert.Equal("BILLING_PRO_REQUIRED", second.Error.Code);
        Assert.Null(api.LastKey); // refused before the worker is asked
    }

    [Fact]
    public async Task A_harmony_that_writes_no_parts_does_not_spend_the_free_one()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi { NoParts = true };

        await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle), default);

        Assert.Null(h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task A_pro_account_never_spends_the_free_harmony()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);

        await Handler(h, user, new RecordingApi()).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle), default);

        Assert.Null(h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task A_pro_request_is_forwarded_and_the_parts_come_back()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("C major", api.LastKey);
        Assert.Equal(4, api.LastNotes!.Count);
        Assert.Equal(["alto", "bass", "soprano", "tenor"], result.Value.Parts!.Keys.Order());
        Assert.Equal("<satb/>", result.Value.PartsMusicXml);
        Assert.Empty(h.Db.TranscriptionJobs);
    }

    [Fact]
    public async Task An_unreadable_key_is_refused_before_the_worker_is_asked()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("H sharp lydian", 100, "4/4", Twinkle), default);

        Assert.True(result.IsFailure);
        Assert.Null(api.LastKey);
    }

    [Fact]
    public void Shapes_that_would_run_for_ever_are_refused_before_the_worker_is_asked()
    {
        var validator = new HarmoniseSheetCommandValidator();
        var note = new NoteEventDto(60, 0, 1, 1, "d", "", 1);

        Assert.True(validator.Validate(new HarmoniseSheetCommand("C major", 100, "4/4", [note])).IsValid);
        Assert.False(validator.Validate(new HarmoniseSheetCommand("C major", 100, "4/4", [note, note with { StartBeat = 1e9 }])).IsValid);
        Assert.False(validator.Validate(new HarmoniseSheetCommand("C major", 100, "4/4", [note with { StartBeat = -1 }])).IsValid);
        Assert.False(validator.Validate(new HarmoniseSheetCommand("C major", 100, "4/4", [note with { DurBeats = 0 }])).IsValid);
        Assert.False(validator.Validate(new HarmoniseSheetCommand("C major", 100, "4/4", Enumerable.Repeat(note, 5001).ToList())).IsValid);
    }

    /// <summary>
    /// What the web sends now that the worker reads the meter: a 3/4 sheet whose notes a pickup moved into
    /// the first bar (the tune starts on beat 2), dotted lengths, and the hymnbook version's own meters.
    /// The shapes are the real worker's output for a sung hymn take (Belmont, 3/4 with a two-beat pickup).
    /// </summary>
    [Theory]
    [InlineData("3/4")]
    [InlineData("6/8")]
    [InlineData("6/4")]
    [InlineData("3/2")]
    [InlineData("2/2")]
    public void A_sheet_the_worker_wrote_with_a_meter_and_a_pickup_is_accepted(string meter)
    {
        var validator = new HarmoniseSheetCommandValidator();
        List<NoteEventDto> pickup =
        [
            new(54, 2, 1, 5, "s", ",", 0.938), new(59, 3, 2, 1, "d", "", 0.95), new(61, 5, 1, 2, "r", "", 0.9),
            new(63, 6, 1.5, 3, "m", "", 0.9), new(61, 7.5, 0.5, 2, "r", "", 0.9), new(59, 8, 3, 1, "d", "", 0.9),
        ];

        var verdict = validator.Validate(new HarmoniseSheetCommand("B major", 100, meter, pickup));

        Assert.True(verdict.IsValid, string.Join("; ", verdict.Errors.Select(e => e.ErrorMessage)));
    }

    // ---------------------------------------------------------------- pay per song: a song unlocked with a credit (R18)

    /// <summary>The whole song as the server banked it: G major, 80 BPM, 3/4, five notes. Never what a client sends.</summary>
    private static readonly List<NoteEventDto> Banked =
        [new(67, 0, 1, 1, "d", "", 1), new(69, 1, 1, 2, "r", "", 1), new(71, 2, 1, 3, "m", "", 1), new(72, 3, 1, 4, "f", "", 1), new(74, 4, 2, 5, "s", "", 1)];

    [Fact]
    public async Task An_unlocked_song_of_ones_own_is_harmonised_from_its_own_notes_and_the_free_one_is_kept()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2)); // the one free harmony is already used
        AddSong(h, user, "job-unlocked", SongAccess.FreePart, unlocked: true);
        var api = new RecordingApi();

        // The client's notes, key and meter are ignored: the parts are written from the song the server holds.
        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-unlocked"), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        Assert.Equal("G major", api.LastKey);
        Assert.Equal(80, api.LastTempo);
        Assert.Equal("3/4", api.LastMeter);
        Assert.Equal(Banked.Select(n => n.PitchMidi), api.LastNotes!.Select(n => n.PitchMidi));
        Assert.Equal(Now.AddDays(-2), h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task An_unlocked_song_does_not_spend_a_free_harmony_still_to_be_had()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        AddSong(h, user, "job-unlocked", SongAccess.Locked, unlocked: true);

        var result = await Handler(h, user, new RecordingApi()).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-unlocked"), default);

        Assert.True(result.IsSuccess);
        Assert.Null(h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task An_unlocked_song_saved_and_transposed_is_harmonised_from_the_saved_sheet()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        AddSong(h, user, "job-unlocked", SongAccess.FreePart, unlocked: true);
        var sheet = new Transcription(user.Id, "Mine", NoteFusion.Core.Solfa.KeyParser.Parse("A major").Value, 72, "4/4", "<s/>",
            [new NoteEvent { PitchMidi = 69, StartBeat = 0, DurationBeats = 1 }, new NoteEvent { PitchMidi = 71, StartBeat = 1, DurationBeats = 1 }], 0.9,
            sourceJobId: "job-unlocked");
        h.Db.Transcriptions.Add(sheet);
        h.Db.SaveChanges();
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "3/4", Twinkle, JobId: "job-unlocked"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("A major", api.LastKey);
        Assert.Equal(72, api.LastTempo);
        Assert.Equal([69, 71], api.LastNotes!.Select(n => n.PitchMidi));
    }

    [Theory]
    [InlineData(SongAccess.Locked, false)]
    [InlineData(SongAccess.Legacy, false)]
    public async Task A_song_not_unlocked_with_a_credit_keeps_todays_rules(SongAccess access, bool unlocked)
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        AddSong(h, user, "job-cut", access, unlocked);
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-cut"), default);

        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_PRO_REQUIRED", result.Error.Code);
        Assert.Null(api.LastKey);
    }

    // ---------------------------------------------------------------- the month's free take comes with its parts (to read)

    [Fact]
    public async Task The_free_take_is_harmonised_from_its_free_part_and_keeps_the_free_one()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2)); // the one free try is already used: the free take needs none
        AddFreeTake(h, user, "job-free");
        var api = new RecordingApi();

        // The client's notes are ignored: the parts are written under the free part the server holds, never the rest.
        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-free"), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        Assert.Equal("G major", api.LastKey);
        Assert.Equal(80, api.LastTempo);
        Assert.Equal("3/4", api.LastMeter);
        Assert.Equal([67, 69], api.LastNotes!.Select(n => n.PitchMidi));
        Assert.Equal(Now.AddDays(-2), h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task The_free_take_does_not_spend_a_free_harmony_still_to_be_had()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        AddFreeTake(h, user, "job-free");

        var result = await Handler(h, user, new RecordingApi()).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-free"), default);

        Assert.True(result.IsSuccess);
        Assert.Null(h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task A_free_take_with_no_free_part_banked_keeps_todays_rules()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        AddSong(h, user, "job-free", SongAccess.FreePart, unlocked: false); // settled without a free part

        var result = await Handler(h, user, new RecordingApi()).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-free"), default);

        Assert.Equal("BILLING_PRO_REQUIRED", result.Error.Code);
    }

    [Fact]
    public async Task Another_accounts_free_take_keeps_todays_rules()
    {
        using var h = new TestHarness(Now);
        var owner = Seed(h);
        var other = User.Create("Other", "other@example.com", h.Hasher.Hash("password123"), Now.AddDays(-30));
        other.UseFreeHarmony(Now.AddDays(-2));
        h.Db.Users.Add(other);
        h.Db.SaveChanges();
        AddFreeTake(h, owner, "job-free");
        var api = new RecordingApi();

        var result = await Handler(h, other, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-free"), default);

        Assert.Equal("BILLING_PRO_REQUIRED", result.Error.Code);
        Assert.Null(api.LastKey);
    }

    [Fact]
    public async Task A_rough_song_keeps_todays_rules()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        var job = AddSong(h, user, "job-rough", SongAccess.FreePart, unlocked: false);
        job.WaiveLowAccuracy(Now);
        h.Db.SaveChanges();

        var result = await Handler(h, user, new RecordingApi()).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-rough"), default);

        Assert.Equal("BILLING_PRO_REQUIRED", result.Error.Code);
    }

    [Fact]
    public async Task Another_accounts_unlocked_song_keeps_todays_rules()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        var other = User.Create("Someone", "someone@example.com", h.Hasher.Hash("password123"), Now.AddDays(-30));
        h.Db.Users.Add(other);
        h.Db.SaveChanges();
        AddSong(h, other, "job-theirs", SongAccess.FreePart, unlocked: true);
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-theirs"), default);

        Assert.Equal("BILLING_PRO_REQUIRED", result.Error.Code);
        Assert.Null(api.LastKey);
    }

    [Fact]
    public async Task The_sheet_an_unlocked_songs_one_trim_made_is_harmonised_from_its_own_notes()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        var source = AddSong(h, user, "job-unlocked", SongAccess.FreePart, unlocked: true);
        var trimmed = AddTrim(h, user, source, "job-trimmed");
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "3/4", Twinkle, JobId: trimmed.JobId), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : "");
        // The trimmed part's own notes, key and meter, not the source's and not the client's.
        Assert.Equal("D major", api.LastKey);
        Assert.Equal(70, api.LastTempo);
        Assert.Equal("4/4", api.LastMeter);
        Assert.Equal([62, 64], api.LastNotes!.Select(n => n.PitchMidi));
        Assert.Equal(Now.AddDays(-2), h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    [Fact]
    public async Task A_sheet_made_while_pro_keeps_todays_rules_once_the_member_lapsed()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        user.UseFreeHarmony(Now.AddDays(-2));
        AddSong(h, user, "job-pro-made", SongAccess.Whole, unlocked: false);
        var api = new RecordingApi();

        var result = await Handler(h, user, api).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-pro-made"), default);

        Assert.Equal("BILLING_PRO_REQUIRED", result.Error.Code);
        Assert.Null(api.LastKey);
    }

    [Fact]
    public async Task A_sheet_made_while_pro_spends_the_free_harmony_as_today()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        AddSong(h, user, "job-pro-made", SongAccess.Whole, unlocked: false);

        var result = await Handler(h, user, new RecordingApi()).Handle(new HarmoniseSheetCommand("C major", 100, "4/4", Twinkle, JobId: "job-pro-made"), default);

        Assert.True(result.IsSuccess);
        Assert.NotNull(h.Db.Users.Single(u => u.Id == user.Id).FreeHarmonyUsedAtUtc);
    }

    /// <summary>The one Trim of <paramref name="source"/>: D major, 70 BPM, 4/4, two notes of its own.</summary>
    private static TranscriptionJob AddTrim(TestHarness h, User user, TranscriptionJob source, string jobId)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-3), "phone-a");
        job.StampAccess(SongAccess.Locked);
        job.TrimOf(source, Now.AddMinutes(-3));
        List<NoteEventDto> part = [new(62, 0, 1, 1, "d", "", 1), new(64, 1, 1, 2, "r", "", 1)];
        job.Settle(TranscriptionResultCache.Serialize(new TranscriptionResultDto("D major", 0.9, 70, "4/4", "<part/>", "", part, ["Doh is D  4/4"], 0.9)), Now.AddMinutes(-1));
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    /// <summary>The month's free take: the whole song banked, and its first two notes (inside the free seconds) as its free part.</summary>
    private static TranscriptionJob AddFreeTake(TestHarness h, User user, string jobId)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-5), "phone-a");
        job.StampAccess(SongAccess.FreePart);
        var part = new FreePartDto(2, Banked.Take(2).ToList(), ["Doh is G  3/4"], "<part/>", null, null, 4);
        var whole = new TranscriptionResultDto("G major", 0.9, 80, "3/4", "<whole/>", "", Banked, ["Doh is G  3/4"], 0.9) { FreePart = part };
        job.Settle(TranscriptionResultCache.Serialize(whole), Now.AddMinutes(-1), freePartJson: TranscriptionResultCache.SerializeFreePart(whole));
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    private static TranscriptionJob AddSong(TestHarness h, User user, string jobId, SongAccess access, bool unlocked)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-5), "phone-a");
        job.StampAccess(access);
        var whole = new TranscriptionResultDto("G major", 0.9, 80, "3/4", "<whole/>", "", Banked, ["Doh is G  3/4"], 0.9);
        job.Settle(TranscriptionResultCache.Serialize(whole), Now.AddMinutes(-1));
        if (unlocked) job.UnlockWithCredit(Now.AddMinutes(-1));
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    [Fact]
    public void A_transcription_does_not_ask_for_parts_unless_told_to()
    {
        Assert.False(new TranscribeOptions().Harmony);
    }

    private static HarmoniseSheetCommandHandler Handler(TestHarness h, User user, ITranscriptionApi api)
        => new(api, h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate);

    private static User Seed(TestHarness h)
    {
        var user = User.Create("Chorister", "alto@example.com", h.Hasher.Hash("password123"), Now.AddDays(-30));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void GoPro(TestHarness h, User user)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_usd", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-3), Now.AddDays(27), "prov-sub-1", Now.AddDays(-3)));
        h.Db.SaveChanges();
    }

    private sealed class RecordingApi : ITranscriptionApi
    {
        public string? LastKey { get; private set; }
        public int LastTempo { get; private set; }
        public string? LastMeter { get; private set; }
        public IReadOnlyList<NoteEventDto>? LastNotes { get; private set; }
        public bool NoParts { get; init; }
        public void Reset() { LastKey = null; LastNotes = null; }

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
        {
            LastKey = key;
            LastTempo = tempoBpm;
            LastMeter = timeSignature;
            LastNotes = notes;
            if (NoParts) return Task.FromResult(Result<HarmonyDto>.Success(new HarmonyDto(null, null)));
            var parts = new[] { "soprano", "alto", "tenor", "bass" }.ToDictionary(v => v, v => new PartDto(notes, ["Doh is C · " + v]));
            return Task.FromResult(Result<HarmonyDto>.Success(new HarmonyDto(parts, "<satb/>")));
        }

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => Task.FromResult(Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null)));

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
