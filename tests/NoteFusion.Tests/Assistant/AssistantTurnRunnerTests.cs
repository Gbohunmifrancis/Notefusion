using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Research;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>
/// The turn runner: a member's message, the tool loop between Claude and our tools, and what the turn is charged. Claude is
/// scripted (<see cref="FakeClaude"/>), Wikipedia and Commons are a fake, and the database is the harness's SQLite.
/// </summary>
public class AssistantTurnRunnerTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
    private const string Email = "ada.obi.private@example.com";
    private static readonly ClaudeUsage Usage = new(100, 20, 50, 10);

    [Fact]
    public async Task A_plain_question_is_answered_and_charged_one_credit()
    {
        using var rig = new Rig();
        var question = "Why is there a fe in the third bar of my anthem, and what does it do to the tune around it?";
        var turn = rig.Ask(question);
        rig.Script(Answer("A fe is fah raised a semitone; it leans up into soh.", bars: [3], followUps: ["How do I sing a fe?"]));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal(1, row.CreditsCharged);
        Assert.Null(row.Stage);
        Assert.Equal("", row.ToolsUsed);
        Assert.Equal((100, 20, 50, 10), (row.InputTokens, row.OutputTokens, row.CacheReadTokens, row.CacheWriteTokens));
        var stored = AssistantAnswer.Deserialize(row.AnswerJson!);
        Assert.Equal("A fe is fah raised a semitone; it leans up into soh.", stored.Answer);
        Assert.Equal([3], stored.Bars);
        Assert.Equal(["How do I sing a fe?"], stored.FollowUps);

        var chat = Assert.Single(rig.Claude.Chats);
        Assert.Equal("low", chat.Effort);
        Assert.Equal(
            ["list_sheets", "get_sheet", "get_job", "read_page", "check_sheet", "offer_fix", "find_hymns", "hymn_story",
             "wiki_search", "wiki_page", "find_picture"],
            chat.Tools.Select(t => t.Name));
        Assert.Equal(AssistantPrompt.Writer, chat.System);
        var only = Assert.Single(chat.Messages);
        Assert.Equal("user", (string?)only!["role"]);
        var member = (string)only["content"]![0]!["text"]!;
        Assert.StartsWith("<member>", member);
        Assert.Contains("Time zone: Africa/Lagos", member);
        Assert.Contains("Plan: free", member);
        Assert.Equal(question, (string?)only["content"]!.AsArray()[^1]!["text"]);

        var conversation = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync();
        Assert.Equal(question[..60].Trim(), conversation.Title);
        Assert.Equal(Now, conversation.UpdatedAtUtc);
    }

    [Fact]
    public async Task A_turn_whose_conversation_was_deleted_is_never_run_and_costs_nothing()
    {
        using var rig = new Rig();
        rig.PageJob("job-page");
        var turn = rig.Ask("Is bar 3 of my page right?", page: "job-page");
        var page = turn.PageUploadKey!;
        rig.Conversation.Delete(Now);
        rig.H.Db.SaveChanges();

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal((AssistantTurnStatus.Failed, 0), (row.Status, row.CreditsCharged));
        Assert.Empty(rig.Claude.Chats);
        // Cleared as the delete clears its turns: what was asked and the page go.
        Assert.Equal(("", (string?)null, (string?)null), (row.Text, row.PageUploadKey, row.PageJobId));
        Assert.DoesNotContain(page, rig.Uploads.Files.Keys);
    }

    [Fact]
    public async Task A_tool_call_runs_and_its_result_goes_back_in_one_user_message()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("What key is Grace in?");
        rig.Script(
            Calls(("get_sheet", new JsonObject { ["sheet_id"] = sheet.Id.ToString() })),
            Answer("Doh is G.", bars: [1]));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal("get_sheet", row.ToolsUsed);
        Assert.Equal((200, 40), (row.InputTokens, row.OutputTokens));
        Assert.Equal(2, rig.Claude.Chats.Count);

        var messages = rig.Claude.Chats[1].Messages;
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => (string)m!["role"]!));
        var call = messages[1]!["content"]!.AsArray().Single(b => (string?)b!["type"] == "tool_use")!;
        // The whole reply goes back, thinking block included.
        Assert.Contains(messages[1]!["content"]!.AsArray(), b => (string?)b!["type"] == "thinking");
        var result = Assert.Single(messages[2]!["content"]!.AsArray())!;
        Assert.Equal("tool_result", (string?)result["type"]);
        Assert.Equal((string?)call["id"], (string?)result["tool_use_id"]);
        Assert.Null(result["is_error"]);
        Assert.Contains("Doh is G", (string?)result["content"]);
    }

    [Fact]
    public async Task Two_tool_calls_in_one_reply_are_both_answered()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("Compare my two sheets.");
        rig.Script(
            Calls(("get_sheet", new JsonObject { ["sheet_id"] = sheet.Id.ToString() }),
                  ("get_sheet", new JsonObject { ["sheet_id"] = Guid.NewGuid().ToString() })),
            Answer("I can see only one of them."));

        await rig.RunAsync(turn);

        Assert.Equal("get_sheet,get_sheet", (await rig.TurnAsync(turn)).ToolsUsed);
        var messages = rig.Claude.Chats[1].Messages;
        Assert.Equal(3, messages.Count);
        var calls = messages[1]!["content"]!.AsArray().Where(b => (string?)b!["type"] == "tool_use").ToList();
        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.Equal(calls.Select(c => (string?)c!["id"]), results.Select(r => (string?)r!["tool_use_id"]));
        Assert.Null(results[0]!["is_error"]);
        // A tool's error goes back to Claude as an error result, never as an exception.
        Assert.True((bool?)results[1]!["is_error"]);
        Assert.Equal(AssistantErrors.NotFound.Message, (string?)results[1]!["content"]);
    }

    [Fact]
    public async Task Seven_rounds_of_tools_end_with_an_answer_now_request()
    {
        using var rig = new Rig();
        var turn = rig.Ask("Find me every Easter hymn.");
        var hunt = Enumerable.Range(0, 6)
            .Select(_ => Calls(("find_hymns", new JsonObject { ["query"] = "risen", ["occasion"] = "Easter", ["metre"] = null, ["tune"] = null })))
            .ToList();
        rig.Script([.. hunt, Answer("Here are the Easter hymns I found.")]);

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal(7, rig.Claude.Chats.Count);
        var last = rig.Claude.Chats[6].Messages[^1]!["content"]!.AsArray();
        Assert.Equal("tool_result", (string?)last[0]!["type"]);
        Assert.Equal("text", (string?)last[^1]!["type"]);
        Assert.Equal("Answer now with what you have.", (string?)last[^1]!["text"]);
        Assert.DoesNotContain("Answer now", rig.Claude.Chats[5].Messages.ToJsonString());
        Assert.Equal(6, row.ToolsUsed.Split(',').Length);
    }

    [Fact]
    public async Task Still_calling_tools_after_the_answer_now_request_fails_as_too_long()
    {
        using var rig = new Rig();
        var turn = rig.Ask("Find me every Easter hymn.");
        rig.Script([.. Enumerable.Range(0, 7).Select(_ => Calls(("find_hymns", new JsonObject
            { ["query"] = "risen", ["occasion"] = null, ["metre"] = null, ["tune"] = null })))]);

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Failed, row.Status);
        Assert.Equal(AssistantErrors.TooLong.Code, row.ErrorCode);
        Assert.Equal(0, row.CreditsCharged);
        Assert.Equal(7, rig.Claude.Chats.Count);
    }

    [Fact]
    public async Task A_turn_whose_account_was_blocked_while_it_waited_never_runs_and_costs_nothing()
    {
        using var rig = new Rig();
        var turn = rig.Ask("What is a fe?");
        // Claimed by the worker (running) before the block is seen.
        turn.Start(Now);
        var restriction = AssistantRestriction.For(rig.User.Id);
        restriction.Block("Spamming the chat", Guid.NewGuid(), Now);
        rig.H.Db.AssistantRestrictions.Add(restriction);
        rig.H.Db.SaveChanges();
        rig.Script(Answer("A fe is fah raised a semitone."));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal((AssistantTurnStatus.Failed, "ASSISTANT_BLOCKED", 0, (string?)null),
            (row.Status, row.ErrorCode, row.CreditsCharged, row.AnswerJson));
        Assert.Empty(rig.Claude.Chats);
        Assert.Equal(0, (await AssistantCredits.ReadAsync(rig.H.Db, rig.H.Clock, rig.Settings, rig.User.Id, null, CancellationToken.None)).AllowanceUsed);
    }

    [Fact]
    public async Task A_turn_whose_account_was_paused_while_it_waited_never_runs_unless_it_is_an_admins()
    {
        using var rig = new Rig();
        var turn = rig.Ask("What is a fe?");
        // Three of the account's requests declined after this one was queued.
        for (var i = 0; i < 3; i++)
        {
            var declined = rig.Ask($"Declined {i}");
            declined.Start(Now);
            declined.Fail(AiErrors.Declined.Code, Now);
            rig.H.Db.SaveChanges();
        }
        rig.Script(Answer("A fe is fah raised a semitone."));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal((AssistantTurnStatus.Failed, "ASSISTANT_PAUSED", 0), (row.Status, row.ErrorCode, row.CreditsCharged));
        Assert.Empty(rig.Claude.Chats);

        // An admin is never paused: the same turn of an admin's is answered.
        rig.H.Db.Users.Where(u => u.Id == rig.User.Id).ExecuteUpdate(s => s.SetProperty(u => u.Role, UserRole.Admin));
        var admins = rig.Ask("And a ta?");

        await rig.RunAsync(admins);

        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(admins)).Status);
        Assert.Single(rig.Claude.Chats);
    }

    [Fact]
    public async Task A_refusal_fails_the_turn_as_declined_and_charges_nothing()
    {
        using var rig = new Rig();
        var turn = rig.Ask("Tell me something you won't.");
        rig.Script(AiErrors.Declined);

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Failed, row.Status);
        // Its own code, so a declined request can be counted (AssistantAbuse) apart from one that broke.
        Assert.Equal("AI_DECLINED", row.ErrorCode);
        Assert.Equal(0, row.CreditsCharged);
        Assert.Null(row.AnswerJson);
        Assert.Null(row.Stage);
        var balance = await AssistantCredits.ReadAsync(rig.H.Db, rig.H.Clock, rig.Settings, rig.User.Id, null, CancellationToken.None);
        Assert.Equal(0, balance.AllowanceUsed);
        Assert.Equal("", (await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync()).Title);
    }

    [Fact]
    public async Task A_stop_other_than_a_tool_call_or_an_answer_fails_the_turn()
    {
        using var rig = new Rig();
        var turn = rig.Ask("What is a cadence?");
        rig.Script(new ClaudeReply("pause_turn", new JsonArray(), Usage));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Failed, row.Status);
        Assert.Equal("AI_FAILED", row.ErrorCode);
        Assert.Equal(0, row.CreditsCharged);
    }

    [Fact]
    public async Task A_picture_or_source_the_tools_did_not_return_is_dropped_from_the_answer()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("Who wrote the words, and fix my second m?");
        rig.Script(
            Calls(("find_picture", new JsonObject { ["subject"] = "Isaac Watts" }),
                  ("wiki_page", new JsonObject { ["title"] = "Isaac Watts" }),
                  ("offer_fix", new JsonObject { ["sheet_id"] = sheet.Id.ToString(), ["edits"] = new JsonArray("make the second m an f"), ["reason"] = "The hymnbook has f." })),
            Answer("Isaac Watts wrote them.",
                pictures: ["p1", "p9", "File:Watts portrait.jpg"],
                sources: [Reference.WattsUrl, "https://example.com/made-up"],
                proposals: [Rig.Offered, Guid.NewGuid().ToString(), "PROPOSAL"]));

        await rig.RunAsync(turn);

        // Claude saw the pictures as short ids with their Commons titles and credits, never an address.
        var results = rig.Claude.Chats[1].Messages[^1]!["content"]!.AsArray();
        var pictures = (string)results[0]!["content"]!;
        Assert.Contains("\"p1\"", pictures);
        Assert.Contains("Watts portrait.jpg", pictures);
        Assert.Contains("CC BY-SA 4.0", pictures);
        Assert.DoesNotContain("http", pictures);
        var offered = await rig.H.Db.AssistantProposals.AsNoTracking().SingleAsync();
        Assert.Equal(offered.Id.ToString(), (string?)JsonNode.Parse((string)results[2]!["content"]!)!["proposalId"]);
        Assert.Equal(turn.Id, offered.TurnId);

        var stored = AssistantAnswer.Deserialize((await rig.TurnAsync(turn)).AnswerJson!);
        Assert.Equal([Reference.Watts], stored.Pictures);
        Assert.Equal([Reference.WattsUrl], stored.Sources);
        Assert.Equal([offered.Id], stored.Proposals);
    }

    [Fact]
    public async Task A_page_turn_costs_three_and_runs_at_medium_effort()
    {
        using var rig = new Rig();
        rig.PageJob("job-page");
        var turn = rig.Ask("Check this page for me.", page: "job-page");
        rig.Script(
            Calls(("read_page", new JsonObject()),
                  ("check_sheet", new JsonObject { ["sheet_id"] = null, ["job_id"] = "job-page" })),
            Answer("The page and the sheet agree."));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal(3, row.CreditsCharged);
        Assert.Equal("read_page,check_sheet", row.ToolsUsed);
        Assert.All(rig.Claude.Chats, c => Assert.Equal("medium", c.Effort));

        var image = rig.Claude.Chats[0].Messages[^1]!["content"]!.AsArray()
            .Single(b => (string?)b!["type"] == "image")!;
        Assert.Equal("image/jpeg", (string?)image["source"]!["media_type"]);
        Assert.Equal(Convert.ToBase64String(Rig.PageBytes), (string?)image["source"]!["data"]);

        var results = rig.Claude.Chats[1].Messages[^1]!["content"]!.AsArray();
        Assert.Contains("Doh is G", (string?)results[0]!["content"]);
        Assert.Contains("job-page", (string?)results[0]!["content"]);
        Assert.Contains("findings", (string?)results[1]!["content"]);
    }

    [Fact]
    public async Task A_page_still_being_read_is_told_to_Claude_as_still_reading()
    {
        using var rig = new Rig(new AssistantSettings { Enabled = true, PageWaitSeconds = 0 });
        rig.PageJob("job-slow", settled: false);
        var turn = rig.Ask("Read this page, and who wrote Abide with Me?", page: "job-slow");
        rig.Script(
            Calls(("read_page", new JsonObject()), ("wiki_search", new JsonObject { ["query"] = "Abide with Me" })),
            Answer("It's still being read; it will be in your Library."));

        await rig.RunAsync(turn);

        var result = rig.Claude.Chats[1].Messages[^1]!["content"]![0]!;
        Assert.True((bool?)result["is_error"]);
        Assert.Equal(AssistantErrors.StillReading.Message, (string?)result["content"]);
        // Answered in Claude's words, and nothing charged for a page the engine had not read, the lookup included.
        var row = await rig.TurnAsync(turn);
        Assert.Equal((AssistantTurnStatus.Answered, 0), (row.Status, row.CreditsCharged));
        Assert.Equal(0, (await AssistantCredits.ReadAsync(rig.H.Db, rig.H.Clock, rig.Settings, rig.User.Id, null, default)).AllowanceUsed);
    }

    [Fact]
    public async Task A_page_the_engine_could_not_read_costs_nothing()
    {
        using var rig = new Rig();
        rig.PageJob("job-failed", failed: true);
        var turn = rig.Ask("Read this page.", page: "job-failed");
        rig.Script(Calls(("read_page", new JsonObject())), Answer("I couldn't read that page; a sharper photo may help."));

        await rig.RunAsync(turn);

        var result = rig.Claude.Chats[1].Messages[^1]!["content"]![0]!;
        Assert.True((bool?)result["is_error"]);
        Assert.Equal(AssistantErrors.NotRead.Message, (string?)result["content"]);
        var row = await rig.TurnAsync(turn);
        Assert.Equal((AssistantTurnStatus.Answered, 0), (row.Status, row.CreditsCharged));
        Assert.Equal("I couldn't read that page; a sharper photo may help.", AssistantAnswer.Deserialize(row.AnswerJson!).Answer);
    }

    [Fact]
    public async Task Read_page_waits_for_the_page_once_a_turn()
    {
        using var rig = new Rig(new AssistantSettings { Enabled = true, PageWaitSeconds = 0 });
        var job = rig.PageJob("job-slow", settled: false);
        var turn = rig.Ask("Read this page.", page: "job-slow");
        rig.Script(Calls(("read_page", new JsonObject())), Calls(("read_page", new JsonObject())), Answer("It's still being read."));
        // The engine finishes the page just after the first read_page gave up on it.
        rig.BeforeChat = chat =>
        {
            if (chat == 1)
                rig.SettlePage(job);
        };

        await rig.RunAsync(turn);

        // The second call answers from what the first got, without waiting again.
        var second = rig.Claude.Chats[2].Messages[^1]!["content"]![0]!;
        Assert.True((bool?)second["is_error"]);
        Assert.Equal(AssistantErrors.StillReading.Message, (string?)second["content"]);
        Assert.Equal(0, (await rig.TurnAsync(turn)).CreditsCharged);
    }

    [Fact]
    public async Task A_page_is_sent_on_its_own_turn_and_the_next_only()
    {
        using var rig = new Rig();
        rig.PageJob("job-page");
        var first = rig.Ask("Read this hymn.", page: "job-page");
        rig.Answered(first, "It is Amazing Grace.");
        var failed = rig.Ask("Something that failed.");
        rig.Failed(failed);
        var second = rig.Ask("And who wrote it?");
        rig.Script(Answer("John Newton."));

        await rig.RunAsync(second);

        var messages = rig.Claude.Chats[0].Messages;
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => (string)m!["role"]!));
        Assert.Contains(messages[0]!["content"]!.AsArray(), b => (string?)b!["type"] == "image");
        Assert.Contains("Read this hymn.", messages[0]!.ToJsonString());
        Assert.Equal("It is Amazing Grace.", (string?)messages[1]!["content"]![0]!["text"]);
        Assert.DoesNotContain("Something that failed.", messages.ToJsonString());

        var third = rig.Ask("When?");
        rig.Script(Answer("In 1779."));

        await rig.RunAsync(third);

        var later = rig.Claude.Chats[1].Messages;
        Assert.Equal(5, later.Count);
        Assert.DoesNotContain("\"image\"", later.ToJsonString());
    }

    [Fact]
    public async Task Earlier_answers_come_back_as_plain_text_after_the_summary()
    {
        using var rig = new Rig();
        rig.Conversation.Summarised("They asked about Amazing Grace and its tune.", 0, Now);
        rig.Conversation.Rename("Amazing Grace");
        rig.H.Db.SaveChanges();
        var first = rig.Ask("What metre is it?");
        rig.Answered(first, "Common metre, 8.6.8.6.");
        var turn = rig.Ask("Name another tune in it.");
        rig.Script(Answer("Try ST ANNE."));

        await rig.RunAsync(turn);

        var messages = rig.Claude.Chats[0].Messages;
        var opening = messages[0]!["content"]!.AsArray();
        Assert.Contains("They asked about Amazing Grace and its tune.", (string?)opening[0]!["text"]);
        Assert.Contains("What metre is it?", opening.ToJsonString());
        Assert.Equal("Common metre, 8.6.8.6.", (string?)messages[1]!["content"]![0]!["text"]);
        Assert.DoesNotContain("followUps", messages.ToJsonString());
        // A conversation already named keeps its name.
        Assert.Equal("Amazing Grace", (await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync()).Title);
    }

    [Fact]
    public async Task Looking_something_up_adds_one_credit_once()
    {
        using var rig = new Rig();
        var turn = rig.Ask("Who was Isaac Watts?");
        rig.Script(
            Calls(("wiki_search", new JsonObject { ["query"] = "Isaac Watts" })),
            Calls(("wiki_page", new JsonObject { ["title"] = "Isaac Watts" }), ("find_picture", new JsonObject { ["subject"] = "Isaac Watts" })),
            Answer("An English hymn writer.", sources: [Reference.WattsUrl], pictures: ["p1"]));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(2, row.CreditsCharged);
        Assert.Equal("wiki_search,wiki_page,find_picture", row.ToolsUsed);
        var stored = AssistantAnswer.Deserialize(row.AnswerJson!);
        Assert.Equal([Reference.WattsUrl], stored.Sources);
        Assert.Single(stored.Pictures);
    }

    [Fact]
    public async Task A_reply_asking_for_more_than_four_calls_has_four_run()
    {
        using var rig = new Rig();
        var turn = rig.Ask("Find me Easter hymns in every metre.");
        rig.Script(
            Calls([.. Enumerable.Range(0, 6).Select(_ => ("find_hymns", new JsonObject
                { ["query"] = "risen", ["occasion"] = "Easter", ["metre"] = null, ["tune"] = null }))]),
            Answer("Here are the Easter hymns I found."));

        await rig.RunAsync(turn);

        // Every call is answered, as the API needs; the two past the fourth are not run.
        var results = rig.Claude.Chats[1].Messages[^1]!["content"]!.AsArray();
        Assert.Equal(6, results.Count);
        Assert.All(results.Take(4), r => Assert.Null(r!["is_error"]));
        Assert.All(results.Skip(4), r =>
        {
            Assert.True((bool?)r!["is_error"]);
            Assert.Equal("Too many calls at once; ask for at most 4.", (string?)r["content"]);
        });
        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal("find_hymns,find_hymns,find_hymns,find_hymns", row.ToolsUsed);
    }

    [Fact]
    public async Task Lookups_and_fixes_are_limited_in_one_turn()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("Tell me all about Isaac Watts, and fix my second m.");
        JsonObject Search() => new() { ["query"] = "Isaac Watts" };
        JsonObject Article() => new() { ["title"] = "Isaac Watts" };
        JsonObject Picture() => new() { ["subject"] = "Isaac Watts" };
        JsonObject Fix() => new()
            { ["sheet_id"] = sheet.Id.ToString(), ["edits"] = new JsonArray("make the second m an f"), ["reason"] = "The hymnbook has f." };
        rig.Script(
            Calls(("wiki_search", Search()), ("wiki_search", Search()), ("wiki_search", Search())),
            Calls(("wiki_page", Article()), ("wiki_page", Article()), ("wiki_page", Article()), ("wiki_page", Article())),
            Calls(("find_picture", Picture()), ("find_picture", Picture()), ("find_picture", Picture()), ("find_picture", Picture())),
            Calls(("offer_fix", Fix()), ("offer_fix", Fix()), ("offer_fix", Fix()), ("offer_fix", Fix())),
            Answer("Isaac Watts wrote it, and here is the fix."));

        await rig.RunAsync(turn);

        // Two searches, three articles, three picture searches and three fixes a turn; the rest are told no and not run.
        void Limited(int chat, string tool, int allowed)
        {
            var results = rig.Claude.Chats[chat].Messages[^1]!["content"]!.AsArray();
            Assert.All(results.Take(allowed), r => Assert.Null(r!["is_error"]));
            Assert.All(results.Skip(allowed), r =>
            {
                Assert.True((bool?)r!["is_error"]);
                Assert.Equal($"That is enough {tool} for this message; answer with what you have.", (string?)r["content"]);
            });
            Assert.Equal(allowed + 1, results.Count);
        }
        Limited(1, "wiki_search", 2);
        Limited(2, "wiki_page", 3);
        Limited(3, "find_picture", 3);
        Limited(4, "offer_fix", 3);
        Assert.Equal(3, await rig.H.Db.AssistantProposals.AsNoTracking().CountAsync());
        Assert.Equal(AssistantTurnStatus.Answered, (await rig.TurnAsync(turn)).Status);
    }

    [Fact]
    public async Task Addresses_are_taken_out_of_the_follow_ups_and_a_fixs_reason()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("Fix my second m.");
        rig.Script(
            Calls(("offer_fix", new JsonObject
            {
                ["sheet_id"] = sheet.Id.ToString(), ["edits"] = new JsonArray("make the second m an f"),
                ["reason"] = "The hymnbook has f (https://hymnary.org/text/amazing_grace).",
            })),
            Answer("Here is the fix.", proposals: [Rig.Offered],
                followUps: ["Who wrote it? See https://example.com/watts", "https://example.com/only-an-address", "Sing it?"]));

        await rig.RunAsync(turn);

        var offered = await rig.H.Db.AssistantProposals.AsNoTracking().SingleAsync();
        Assert.Equal("The hymnbook has f.", offered.Reason);
        var stored = AssistantAnswer.Deserialize((await rig.TurnAsync(turn)).AnswerJson!);
        Assert.Equal(["Who wrote it? See", "Sing it?"], stored.FollowUps);
    }

    [Fact]
    public async Task Wikimedia_down_still_answers_without_pictures_and_without_the_lookup_credit()
    {
        using var rig = new Rig();
        rig.Reference.Down = true;
        var turn = rig.Ask("Show me Isaac Watts.");
        rig.Script(
            Calls(("find_picture", new JsonObject { ["subject"] = "Isaac Watts" }), ("wiki_search", new JsonObject { ["query"] = "Isaac Watts" })),
            Answer("I couldn't reach Wikipedia just now.", pictures: ["p1"], sources: [Reference.WattsUrl]));

        await rig.RunAsync(turn);

        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal(1, row.CreditsCharged);
        var stored = AssistantAnswer.Deserialize(row.AnswerJson!);
        Assert.Empty(stored.Pictures);
        Assert.Empty(stored.Sources);
        var results = rig.Claude.Chats[1].Messages[^1]!["content"]!.AsArray();
        Assert.All(results, r => Assert.True((bool?)r!["is_error"]));
        Assert.Equal(AiErrors.Busy.Message, (string?)results[0]!["content"]);
    }

    [Fact]
    public async Task Web_search_is_offered_only_while_the_web_can_be_searched()
    {
        using var rig = new Rig();
        rig.Research.Ready = true;
        var turn = rig.Ask("Who first sang When I Survey?");
        rig.Script(Answer("A Watts hymn."));

        await rig.RunAsync(turn);

        Assert.Equal(
            ["list_sheets", "get_sheet", "get_job", "read_page", "check_sheet", "offer_fix", "find_hymns", "hymn_story",
             "wiki_search", "wiki_page", "web_search", "find_picture"],
            Assert.Single(rig.Claude.Chats).Tools.Select(t => t.Name));
        // Not set up, it is not offered: A_plain_question_is_answered_and_charged_one_credit's list has no web_search.
    }

    [Fact]
    public async Task A_web_search_returns_its_pages_adds_the_lookup_credit_and_only_its_addresses_are_kept()
    {
        using var rig = new Rig();
        rig.Research.Ready = true;
        var turn = rig.Ask("Where was When I Survey first sung?");
        rig.Script(
            Calls(("web_search", new JsonObject { ["query"] = "When I Survey first sung", ["site"] = "https://www.Hymnary.org/text" })),
            Answer("Watts wrote it for communion.", sources: [Research.HymnaryUrl, "https://example.com/made-up", Research.ArchiveUrl]));

        await rig.RunAsync(turn);

        var (query, options) = Assert.Single(rig.Research.Searches);
        Assert.Equal("When I Survey first sung", query);
        Assert.Equal(["hymnary.org"], options.IncludeDomains);
        Assert.Equal(5, options.NumResults);
        var result = JsonNode.Parse((string)rig.Claude.Chats[1].Messages[^1]!["content"]![0]!["content"]!)!;
        var pages = result["pages"]!.AsArray();
        Assert.Equal(2, pages.Count);
        Assert.Equal((Research.HymnaryUrl, "2001-01-01T00:00:00.000Z"), ((string?)pages[0]!["url"], (string?)pages[0]!["date"]));
        Assert.Equal("First published in Hymns and Spiritual Songs, 1707.", (string?)pages[0]!["highlights"]![0]);
        Assert.Equal("Isaac Watts wrote it for a communion service.", (string?)pages[1]!["highlights"]![0]); // no highlights: its text

        var row = await rig.TurnAsync(turn);
        Assert.Equal(2, row.CreditsCharged);
        Assert.Equal("web_search", row.ToolsUsed);
        Assert.Equal([Research.HymnaryUrl, Research.ArchiveUrl], AssistantAnswer.Deserialize(row.AnswerJson!).Sources);
    }

    [Fact]
    public async Task Web_search_is_limited_to_two_a_turn_and_a_failed_one_costs_nothing()
    {
        using var rig = new Rig();
        rig.Research.Ready = true;
        rig.Research.Down = true;
        var turn = rig.Ask("Tell me everything about When I Survey.");
        JsonObject Search() => new() { ["query"] = "When I Survey" };
        rig.Script(
            Calls(("web_search", Search()), ("web_search", Search()), ("web_search", Search())),
            Answer("I couldn't search the web just now.", sources: [Research.HymnaryUrl]));

        await rig.RunAsync(turn);

        var results = rig.Claude.Chats[1].Messages[^1]!["content"]!.AsArray();
        Assert.All(results.Take(2), r => Assert.Equal(WebResearchErrors.Unavailable.Message, (string?)r!["content"]));
        Assert.Equal("That is enough web_search for this message; answer with what you have.", (string?)results[2]!["content"]);
        Assert.All(results, r => Assert.True((bool?)r!["is_error"]));
        Assert.Equal(2, rig.Research.Searches.Count);
        var row = await rig.TurnAsync(turn);
        Assert.Equal(1, row.CreditsCharged); // nothing found: no lookup credit
        Assert.Empty(AssistantAnswer.Deserialize(row.AnswerJson!).Sources);
    }

    [Fact]
    public async Task Claude_is_never_given_the_email_address()
    {
        using var rig = new Rig(email: Email, timeZone: "Europe/London", pro: true);
        var sheet = rig.Sheet("Grace");
        rig.OnSheet(sheet.Id);
        var turn = rig.Ask("What are my sheets, and explain this one.");
        rig.Script(
            Calls(("list_sheets", new JsonObject { ["query"] = null, ["limit"] = 5 }),
                  ("get_sheet", new JsonObject { ["sheet_id"] = sheet.Id.ToString() })),
            Answer("You have one sheet, Grace."));

        await rig.RunAsync(turn);

        Assert.Equal(2, rig.Claude.Chats.Count);
        foreach (var chat in rig.Claude.Chats)
        {
            var sent = chat.System + chat.Messages.ToJsonString()
                + string.Concat(chat.Tools.Select(t => t.Name + t.Description + t.InputSchema.ToJsonString()));
            Assert.DoesNotContain(Email, sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ada.obi", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Ada Obi", sent);
        }

        // What it is given, at the start of the newest message: the first name, the plan, the credits left, the time zone
        // and the sheet. The system prompt holds none of it.
        var member = (string)rig.Claude.Chats[0].Messages[^1]!["content"]![0]!["text"]!;
        Assert.StartsWith("<member>", member);
        Assert.Contains("First name: Ada\n", member);
        Assert.Contains("Plan: Pro", member);
        Assert.Contains("Credits left: 98", member);
        Assert.Contains("Time zone: Europe/London", member);
        Assert.Contains(sheet.Id.ToString(), member);
        Assert.Equal(AssistantPrompt.Writer, rig.Claude.Chats[0].System);

        // The next turn's credits differ, but the system prompt is byte for byte the same, so it stays cached.
        var next = rig.Ask("And the second bar?");
        rig.Script(Answer("Bar 2 is s m."));
        await rig.RunAsync(next);
        Assert.Equal(3, rig.Claude.Chats.Count);
        Assert.Equal(rig.Claude.Chats[0].System, rig.Claude.Chats[2].System);
        Assert.Contains("Credits left: 97", (string)rig.Claude.Chats[2].Messages[^1]!["content"]![0]!["text"]!);
        Assert.DoesNotContain("<member>", rig.Claude.Chats[2].Messages[0]!.ToJsonString());
    }

    [Fact]
    public async Task A_name_that_is_an_email_address_is_not_given_as_the_first_name()
    {
        using var rig = new Rig(email: Email, fullName: Email);
        var turn = rig.Ask("Hello?");
        rig.Script(Answer("Hello."));

        await rig.RunAsync(turn);

        var chat = Assert.Single(rig.Claude.Chats);
        Assert.DoesNotContain("@", chat.System + chat.Messages.ToJsonString());
        Assert.Contains("First name: \n", (string)chat.Messages[^1]!["content"]![0]!["text"]!);
    }

    [Fact]
    public async Task A_tool_that_throws_is_an_error_result_and_the_turn_still_answers()
    {
        using var rig = new Rig(failProposalSaves: true);
        rig.Reference.Throws = true;
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("Show me Watts and fix my second m.");
        rig.Script(
            Calls(("find_picture", new JsonObject { ["subject"] = "Isaac Watts" }),
                  ("offer_fix", new JsonObject { ["sheet_id"] = sheet.Id.ToString(), ["edits"] = new JsonArray("make the second m an f"), ["reason"] = "The page has f." }),
                  ("get_sheet", new JsonObject { ["sheet_id"] = sheet.Id.ToString() })),
            Answer("I couldn't do all of that just now.", proposals: [Rig.Offered]));

        await rig.RunAsync(turn);

        var results = rig.Claude.Chats[1].Messages[^1]!["content"]!.AsArray();
        Assert.Equal(3, results.Count);
        Assert.True((bool?)results[0]!["is_error"]);
        Assert.Equal(AssistantErrors.ToolFailed.Message, (string?)results[0]!["content"]);
        Assert.True((bool?)results[1]!["is_error"]);
        Assert.Equal(AssistantErrors.ToolFailed.Message, (string?)results[1]!["content"]);
        Assert.Null(results[2]!["is_error"]);
        Assert.Contains("Doh is G", (string?)results[2]!["content"]);

        // The failed proposal was not left to be saved again: every later save, the last one included, went through.
        var row = await rig.TurnAsync(turn);
        Assert.Equal(AssistantTurnStatus.Answered, row.Status);
        Assert.Equal(1, row.CreditsCharged);
        Assert.Equal("find_picture,offer_fix,get_sheet", row.ToolsUsed);
        Assert.Empty(AssistantAnswer.Deserialize(row.AnswerJson!).Proposals);
        Assert.False(await rig.H.Db.AssistantProposals.AnyAsync());
    }

    [Fact]
    public async Task Tool_results_keep_octave_marks_and_Yoruba_letters_readable()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Ọlọrun ni – Grace", [(55, 0.0), (59, 1.0), (62, 2.0), (67, 3.0)]);
        var turn = rig.Ask("Read it.");
        rig.Script(Calls(("get_sheet", new JsonObject { ["sheet_id"] = sheet.Id.ToString() })), Answer("Done."));

        await rig.RunAsync(turn);

        var content = (string)rig.Claude.Chats[1].Messages[^1]!["content"]![0]!["content"]!;
        Assert.Contains("Ọlọrun ni – Grace", content);
        Assert.Contains("\"octaveMark\":\"'\"", content);
        Assert.DoesNotContain("\\u", content);
    }

    [Fact]
    public void Addresses_written_in_the_answer_text_are_taken_out()
    {
        var text = ReadText(
            "Isaac Watts wrote it (https://en.wikipedia.org/wiki/Abide_with_Me_(hymn)). He wrote [many hymns](https://example.com/hymns), " +
            "see http://hymnary.org/person/Watts_Isaac.\n\nAsk me about the tune.");

        Assert.DoesNotContain("http", text);
        Assert.DoesNotContain("hymn)", text);
        Assert.Contains("He wrote many hymns,", text);
        Assert.EndsWith("\n\nAsk me about the tune.", text);
        // An answer without an address is kept exactly as written.
        Assert.Equal("Plain words, kept  as they are .", ReadText("Plain words, kept  as they are ."));
    }

    [Fact]
    public void The_bars_said_to_be_wrong_are_kept_apart_from_the_bars_mentioned()
    {
        var kept = AssistantAnswer.Read(new JsonObject
        {
            ["answer"] = "Bar 4 holds its d a beat short; bar 8, which repeats the line, holds it for two.",
            ["bars"] = new JsonArray(4, 8),
            ["flagged"] = new JsonArray(4, 4, -1),
            ["pictures"] = new JsonArray(),
            ["proposals"] = new JsonArray(),
            ["sources"] = new JsonArray(),
            ["followUps"] = new JsonArray(),
        }.ToJsonString(), new TurnLedger());

        Assert.Equal([4, 8], kept.Bars);
        Assert.Equal([4], kept.Flagged);
        // An answer kept before `flagged` was asked for reads back without it.
        var old = AssistantAnswer.Deserialize("""{"answer":"Yes.","bars":[3],"pictures":[],"proposals":[],"sources":[],"followUps":[]}""");
        Assert.Null(old.Flagged);
        Assert.Contains("flagged", AssistantAnswer.Schema()["required"]!.AsArray().Select(n => (string?)n));
    }

    private static string ReadText(string answer)
        => AssistantAnswer.Read(new JsonObject
        {
            ["answer"] = answer,
            ["bars"] = new JsonArray(),
            ["pictures"] = new JsonArray(),
            ["proposals"] = new JsonArray(),
            ["sources"] = new JsonArray(),
            ["followUps"] = new JsonArray(),
        }.ToJsonString(), new TurnLedger()).Answer;

    [Fact]
    public void A_title_is_never_cut_through_a_character()
    {
        var question = new string('a', 59) + "🎵 and the rest of the question";
        var title = AssistantTurnRunner.TitleFrom(question)!;
        Assert.Equal(new string('a', 59), title);
        Assert.False(char.IsHighSurrogate(title[^1]));
        Assert.Equal("Short one", AssistantTurnRunner.TitleFrom("  Short \n one "));
    }

    [Fact]
    public async Task Progress_is_published_on_the_conversation_stream()
    {
        using var rig = new Rig();
        var sheet = rig.Sheet("Grace");
        var turn = rig.Ask("Check Grace.");
        using var watch = rig.Events.Watch(AssistantEvents.Key(rig.Conversation.Id), "test")!;
        rig.Script(
            Calls(("check_sheet", new JsonObject { ["sheet_id"] = sheet.Id.ToString(), ["job_id"] = null })),
            Answer("Grace looks right."));

        await rig.RunAsync(turn);

        var seen = new List<JobEvent>();
        while (watch.Events.TryRead(out var e))
            seen.Add(e);
        Assert.True(seen.Count >= 3, $"saw {seen.Count}");
        Assert.All(seen, e => Assert.Equal(AssistantEvents.Turn, e.Name));
        Assert.Equal("assistant:" + rig.Conversation.Id, AssistantEvents.Key(rig.Conversation.Id));

        // Each publish follows the save it tells of: running, the tool's stage, then the answer.
        Assert.Equal(
            new (AssistantTurnStatus, string?)[]
            {
                (AssistantTurnStatus.Running, null), (AssistantTurnStatus.Running, "Checking bar lengths…"), (AssistantTurnStatus.Answered, null),
            },
            rig.Published);
    }

    // ── Scripted replies ─────────────────────────────────────────────────────────────────────────────────────────────

    internal static Result<ClaudeReply> Answer(
        string answer, int[]? bars = null, string[]? pictures = null, string[]? proposals = null, string[]? sources = null,
        string[]? followUps = null, int[]? flagged = null)
    {
        static JsonArray Of<T>(IEnumerable<T>? items) => new([.. (items ?? []).Select(i => (JsonNode?)JsonValue.Create(i))]);
        var json = new JsonObject
        {
            ["answer"] = answer,
            ["bars"] = Of(bars),
            ["flagged"] = Of(flagged),
            ["pictures"] = Of(pictures),
            ["proposals"] = Of(proposals),
            ["sources"] = Of(sources),
            ["followUps"] = Of(followUps),
        }.ToJsonString();
        return new ClaudeReply("end_turn",
            new JsonArray(new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "sig" },
                new JsonObject { ["type"] = "text", ["text"] = json }),
            Usage);
    }

    private static Result<ClaudeReply> Calls(params (string Name, JsonObject Input)[] calls)
    {
        var content = new JsonArray(new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "sig" });
        foreach (var (name, input) in calls)
            content.Add(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_" + Guid.NewGuid().ToString("N"), ["name"] = name, ["input"] = input });
        return new ClaudeReply("tool_use", content, Usage);
    }

    // ── The rig ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One member (Ada) with one conversation, scripted Claude, fake references and uploads, and a live event stream.</summary>
    internal sealed class Rig : IDisposable
    {
        public static readonly byte[] PageBytes = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

        private readonly Queue<Result<ClaudeReply>> _replies = new();
        private readonly Spy _spy;

        public Rig(AssistantSettings? settings = null, string email = "ada@example.com", string? timeZone = null, bool pro = false,
            string fullName = "Ada Obi", bool failProposalSaves = false, bool failSummarySaves = false)
        {
            H = new TestHarness(Now);
            Settings = settings ?? new AssistantSettings { Enabled = true };
            // The runner's own context on the same database; with failProposalSaves, a save holding a new proposal throws.
            RunDb = failProposalSaves || failSummarySaves
                ? new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>(H.Options)
                    .AddInterceptors(failSummarySaves ? new FailSummarySaves() : new FailProposalSaves()).Options)
                : H.Db;
            User = NoteFusion.Core.Entities.User.Create(fullName, email, "hash", Now.AddDays(-30));
            H.Db.Users.Add(User);
            H.Db.SaveChanges();
            if (timeZone is not null)
                H.Db.Users.Where(u => u.Id == User.Id).ExecuteUpdate(s => s.SetProperty(u => u.TimeZone, timeZone));
            if (pro)
            {
                var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_usd_notes", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
                H.Db.Plans.Add(plan);
                H.Db.Subscriptions.Add(Subscription.Start(User.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-5), Now.AddDays(25), null, Now.AddDays(-5)));
            }
            Pool = pro ? AssistantCreditPool.Pro : AssistantCreditPool.Free;
            Conversation = AssistantConversation.Start(User.Id, null, Now.AddHours(-1));
            H.Db.AssistantConversations.Add(Conversation);
            H.Db.SaveChanges();
            Claude = new FakeClaude(_replies, a => OnAsk(a));
            _spy = new Spy(Events, this);
        }

        public TestHarness H { get; }
        public ApplicationDbContext RunDb { get; }
        public AssistantSettings Settings { get; }
        public User User { get; }
        public AssistantCreditPool Pool { get; }
        public AssistantConversation Conversation { get; private set; }
        public FakeClaude Claude { get; }
        /// <summary>What <c>AskAsync</c> (the summary) answers.</summary>
        public Func<ClaudeAsk, Result<string>> OnAsk { get; set; } = _ => "{}";
        public Reference Reference { get; } = new();
        /// <summary>Exa, not set up unless a test says so.</summary>
        public Research Research { get; } = new();
        public Uploads Uploads { get; } = new();
        public InMemoryJobEvents Events { get; } = new();

        /// <summary>The turn's status and stage as saved, read back at each publish.</summary>
        public List<(AssistantTurnStatus, string?)> Published { get; } = [];

        /// <summary>Written in a scripted answer, it stands for the proposal offered in the turn (its id is made as the tool runs).</summary>
        public const string Offered = "{offered}";

        private Guid _running;

        public void Script(params Result<ClaudeReply>[] replies)
        {
            foreach (var r in replies)
                _replies.Enqueue(r);
        }

        public void OnSheet(Guid sheetId)
        {
            H.Db.AssistantConversations.Remove(Conversation);
            H.Db.SaveChanges();
            Conversation = AssistantConversation.Start(User.Id, sheetId, Now.AddHours(-1));
            H.Db.AssistantConversations.Add(Conversation);
            H.Db.SaveChanges();
        }

        public AssistantTurn Ask(string text, string? page = null)
        {
            var index = H.Db.AssistantTurns.Count(t => t.ConversationId == Conversation.Id);
            var turn = AssistantTurn.Queue(Conversation.Id, User.Id, index, text, Pool,
                AssistantCredits.HoldFor(page is not null, Settings), AssistantTurnRunner.EffortFor(page is not null), null, Now);
            if (page is not null)
            {
                var key = $"assistant/{User.Id:N}/{Guid.NewGuid():N}.jpg";
                Uploads.Files[key] = PageBytes;
                turn.AttachPage(page, key, "image/jpeg");
            }
            H.Db.AssistantTurns.Add(turn);
            H.Db.SaveChanges();
            return turn;
        }

        public void Answered(AssistantTurn turn, string answer)
        {
            turn.Start(Now);
            turn.Answer($$"""{"answer":{{System.Text.Json.JsonSerializer.Serialize(answer)}},"bars":[],"pictures":[],"proposals":[],"sources":[],"followUps":["More?"]}""", 1, Now);
            H.Db.SaveChanges();
        }

        public void Failed(AssistantTurn turn)
        {
            turn.Start(Now);
            turn.Fail("AI_FAILED", Now);
            H.Db.SaveChanges();
        }

        /// <summary>A sheet in G major, 3/4; by default a two-beat pickup, d s m.</summary>
        public Transcription Sheet(string title, (int Pitch, double Start)[]? notes = null)
        {
            var sheet = new Transcription(User.Id, title, new MusicalKey(7, KeyMode.Major), 90, "3/4", "<score/>",
                (notes ?? [(55, 2.0), (62, 3.0), (59, 4.0)]).Select(n => new NoteEvent { PitchMidi = n.Pitch, StartBeat = n.Start, DurationBeats = 1, Confidence = 0.9 }), 0.8);
            H.Db.Transcriptions.Add(sheet);
            H.Db.SaveChanges();
            return sheet;
        }

        /// <summary>A page's job: read into a sheet, still being read, or (<paramref name="failed"/>) ended without one.</summary>
        public TranscriptionJob PageJob(string jobId, bool settled = true, bool failed = false)
        {
            var job = TranscriptionJob.Record(jobId, User.Id, Now);
            if (failed)
                job.Settle(null, Now, "TRANS_FAILED");
            else if (settled)
                job.Settle(PageResult, Now);
            H.Db.TranscriptionJobs.Add(job);
            H.Db.SaveChanges();
            return job;
        }

        /// <summary>The engine finishing a page's job.</summary>
        public void SettlePage(TranscriptionJob job)
        {
            job.Settle(PageResult, Now);
            H.Db.SaveChanges();
        }

        private static string PageResult => TranscriptionResultCache.Serialize(new TranscriptionResultDto("G major", 0.9, 90, "3/4", "<score/>", "",
            [new NoteEventDto(55, 2, 1, 5, "s", ",", 0.9), new NoteEventDto(60, 3, 1, 1, "d", "", 0.9)], [], 0.8));

        /// <summary>Run before each chat reaches Claude, with how many it was sent before it.</summary>
        public Action<int>? BeforeChat { get; set; }

        public async Task RunAsync(AssistantTurn turn)
        {
            _running = turn.Id;
            var claude = new OfferedProposalClaude(Claude, H, () => BeforeChat?.Invoke(Claude.Chats.Count));
            var tools = new AssistantTools(new SheetTools(RunDb, H.Clock), new FixTools(RunDb, H.Clock), HymnCatalogue.Load(), Reference, Research);
            var runner = new AssistantTurnRunner(RunDb, H.Clock, claude, tools, Uploads, _spy, Settings, NullLogger<AssistantTurnRunner>.Instance);
            await runner.RunAsync(turn.Id, CancellationToken.None);
        }

        public Task<AssistantTurn> TurnAsync(AssistantTurn turn)
            => H.Db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Id == turn.Id);

        public void Dispose()
        {
            if (!ReferenceEquals(RunDb, H.Db))
                RunDb.Dispose();
            H.Dispose();
        }

        /// <summary>A save that writes a conversation's summary refused as a concurrent change would be.</summary>
        private sealed class FailSummarySaves : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (eventData.Context!.ChangeTracker.Entries<AssistantConversation>().Any(e => e.Property(c => c.Summary).IsModified))
                    throw new DbUpdateConcurrencyException("The conversation changed under the summary.");
                return base.SavingChangesAsync(eventData, result, cancellationToken);
            }
        }

        /// <summary>The database refusing any save that holds a new proposal, as a lost connection or a constraint would.</summary>
        private sealed class FailProposalSaves : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (eventData.Context!.ChangeTracker.Entries<AssistantProposal>().Any(e => e.State == EntityState.Added))
                    throw new DbUpdateException("The database refused the proposal.");
                return base.SavingChangesAsync(eventData, result, cancellationToken);
            }
        }

        /// <summary>Hands every event on, and notes the turn as the database holds it at that moment.</summary>
        private sealed class Spy(InMemoryJobEvents inner, Rig rig) : IJobEvents
        {
            public JobWatch? Watch(string jobId, string watcher, bool away = false) => inner.Watch(jobId, watcher, away);

            public bool IsWatched(string jobId) => inner.IsWatched(jobId);

            public int Publish(string jobId, JobEvent jobEvent)
            {
                var row = rig.H.Db.AssistantTurns.AsNoTracking().Single(t => t.Id == rig._running);
                rig.Published.Add((row.Status, row.Stage));
                return inner.Publish(jobId, jobEvent);
            }
        }
    }

    /// <summary>Claude that names the proposal offered in the turn where its scripted answer says <see cref="Rig.Offered"/>.</summary>
    private sealed class OfferedProposalClaude(FakeClaude inner, TestHarness h, Action before) : IClaude
    {
        public bool Ready => true;

        public Task<Result<string>> AskAsync(ClaudeAsk ask, CancellationToken ct) => inner.AskAsync(ask, ct);

        public async Task<Result<ClaudeReply>> ChatAsync(ClaudeChat chat, CancellationToken ct)
        {
            before();
            var reply = await inner.ChatAsync(chat, ct);
            if (reply.IsFailure || reply.Value.StopReason != "end_turn" || !reply.Value.Content.ToJsonString().Contains(Rig.Offered))
                return reply;
            var offered = h.Db.AssistantProposals.AsNoTracking().Select(p => p.Id).SingleOrDefault();
            var content = new JsonArray([.. reply.Value.Content.Select(b =>
                (string?)b!["type"] == "text"
                    ? new JsonObject { ["type"] = "text", ["text"] = ((string)b["text"]!).Replace(Rig.Offered, offered.ToString()) }
                    : b.DeepClone())]);
            return new ClaudeReply(reply.Value.StopReason, content, reply.Value.Usage);
        }
    }

    /// <summary>Wikipedia and Commons for the tests: one page, one search hit and one picture, or all of it unreachable.</summary>
    internal sealed class Reference : IReference
    {
        public const string WattsUrl = "https://en.wikipedia.org/wiki/Isaac_Watts";

        public static readonly Picture Watts = new("File:Watts portrait.jpg", "https://commons.wikimedia.org/wiki/File:Watts_portrait.jpg",
            "https://upload.wikimedia.org/wikipedia/commons/thumb/w/watts.jpg/640px-watts.jpg", "Unknown painter", "CC BY-SA 4.0", "Unknown painter / CC BY-SA 4.0");

        public bool Down { get; set; }

        /// <summary>The client itself throws, as a bug in it would.</summary>
        public bool Throws { get; set; }

        public Task<Result<IReadOnlyList<WikiHit>>> SearchAsync(string query, CancellationToken ct)
            => Task.FromResult(Down
                ? Result.Failure<IReadOnlyList<WikiHit>>(AiErrors.Busy)
                : Result.Success<IReadOnlyList<WikiHit>>([new WikiHit("Isaac Watts", WattsUrl, "English hymn writer")]));

        public Task<Result<WikiPage>> PageAsync(string title, CancellationToken ct)
            => Task.FromResult(Down
                ? Result.Failure<WikiPage>(AiErrors.Busy)
                : Result.Success(new WikiPage("Isaac Watts", WattsUrl, "Isaac Watts (1674–1748) was an English hymn writer.")));

        public Task<Result<IReadOnlyList<Picture>>> PicturesAsync(string subject, CancellationToken ct)
            => Throws ? throw new InvalidOperationException("The picture client broke.") : Task.FromResult(Down
                ? Result.Failure<IReadOnlyList<Picture>>(AiErrors.Busy)
                : Result.Success<IReadOnlyList<Picture>>([Watts]));
    }

    /// <summary>Exa for the tests: two pages, or (Down) unreachable; every search kept.</summary>
    internal sealed class Research : IWebResearch
    {
        public const string HymnaryUrl = "https://hymnary.org/text/when_i_survey_the_wondrous_cross";
        public const string ArchiveUrl = "https://www.hymnologyarchive.com/when-i-survey-the-wondrous-cross";

        public bool Ready { get; set; }

        public bool Down { get; set; }

        public List<(string Query, WebSearchOptions Options)> Searches { get; } = [];

        public Task<Result<IReadOnlyList<WebSource>>> SearchAsync(string query, WebSearchOptions options, CancellationToken ct)
        {
            Searches.Add((query, options));
            return Task.FromResult(Down
                ? Result.Failure<IReadOnlyList<WebSource>>(WebResearchErrors.Unavailable)
                : Result.Success<IReadOnlyList<WebSource>>(
                [
                    new WebSource("When I Survey the Wondrous Cross", HymnaryUrl, "2001-01-01T00:00:00.000Z",
                        ["First published in Hymns and Spiritual Songs, 1707."], "Full text."),
                    new WebSource("When I Survey: its history", ArchiveUrl, null, [], "Isaac Watts wrote it for a communion service."),
                ]));
        }
    }

    /// <summary>The page store, in memory.</summary>
    internal sealed class Uploads : IAssistantUploads
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public Task<Result<string>> SaveAsync(Guid userId, byte[] data, string mediaType, CancellationToken ct)
        {
            var key = $"assistant/{userId:N}/{Guid.NewGuid():N}";
            Files[key] = data;
            return Task.FromResult(Result.Success(key));
        }

        public Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct)
            => Task.FromResult(Files.TryGetValue(key, out var data) ? Result.Success(data) : Result.Failure<byte[]>(AssistantErrors.NotFound));

        public Task<IReadOnlyCollection<string>> DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
        {
            foreach (var key in keys)
                Files.Remove(key);
            return Task.FromResult<IReadOnlyCollection<string>>([]);
        }

        public Task DeleteAllForUserAsync(Guid userId, CancellationToken ct)
        {
            foreach (var key in Files.Keys.Where(k => k.StartsWith($"assistant/{userId:N}/", StringComparison.Ordinal)).ToList())
                Files.Remove(key);
            return Task.CompletedTask;
        }
    }
}
