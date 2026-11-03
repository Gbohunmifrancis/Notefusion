using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.HymnFinder;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// "Which hymn is it?" answered in the owner's words: Claude chooses among the hymns the job's tune was offered, and
/// nothing outside that list ever comes back; another account's job, a job with no tune offered and Claude switched
/// off answer plainly.
/// </summary>
public class HymnFinderTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);

    private static readonly HymnSettingDto Alas = new("alas-and-did-my-saviour-bleed", "Alas! and Did My Saviour Bleed",
        "https://notefusion.studio/hymns/alas-and-did-my-saviour-bleed", "Words by Isaac Watts.", "A - las! and did my Sav - iour bleed");

    private static readonly HymnSettingDto Grace = new("amazing-grace", "Amazing Grace",
        "https://notefusion.studio/hymns/amazing-grace", "Words by John Newton.", "A - maz - ing grace! how sweet the sound");

    [Fact]
    public async Task A_remembered_line_names_one_of_the_hymns_the_tune_was_offered()
    {
        using var h = new TestHarness(Now);
        var owner = Guid.NewGuid();
        await Seed(h, owner, "job-1", [Grace, Alas]);
        var claude = new FakeClaude("""{"slug":"alas-and-did-my-saviour-bleed"}""");

        var found = await Find(h, owner, claude, "job-1", "  and did my saviour bleed  ");

        Assert.True(found.IsSuccess, found.IsFailure ? found.Error.Message : null);
        Assert.Equal("alas-and-did-my-saviour-bleed", found.Value.Slug);
        var ask = Assert.Single(claude.Asks);
        Assert.Equal("low", ask.Effort);
        Assert.Contains("<typed>\nand did my saviour bleed\n</typed>", ask.Text, StringComparison.Ordinal);
        Assert.Contains("alas-and-did-my-saviour-bleed | Alas! and Did My Saviour Bleed | Alas! and did my Saviour bleed", ask.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hymn_outside_the_list_or_no_answer_is_no_hymn()
    {
        using var h = new TestHarness(Now);
        var owner = Guid.NewGuid();
        await Seed(h, owner, "job-1", [Grace, Alas]);

        Assert.Null((await Find(h, owner, new FakeClaude("""{"slug":"how-great-thou-art"}"""), "job-1", "how great thou art")).Value.Slug);
        Assert.Null((await Find(h, owner, new FakeClaude("""{"slug":""}"""), "job-1", "something else")).Value.Slug);
        Assert.Equal("AI_FAILED", (await Find(h, owner, new FakeClaude("not json"), "job-1", "grace")).Error.Code);
    }

    [Fact]
    public async Task Only_the_owner_of_a_job_with_hymns_on_offer_is_answered_and_only_while_claude_is_on()
    {
        using var h = new TestHarness(Now);
        var owner = Guid.NewGuid();
        await Seed(h, owner, "job-1", [Grace, Alas]);
        await Seed(h, owner, "job-2", []);
        var claude = new FakeClaude("""{"slug":"amazing-grace"}""");

        Assert.Equal("HYMN_FIND_NOTHING_TO_CHOOSE", (await Find(h, Guid.NewGuid(), claude, "job-1", "grace")).Error.Code);
        Assert.Equal("HYMN_FIND_NOTHING_TO_CHOOSE", (await Find(h, owner, claude, "job-2", "grace")).Error.Code);
        Assert.Equal("HYMN_FIND_NOTHING_TO_CHOOSE", (await Find(h, owner, claude, "job-9", "grace")).Error.Code);
        Assert.Equal("AI_OFF", (await Find(h, owner, new FakeClaude("{}", ready: false), "job-1", "grace")).Error.Code);
        Assert.Empty(claude.Asks);
    }

    [Fact]
    public void Too_little_or_too_much_typed_is_refused_before_anything_is_asked()
    {
        var validator = new FindHymnCommandValidator();
        Assert.False(validator.Validate(new FindHymnCommand("job-1", " a ")).IsValid);
        Assert.False(validator.Validate(new FindHymnCommand("job-1", new string('x', FindHymnCommandValidator.TextMax + 1))).IsValid);
        Assert.True(validator.Validate(new FindHymnCommand("job-1", "Oluwa ni Oluso Aguntan mi")).IsValid);
    }

    private static Task<Result<FoundHymnDto>> Find(TestHarness h, Guid caller, FakeClaude claude, string jobId, string text)
        => new FindHymnCommandHandler(h.Db, new StubCurrentUser(caller), claude).Handle(new FindHymnCommand(jobId, text), default);

    private static async Task Seed(TestHarness h, Guid owner, string jobId, IReadOnlyList<HymnSettingDto> settings)
    {
        var offer = new HymnMatchDto("tune-new-britain", "New Britain", "NEW BRITAIN", "https://notefusion.studio/hymns/tunes/new-britain",
            "NoteFusion", "Public domain.", "", "score", 0.7, Settings: settings, SettingsTotal: settings.Count);
        var heard = new TranscriptionResultDto("G major", 0.8, 84, "3/4", "<s/>", "", [], ["Doh is G"], 0.7, HymnMatch: offer);
        var job = TranscriptionJob.Record(jobId, owner, Now.AddMinutes(-5));
        job.Settle(TranscriptionResultCache.Serialize(heard), Now.AddMinutes(-4));
        h.Db.TranscriptionJobs.Add(job);
        await h.Db.SaveChangesAsync();
    }
}
