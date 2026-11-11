using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Tests.Assistant;

/// <summary>Long conversations: the last twenty answered turns whole, the older ones folded once into the summary.</summary>
public class AssistantSummaryTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    private static string Summary(string text) => new JsonObject { ["summary"] = text }.ToJsonString();

    [Fact]
    public async Task Twenty_turns_are_kept_whole_and_the_older_ones_are_summarised_once()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        for (var i = 0; i < 23; i++)
            rig.Answered(rig.Ask($"Question {i}"), $"Answer {i}");
        rig.OnAsk = _ => Summary("They asked 0 to 2.");
        var turn = rig.Ask("Question 23");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        var ask = Assert.Single(rig.Claude.Asks);
        Assert.Equal("low", ask.Effort);
        Assert.Equal(1500, ask.MaxTokens);
        Assert.Contains("Question 0", ask.Text);
        Assert.Contains("Answer 2", ask.Text);
        Assert.DoesNotContain("Question 3", ask.Text);
        var conversation = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync();
        Assert.Equal("They asked 0 to 2.", conversation.Summary);
        Assert.Equal(2, conversation.SummarisedThrough);

        var messages = rig.Claude.Chats[0].Messages;
        var json = messages.ToJsonString();
        Assert.Contains("They asked 0 to 2.", json);
        Assert.DoesNotContain("Question 2\"", json);
        Assert.Contains("Question 3", json);
        Assert.Contains("Question 22", json);
        Assert.Equal(41, messages.Count);

        // The next turn folds only the one newly beyond twenty, on top of the summary.
        rig.Answered(turn, "Fine.");
        rig.OnAsk = _ => Summary("They asked 0 to 3.");
        var next = rig.Ask("Question 24");
        rig.Script(AssistantTurnRunnerTests.Answer("Ok."));
        await rig.RunAsync(next);
        Assert.Equal(2, rig.Claude.Asks.Count);
        Assert.Contains("They asked 0 to 2.", rig.Claude.Asks[1].Text);
        Assert.Contains("Question 3", rig.Claude.Asks[1].Text);
        Assert.DoesNotContain("Question 4", rig.Claude.Asks[1].Text);
    }

    [Fact]
    public async Task Twenty_or_fewer_answered_turns_ask_for_no_summary()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        for (var i = 0; i < 20; i++)
            rig.Answered(rig.Ask($"Question {i}"), $"Answer {i}");
        var turn = rig.Ask("Question 20");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        Assert.Empty(rig.Claude.Asks);
        Assert.Null((await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync()).Summary);
    }

    [Fact]
    public async Task A_failed_summary_keeps_the_old_one_and_the_turn_still_runs()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        rig.Conversation.Summarised("Old summary.", 0, Now);
        rig.H.Db.SaveChanges();
        for (var i = 0; i < 22; i++)
            rig.Answered(rig.Ask($"Question {i}"), $"Answer {i}");
        rig.OnAsk = _ => AiErrors.Failed("down");
        var turn = rig.Ask("Question 22");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(turn)).Status);
        var conversation = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync();
        Assert.Equal("Old summary.", conversation.Summary);
        Assert.Equal(0, conversation.SummarisedThrough);
        Assert.Single(rig.Claude.Asks);
    }
}
