using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

public class FixToolsTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    private static (Guid Owner, Transcription Sheet, Guid Turn) Setup(TestHarness h)
    {
        var user = User.Create("Ada", "ada@example.com", "hash", Now);
        h.Db.Users.Add(user);
        var sheet = new Transcription(user.Id, "Grace", new MusicalKey(7, KeyMode.Major), 90, "4/4", "<score/>",
            [new NoteEvent { PitchMidi = 55, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8);
        h.Db.Transcriptions.Add(sheet);
        h.Db.SaveChanges();
        return (user.Id, sheet, Guid.NewGuid());
    }

    [Fact]
    public async Task Offering_a_fix_stores_phrases_and_leaves_the_sheet_alone()
    {
        using var h = new TestHarness(Now);
        var (owner, sheet, turn) = Setup(h);

        var got = await new FixTools(h.Db, h.Clock).OfferAsync(owner, turn, sheet.Id, ["make the second m an f", "delete note 6"], "Fix the slips");

        Assert.True(got.IsSuccess);
        var id = Guid.Parse((string)got.Value["proposalId"]!);
        var row = await h.Db.AssistantProposals.AsNoTracking().SingleAsync(p => p.Id == id);
        Assert.Equal(AssistantProposalStatus.Offered, row.Status);
        Assert.Equal(sheet.Id, row.SheetId);
        Assert.Equal(owner, row.UserId);
        Assert.Equal(turn, row.TurnId);
        Assert.Equal(["make the second m an f", "delete note 6"], System.Text.Json.JsonSerializer.Deserialize<string[]>(row.EditsJson));
        Assert.Equal("Fix the slips", row.Reason);
        var after = await h.Db.Transcriptions.AsNoTracking().SingleAsync(t => t.Id == sheet.Id);
        var note = Assert.Single(after.Notes);
        Assert.Equal((55, 0d, 1d), (note.PitchMidi, note.StartBeat, note.DurationBeats));
        Assert.Equal(("Grace", new MusicalKey(7, KeyMode.Major).ToString(), 90), (after.Title, after.Key.ToString(), after.TempoBpm));
    }

    [Fact]
    public async Task A_fix_cannot_be_offered_on_someone_elses_sheet()
    {
        using var h = new TestHarness(Now);
        var (_, sheet, turn) = Setup(h);

        var got = await new FixTools(h.Db, h.Clock).OfferAsync(Guid.NewGuid(), turn, sheet.Id, ["delete note 1"], "x");

        Assert.Equal(AssistantErrors.NotFound, got.Error);
        Assert.False(await h.Db.AssistantProposals.AnyAsync());
    }

    [Fact]
    public async Task More_than_10_edits_is_refused()
    {
        using var h = new TestHarness(Now);
        var (owner, sheet, turn) = Setup(h);
        var tools = new FixTools(h.Db, h.Clock);

        Assert.Equal(AssistantErrors.TooManyEdits, (await tools.OfferAsync(owner, turn, sheet.Id, Enumerable.Repeat("delete note 1", 11).ToList(), "x")).Error);
        Assert.Equal(AssistantErrors.TooManyEdits, (await tools.OfferAsync(owner, turn, sheet.Id, [], "x")).Error);
        Assert.Equal(AssistantErrors.TooManyEdits, (await tools.OfferAsync(owner, turn, sheet.Id, [new string('a', 121)], "x")).Error);
        Assert.False(await h.Db.AssistantProposals.AnyAsync());
    }
}
