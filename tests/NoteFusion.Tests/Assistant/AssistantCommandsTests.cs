using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Hymns.Dtos;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Ai;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;
using SkiaSharp;

namespace NoteFusion.Tests.Assistant;

/// <summary>
/// Notes' API, handler by handler: every route hidden while it is off or not allowed, a message queued holding its credits, a
/// page sent for transcription with the message (refused whole when the transcription is), the day's ceiling before the credits,
/// only the caller's own conversations, proposals and sheets, and a conversation deleted with its turns, proposals and pages.
/// </summary>
public class AssistantCommandsTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly AssistantSettings On = new() { Enabled = true };

    [Fact]
    public async Task Every_route_is_404_while_Notes_is_off_or_for_a_member_in_phase_1()
    {
        using var rig = new Rig();
        var admin = rig.Admin("femi@example.com");
        var member = rig.Member("ada@example.com");
        var conversation = rig.Conversation(admin);
        var turn = rig.Turn(conversation, "Why fe?", AssistantTurnStatus.Answered);
        var proposal = rig.Proposal(turn, Guid.NewGuid());

        foreach (var (who, settings) in new[] { (admin, new AssistantSettings()), (member, On), (member, new AssistantSettings()) })
        {
            var calls = rig.As(who, settings);
            AssertOff(await calls.HomeAsync());
            AssertOff(await calls.StartAsync(null));
            AssertOff(await calls.ThreadAsync(conversation.Id));
            AssertOff(await calls.DeleteAsync(conversation.Id));
            AssertOff(await calls.SendAsync(conversation.Id, "Hello?"));
            AssertOff(await calls.SendAsync(conversation.Id, "Read this.", Page.Png(), "page.png", "staff"));
            AssertOff(await calls.DecideAsync(proposal.Id, applied: true));
            // A message Notes would refuse is still only "not here": nothing says the route exists.
            AssertOff(await calls.SendAsync(conversation.Id, "  "));
            AssertOff(await calls.SendAsync(conversation.Id, new string('x', 2001)));
            AssertOff(await calls.SendAsync(conversation.Id, "Read this.", Page.Png(), "page.gif", "braille"));
        }

        Assert.Null((await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync()).DeletedAtUtc);
        Assert.Equal(1, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Equal(AssistantProposalStatus.Offered, (await rig.H.Db.AssistantProposals.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
    }

    [Fact]
    public async Task A_message_queues_a_turn_holding_its_credits()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi, at: Now.AddHours(-3));
        var calls = rig.As(femi);

        var first = await calls.SendAsync(conversation.Id, "  What is a fe?  ");
        var second = await calls.SendAsync(conversation.Id, "And a ta?");

        Assert.True(first.IsSuccess, first.IsFailure ? first.Error.Message : null);
        Assert.Equal((0, "What is a fe?", "queued", (string?)null, (JsonNode?)null, 0), (first.Value.Index, first.Value.Text, first.Value.Status,
            first.Value.PageJobId, first.Value.Answer, first.Value.CreditsCharged));
        Assert.Equal(1, second.Value.Index);

        var turns = await rig.H.Db.AssistantTurns.AsNoTracking().OrderBy(t => t.Index).ToListAsync();
        Assert.Equal(2, turns.Count);
        var turn = turns[0];
        // A message and a possible lookup are held: two credits from the free pool, at low effort, on the caller's phone.
        Assert.Equal((AssistantTurnStatus.Queued, AssistantCreditPool.Free, 2, "low", StubDeviceFingerprint.OwnPhone(femi.Id)),
            (turn.Status, turn.Pool, turn.CreditsHeld, turn.Effort, turn.DeviceFingerprint));
        Assert.Null(turn.PageUploadKey);
        Assert.Equal(4, (await rig.BalanceAsync(femi)).AllowanceUsed);
        Assert.Equal(Now, (await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync()).UpdatedAtUtc);

        // Its own keys (Ruling 6), never the transcription's: the account's, and for a free account its phone's and inbox's.
        Assert.Equal(
            ["assistant-device:" + StubDeviceFingerprint.OwnPhone(femi.Id), "assistant-mailbox:femi@example.com", $"assistant-user:{femi.Id}"],
            rig.Gate.Keys.Take(3));
        Assert.DoesNotContain(rig.Gate.Keys, k => k.StartsWith("user:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pro_message_is_held_from_the_month_and_takes_only_the_account_key()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        rig.GoPro(femi);
        var conversation = rig.Conversation(femi);

        var sent = await rig.As(femi).SendAsync(conversation.Id, "What is a fe?");

        Assert.True(sent.IsSuccess);
        Assert.Equal(AssistantCreditPool.Pro, (await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync()).Pool);
        Assert.Equal([$"assistant-user:{femi.Id}"], rig.Gate.Keys);
    }

    [Fact]
    public async Task A_message_with_a_page_starts_its_transcription_and_keeps_the_page()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        var calls = rig.As(femi);
        var photo = Page.Png(4000, 3000);

        var sent = await calls.SendAsync(conversation.Id, "Check this page", photo, "hymn.png", "staff");

        Assert.True(sent.IsSuccess, sent.IsFailure ? sent.Error.Message : null);
        // The engine reads the page as it was sent, as a staff page: the trial pays for it.
        var (command, bytes) = Assert.Single(rig.Submitted);
        Assert.Equal(("hymn.png", false, (long?)photo.Length), (command.FileName, command.SolfaPage, command.SizeBytes));
        Assert.Equal(photo, bytes);
        var job = await rig.H.Db.TranscriptionJobs.AsNoTracking().SingleAsync();
        Assert.Equal(femi.Id, job.UserId);
        Assert.Equal(job.JobId, sent.Value.PageJobId);

        // Notes keeps the page Claude will see: upright, at most 2000 px on its longest side, as a JPEG.
        var turn = await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync();
        Assert.Equal((job.JobId, "image/jpeg", 4, "medium"), (turn.PageJobId, turn.PageMediaType, turn.CreditsHeld, turn.Effort));
        var kept = rig.H.AssistantUploads.Files[turn.PageUploadKey!];
        using (var back = SKBitmap.Decode(kept))
            Assert.Equal((2000, 1500), (back.Width, back.Height));

        // A PDF of tonic solfa: read by the solfa reader from the bytes sent, and kept as it is.
        rig.Reader = new StaffReader();
        var pdf = Page.Pdf();
        var solfa = await calls.SendAsync(conversation.Id, "And this one", pdf, "hymns.pdf", "solfa");

        Assert.True(solfa.IsSuccess, solfa.IsFailure ? solfa.Error.Message : null);
        Assert.True(rig.Submitted[1].Command.SolfaPage);
        Assert.Equal(pdf, rig.Reader is StaffReader read ? read.Read : null);
        var second = await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Index == 1);
        Assert.Equal("application/pdf", second.PageMediaType);
        Assert.Equal(pdf, rig.H.AssistantUploads.Files[second.PageUploadKey!]);
    }

    [Fact]
    public async Task A_page_the_week_will_not_pay_for_is_refused_and_no_turn_or_credit_is_held()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        TrialFixtures.SpendTrial(rig.H, femi.Id);
        var conversation = rig.Conversation(femi);
        var calls = rig.As(femi);
        // The week's free transcription, used on a hum.
        Assert.True((await calls.TranscribeAsync("hum.m4a")).IsSuccess);
        var jobs = await rig.H.Db.TranscriptionJobs.AsNoTracking().CountAsync();

        var refused = await calls.SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        Assert.Equal("BILLING_FREE_TIER_LIMIT", refused.Error.Code);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Equal(0, (await rig.BalanceAsync(femi)).AllowanceUsed);
        Assert.Equal(jobs, await rig.H.Db.TranscriptionJobs.AsNoTracking().CountAsync());
        // Kept before it was sent, and deleted when the transcription was refused.
        Assert.Single(rig.H.AssistantUploads.Deleted);
        Assert.Empty(rig.H.AssistantUploads.Files);

        // A page the engine itself refuses is refused with its code, and nothing is kept.
        var bola = rig.Admin("bola@example.com");
        rig.GoPro(bola);
        var hers = rig.Conversation(bola);
        rig.Api.Refusal = TranscriptionErrors.InvalidAudio;
        var rejected = await rig.As(bola).SendAsync(hers.Id, "Check this page", Page.Png(), "hymn.png", null);

        Assert.Equal(TranscriptionErrors.InvalidAudio.Code, rejected.Error.Code);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Equal(2, rig.H.AssistantUploads.Deleted.Count);
        Assert.Empty(rig.H.AssistantUploads.Files);

        // A message without a page still goes: the week's transcriptions are not Notes' credits.
        Assert.True((await calls.SendAsync(conversation.Id, "What is a fe?")).IsSuccess);
    }

    [Fact]
    public async Task A_photo_that_is_no_picture_is_refused_before_its_transcription_starts()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);

        var refused = await rig.As(femi).SendAsync(conversation.Id, "Check this page", [1, 2, 3, 4], "hymn.jpg", "staff");

        Assert.Equal("ASSISTANT_PAGE_TYPE", refused.Error.Code);
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task A_page_the_store_cannot_keep_is_refused_before_its_transcription_starts()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        rig.Uploads = new RefusingUploads();

        var refused = await rig.As(femi).SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        Assert.Equal(ProviderErrors.UnavailableCode, refused.Error.Code);
        Assert.Empty(rig.Submitted);
        Assert.Equal(0, await rig.H.Db.TranscriptionJobs.AsNoTracking().CountAsync());
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task A_message_whose_request_ends_once_its_page_is_sent_still_queues_its_turn()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        using var request = new CancellationTokenSource();
        // The client hangs up just as the page's transcription has started.
        rig.AfterSubmit = request.Cancel;

        var sent = await rig.As(femi).SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff", request.Token);

        Assert.True(sent.IsSuccess);
        var job = await rig.H.Db.TranscriptionJobs.AsNoTracking().SingleAsync();
        Assert.Equal(job.JobId, (await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync()).PageJobId);
    }

    [Fact]
    public async Task Out_of_credits_is_refused_with_ASSISTANT_NO_CREDITS()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        // Eight of the ten free credits spent, days ago: a message (two held) still fits, a page (four held) does not.
        rig.Turn(conversation, "Earlier", AssistantTurnStatus.Answered, AssistantCreditPool.Free, 8, Now.AddDays(-3));
        var calls = rig.As(femi);

        var page = await calls.SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        Assert.Equal("ASSISTANT_NO_CREDITS", page.Error.Code);
        Assert.Equal("You've used your Notes credits.", page.Error.Message);
        Assert.Empty(rig.Submitted);
        Assert.True((await calls.SendAsync(conversation.Id, "What is a fe?")).IsSuccess);
        Assert.Equal("ASSISTANT_NO_CREDITS", (await calls.SendAsync(conversation.Id, "And a ta?")).Error.Code);
        Assert.Equal(2, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());

        // Pro's month spent: told when it comes back.
        var bola = rig.Admin("bola@example.com");
        rig.GoPro(bola);
        var hers = rig.Conversation(bola);
        for (var day = 1; day <= 10; day++)
            rig.Turn(hers, $"Day {day}", AssistantTurnStatus.Answered, AssistantCreditPool.Pro, 10, new DateTime(2026, 11, day, 9, 0, 0, DateTimeKind.Utc));

        var spent = await rig.As(bola).SendAsync(hers.Id, "One more?");

        Assert.Equal("ASSISTANT_NO_CREDITS", spent.Error.Code);
        Assert.Equal("You've used your Notes credits. They come back on 1 December.", spent.Error.Message);
    }

    [Fact]
    public async Task The_daily_ceiling_refuses_with_ASSISTANT_DAILY_LIMIT()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        rig.GoPro(femi);
        var conversation = rig.Conversation(femi);
        // Thirty-nine credits today; the month's other sixty-one before it, so none are left either: the day is said first.
        for (var day = 1; day <= 6; day++)
            rig.Turn(conversation, $"Day {day}", AssistantTurnStatus.Answered, AssistantCreditPool.Pro, day == 6 ? 11 : 10,
                new DateTime(2026, 11, day, 9, 0, 0, DateTimeKind.Utc));
        for (var i = 0; i < 3; i++)
            rig.Turn(conversation, $"Today {i}", AssistantTurnStatus.Answered, AssistantCreditPool.Pro, 13, Now.Date.AddHours(8 + i));

        var refused = await rig.As(femi).SendAsync(conversation.Id, "What is a fe?");

        Assert.Equal("ASSISTANT_DAILY_LIMIT", refused.Error.Code);
        Assert.Equal(9, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());

        // With credits left, the day alone refuses too.
        var bola = rig.Admin("bola@example.com");
        rig.GoPro(bola);
        var hers = rig.Conversation(bola);
        rig.Turn(hers, "Busy day", AssistantTurnStatus.Answered, AssistantCreditPool.Pro, 39, Now.Date.AddHours(8));
        Assert.Equal("ASSISTANT_DAILY_LIMIT", (await rig.As(bola).SendAsync(hers.Id, "What is a fe?")).Error.Code);
    }

    [Fact]
    public async Task The_61st_message_of_a_day_is_refused_whatever_the_first_60_cost()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        rig.GoPro(femi);
        var conversation = rig.Conversation(femi);
        // Yesterday's do not count; today's count answered or not, charged or not.
        rig.Turn(conversation, "Yesterday", AssistantTurnStatus.Answered, AssistantCreditPool.Pro, 0, Now.Date.AddHours(-2));
        for (var i = 0; i < 59; i++)
            rig.Turn(conversation, $"Today {i}", i % 2 == 0 ? AssistantTurnStatus.Failed : AssistantTurnStatus.Answered,
                AssistantCreditPool.Pro, 0, Now.Date.AddMinutes(i + 1), failedWith: i % 4 == 0 ? "AI_FAILED" : null);
        var calls = rig.As(femi);
        // The home says how many today still takes: 60 less the 59 sent today, whatever came of them.
        Assert.Equal(1, (await calls.HomeAsync()).Value.MessagesLeftToday);

        Assert.True((await calls.SendAsync(conversation.Id, "The sixtieth")).IsSuccess);
        Assert.Equal(0, (await calls.HomeAsync()).Value.MessagesLeftToday);
        var refused = await calls.SendAsync(conversation.Id, "The sixty-first");

        Assert.Equal(("ASSISTANT_DAILY_LIMIT", ErrorType.Forbidden), (refused.Error.Code, refused.Error.Type));
        Assert.Equal(61, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        // The credits' ceiling was nowhere near (the sixtieth holds two): the count of messages refused it.
        Assert.Equal(38, (await calls.HomeAsync()).Value.Credits.DailyLeft);
        // MessagesPerDay 0 turns the count off, and the home says no number.
        var uncapped = rig.As(femi, new AssistantSettings { Enabled = true, MessagesPerDay = 0 });
        Assert.Null((await uncapped.HomeAsync()).Value.MessagesLeftToday);
        Assert.True((await uncapped.SendAsync(conversation.Id, "No cap")).IsSuccess);
    }

    [Fact]
    public async Task A_blocked_account_cannot_send_but_still_reads_and_deletes_its_conversations()
    {
        using var rig = new Rig();
        var open = new AssistantSettings { Enabled = true, AdminsOnly = false };
        var ada = rig.Member("ada@example.com");
        var hers = rig.Conversation(ada);
        rig.Turn(hers, "Earlier", AssistantTurnStatus.Answered);
        var another = rig.Conversation(ada);
        var calls = rig.As(ada, open);
        Assert.Null((await calls.HomeAsync()).Value.Restriction);
        rig.Block(ada, "Spamming the chat");

        var refused = await calls.SendAsync(hers.Id, "Hello?");
        var page = await calls.SendAsync(hers.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        Assert.Equal(("ASSISTANT_BLOCKED", ErrorType.Forbidden), (refused.Error.Code, refused.Error.Type));
        Assert.Equal(AssistantErrors.Blocked, page.Error);
        Assert.Equal(1, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
        // Home says so, and what she wrote is still hers to read and delete.
        Assert.Equal(new AssistantRestrictionDto(true, false, null), (await calls.HomeAsync()).Value.Restriction);
        Assert.True((await calls.ThreadAsync(hers.Id)).IsSuccess);
        Assert.True((await calls.DeleteAsync(another.Id)).IsSuccess);

        // An admin can be blocked too.
        var femi = rig.Admin("femi@example.com");
        rig.Block(femi, "Trying it out");
        Assert.Equal(AssistantErrors.Blocked, (await rig.As(femi).SendAsync(rig.Conversation(femi).Id, "Hello?")).Error);
    }

    [Fact]
    public async Task A_block_written_just_before_a_message_takes_its_lease_refuses_it()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        await using var another = new ApplicationDbContext(rig.H.Options);
        // The block, from the console, is written after the message was checked and before it takes the account's lease.
        rig.Gate.BeforeAcquire = async () =>
        {
            var restriction = AssistantRestriction.For(femi.Id);
            restriction.Block("Spamming the chat", Guid.NewGuid(), Now);
            another.AssistantRestrictions.Add(restriction);
            await another.SaveChangesAsync();
        };

        var sent = await rig.As(femi).SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        Assert.Equal(AssistantErrors.Blocked, sent.Error);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
    }

    [Fact]
    public async Task A_paused_member_cannot_send_and_an_admin_with_as_many_declined_still_can()
    {
        using var rig = new Rig();
        var open = new AssistantSettings { Enabled = true, AdminsOnly = false };
        var ada = rig.Member("ada@example.com");
        var hers = rig.Conversation(ada);
        for (var i = 0; i < 3; i++)
            rig.Turn(hers, $"Declined {i}", AssistantTurnStatus.Failed, at: Now.AddHours(-i - 1), failedWith: AiErrors.Declined.Code);
        var calls = rig.As(ada, open);

        var refused = await calls.SendAsync(hers.Id, "Hello?");

        Assert.Equal(("ASSISTANT_PAUSED", ErrorType.Forbidden), (refused.Error.Code, refused.Error.Type));
        Assert.Equal(3, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        // Home says until when: the oldest of the three a day old.
        Assert.Equal(new AssistantRestrictionDto(false, true, Now.AddHours(21)), (await calls.HomeAsync()).Value.Restriction);

        var femi = rig.Admin("femi@example.com");
        var his = rig.Conversation(femi);
        for (var i = 0; i < 3; i++)
            rig.Turn(his, $"Declined {i}", AssistantTurnStatus.Failed, at: Now.AddHours(-i - 1), failedWith: AiErrors.Declined.Code);
        var admin = rig.As(femi, open);
        Assert.True((await admin.SendAsync(his.Id, "Hello?")).IsSuccess);
        Assert.Null((await admin.HomeAsync()).Value.Restriction);
    }

    [Fact]
    public async Task Someone_elses_conversation_or_proposal_is_not_found()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var bola = rig.Admin("bola@example.com");
        var his = rig.Conversation(femi);
        var turn = rig.Turn(his, "Why fe?", AssistantTurnStatus.Answered);
        var proposal = rig.Proposal(turn, Guid.NewGuid());
        var calls = rig.As(bola);

        AssertNotFound(await calls.ThreadAsync(his.Id));
        AssertNotFound(await calls.SendAsync(his.Id, "Hello?"));
        AssertNotFound(await calls.SendAsync(his.Id, "Read this.", Page.Png(), "page.png", "staff"));
        AssertNotFound(await calls.DeleteAsync(his.Id));
        AssertNotFound(await calls.DecideAsync(proposal.Id, applied: true));
        AssertNotFound(await calls.ThreadAsync(Guid.NewGuid()));
        AssertNotFound(await calls.DecideAsync(Guid.NewGuid(), applied: false));

        Assert.Equal(1, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Equal(1, await rig.H.Db.AssistantConversations.AsNoTracking().CountAsync());
        Assert.Equal(AssistantProposalStatus.Offered, (await rig.H.Db.AssistantProposals.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(rig.Submitted);
        Assert.DoesNotContain((await calls.HomeAsync()).Value.Conversations, c => c.Id == his.Id);
    }

    [Fact]
    public async Task A_conversation_cannot_be_opened_on_a_sheet_the_caller_cannot_read()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var bola = rig.Admin("bola@example.com");
        var singer = rig.Admin("singer@example.com");
        var hers = rig.Sheet(bola, "Her hymn");
        var mine = rig.Sheet(femi, "My hymn");
        // A sheet Bola shares with the choir she directs: her singers may read it.
        var choir = Choir.Start(bola.Id, "St Mary's", "ABCDEFGH", Guid.NewGuid(), 25, PaymentProvider.Paystack,
            Now.AddDays(-5), Now.AddDays(25), Now.AddDays(-5));
        rig.H.Db.Choirs.Add(choir);
        rig.H.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer.Id, Now.AddDays(-4)));
        var shared = rig.Sheet(bola, "Anthem");
        shared.ShareWithChoir(choir.Id);
        rig.H.Db.SaveChanges();

        AssertNotFound(await rig.As(femi).StartAsync(hers.Id));
        AssertNotFound(await rig.As(femi).StartAsync(shared.Id));
        AssertNotFound(await rig.As(femi).StartAsync(Guid.NewGuid()));
        Assert.Equal(0, await rig.H.Db.AssistantConversations.AsNoTracking().CountAsync());

        var opened = await rig.As(femi).StartAsync(mine.Id);
        Assert.True(opened.IsSuccess);
        Assert.Equal(((Guid?)mine.Id, "", Now), (opened.Value.SheetId, opened.Value.Title, opened.Value.UpdatedAtUtc));
        Assert.Equal(shared.Id, (await rig.As(singer).StartAsync(shared.Id)).Value.SheetId);
        Assert.Null((await rig.As(femi).StartAsync(null)).Value.SheetId);
        Assert.Equal(3, await rig.H.Db.AssistantConversations.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task Deleting_a_conversation_hides_it_clears_its_turns_and_deletes_their_pages()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var calls = rig.As(femi);
        var conversation = rig.Conversation(femi);
        var withPage = rig.Turn(conversation, "Check this page", AssistantTurnStatus.Answered, credits: 4, page: true);
        rig.Turn(conversation, "And bar 3?", AssistantTurnStatus.Failed);
        var offered = rig.Proposal(withPage, Guid.NewGuid());
        conversation.Rename("Check this page");
        conversation.Summarised("Femi sent a page of Abide with Me.", 1, Now.AddMinutes(-20));
        rig.H.Db.SaveChanges();
        var other = rig.Conversation(femi);
        var kept = rig.Turn(other, "Another?", AssistantTurnStatus.Answered, page: true);
        rig.Proposal(kept, Guid.NewGuid());
        var (page, keptPage) = (withPage.PageUploadKey!, kept.PageUploadKey!);
        var before = (await rig.BalanceAsync(femi)).AllowanceUsed;

        var deleted = await calls.DeleteAsync(conversation.Id);

        Assert.True(deleted.IsSuccess, deleted.IsFailure ? deleted.Error.Message : null);
        // Hidden everywhere, its title and summary gone; the row stays for its turns' credits.
        var row = await rig.H.Db.AssistantConversations.AsNoTracking().SingleAsync(c => c.Id == conversation.Id);
        Assert.Equal(((DateTime?)Now, "", (string?)null), (row.DeletedAtUtc, row.Title, row.Summary));
        Assert.Equal([other.Id], (await calls.HomeAsync()).Value.Conversations.Select(c => c.Id));
        AssertNotFound(await calls.ThreadAsync(conversation.Id));
        AssertNotFound(await calls.SendAsync(conversation.Id, "Hello again?"));
        AssertNotFound(await calls.DeleteAsync(conversation.Id));
        AssertNotFound(await calls.DecideAsync(offered.Id, applied: true));

        // Its turns keep their credits and lose what was said and their pages.
        var turns = await rig.H.Db.AssistantTurns.AsNoTracking().Where(t => t.ConversationId == conversation.Id).OrderBy(t => t.Index).ToListAsync();
        Assert.Equal(
            [(AssistantTurnStatus.Answered, 4, 4), (AssistantTurnStatus.Failed, 2, 0)],
            turns.Select(t => (t.Status, t.CreditsHeld, t.CreditsCharged)));
        Assert.All(turns, t => Assert.Equal(("", (string?)null, (string?)null, (string?)null), (t.Text, t.AnswerJson, t.Stage, t.ErrorCode)));
        Assert.All(turns, t => Assert.Equal(((string?)null, (string?)null), (t.PageUploadKey, t.PageJobId)));
        Assert.Equal(before, (await rig.BalanceAsync(femi)).AllowanceUsed);
        Assert.Equal([page], rig.H.AssistantUploads.Deleted);
        Assert.Equal([keptPage], rig.H.AssistantUploads.Files.Keys);
        Assert.Equal([kept.Id], await rig.H.Db.AssistantProposals.AsNoTracking().Select(p => p.TurnId).ToListAsync());

        // The other conversation is as it was; and the delete held the account's message lease.
        var untouched = await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Id == kept.Id);
        Assert.Equal(("Another?", keptPage), (untouched.Text, untouched.PageUploadKey));
        Assert.Contains($"assistant-user:{femi.Id}", rig.Gate.Keys);
    }

    [Fact]
    public async Task A_deleted_conversation_does_not_hand_its_credits_back()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var calls = rig.As(femi);
        var conversation = rig.Conversation(femi);
        // The ten free credits, spent over five days, the last today.
        for (var day = 0; day < 5; day++)
            rig.Turn(conversation, $"Question {day}", AssistantTurnStatus.Answered, AssistantCreditPool.Free, 2, Now.AddDays(day - 4));
        var fresh = rig.Conversation(femi);
        var before = (await calls.HomeAsync()).Value.Credits;
        Assert.Equal("ASSISTANT_NO_CREDITS", (await calls.SendAsync(fresh.Id, "One more?")).Error.Code);

        Assert.True((await calls.DeleteAsync(conversation.Id)).IsSuccess);

        Assert.Equal(10, (await rig.BalanceAsync(femi)).AllowanceUsed);
        Assert.Equal(before, (await calls.HomeAsync()).Value.Credits);
        Assert.Equal((0, 38), (before.Remaining, before.DailyLeft));
        Assert.Equal("ASSISTANT_NO_CREDITS", (await calls.SendAsync(fresh.Id, "One more?")).Error.Code);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync(t => t.ConversationId == fresh.Id));
    }

    [Fact]
    public async Task A_message_still_waiting_in_a_deleted_conversation_never_runs_and_costs_nothing()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        var waiting = rig.Turn(conversation, "And bar 4?", AssistantTurnStatus.Queued);
        Assert.Equal(2, (await rig.BalanceAsync(femi)).AllowanceUsed);

        Assert.True((await rig.As(femi).DeleteAsync(conversation.Id)).IsSuccess);

        var row = await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Id == waiting.Id);
        Assert.Equal((AssistantTurnStatus.Failed, 0, ""), (row.Status, row.CreditsCharged, row.Text));
        Assert.Equal(0, (await rig.BalanceAsync(femi)).AllowanceUsed);
    }

    [Fact]
    public async Task A_conversation_with_a_turn_being_answered_is_not_deleted_until_it_ends()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var running = rig.Conversation(femi);
        var answering = rig.Turn(running, "Check this page", AssistantTurnStatus.Running, page: true);

        var busy = await rig.As(femi).DeleteAsync(running.Id);

        Assert.Equal(("ASSISTANT_BUSY", ErrorType.Conflict), (busy.Error.Code, busy.Error.Type));
        Assert.Equal("Wait for Notes to finish answering, then delete it.", busy.Error.Message);
        Assert.Equal("Check this page", (await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Id == answering.Id)).Text);

        // The worker claiming a queued turn as the delete is written: refused the same way, nothing changed, the page kept.
        var queued = rig.Conversation(femi);
        var turn = rig.Turn(queued, "Check this page", AssistantTurnStatus.Queued, page: true);
        rig.Proposal(turn, Guid.NewGuid());
        await using var racing = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>(rig.H.Options).AddInterceptors(new ClaimedAsItIsDeleted(rig.H.Options, turn.Id)).Options);

        var raced = await rig.As(femi, db: racing).DeleteAsync(queued.Id);

        Assert.Equal("ASSISTANT_BUSY", raced.Error.Code);
        Assert.All(await rig.H.Db.AssistantConversations.AsNoTracking().ToListAsync(), c => Assert.Null(c.DeletedAtUtc));
        var claimed = await rig.H.Db.AssistantTurns.AsNoTracking().SingleAsync(t => t.Id == turn.Id);
        Assert.Equal((AssistantTurnStatus.Running, "Check this page", turn.PageUploadKey), (claimed.Status, claimed.Text, claimed.PageUploadKey));
        Assert.Equal(1, await rig.H.Db.AssistantProposals.AsNoTracking().CountAsync());
        Assert.Empty(rig.H.AssistantUploads.Deleted);
    }

    [Fact]
    public async Task A_delete_that_lands_just_before_a_message_takes_its_lease_leaves_no_turn()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        await using var another = new ApplicationDbContext(rig.H.Options);
        // The delete, from another request, is written after the message was checked and before it takes the account's lease.
        rig.Gate.BeforeAcquire = async () => Assert.True((await rig.As(femi, db: another).DeleteAsync(conversation.Id)).IsSuccess);

        var sent = await rig.As(femi).SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        AssertNotFound(sent);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
        Assert.Equal(0, (await rig.BalanceAsync(femi)).AllowanceUsed);
    }

    [Fact]
    public async Task A_free_message_that_names_no_phone_is_refused_before_anything_is_held()
    {
        using var rig = new Rig();
        var open = new AssistantSettings { Enabled = true, AdminsOnly = false };
        var ada = rig.Member("ada@example.com");
        var hers = rig.Conversation(ada);

        var refused = await rig.As(ada, open, withDevice: false).SendAsync(hers.Id, "What is a fe?");
        // A page too, before it is kept or sent for transcription.
        var page = await rig.As(ada, open, withDevice: false).SendAsync(hers.Id, "Check this page", Page.Png(), "hymn.png", "staff");

        Assert.Equal(("ASSISTANT_DEVICE_REQUIRED", ErrorType.Validation), (refused.Error.Code, refused.Error.Type));
        Assert.Equal("Please update the app to keep using Notes' free credits.", refused.Error.Message);
        Assert.Equal(AssistantErrors.DeviceRequired, page.Error);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
        Assert.Empty(rig.H.AssistantUploads.Deleted);
        // Her phone named, it goes.
        Assert.True((await rig.As(ada, open).SendAsync(hers.Id, "What is a fe?")).IsSuccess);

        // Pro's month, bought credits and an admin are not asked for one.
        var bola = rig.Member("bola@example.com");
        rig.GoPro(bola);
        Assert.True((await rig.As(bola, open, withDevice: false).SendAsync(rig.Conversation(bola).Id, "What is a fe?")).IsSuccess);
        var chi = rig.Member("chi@example.com");
        var chis = rig.Conversation(chi);
        rig.Turn(chis, "Earlier", AssistantTurnStatus.Answered, AssistantCreditPool.Free, 10, Now.AddDays(-3));
        rig.H.Db.LedgerEntries.Add(LedgerEntry.Create(
            chi.Id, Guid.NewGuid(), LedgerDirection.Credit, LedgerEntryReason.AssistantCredits, 499, "USD", "Notes credits", Now.AddDays(-1)));
        rig.H.Db.SaveChanges();
        Assert.True((await rig.As(chi, open, withDevice: false).SendAsync(chis.Id, "What is a fe?")).IsSuccess);
        var femi = rig.Admin("femi@example.com");
        Assert.True((await rig.As(femi, open, withDevice: false).SendAsync(rig.Conversation(femi).Id, "What is a fe?")).IsSuccess);

        var pools = await rig.H.Db.AssistantTurns.AsNoTracking().Where(t => t.Status == AssistantTurnStatus.Queued)
            .ToDictionaryAsync(t => t.UserId, t => t.Pool);
        Assert.Equal(
            [(ada.Id, AssistantCreditPool.Free), (bola.Id, AssistantCreditPool.Pro), (chi.Id, AssistantCreditPool.Bought), (femi.Id, AssistantCreditPool.Free)],
            new[] { ada.Id, bola.Id, chi.Id, femi.Id }.Select(id => (id, pools[id])));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Home_says_coming_soon_when_Claude_is_not_set_up(bool ready, bool comingSoon)
    {
        using var rig = new Rig { Claude = new FakeClaude("{}", ready: ready) };
        var femi = rig.Admin("femi@example.com");

        var home = await rig.As(femi).HomeAsync();

        Assert.True(home.IsSuccess);
        Assert.Equal(comingSoon, home.Value.ComingSoon);
    }

    [Fact]
    public async Task A_message_while_Claude_is_not_set_up_is_refused_before_anything_is_held()
    {
        using var rig = new Rig { Claude = new FakeClaude("{}", ready: false) };
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        var calls = rig.As(femi);

        Assert.Equal(AiErrors.Off, (await calls.SendAsync(conversation.Id, "What is a fe?")).Error);
        Assert.Equal(AiErrors.Off, (await calls.SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.png", "staff")).Error);

        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
        Assert.Equal(0, await rig.H.Db.TranscriptionJobs.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task A_PDF_over_20_MB_or_one_that_is_not_a_PDF_is_refused_before_its_transcription_starts()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        var calls = rig.As(femi);
        var large = new byte[20 * 1024 * 1024 + 1];
        "%PDF-1.7\n"u8.CopyTo(large);

        var tooLarge = await calls.SendAsync(conversation.Id, "Check this book", large, "hymns.pdf", "staff");
        var notPdf = await calls.SendAsync(conversation.Id, "Check this page", Page.Png(), "hymn.pdf", "staff");

        Assert.Equal(("ASSISTANT_PAGE_TYPE", "A PDF can be at most 20 MB. Send a photo of the page, or a PDF of just that page."),
            (tooLarge.Error.Code, tooLarge.Error.Message));
        Assert.Equal(AssistantErrors.PageType, notPdf.Error);
        Assert.Empty(rig.Submitted);
        Assert.Empty(rig.H.AssistantUploads.Files);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());
        // Twenty megabytes is still a page.
        Assert.True((await calls.SendAsync(conversation.Id, "Check this book", large[..^1], "hymns.pdf", "staff")).IsSuccess);
    }

    [Fact]
    public async Task A_thread_shows_each_turn_and_its_answer_with_pictures_and_proposals()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var sheet = rig.Sheet(femi, "My hymn");
        rig.H.Db.SaveChanges();
        var conversation = rig.Conversation(femi, sheet.Id);
        var answered = rig.Turn(conversation, "Who wrote it?", AssistantTurnStatus.Queued);
        var proposal = rig.Proposal(answered, sheet.Id);
        var watts = new Picture("File:Isaac Watts.jpg", "https://commons.wikimedia.org/wiki/File:Isaac_Watts.jpg",
            "https://upload.wikimedia.org/watts-320.jpg", "Unknown author", "Public domain", "Isaac Watts, by an unknown artist");
        var stored = new StoredAnswer("Isaac Watts wrote it, and bar 3 has a slip.", [3], [watts], [proposal.Id],
            ["https://en.wikipedia.org/wiki/Isaac_Watts"], ["What else did he write?"]);
        rig.Answer(answered, AssistantAnswer.Serialize(stored), 2);
        var failed = rig.Turn(conversation, "And the tune?", AssistantTurnStatus.Failed);
        rig.Turn(conversation, "Check this page", AssistantTurnStatus.Running, page: true);
        rig.Turn(conversation, "And this?", AssistantTurnStatus.Queued);
        Assert.True((await rig.As(femi).DecideAsync(proposal.Id, applied: true)).IsSuccess);

        var thread = await rig.As(femi).ThreadAsync(conversation.Id);

        Assert.True(thread.IsSuccess, thread.IsFailure ? thread.Error.Message : null);
        Assert.Equal((conversation.Id, sheet.Id), (thread.Value.Conversation.Id, thread.Value.Conversation.SheetId));
        Assert.Equal(["answered", "failed", "running", "queued"], thread.Value.Turns.Select(t => t.Status));
        Assert.Equal([0, 1, 2, 3], thread.Value.Turns.Select(t => t.Index));
        Assert.Equal((AssistantErrors.Stalled.Code, (string?)null), (thread.Value.Turns[1].ErrorCode, thread.Value.Turns[1].Answer?.ToJsonString()));
        Assert.Equal("Reading the page…", thread.Value.Turns[2].Stage);
        Assert.Equal(2, thread.Value.Turns[0].CreditsCharged);

        // On the wire, camelCase, the picture by its short id (never the Commons title) and the proposal resolved.
        var wire = JsonNode.Parse(JsonSerializer.Serialize(thread.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;
        var answer = wire["turns"]![0]!["answer"]!;
        Assert.Equal("Isaac Watts wrote it, and bar 3 has a slip.", (string?)answer["answer"]);
        Assert.Equal(3, (int)answer["bars"]![0]!);
        Assert.Equal(
            """{"id":"p1","thumbUrl":"https://upload.wikimedia.org/watts-320.jpg","filePage":"https://commons.wikimedia.org/wiki/File:Isaac_Watts.jpg","author":"Unknown author","licence":"Public domain","credit":"Isaac Watts, by an unknown artist"}""",
            answer["pictures"]![0]!.ToJsonString());
        Assert.Equal(
            $$"""{"id":"{{proposal.Id}}","sheetId":"{{sheet.Id}}","edits":["make the second m an f"],"reason":"The m is a semitone low.","status":"applied"}""",
            answer["proposals"]![0]!.ToJsonString());
        Assert.Equal("https://en.wikipedia.org/wiki/Isaac_Watts", (string?)answer["sources"]![0]);
        Assert.Equal("What else did he write?", (string?)answer["followUps"]![0]);
        Assert.Equal(failed.Id.ToString(), (string?)wire["turns"]![1]!["id"]);

        var dismissed = rig.Proposal(answered, sheet.Id);
        Assert.True((await rig.As(femi).DecideAsync(dismissed.Id, applied: false)).IsSuccess);
        var row = await rig.H.Db.AssistantProposals.AsNoTracking().SingleAsync(p => p.Id == dismissed.Id);
        Assert.Equal((AssistantProposalStatus.Dismissed, (DateTime?)Now), (row.Status, row.DecidedAtUtc));
    }

    [Fact]
    public async Task Home_shows_the_credits_and_the_callers_conversations_newest_first()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var older = rig.Conversation(femi, at: Now.AddDays(-2));
        var newer = rig.Conversation(femi, at: Now.AddHours(-1));
        rig.Conversation(rig.Admin("bola@example.com"));
        rig.Turn(older, "Why fe?", AssistantTurnStatus.Answered, AssistantCreditPool.Free, 3, Now.AddHours(-2));

        var home = await rig.As(femi).HomeAsync();

        Assert.True(home.IsSuccess);
        Assert.Equal([newer.Id, older.Id], home.Value.Conversations.Select(c => c.Id));
        Assert.Equal(new AssistantCreditsDto(false, 7, 10, 0, null, 37, 0), home.Value.Credits);
    }

    [Fact]
    public async Task Home_says_how_many_credits_were_bought_so_a_client_can_tell_a_pack_landed()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        rig.H.Db.LedgerEntries.Add(LedgerEntry.Create(
            femi.Id, Guid.NewGuid(), LedgerDirection.Credit, LedgerEntryReason.AssistantCredits, 499, "USD", "100 Notes credits", Now.AddDays(-1)));
        rig.H.Db.SaveChanges();
        rig.Turn(rig.Conversation(femi), "Why fe?", AssistantTurnStatus.Answered, AssistantCreditPool.Bought, 3, Now.AddHours(-2));

        var credits = (await rig.As(femi).HomeAsync()).Value.Credits;

        Assert.Equal((97, 100, 107), (credits.BoughtLeft, credits.BoughtTotal, credits.Remaining));
    }

    [Fact]
    public async Task A_message_is_words_or_a_page_and_a_page_is_a_photo_or_PDF_read_as_staff_or_solfa()
    {
        using var rig = new Rig();
        var femi = rig.Admin("femi@example.com");
        var conversation = rig.Conversation(femi);
        var calls = rig.As(femi);

        Assert.Equal(AssistantErrors.EmptyMessage, (await calls.SendAsync(conversation.Id, "  ")).Error);
        Assert.Equal(AssistantErrors.MessageTooLong, (await calls.SendAsync(conversation.Id, new string('x', 2001))).Error);
        Assert.Equal(AssistantErrors.PageType, (await calls.SendAsync(conversation.Id, "Read it", Page.Png(), "page.gif", null)).Error);
        Assert.Equal(AssistantErrors.PageType, (await calls.SendAsync(conversation.Id, "Read it", Page.Png(), null, null)).Error);
        Assert.Equal(AssistantErrors.Notation, (await calls.SendAsync(conversation.Id, "Read it", Page.Png(), "page.png", "braille")).Error);
        // A body Notes refuses is the API's validation failure, as a pipeline validator's was.
        Assert.Equal(("Validation.Failed", ErrorType.Validation), (AssistantErrors.EmptyMessage.Code, AssistantErrors.EmptyMessage.Type));
        Assert.Empty(rig.Submitted);
        Assert.Equal(0, await rig.H.Db.AssistantTurns.AsNoTracking().CountAsync());

        Assert.True((await calls.SendAsync(conversation.Id, new string('x', 2000))).IsSuccess);
        // A page may come with no words, named in any case, read as staff or solfa.
        Assert.True((await calls.SendAsync(conversation.Id, "", Page.Png(), "page.JPG", "Staff")).IsSuccess);
        foreach (var name in new[] { "a.jpeg", "a.png", "a.webp", "a.pdf" })
            Assert.NotNull(AssistantPageFiles.MediaTypeOf(name));
        Assert.True(AssistantPageFiles.IsNotation(null) && AssistantPageFiles.IsNotation("solfa") && AssistantPageFiles.IsNotation(" SOLFA "));
    }

    [Fact]
    public void A_page_is_prepared_upright_and_small_a_PDF_as_it_is_and_anything_else_refused()
    {
        var pages = new PageImages();

        var photo = pages.Prepare(Page.Png(1500, 4500), "image/png");
        Assert.Equal("image/jpeg", photo.Value.MediaType);
        using (var back = SKBitmap.Decode(photo.Value.Data))
            Assert.Equal((667, 2000), (back.Width, back.Height));
        var small = pages.Prepare(Page.Png(800, 600), "image/webp");
        using (var back = SKBitmap.Decode(small.Value.Data))
            Assert.Equal((800, 600), (back.Width, back.Height));

        var pdf = Page.Pdf();
        Assert.Equal(("application/pdf", pdf), (pages.Prepare(pdf, "application/pdf").Value.MediaType, pages.Prepare(pdf, "application/pdf").Value.Data));
        var large = new byte[PageImages.MaxPdfBytes + 1];
        "%PDF-"u8.CopyTo(large);
        Assert.Equal(AssistantErrors.PageTooLarge, pages.Prepare(large, "application/pdf").Error);
        Assert.Equal(AssistantErrors.PageType, pages.Prepare(Page.Png(), "application/pdf").Error);
        Assert.Equal(AssistantErrors.PageType, pages.Prepare([], "application/pdf").Error);
        Assert.Equal(AssistantErrors.PageType, pages.Prepare([1, 2, 3], "image/jpeg").Error);
        Assert.Equal(AssistantErrors.PageType, pages.Prepare([], "image/png").Error);
    }

    private static void AssertOff<T>(Result<T> result) => AssertOff((Result)result);

    private static void AssertOff(Result result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(("ASSISTANT_OFF", ErrorType.NotFound), (result.Error.Code, result.Error.Type));
    }

    private static void AssertNotFound<T>(Result<T> result) => AssertNotFound((Result)result);

    private static void AssertNotFound(Result result)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(("ASSISTANT_NOT_FOUND", ErrorType.NotFound), (result.Error.Code, result.Error.Type));
    }

    private static class Page
    {
        public static byte[] Png(int width = 1200, int height = 900)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(SKColors.White);
            using var image = SKImage.FromBitmap(bitmap);
            return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        }

        public static byte[] Pdf() => "%PDF-1.4\n%a page of tonic solfa\n"u8.ToArray();
    }

    /// <summary>One account calling Notes' handlers, each built on the rig's harness as the API's scope would build it.</summary>
    private sealed class Calls(Rig rig, Guid userId, AssistantSettings settings, string? device, IApplicationDbContext db)
    {
        private readonly StubCurrentUser _caller = new(userId, UserRole.Admin);
        private readonly StubDeviceFingerprint _device = new(device);

        public Task<Result<AssistantHomeDto>> HomeAsync()
            => new GetAssistantHomeQueryHandler(db, _caller, rig.H.Clock, _device, settings, rig.Claude).Handle(new GetAssistantHomeQuery(), default);

        public Task<Result<AssistantConversationDto>> StartAsync(Guid? sheetId)
            => new StartAssistantConversationCommandHandler(db, _caller, rig.H.Clock, settings, new SheetTools(db, rig.H.Clock))
                .Handle(new StartAssistantConversationCommand(sheetId), default);

        public Task<Result<AssistantThreadDto>> ThreadAsync(Guid conversationId)
            => new GetAssistantThreadQueryHandler(db, _caller, settings).Handle(new GetAssistantThreadQuery(conversationId), default);

        public Task<Result> DeleteAsync(Guid conversationId)
            => new DeleteAssistantConversationCommandHandler(db, _caller, rig.H.Clock, rig.Gate, rig.Uploads, settings)
                .Handle(new DeleteAssistantConversationCommand(conversationId), default);

        public Task<Result> DecideAsync(Guid proposalId, bool applied)
            => new DecideAssistantProposalCommandHandler(db, _caller, rig.H.Clock, settings)
                .Handle(new DecideAssistantProposalCommand(proposalId, applied), default);

        public Task<Result<AssistantTurnDto>> SendAsync(
            Guid conversationId, string text, byte[]? page = null, string? fileName = null, string? notation = null,
            CancellationToken ct = default)
            => new SendAssistantMessageCommandHandler(
                    db, _caller, rig.H.Clock, _device, rig.Gate, new TranscribingSender(rig, userId, device),
                    rig.Uploads, new PageImages(), rig.Claude, settings)
                .Handle(new SendAssistantMessageCommand(
                    conversationId, text, page is null ? null : new MemoryStream(page), fileName,
                    page is null ? null : "application/octet-stream", notation), ct);

        /// <summary>A transcription submitted on its own (the Record screen's), through the same handler a page goes through.</summary>
        public Task<Result<string>> TranscribeAsync(string fileName)
            => new TranscribingSender(rig, userId, device)
                .Send(new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), fileName, TranscriptionMode.Melody, null, null));
    }

    /// <summary>
    /// The send handler's <see cref="ISender"/>: a page's <see cref="SubmitTranscriptionCommand"/> goes to the real handler, on the
    /// harness's own gate (the one the send handler's gate wraps, so a shared key would hang the test), and is recorded with the
    /// bytes it carried.
    /// </summary>
    private sealed class TranscribingSender(Rig rig, Guid userId, string? device) : ISender
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not SubmitTranscriptionCommand submit)
                throw new NotSupportedException($"{request.GetType().Name} is not wired into the test sender.");
            using var copy = new MemoryStream();
            await submit.Audio.CopyToAsync(copy, cancellationToken);
            rig.Submitted.Add((submit, copy.ToArray()));
            var handler = new SubmitTranscriptionCommandHandler(
                rig.Api, rig.H.Db, new StubCurrentUser(userId), rig.H.Clock, new StubDeviceFingerprint(device),
                rig.H.DeviceRegister, rig.H.Activity(userId, device), rig.H.QuotaGate, rig.Reader);
            var submitted = await handler.Handle(submit with { Audio = new MemoryStream(copy.ToArray()) }, cancellationToken);
            rig.AfterSubmit?.Invoke();
            return (TResponse)(object)submitted;
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class Rig : IDisposable
    {
        public Rig()
        {
            Gate = new KeyRecordingGate(H.QuotaGate);
            Uploads = H.AssistantUploads;
        }

        public TestHarness H { get; } = new(Now);
        public FakeApi Api { get; } = new();
        public KeyRecordingGate Gate { get; }
        public ISolfaPageReader? Reader { get; set; }

        /// <summary>The page store the handlers use: the harness's (which its interceptor deletes from) unless a test says otherwise.</summary>
        public IAssistantUploads Uploads { get; set; }

        /// <summary>Run once a page's transcription has been submitted, before the send handler goes on.</summary>
        public Action? AfterSubmit { get; set; }
        public List<(SubmitTranscriptionCommand Command, byte[] Bytes)> Submitted { get; } = [];

        /// <summary>Claude as the send handler sees it: set up, unless a test says otherwise.</summary>
        public IClaude Claude { get; init; } = new FakeClaude("{}");

        /// <summary>One account's calls, naming its own phone unless <paramref name="withDevice"/> is false (no X-Device-Id).</summary>
        public Calls As(User user, AssistantSettings? settings = null, IApplicationDbContext? db = null, bool withDevice = true)
            => new(this, user.Id, settings ?? On, withDevice ? StubDeviceFingerprint.OwnPhone(user.Id) : null, db ?? H.Db);

        public User Admin(string email) => Add(User.CreateAdmin("Femi Ade", email, "hash", Now.AddDays(-30)));

        public User Member(string email) => Add(User.Create("Ada Obi", email, "hash", Now.AddDays(-30)));

        private User Add(User user)
        {
            H.Db.Users.Add(user);
            H.Db.SaveChanges();
            return user;
        }

        public void GoPro(User user)
        {
            var start = new DateTime(2026, 10, 27, 9, 0, 0, DateTimeKind.Utc);
            var plan = Plan.Create(Guid.NewGuid(), $"pro_monthly_usd_{user.Id:N}", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
            H.Db.Plans.Add(plan);
            H.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, start, Now.AddDays(30), null, start));
            H.Db.SaveChanges();
        }

        public AssistantConversation Conversation(User user, Guid? sheetId = null, DateTime? at = null)
        {
            var conversation = AssistantConversation.Start(user.Id, sheetId, at ?? Now.AddHours(-2));
            H.Db.AssistantConversations.Add(conversation);
            H.Db.SaveChanges();
            return conversation;
        }

        /// <summary>A turn at the end of the conversation, in the state asked; with a page, its file kept in the store.</summary>
        public AssistantTurn Turn(
            AssistantConversation conversation, string text, AssistantTurnStatus status,
            AssistantCreditPool pool = AssistantCreditPool.Free, int credits = 2, DateTime? at = null, bool page = false,
            string? failedWith = null)
        {
            var when = at ?? Now.AddMinutes(-30);
            var index = H.Db.AssistantTurns.AsNoTracking().Count(t => t.ConversationId == conversation.Id);
            var turn = AssistantTurn.Queue(conversation.Id, conversation.UserId, index, text, pool, credits, "low", null, when);
            if (page)
            {
                var key = H.AssistantUploads.SaveAsync(conversation.UserId, [1, 2, 3], "image/jpeg", default).Result.Value;
                turn.AttachPage($"job-{Guid.NewGuid():N}", key, "image/jpeg");
            }
            if (status != AssistantTurnStatus.Queued)
            {
                turn.Start(when);
                turn.SetStage("Reading the page…");
            }
            if (status == AssistantTurnStatus.Answered)
                turn.Answer("""{"answer":"Yes.","bars":[],"pictures":[],"proposals":[],"sources":[],"followUps":[]}""", credits, when);
            if (status == AssistantTurnStatus.Failed)
                turn.Fail(failedWith ?? AssistantErrors.Stalled.Code, when);
            H.Db.AssistantTurns.Add(turn);
            H.Db.SaveChanges();
            return turn;
        }

        public void Answer(AssistantTurn turn, string json, int credits)
        {
            turn.Start(Now.AddMinutes(-29));
            turn.Answer(json, credits, Now.AddMinutes(-28));
            H.Db.SaveChanges();
        }

        public AssistantProposal Proposal(AssistantTurn turn, Guid sheetId)
        {
            var proposal = AssistantProposal.Offer(turn.Id, turn.UserId, sheetId, """["make the second m an f"]""", "The m is a semitone low.", Now);
            H.Db.AssistantProposals.Add(proposal);
            H.Db.SaveChanges();
            return proposal;
        }

        public Transcription Sheet(User owner, string title)
        {
            var sheet = new Transcription(owner.Id, title, new MusicalKey(7, KeyMode.Major), 90, "4/4", "<score/>",
                [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8);
            H.Db.Transcriptions.Add(sheet);
            H.Db.SaveChanges();
            return sheet;
        }

        /// <summary>Notes switched off on <paramref name="user"/>'s account by an admin.</summary>
        public void Block(User user, string reason)
        {
            var restriction = AssistantRestriction.For(user.Id);
            restriction.Block(reason, Guid.NewGuid(), Now);
            H.Db.AssistantRestrictions.Add(restriction);
            H.Db.SaveChanges();
        }

        public Task<AssistantBalance> BalanceAsync(User user)
            => AssistantCredits.ReadAsync(H.Db, H.Clock, On, user.Id, StubDeviceFingerprint.OwnPhone(user.Id), default);

        public void Dispose() => H.Dispose();
    }

    /// <summary>A page store that is down: it keeps nothing.</summary>
    private sealed class RefusingUploads : IAssistantUploads
    {
        public Task<Result<string>> SaveAsync(Guid userId, byte[] data, string mediaType, CancellationToken ct)
            => Task.FromResult<Result<string>>(ProviderErrors.Unavailable);

        public Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<string>> DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
            => throw new NotSupportedException();

        public Task DeleteAllForUserAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>
    /// The handlers' gate, recording every key taken, over the harness's own (which the transcription's handler takes); when a
    /// test sets <see cref="BeforeAcquire"/>, it runs once, just before the next key is taken.
    /// </summary>
    private sealed class KeyRecordingGate(IQuotaGate inner) : IQuotaGate
    {
        private Func<Task>? _before;

        public ConcurrentQueue<string> Keys { get; } = new();

        public Func<Task>? BeforeAcquire { set => _before = value; }

        public async Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken ct = default)
        {
            if (Interlocked.Exchange(ref _before, null) is { } before)
                await before();
            Keys.Enqueue(key);
            return await inner.AcquireAsync(key, ct);
        }
    }

    /// <summary>The worker claiming a turn (queued to running) just before the delete is written.</summary>
    private sealed class ClaimedAsItIsDeleted(DbContextOptions<ApplicationDbContext> options, Guid turnId) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await using var worker = new ApplicationDbContext(options);
            await worker.AssistantTurns.Where(t => t.Id == turnId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, AssistantTurnStatus.Running), cancellationToken);
            return result;
        }
    }

    /// <summary>A staff page read by the solfa reader: the photo goes to the engine as it is.</summary>
    private sealed class StaffReader : ISolfaPageReader
    {
        public byte[]? Read { get; private set; }

        public Task<Result<SolfaPageRead>> ReadAsync(byte[] file, string fileName, CancellationToken ct)
        {
            Read = file;
            return Task.FromResult(Result.Success(new SolfaPageRead("staff", "Abide with Me", "Eb", 4, 0,
                [new SolfaPageNote("d", 0, 1)], "Abide with me", "")));
        }
    }

    /// <summary>The engine, taking every upload and page as a job unless told to refuse.</summary>
    private sealed class FakeApi : ITranscriptionApi
    {
        private int _jobs;

        public Error? Refusal { get; set; }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => Task.FromResult(Next());

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => Task.FromResult(Next());

        private Result<string> Next()
            => Refusal is { } refused ? Result.Failure<string>(refused) : $"job-{Interlocked.Increment(ref _jobs)}";

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<int>> PingAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
