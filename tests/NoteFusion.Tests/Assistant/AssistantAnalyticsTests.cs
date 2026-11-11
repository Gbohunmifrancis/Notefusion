using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Assistant;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>The console's Notes page: cost per credit from the tokens, failures and tools counted, and no conversation text.</summary>
public class AssistantAnalyticsTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    private static async Task<AssistantAnalyticsDto> Read(TestHarness h)
    {
        var result = await new GetAssistantAnalyticsQueryHandler(h.Db, h.Clock, new AssistantSettings())
            .Handle(new GetAssistantAnalyticsQuery(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static User Seed(TestHarness h)
    {
        var user = User.Create("Test User", "ada@example.com", h.Hasher.Hash("password123"), Now);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static AssistantTurn Turn(
        TestHarness h, User user, int credits, string? failedWith = null, string text = "Why fe?",
        (int In, int Out, int Read, int Write)? tokens = null, string[]? tools = null, AssistantCreditPool pool = AssistantCreditPool.Pro)
    {
        var at = Now.AddHours(-2);
        var conversation = AssistantConversation.Start(user.Id, null, at);
        var turn = AssistantTurn.Queue(conversation.Id, user.Id, 0, text, pool, credits, "low", null, at);
        turn.Start(at);
        if (tokens is { } t)
            turn.AddUsage(t.In, t.Out, t.Read, t.Write);
        foreach (var tool in tools ?? [])
            turn.UsedTool(tool);
        if (failedWith is null)
            turn.Answer("{\"answer\":\"secret answer\"}", credits, at);
        else
            turn.Fail(failedWith, at);
        h.Db.AssistantConversations.Add(conversation);
        h.Db.AssistantTurns.Add(turn);
        h.Db.SaveChanges();
        return turn;
    }

    [Fact]
    public async Task Cost_per_credit_is_the_token_cost_over_credits_charged()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        // 1M input ($4) + 100k output ($2) + 1M cache read ($0.20) + 200k cache write ($1) = $7.20 over 2 + 1 credits.
        Turn(h, user, 2, tokens: (1_000_000, 100_000, 1_000_000, 200_000));
        Turn(h, user, 1);

        var d = await Read(h);

        Assert.Equal(7.2m, d.CostUsd);
        Assert.Equal(2.4m, d.CostPerCreditUsd);
        Assert.Equal(3, d.CreditsCharged);
        Assert.Equal(2, d.TurnsAnswered);
        Assert.Contains("summary", d.CostNote);
    }

    [Fact]
    public async Task Cost_per_credit_is_null_when_nothing_was_charged()
    {
        using var h = new TestHarness(Now);
        Turn(h, Seed(h), 1, failedWith: "ASSISTANT_STALLED", tokens: (1000, 100, 0, 0));

        var d = await Read(h);

        Assert.Null(d.CostPerCreditUsd);
        Assert.True(d.CostUsd > 0);
    }

    [Fact]
    public async Task Failures_are_counted_by_code_and_tools_by_name()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Turn(h, user, 1, failedWith: "ASSISTANT_STALLED");
        Turn(h, user, 1, failedWith: "ASSISTANT_STALLED");
        Turn(h, user, 1, failedWith: "AI_OFF");
        Turn(h, user, 1, tools: ["get_sheet", "wikipedia"]);
        Turn(h, user, 1, tools: ["get_sheet"]);

        var d = await Read(h);

        Assert.Equal(3, d.TurnsFailed);
        Assert.Equal(["ASSISTANT_STALLED:2", "AI_OFF:1"], d.Failures.Select(f => $"{f.Key}:{f.Count}"));
        Assert.Equal(["get_sheet:2", "wikipedia:1"], d.Tools.Select(f => $"{f.Key}:{f.Count}"));
    }

    [Fact]
    public async Task Deleted_conversations_still_count_and_packs_are_counted()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var turn = Turn(h, user, 3, pool: AssistantCreditPool.Bought);
        var conversation = h.Db.AssistantConversations.Single(c => c.Id == turn.ConversationId);
        conversation.Delete(Now);
        turn.Scrub();
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, Guid.NewGuid(), LedgerDirection.Credit, LedgerEntryReason.AssistantCredits, 499, "USD", "Notes credits", Now.AddHours(-1)));
        h.Db.SaveChanges();

        var d = await Read(h);

        Assert.Equal(3, d.CreditsCharged);
        Assert.Equal(1, d.PacksBought);
        Assert.Equal(3, d.Days.Sum(x => x.BoughtCredits));
    }

    [Fact]
    public async Task No_conversation_text_reaches_the_report()
    {
        using var h = new TestHarness(Now);
        Turn(h, Seed(h), 1, text: "my very private question", tools: ["get_sheet"]);

        var d = await Read(h);
        var json = System.Text.Json.JsonSerializer.Serialize(d);

        Assert.DoesNotContain("private", json);
        Assert.DoesNotContain("secret answer", json);
        Assert.DoesNotContain("Why fe", json);
    }
}
