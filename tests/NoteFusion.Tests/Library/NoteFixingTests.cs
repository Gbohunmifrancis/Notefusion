using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Library;

/// <summary>
/// Fixing notes by hand is Pro's (<see cref="Application.Library.NoteFixing"/>): a free account's correction is refused
/// <c>PRO_REQUIRED_FIX_NOTES</c>, on <c>PUT /api/library/{id}/notes</c> and on a Save carrying it, while the versions the
/// transcription itself offered (another doh, the hymnbook's, a transposition of either) stay free.
/// </summary>
public class NoteFixingTests
{
    // As heard: C E G in C. The doh question's other reading writes the same notes in G's scale (F# for F would not
    // apply here; any pitches the worker sent are the alternative's, index for index).
    private static readonly IReadOnlyList<NoteEventDto> Heard =
    [
        new(60, 0.0, 1.0, 1, "d", "", 0.9),
        new(64, 1.0, 1.0, 3, "m", "", 0.4),
        new(67, 2.0, 1.0, 5, "s", "", 0.9),
    ];

    private static readonly int[] OtherDoh = [59, 64, 67];

    private static readonly IReadOnlyList<NoteEventDto> Hymnbook =
    [
        new(60, 0.0, 2.0, 1, "d", "", 1.0),
        new(62, 2.0, 1.0, 2, "r", "", 1.0),
    ];

    [Fact]
    public async Task A_free_accounts_hand_correction_is_refused_and_the_sheet_kept_as_it_was()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        var result = await Put(h, userId, saved, Edited(1, 65));

        Assert.True(result.IsFailure);
        Assert.Equal("PRO_REQUIRED_FIX_NOTES", result.Error.Code);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.DoesNotMatch("[A-Z]{3,}_", result.Error.Message); // a sentence the clients show as it is
        Assert.Equal([60, 64, 67], h.Db.Transcriptions.Single().Notes.Select(n => n.PitchMidi));
    }

    [Fact]
    public async Task A_deleted_note_is_a_correction_too()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        var result = await Put(h, userId, saved, [Heard[0], Heard[2]]);

        Assert.Equal("PRO_REQUIRED_FIX_NOTES", result.Error.Code);
    }

    [Fact]
    public async Task A_pro_member_fixes_any_note()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        MakePro(h, userId);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        var result = await Put(h, userId, saved, Edited(1, 65));

        Assert.True(result.IsSuccess);
        Assert.Equal(65, result.Value.Notes![1].PitchMidi);
    }

    [Fact]
    public async Task A_free_account_still_chooses_another_doh_through_the_notes_route()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        // The phone's "which doh is it?" saves the alternative's pitches, index for index, then the key.
        var result = await Put(h, userId, saved, WithPitches(Heard, OtherDoh));

        Assert.True(result.IsSuccess);
        Assert.Equal(OtherDoh, h.Db.Transcriptions.Single().Notes.Select(n => n.PitchMidi));
    }

    [Fact]
    public async Task A_version_moved_as_a_whole_is_a_transposition_not_a_fix()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        Assert.True((await Put(h, userId, saved, WithPitches(Heard, [63, 68, 71]))).IsSuccess);   // +3
        Assert.True((await Put(h, userId, saved, WithPitches(Heard, [57, 62, 65]))).IsSuccess);   // the other doh, −2
        Assert.True((await Put(h, userId, saved, Hymnbook)).IsSuccess);                            // the hymnbook's
    }

    [Fact]
    public async Task A_version_with_its_bar_line_moved_is_not_a_fix()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        // Every note half a beat later (Move the bar line), and the other doh on top of it.
        var moved = Heard.Select(n => n with { StartBeat = n.StartBeat + 0.5 }).ToList();
        Assert.True((await Put(h, userId, saved, moved)).IsSuccess);
        Assert.True((await Put(h, userId, saved, WithPitches(moved, OtherDoh))).IsSuccess);
        // One note moved on its own is a hand correction.
        var one = Heard.Select((n, i) => i == 2 ? n with { StartBeat = 2.5 } : n).ToList();
        Assert.Equal("PRO_REQUIRED_FIX_NOTES", (await Put(h, userId, saved, one)).Error.Code);
    }

    [Fact]
    public async Task The_sheets_own_notes_sent_again_are_kept_after_pro_has_lapsed()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        MakePro(h, userId);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);
        Assert.True((await Put(h, userId, saved, Edited(1, 65))).IsSuccess); // fixed while a member
        h.Db.Subscriptions.RemoveRange(h.Db.Subscriptions);
        await h.Db.SaveChangesAsync();

        // A repeat of the sheet as it stands (a lost answer sent again) is no new fix; another change is.
        Assert.True((await Put(h, userId, saved, Edited(1, 65))).IsSuccess);
        Assert.Equal("PRO_REQUIRED_FIX_NOTES", (await Put(h, userId, saved, Edited(1, 66))).Error.Code);
    }

    [Fact]
    public async Task Transpose_and_key_stay_free()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);
        var saved = await Save(h, userId, Heard);

        var moved = await new TransposeTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId))
            .Handle(new TransposeTranscriptionCommand(saved, 2), default);
        Assert.True(moved.IsSuccess);
        var keyed = await new UpdateTranscriptionKeyCommandHandler(h.Db, new StubCurrentUser(userId))
            .Handle(new UpdateTranscriptionKeyCommand(saved, "A minor"), default);
        Assert.True(keyed.IsSuccess);
    }

    [Fact]
    public async Task A_free_save_of_the_jobs_own_versions_goes_through_and_one_with_a_fix_does_not()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await SeedJob(h, userId);

        Assert.True((await SaveResult(h, userId, Heard)).IsSuccess);
        Assert.True((await SaveResult(h, userId, WithPitches(Heard, OtherDoh))).IsSuccess);
        Assert.True((await SaveResult(h, userId, WithPitches(Heard, [62, 66, 69]))).IsSuccess);
        Assert.True((await SaveResult(h, userId, Hymnbook)).IsSuccess);

        var fixedByHand = await SaveResult(h, userId, Edited(1, 65));
        Assert.Equal("PRO_REQUIRED_FIX_NOTES", fixedByHand.Error.Code);
    }

    [Fact]
    public async Task A_save_with_no_banked_result_to_compare_is_not_refused()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);

        Assert.True((await SaveResult(h, userId, Edited(1, 65), jobId: "no-such-job")).IsSuccess);
        Assert.True((await SaveResult(h, userId, Edited(1, 65), jobId: null)).IsSuccess);
    }

    [Fact]
    public async Task A_pro_member_saves_a_fixed_result()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        MakePro(h, userId);
        await SeedJob(h, userId);

        Assert.True((await SaveResult(h, userId, Edited(1, 65))).IsSuccess);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    public static void MakePro(TestHarness h, Guid userId)
    {
        var plan = h.Db.Plans.FirstOrDefault();
        if (plan is null)
        {
            plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN", BillingInterval.Monthly);
            h.Db.Plans.Add(plan);
            h.Db.SaveChanges();
        }
        h.Db.Subscriptions.Add(Subscription.Start(userId, plan.Id, PaymentProvider.Paystack,
            h.Clock.UtcNow.AddDays(-5), h.Clock.UtcNow.AddDays(25), $"sub_{userId:N}", h.Clock.UtcNow));
        h.Db.SaveChanges();
    }

    private static IReadOnlyList<NoteEventDto> Edited(int index, int pitch)
        => Heard.Select((n, i) => i == index ? n with { PitchMidi = pitch, Conf = 1.0 } : n).ToList();

    private static IReadOnlyList<NoteEventDto> WithPitches(IReadOnlyList<NoteEventDto> notes, int[] pitches)
        => notes.Select((n, i) => n with { PitchMidi = pitches[i] }).ToList();

    private static Task<Result<Application.Library.Dtos.SavedTranscriptionDto>> Put(
        TestHarness h, Guid userId, Guid id, IReadOnlyList<NoteEventDto> notes)
        => new UpdateTranscriptionNotesCommandHandler(h.Db, new StubCurrentUser(userId), h.Clock)
            .Handle(new UpdateTranscriptionNotesCommand(id, notes), default);

    private static Task<Result<Application.Library.Dtos.SavedTranscriptionDto>> SaveResult(
        TestHarness h, Guid userId, IReadOnlyList<NoteEventDto> notes, string? jobId = "job-1")
        => new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(new SaveTranscriptionCommand("Tune", "C", 100, "4/4", "<score/>", notes, 0.6, jobId), default);

    private static async Task<Guid> Save(TestHarness h, Guid userId, IReadOnlyList<NoteEventDto> notes, string? jobId = "job-1")
        => (await SaveResult(h, userId, notes, jobId)).Value.Id;

    private static async Task SeedJob(TestHarness h, Guid userId)
    {
        var hymn = new HymnMatchDto("old-hundredth", "Old Hundredth", "OLD 100TH", "https://notefusion.studio/hymns/old-hundredth",
            "NoteFusion", "Public domain.", "Tune OLD 100TH.", "score", 0.8, "C major", "4/4", 100, 0, Hymnbook, ["Doh is C"], "<hymn/>", "");
        var heard = new TranscriptionResultDto("C major", 0.4, 100, "4/4", "<s/>", "", Heard, ["Doh is C"], 0.6,
            KeyAlternatives: [new KeyAlternativeDto("G major", OtherDoh)], HymnMatch: hymn);
        var job = TranscriptionJob.Record("job-1", userId, h.Clock.UtcNow.AddMinutes(-5));
        job.Settle(TranscriptionResultCache.Serialize(heard), h.Clock.UtcNow.AddMinutes(-4));
        h.Db.TranscriptionJobs.Add(job);
        await h.Db.SaveChangesAsync();
    }

    private static async Task<Guid> SeedUser(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free Singer", email, h.Hasher.Hash("password123"), h.Clock.UtcNow);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user.Id;
    }
}
