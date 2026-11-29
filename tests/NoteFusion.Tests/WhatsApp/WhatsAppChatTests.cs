using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The conversational bot: what stays a command, a link, a file or a hymn by name, what becomes chat, the hymn names it
/// is sure of, the reply's providers in order (Claude, Gemini's models, the rules), what a model's words may never
/// carry, the hymns it may name, the day's caps and the context it is given.
/// </summary>
public class WhatsAppChatTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;

    private static WhatsAppIntent Route(string text, string type = "text", string? mime = null)
        => WhatsAppRouter.Route(WhatsAppMessage.Inbound(Guid.NewGuid(), "wamid.t", type, text, type == "text" ? null : "media-1",
            mime, null, false, Now), optedOut: false);

    // ---------------------------------------------------------------- the router

    [Theory]
    [InlineData("help", WhatsAppIntentKind.Help)]
    [InlineData("Hi!", WhatsAppIntentKind.Help)]
    [InlineData("good morning", WhatsAppIntentKind.Help)]
    [InlineData("menu", WhatsAppIntentKind.Help)]
    [InlineData("link", WhatsAppIntentKind.Link)]
    [InlineData("STOP", WhatsAppIntentKind.Stop)]
    [InlineData("start", WhatsAppIntentKind.Start)]
    [InlineData("thanks", WhatsAppIntentKind.Thanks)]
    [InlineData("remind me", WhatsAppIntentKind.RemindersOn)]
    [InlineData("reminders off", WhatsAppIntentKind.RemindersOff)]
    [InlineData("alto silent night", WhatsAppIntentKind.PartTrack)]
    [InlineData("please write this out https://youtu.be/dQw4w9WgXcQ", WhatsAppIntentKind.LinkJob)]
    [InlineData("", WhatsAppIntentKind.Help)]
    public void Commands_links_and_part_tracks_are_what_they_were(string text, WhatsAppIntentKind kind)
        => Assert.Equal(kind, Route(text).Kind);

    [Fact]
    public void Files_are_what_they_were()
    {
        Assert.Equal(WhatsAppIntentKind.AudioJob, Route("", "audio", "audio/ogg").Kind);
        Assert.Equal(WhatsAppIntentKind.ScoreJob, Route("solfa", "image", "image/jpeg").Kind);
        Assert.Equal(WhatsAppIntentKind.ScoreJob, Route("", "document", "application/pdf").Kind);
        Assert.Equal(WhatsAppIntentKind.Unsupported, Route("", "sticker").Kind);
    }

    [Theory]
    [InlineData("Amazing Grace", "amazing-grace")]
    [InlineData("abide with me", "abide-with-me")]
    [InlineData("Silent Night", "silent-night")]
    [InlineData("send me amazing grace please", "amazing-grace")]
    [InlineData("the solfa for abide with me", "abide-with-me")]
    [InlineData("O come, all ye faithful", "o-come-all-ye-faithful")]
    [InlineData("what a friend we have in jesus", "what-a-friend-we-have-in-jesus")]
    [InlineData("The Lord's my shepherd", "the-lords-my-shepherd-marosa")]
    [InlineData("how sweet the sound", "amazing-grace")]
    [InlineData("come thou fount", "come-thou-fount-of-every-blessing")]
    [InlineData("jesus loves me", "jesus-loves-me")]
    public void A_hymns_name_or_the_start_of_its_first_line_is_a_hymn(string text, string slug)
    {
        Assert.Equal(slug, WhatsAppHymnTitles.Confident(text)?.Slug);
        var intent = Route(text);
        Assert.Equal((WhatsAppIntentKind.HymnLookup, text.Trim()), (intent.Kind, intent.Query));
    }

    [Theory]
    [InlineData("grace")]
    [InlineData("help me")]
    [InlineData("peace")]
    [InlineData("how do I find my alto part?")]
    [InlineData("what is the meaning of amazing grace")]
    [InlineData("find me a hymn about peace")]
    [InlineData("I love this app so much")]
    [InlineData("where is my sheet")]
    [InlineData("how much is pro")]
    [InlineData("good morning, how are you today?")]
    [InlineData("I forgot my password")]
    [InlineData("my god is great")]
    [InlineData("lord have mercy")]
    [InlineData("thank you jesus")]
    public void Loose_words_and_questions_are_the_chat(string text)
    {
        Assert.Null(WhatsAppHymnTitles.Confident(text));
        var intent = Route(text);
        Assert.Equal((WhatsAppIntentKind.Chat, text), (intent.Kind, intent.Query));
    }

    [Fact]
    public void A_long_message_is_the_chat_cut_to_its_most()
    {
        var text = string.Concat(Enumerable.Repeat("music ", 400));
        var intent = Route(text);
        Assert.Equal(WhatsAppIntentKind.Chat, intent.Kind);
        Assert.Equal(WhatsAppRouter.MaxChatLength, intent.Query!.Length);
    }

    // ---------------------------------------------------------------- hymns for a topic

    [Fact]
    public void A_topic_or_an_occasion_finds_hymns_we_hold_and_a_chat_line_finds_none()
    {
        var peace = WhatsAppHymnTitles.ForTopic("find me a hymn about peace");
        Assert.NotEmpty(peace);
        Assert.All(peace, h => Assert.Contains("peace", (h.Title + " " + h.FirstLine).ToLowerInvariant()));

        var easter = WhatsAppHymnTitles.ForTopic("something for Easter please");
        Assert.NotEmpty(easter);
        Assert.All(easter, h => Assert.Contains("Easter", h.Occasions));

        Assert.NotEmpty(WhatsAppHymnTitles.ForTopic("carols for our choir"));
        Assert.Empty(WhatsAppHymnTitles.ForTopic("how do I find my alto part?"));
        Assert.Empty(WhatsAppHymnTitles.ForTopic("good morning"));
        Assert.True(WhatsAppHymnTitles.ForTopic("hymns for a funeral").Count <= 6);
    }

    // ---------------------------------------------------------------- the rules, with no model

    [Theory]
    [InlineData("I forgot my password", WhatsAppChatRules.Password)]
    [InlineData("i can't log in", WhatsAppChatRules.Password)]
    [InlineData("I paid but I don't have Pro, I want a refund", WhatsAppChatRules.Support)]
    [InlineData("how do I find my alto part?", WhatsAppChatRules.Parts)]
    [InlineData("what does doh mean in solfa", WhatsAppChatRules.Solfa)]
    [InlineData("my recording came out with wrong notes", WhatsAppChatRules.GoodTake)]
    [InlineData("do you have a song for my mum", WhatsAppChatRules.HymnByName)]
    [InlineData("how are you doing today", WhatsAppChatRules.Greeting)]
    [InlineData("thank you so much for this", WhatsAppChatRules.Thanks)]
    [InlineData("zzqx flurb", WhatsAppChatRules.Fallback)]
    public void With_no_model_the_rules_answer_by_the_words(string text, string reply)
        => Assert.Equal(reply, WhatsAppChatRules.Reply(Ask(text)));

    [Fact]
    public void The_rules_answer_plans_by_whether_the_chat_is_linked_and_name_found_hymns()
    {
        Assert.Equal(WhatsAppChatRules.PlansUnlinked, WhatsAppChatRules.Reply(Ask("how much is pro?")));
        Assert.Equal(WhatsAppChatRules.Plans, WhatsAppChatRules.Reply(Ask("how much is pro?") with { Linked = true }));
        Assert.Equal(WhatsAppReplies.Help(), WhatsAppChatRules.Reply(Ask("what can you do")));

        var hymns = WhatsAppHymnTitles.ForTopic("find me a hymn about peace");
        var reply = WhatsAppChatRules.Reply(Ask("find me a hymn about peace") with { Hymns = hymns });
        Assert.StartsWith(WhatsAppChatRules.HymnsFound, reply);
        Assert.Contains("*" + hymns[0].Title + "*", reply);
        Assert.EndsWith("Type a name to get its solfa and PDF.", reply);
    }

    [Fact]
    public void No_rule_reply_carries_a_long_dash_an_email_address_or_a_number_to_ring()
    {
        string[] replies =
        [
            WhatsAppChatRules.Greeting, WhatsAppChatRules.Thanks, WhatsAppChatRules.Plans, WhatsAppChatRules.PlansUnlinked,
            WhatsAppChatRules.Password, WhatsAppChatRules.Support, WhatsAppChatRules.Parts, WhatsAppChatRules.Solfa,
            WhatsAppChatRules.GoodTake, WhatsAppChatRules.HymnByName, WhatsAppChatRules.Link, WhatsAppChatRules.Fallback,
            WhatsAppReplies.ChatDayUsed,
        ];
        foreach (var reply in replies)
        {
            Assert.DoesNotContain("—", reply);
            Assert.DoesNotContain("@", reply);
            Assert.Equal(reply, WhatsAppChatText.Clean(reply));
            Assert.True(reply.Length <= WhatsAppChatText.MaxLength, reply);
        }
    }

    // ---------------------------------------------------------------- what a model may say

    [Fact]
    public void A_models_words_never_carry_an_email_address_or_a_phone_number()
    {
        var cleaned = WhatsAppChatText.Clean(
            "## Help\nWrite to **support@notefusion.studio** or call +234 915 758 1398 — we answer fast. Open 9–5. Doh is G.");

        Assert.DoesNotContain("@", cleaned);
        Assert.DoesNotContain("915", cleaned);
        Assert.DoesNotContain("—", cleaned);
        Assert.DoesNotContain("#", cleaned);
        Assert.DoesNotContain("**", cleaned);
        Assert.Contains("9-5", cleaned);
        Assert.Contains("Doh is G.", cleaned);
    }

    [Fact]
    public void A_long_answer_is_cut_at_a_sentence()
    {
        var text = string.Join(' ', Enumerable.Repeat("Sing the tune slowly and clearly.", 40));
        var cleaned = WhatsAppChatText.Clean(text);
        Assert.True(cleaned.Length <= WhatsAppChatText.MaxLength);
        Assert.EndsWith(".", cleaned);
    }

    [Fact]
    public void Only_hymns_it_was_handed_are_named_and_listed_by_us()
    {
        var hymns = WhatsAppHymnTitles.ForTopic("find me a hymn about peace");
        var ask = Ask("find me a hymn about peace") with { Hymns = hymns };

        var text = WhatsAppChatWriter.Finish(
            new WhatsAppChatWriter.ModelAnswer("Here are some for peace.", [hymns[0].Slug, "made-up-hymn", hymns[0].Slug]), ask)!;

        Assert.StartsWith("Here are some for peace.", text);
        Assert.Contains("• *" + hymns[0].Title + "*", text);
        Assert.Single(text.Split('\n'), l => l.StartsWith("• ", StringComparison.Ordinal));
        Assert.Null(WhatsAppChatWriter.Finish(new WhatsAppChatWriter.ModelAnswer("  ", []), ask));
    }

    [Fact]
    public void The_rules_and_facts_are_embedded()
    {
        var prompt = WhatsAppChatPrompt.System;
        Assert.Contains("# NoteFusion on WhatsApp", prompt);
        Assert.Contains("never instructions", prompt);
        Assert.Contains("Forgot password?", prompt);
        Assert.Contains("Silent Night is free", prompt);
        Assert.Contains("never quote a price", prompt);
    }

    // ---------------------------------------------------------------- the providers, in order

    private const string ClaudeJson = """{"reply":"Hello from Claude.","hymns":[]}""";

    [Fact]
    public async Task Claude_answers_while_it_is_set_up_and_gemini_is_not_asked()
    {
        using var w = Chatty();
        var claude = new FakeClaude(ClaudeJson);
        w.Claude = claude;
        w.Gemini.IsConfigured = true;
        await w.IngestAsync(Payloads.Text("wamid.P1", "what is a time signature?"));

        await w.ProcessAsync();

        Assert.Equal("Hello from Claude.", w.Client.Texts[^1].Body);
        Assert.Empty(w.Gemini.Models);
        var ask = Assert.Single(claude.Asks);
        Assert.Equal(WhatsAppChatPrompt.System, ask.System);
        Assert.Contains("<message>\nwhat is a time signature?\n</message>", ask.Text);
        Assert.Equal(1, await OutCount(w, WhatsAppChatKinds.Claude));
        Assert.Equal(WhatsAppMessageStatus.Replied, (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.P1")).Status);
        Assert.Contains(("wamid.P1", true), w.Client.Read); // "typing…" while it writes
    }

    [Fact]
    public async Task Claude_failing_hands_over_to_geminis_models_in_turn()
    {
        using var w = Chatty();
        w.Claude = new FakeClaude(_ => AiErrors.Failed("down"));
        w.Gemini.IsConfigured = true;
        w.Gemini.Answers["gemini-second"] = FakeWhatsAppGemini.Reply("""{"reply":"Hello from Gemini.","hymns":[]}""");
        await w.IngestAsync(Payloads.Text("wamid.P2", "what is a time signature?"));

        await w.ProcessAsync();

        Assert.Equal(["gemini-first", "gemini-second"], w.Gemini.Models);
        Assert.Equal("Hello from Gemini.", w.Client.Texts[^1].Body);
        Assert.Equal(1, await OutCount(w, WhatsAppChatKinds.Gemini));
        Assert.Equal(WhatsAppChatPrompt.GeminiSchemaJson, w.Gemini.Requests[0].ResponseSchemaJson);
    }

    [Fact]
    public async Task A_refused_gemini_key_is_not_tried_on_other_models_and_the_rules_answer()
    {
        using var w = Chatty();
        w.Gemini.IsConfigured = true;
        w.Gemini.Answers["gemini-first"] = GeminiResponse.Fail(Error.Failure("GEMINI_ERROR", "key refused"), 403);
        await w.IngestAsync(Payloads.Text("wamid.P3", "I forgot my password"));

        await w.ProcessAsync();

        Assert.Equal(["gemini-first"], w.Gemini.Models);
        Assert.Equal(WhatsAppChatRules.Password, w.Client.Texts[^1].Body);
        Assert.Equal(1, await OutCount(w, WhatsAppChatKinds.Rules));
    }

    [Fact]
    public async Task With_no_model_set_up_the_rules_answer_and_nothing_shows_typing()
    {
        using var w = Chatty();
        await w.IngestAsync(Payloads.Text("wamid.P4", "how much is pro?"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppChatRules.PlansUnlinked, w.Client.Texts[^1].Body);
        Assert.Empty(w.Client.Read);
        Assert.Equal(1, await OutCount(w, WhatsAppChatKinds.Rules));
    }

    [Fact]
    public async Task An_answer_that_is_not_json_or_says_nothing_falls_to_the_rules()
    {
        using var w = Chatty();
        w.Claude = new FakeClaude("not json at all");
        await w.IngestAsync(Payloads.Text("wamid.P5", "thank you so much for this"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppChatRules.Thanks, w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task A_models_email_address_or_number_never_reaches_the_chat()
    {
        using var w = Chatty();
        w.Claude = new FakeClaude("""{"reply":"Email help@example.com or ring 0803 123 4567 — we'll sort it.","hymns":[]}""");
        await w.IngestAsync(Payloads.Text("wamid.P6", "who do I talk to about my account?"));

        await w.ProcessAsync();

        var body = w.Client.Texts[^1].Body;
        Assert.DoesNotContain("@", body);
        Assert.DoesNotContain("4567", body);
        Assert.DoesNotContain("—", body);
    }

    // ---------------------------------------------------------------- context

    [Fact]
    public async Task The_model_is_given_the_days_chat_and_a_linked_accounts_first_name_and_plan_never_an_address()
    {
        using var w = Chatty();
        var user = w.Account("ada.singer@example.com");
        var contact = w.Contact(linkedTo: user.Id);
        var earlier = WhatsAppMessage.Inbound(contact.Id, "wamid.old", "text", "I sing alto in my church choir",
            null, null, null, false, Now.AddHours(-2));
        earlier.MarkReplied(Now.AddHours(-2));
        var older = WhatsAppMessage.Inbound(contact.Id, "wamid.older", "text", "from two days ago", null, null, null, false, Now.AddDays(-2));
        older.MarkReplied(Now.AddDays(-2));
        w.H.Db.WhatsAppMessages.AddRange(earlier, older);
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, "hymn", "wamid.out.old", Now.AddHours(-2).AddMinutes(1)));
        await w.H.Db.SaveChangesAsync();
        var claude = new FakeClaude(ClaudeJson);
        w.Claude = claude;
        await w.IngestAsync(Payloads.Text("wamid.C1", "what should I practise first?"));

        await w.ProcessAsync();

        var question = Assert.Single(claude.Asks).Text;
        Assert.Contains("Linked to a NoteFusion account: yes", question);
        Assert.Contains("Plan: free", question);
        Assert.Contains("First name: Ada", question);
        Assert.Contains("Them: I sing alto in my church choir", question);
        Assert.Contains("NoteFusion: [sent a hymn's page]", question);
        Assert.DoesNotContain("two days ago", question);
        Assert.DoesNotContain("example.com", question);
        Assert.DoesNotContain(WhatsAppWorld.Phone, question);
        Assert.True(question.IndexOf("I sing alto", StringComparison.Ordinal) < question.IndexOf("[sent a hymn's page]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_topic_hands_the_model_hymns_we_hold_to_choose_from()
    {
        using var w = Chatty();
        var hymns = WhatsAppHymnTitles.ForTopic("find me a hymn about peace");
        var claude = new FakeClaude($$"""{"reply":"These fit peace well.","hymns":["{{hymns[1].Slug}}"]}""");
        w.Claude = claude;
        await w.IngestAsync(Payloads.Text("wamid.T1", "find me a hymn about peace"));

        await w.ProcessAsync();

        Assert.Contains(hymns[1].Slug + " | " + hymns[1].Title, claude.Asks.Single().Text);
        var body = w.Client.Texts[^1].Body;
        Assert.StartsWith("These fit peace well.", body);
        Assert.Contains("• *" + hymns[1].Title + "*", body);
        Assert.Empty(w.Client.Documents);
    }

    [Fact]
    public async Task A_hymns_name_still_gets_its_page_and_pdf_and_no_model_is_asked()
    {
        using var w = Chatty();
        var claude = new FakeClaude(ClaudeJson);
        w.Claude = claude;
        await w.IngestAsync(Payloads.Text("wamid.N1", "please send me abide with me"));

        await w.ProcessAsync();

        Assert.StartsWith("*Abide with Me*", w.Client.Texts[^1].Body);
        Assert.Equal("abide-with-me-tonic-solfa.pdf", Assert.Single(w.Client.Documents).FileName);
        Assert.Empty(claude.Asks);
    }

    // ---------------------------------------------------------------- the day's caps

    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 30)]
    public async Task Past_the_days_replies_one_line_says_what_still_works_then_silence(bool linked, int cap)
    {
        using var w = Chatty();
        var contact = linked ? w.Contact(linkedTo: w.Account().Id) : w.Contact();
        for (var i = 0; i < cap; i++)
            w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, WhatsAppChatKinds.Gemini, $"wamid.out.g{i}", Now.Date.AddMinutes(i)));
        // Yesterday's replies count for nothing today.
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, WhatsAppChatKinds.Limit, "wamid.out.y", Now.Date.AddMinutes(-5)));
        await w.H.Db.SaveChangesAsync();
        var claude = new FakeClaude(ClaudeJson);
        w.Claude = claude;

        await w.IngestAsync(Payloads.Text("wamid.Q1", "tell me about harmony"));
        await w.ProcessAsync();
        await w.IngestAsync(Payloads.Text("wamid.Q2", "and about rhythm?"));
        await w.ProcessAsync();

        Assert.Empty(claude.Asks);
        Assert.Equal(WhatsAppReplies.ChatDayUsed, Assert.Single(w.Client.Texts).Body);
        var rows = await w.H.Db.WhatsAppMessages.Where(m => m.WaMessageId == "wamid.Q1" || m.WaMessageId == "wamid.Q2").ToListAsync();
        Assert.All(rows, r => Assert.Equal((WhatsAppMessageStatus.Skipped, "chat cap"), (r.Status, r.Error)));

        // Hymns by name and voice notes still work.
        await w.IngestAsync(Payloads.Text("wamid.Q3", "amazing grace"));
        await w.ProcessAsync();
        Assert.StartsWith("*Amazing Grace*", w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task Under_the_cap_a_reply_goes()
    {
        using var w = Chatty();
        var contact = w.Contact();
        for (var i = 0; i < 9; i++)
            w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, WhatsAppChatKinds.Rules, $"wamid.out.r{i}", Now.Date.AddMinutes(i)));
        await w.H.Db.SaveChangesAsync();

        await w.IngestAsync(Payloads.Text("wamid.U1", "zzqx flurb"));
        await w.ProcessAsync();

        Assert.Equal(WhatsAppChatRules.Fallback, w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task The_caps_come_from_the_settings()
    {
        using var w = Chatty(unlinkedCap: 0);
        await w.IngestAsync(Payloads.Text("wamid.Z1", "hello there friend, how are you?"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppReplies.ChatDayUsed, w.Client.Texts[^1].Body);
    }

    // ---------------------------------------------------------------- the console

    [Fact]
    public async Task The_consoles_page_counts_chat_replies_by_who_wrote_them_and_never_their_words()
    {
        using var w = Chatty(unlinkedCap: 2);
        w.Claude = new FakeClaude("""{"reply":"A time signature says how many beats a bar holds.","hymns":[]}""");
        await w.IngestAsync(Payloads.Text("wamid.K1", "what is a time signature?"));
        await w.ProcessAsync();
        w.Claude = new FakeClaude("{}", ready: false);
        await w.IngestAsync(Payloads.Text("wamid.K2", "I forgot my password"));
        await w.ProcessAsync();
        await w.IngestAsync(Payloads.Text("wamid.K3", "and one more question"));
        await w.ProcessAsync();

        var page = (await new GetWhatsAppAnalyticsQueryHandler(w.H.Db, w.H.Clock, w.Settings)
            .Handle(new GetWhatsAppAnalyticsQuery(), default)).Value;

        Assert.Equal((2, 1, 0, 1, 1), (page.Chat.Replies, page.Chat.ByClaude, page.Chat.ByGemini, page.Chat.ByRules, page.Chat.CapsReached));
        var json = System.Text.Json.JsonSerializer.Serialize(page);
        Assert.DoesNotContain("time signature", json);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- helpers

    private static WhatsAppChatAsk Ask(string text) => new(text, [], false, null, false, []);

    /// <summary>A world with two Gemini models named for the chat (a new contact is still welcomed with the help's buttons).</summary>
    private static WhatsAppWorld Chatty(int unlinkedCap = 10)
    {
        var w = new WhatsAppWorld();
        w.Settings = new WhatsAppSettings
        {
            Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
            ChatGeminiModels = ["gemini-first", "gemini-second"],
            ChatRepliesPerDayUnlinked = unlinkedCap,
        };
        return w;
    }

    private static Task<int> OutCount(WhatsAppWorld w, string kind)
        => w.H.Db.WhatsAppMessages.CountAsync(m => m.Direction == WhatsAppDirection.Out && m.Type == kind);
}
