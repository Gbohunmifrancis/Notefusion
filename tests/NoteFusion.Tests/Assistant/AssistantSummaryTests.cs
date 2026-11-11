using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Tests.Assistant;

/// <summary>Long conversations: every answered turn after the summary whole, folded to the newest twenty past thirty.</summary>
public class AssistantSummaryTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    private static string Summary(string text) => new JsonObject { ["summary"] = text }.ToJsonString();

    private static void Fill(AssistantTurnRunnerTests.Rig rig, int count)
    {
        for (var i = 0; i < count; i++)
            rig.Answered(rig.Ask($"Question {i}"), $"Answer {i}");
    }

    private static string Sent(AssistantTurnRunnerTests.Rig rig, int chat = 0) => rig.Claude.Chats[chat].Messages.ToJsonString();

    [Fact]
    public async Task Thirty_waiting_turns_are_all_sent_whole_with_no_fold()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        Fill(rig, 30);
        var turn = rig.Ask("Question 30");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        Assert.Empty(rig.Claude.Asks);
        Assert.Equal(61, rig.Claude.Chats[0].Messages.Count);
        Assert.Contains("Question 0\"", Sent(rig));
        Assert.Null((await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync()).Summary);
    }

    [Fact]
    public async Task Thirty_one_waiting_turns_are_folded_once_down_to_the_newest_twenty()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        Fill(rig, 31);
        rig.OnAsk = _ => Summary("They asked 0 to 10.");
        var turn = rig.Ask("Question 31");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        var ask = Assert.Single(rig.Claude.Asks);
        Assert.Equal("low", ask.Effort);
        Assert.Equal(AssistantSummary.MaxTokens, ask.MaxTokens);
        Assert.Contains("Question 0\n", ask.Text);
        Assert.Contains("Answer 10\n", ask.Text);
        Assert.DoesNotContain("Question 11", ask.Text);
        var conversation = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync();
        Assert.Equal("They asked 0 to 10.", conversation.Summary);
        Assert.Equal(10, conversation.SummarisedThrough);

        var json = Sent(rig);
        Assert.Contains("They asked 0 to 10.", json);
        Assert.DoesNotContain("Question 10\"", json);
        Assert.Contains("Question 11\"", json);
        Assert.Contains("Question 30\"", json);
        Assert.Equal(41, rig.Claude.Chats[0].Messages.Count);

        // The next turns wait on the summary: no new fold until more than thirty wait again.
        rig.Answered(turn, "Fine.");
        var next = rig.Ask("Question 32");
        rig.Script(AssistantTurnRunnerTests.Answer("Ok."));
        await rig.RunAsync(next);
        Assert.Single(rig.Claude.Asks);
        Assert.Contains("Question 11\"", Sent(rig, 1));
    }

    [Fact]
    public async Task A_failed_fold_keeps_the_old_summary_and_sends_every_turn_after_it()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        rig.Conversation.Summarised("Old summary.", 5, Now);
        rig.H.Db.SaveChanges();
        Fill(rig, 40);
        rig.OnAsk = _ => AiErrors.Failed("down");
        var turn = rig.Ask("Question 40");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(turn)).Status);
        var conversation = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync();
        Assert.Equal(("Old summary.", 5), (conversation.Summary, conversation.SummarisedThrough));
        var json = Sent(rig);
        // Turns 0..5 are in the old summary; 6..39 are all sent, none lost.
        Assert.DoesNotContain("Question 5\"", json);
        for (var i = 6; i < 40; i++)
            Assert.Contains($"\"Question {i}\"", json);
    }

    [Fact]
    public async Task With_every_fold_failing_only_the_newest_sixty_are_sent()
    {
        using var rig = new AssistantTurnRunnerTests.Rig();
        Fill(rig, 70);
        rig.OnAsk = _ => AiErrors.Failed("down");
        var turn = rig.Ask("Question 70");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        var json = Sent(rig);
        Assert.DoesNotContain("\"Question 9\"", json);
        Assert.Contains("\"Question 10\"", json);
        Assert.Contains("\"Question 69\"", json);
        Assert.Equal(121, rig.Claude.Chats[0].Messages.Count);
    }

    [Fact]
    public async Task A_summary_save_that_throws_keeps_the_old_summary_and_the_turn_answers()
    {
        using var rig = new AssistantTurnRunnerTests.Rig(failSummarySaves: true);
        rig.Conversation.Summarised("Old summary.", 5, Now);
        rig.H.Db.SaveChanges();
        Fill(rig, 40);
        rig.OnAsk = _ => Summary("A new one.");
        var turn = rig.Ask("Question 40");
        rig.Script(AssistantTurnRunnerTests.Answer("Fine."));

        await rig.RunAsync(turn);

        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(turn)).Status);
        var conversation = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync();
        Assert.Equal(("Old summary.", 5), (conversation.Summary, conversation.SummarisedThrough));
    }
}
