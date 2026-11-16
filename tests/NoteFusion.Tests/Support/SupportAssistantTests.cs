using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Offers;

namespace NoteFusion.Tests.Support;

/// <summary>
/// The support assistant: answering what the facts answer while no one is in, checking in on a complaint that went quiet
/// (a note in the chat, an email held by the quota), and closing what stays quiet.
/// </summary>
public sealed class SupportAssistantTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);
    private const string VisitorKey = "vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv";
    private const string CanAnswer = """{"canResolve":true,"reply":" Your free ones come back on Friday at 6pm. Someone from the team will see this too. ","notes":""}""";
    private const string CannotAnswer = """{"canResolve":false,"reply":"Thanks, Ada. Someone from the team will look at your payment and reply here.","notes":"Asks for a refund for a song that failed."}""";
    private const string Complaint = """{"complaint":true,"problem":"the song link that wouldn't download."}""";
    private const string NoComplaint = """{"complaint":false,"problem":""}""";

    private static readonly SupportAssistantSettings Settings = new();

    private sealed class World : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public InMemoryJobEvents Events { get; } = new();

        public User Customer()
        {
            var user = User.Create("Ada Obi", "ada@example.com", H.Hasher.Hash("pw"), Now.AddDays(-10));
            H.Db.Users.Add(user);
            H.Db.SaveChanges();
            return user;
        }

        public User Admin()
        {
            var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", H.Hasher.Hash("pw"), Now.AddDays(-90));
            H.Db.Users.Add(admin);
            H.Db.SaveChanges();
            return admin;
        }

        public async Task<Guid> Say(string body, Guid? userId = null, string? email = null)
        {
            var sent = await new SendSupportMessageCommandHandler(H.Db, new StubCurrentUser(userId), H.Clock, Events, H.Push, H.WebPush, new NoteFusion.Infrastructure.Media.SupportPictureMaker(), H.SupportPictures)
                .Handle(new SendSupportMessageCommand(body, userId is null ? VisitorKey : null, "web", "/app", userId is null ? "Chidi" : null, email), default);
            Assert.True(sent.IsSuccess);
            return H.Db.SupportConversations.Single().Id;
        }

        public Task Reply(Guid id, User admin, string body)
            => new ReplySupportCommandHandler(H.Db, new StubCurrentUser(admin.Id, UserRole.Admin), H.Clock, Events, H.Push, H.WebPush, new NoteFusion.Infrastructure.Media.SupportPictureMaker(), H.SupportPictures)
                .Handle(new ReplySupportCommand(id, body), default);

        public Task<int> Answer(FakeClaude claude)
            => new AnswerSupportWhileAwayCommandHandler(H.Db, H.Clock, claude, Settings, Events, H.Push, H.WebPush, H.Email)
                .Handle(new AnswerSupportWhileAwayCommand(), default);

        public Task<FollowUpSupportResult> FollowUp(FakeClaude claude, NoteFusion.Application.Common.Interfaces.IEmailQuota? quota = null)
            => new FollowUpSupportCommandHandler(H.Db, H.Clock, claude, Settings, Events, H.Push, H.WebPush, H.Email, quota)
                .Handle(new FollowUpSupportCommand(), default);

        public SupportConversation Thread() => H.Db.SupportConversations.AsNoTracking().Single();

        public List<SupportMessageDto> Messages() => SupportRules.ThreadAsync(H.Db, Thread().Id, default).Result.ToList();

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public async Task Within_seconds_it_answers_what_the_facts_answer_as_the_assistant()
    {
        using var w = new World();
        var ada = w.Customer();
        await w.Say("When do my free ones come back?", ada.Id);
        var claude = new FakeClaude(CanAnswer);

        w.H.Clock.UtcNow = Now.AddSeconds(5);
        Assert.Equal(0, await w.Answer(claude));   // a second line typed straight after is answered with it
        Assert.Empty(claude.Asks);

        w.H.Clock.UtcNow = Now.AddSeconds(Settings.AutoReplyAfterSeconds + 1);
        Assert.Equal(1, await w.Answer(claude));

        Assert.EndsWith(SupportRules.AnswerAlone, Assert.Single(claude.Asks).Text);
        var answer = w.Messages()[^1];
        Assert.True(answer.Automatic);
        Assert.True(answer.FromAdmin);
        Assert.Equal(SupportRules.AssistantName, answer.AdminName);
        Assert.Equal("Your free ones come back on Friday at 6pm. Someone from the team will see this too.", answer.Body);
        Assert.True(w.Thread().UnreadByAdmin);   // still the team's to read
        var push = Assert.Single(w.H.Push.Sent, p => p.Recipients.Contains(ada.Id));
        Assert.Equal(SupportRules.AssistantName, push.Message.Title);
        Assert.Empty(w.H.Email.CustomEmails);   // answered: nobody is needed

        // The same message is never looked at twice.
        w.H.Clock.UtcNow = Now.AddMinutes(30);
        Assert.Equal(0, await w.Answer(claude));
        Assert.Single(claude.Asks);
    }

    [Fact]
    public async Task When_it_cannot_answer_it_says_a_person_will_reply_and_emails_the_admins_once()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        await w.Say("Please refund my payment.", ada.Id);
        var cannot = new FakeClaude(CannotAnswer);

        w.H.Clock.UtcNow = Now.AddMinutes(1);
        Assert.Equal(1, await w.Answer(cannot));
        var told = w.Messages()[^1];
        Assert.True(told.Automatic);
        Assert.Contains("Someone from the team", told.Body);
        Assert.NotNull(w.Thread().NeedsPersonSinceUtc);
        var mail = Assert.Single(w.H.Email.CustomEmails);
        Assert.Equal("francis@notefusion.studio", mail.To.Email);
        Assert.StartsWith("Support needs you: Asks for a refund", mail.Subject);
        Assert.Contains("Please refund my payment.", mail.BodyHtml);
        Assert.Equal(Settings.SupportConsoleUrl, mail.CtaUrl);

        // They write again and it still needs a person: no second "someone will reply", no second email.
        w.H.Clock.UtcNow = Now.AddMinutes(3);
        await w.Say("Hello?", ada.Id);
        w.H.Clock.UtcNow = Now.AddMinutes(4);
        Assert.Equal(0, await w.Answer(cannot));
        Assert.Equal(2, cannot.Asks.Count);
        Assert.Single(w.Messages(), m => m.Automatic);
        Assert.Single(w.H.Email.CustomEmails);
    }

    [Fact]
    public async Task A_thread_waiting_on_a_person_is_never_checked_in_on_or_closed()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        await w.Say("Please refund my payment.", ada.Id);
        w.H.Clock.UtcNow = Now.AddMinutes(1);
        await w.Answer(new FakeClaude(CannotAnswer));   // "someone will reply" is the last word

        w.H.Clock.UtcNow = Now.AddDays(6);
        var stillOpen = new FakeClaude(Complaint);
        Assert.Equal(new FollowUpSupportResult(0, 0), await w.FollowUp(stillOpen));
        Assert.Empty(stillOpen.Asks);
        Assert.False(w.Thread().IsClosed);
    }

    [Fact]
    public async Task An_admin_opening_the_thread_does_not_stop_it_but_an_admins_answer_does()
    {
        using var w = new World();
        var ada = w.Customer();
        var admin = w.Admin();
        var id = await w.Say("When do my free ones come back?", ada.Id);
        var c = w.H.Db.SupportConversations.Single();
        c.ReadByAdmin(Now.AddSeconds(5));   // the console has it open
        w.H.Db.SaveChanges();
        var can = new FakeClaude(CanAnswer);

        w.H.Clock.UtcNow = Now.AddMinutes(1);
        Assert.Equal(1, await w.Answer(can));

        // A person answers, then the customer writes again: the person is in, the assistant leaves it to them.
        w.H.Clock.UtcNow = Now.AddMinutes(2);
        await w.Reply(id, admin, "Hi Ada, Friday at 6pm.");
        w.H.Clock.UtcNow = Now.AddMinutes(3);
        await w.Say("Thanks! And can I get a refund?", ada.Id);
        w.H.Clock.UtcNow = Now.AddMinutes(4);
        Assert.Equal(0, await w.Answer(can));
        Assert.Single(can.Asks);
        Assert.Null(w.Thread().NeedsPersonSinceUtc);
    }

    [Fact]
    public async Task When_claude_fails_nothing_is_said_and_the_admins_are_emailed()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        await w.Say("The app closes when I press Save.", ada.Id);

        w.H.Clock.UtcNow = Now.AddMinutes(1);
        Assert.Equal(0, await w.Answer(new FakeClaude(_ => NoteFusion.Shared.Results.Result.Failure<string>(
            NoteFusion.Shared.Results.Error.Network("Claude", "down")))));
        Assert.DoesNotContain(w.Messages(), m => m.Automatic);
        Assert.Contains("couldn't answer", Assert.Single(w.H.Email.CustomEmails).Subject);
    }

    [Fact]
    public async Task It_does_nothing_without_claude()
    {
        using var w = new World();
        await w.Say("Hi", w.Customer().Id);
        w.H.Clock.UtcNow = Now.AddHours(1);
        Assert.Equal(0, await w.Answer(new FakeClaude(CanAnswer, ready: false)));
        Assert.Equal(new FollowUpSupportResult(0, 0), await w.FollowUp(new FakeClaude(Complaint, ready: false)));
    }

    [Fact]
    public async Task A_quiet_complaint_is_checked_in_on_by_chat_and_email_then_closed()
    {
        using var w = new World();
        var ada = w.Customer();
        var admin = w.Admin();
        var id = await w.Say("My song link won't download.", ada.Id);
        w.H.Clock.UtcNow = Now.AddMinutes(30);
        await w.Reply(id, admin, "YouTube refused it for a while; try again now.");
        var claude = new FakeClaude(Complaint);

        w.H.Clock.UtcNow = Now.AddDays(1);
        Assert.Equal(new FollowUpSupportResult(0, 0), await w.FollowUp(claude));   // not yet
        Assert.Empty(claude.Asks);

        w.H.Clock.UtcNow = Now.AddDays(2).AddHours(1);
        Assert.Equal(new FollowUpSupportResult(1, 0), await w.FollowUp(claude));

        Assert.EndsWith(SupportRules.StillOpen, Assert.Single(claude.Asks).Text);
        var note = w.Messages()[^1];
        Assert.True(note.Automatic);
        Assert.Equal(FollowUpSupportCommandHandler.Note("the song link that wouldn't download", new DateOnly(2026, 11, 7)), note.Body);
        Assert.Contains("Saturday 7 November", note.Body);
        var (to, email) = Assert.Single(w.H.Email.SupportFollowUps);
        Assert.Equal("ada@example.com", to.Email);
        Assert.Equal(new SupportFollowUpEmail("the song link that wouldn't download", new DateOnly(2026, 11, 7), true), email);
        Assert.Contains(w.H.Push.Sent, p => p.Recipients.Contains(ada.Id) && p.Message.Title == SupportRules.AssistantName);

        // Asked once only.
        w.H.Clock.UtcNow = Now.AddDays(3);
        Assert.Equal(new FollowUpSupportResult(0, 0), await w.FollowUp(claude));
        Assert.Single(claude.Asks);

        // Quiet for three days after the check-in: closed.
        w.H.Clock.UtcNow = Now.AddDays(5).AddHours(2);
        Assert.Equal(new FollowUpSupportResult(0, 1), await w.FollowUp(claude));
        Assert.True(w.Thread().IsClosed);
    }

    [Fact]
    public async Task Writing_back_after_the_check_in_keeps_it_open()
    {
        using var w = new World();
        var ada = w.Customer();
        var id = await w.Say("The notes came out wrong.", ada.Id);
        w.H.Clock.UtcNow = Now.AddMinutes(30);
        await w.Reply(id, w.Admin(), "Record one voice at a time, close to the microphone.");
        w.H.Clock.UtcNow = Now.AddDays(2).AddHours(1);
        await w.FollowUp(new FakeClaude(Complaint));

        w.H.Clock.UtcNow = Now.AddDays(3);
        await w.Say("Still wrong, sorry.", ada.Id);
        Assert.Null(w.Thread().FollowUpSentAtUtc);

        w.H.Clock.UtcNow = Now.AddDays(6);
        await w.FollowUp(new FakeClaude(Complaint));
        Assert.False(w.Thread().IsClosed);
    }

    [Fact]
    public async Task An_answered_question_is_closed_quietly()
    {
        using var w = new World();
        var id = await w.Say("Can I export to MuseScore?", w.Customer().Id);
        w.H.Clock.UtcNow = Now.AddMinutes(30);
        await w.Reply(id, w.Admin(), "Yes: MusicXML from the sheet's menu.");

        w.H.Clock.UtcNow = Now.AddDays(2).AddHours(1);
        Assert.Equal(new FollowUpSupportResult(0, 1), await w.FollowUp(new FakeClaude(NoComplaint)));

        Assert.True(w.Thread().IsClosed);
        Assert.Empty(w.H.Email.SupportFollowUps);
        Assert.DoesNotContain(w.Messages(), m => m.Automatic);
    }

    [Fact]
    public async Task The_email_waits_while_the_quota_holds_optional_mail()
    {
        using var w = new World();
        var id = await w.Say("My payment didn't go through.", w.Customer().Id);
        w.H.Clock.UtcNow = Now.AddMinutes(30);
        await w.Reply(id, w.Admin(), "Could you try once more?");
        w.H.Clock.UtcNow = Now.AddDays(2).AddHours(1);
        var claude = new FakeClaude(Complaint);

        Assert.Equal(new FollowUpSupportResult(0, 0), await w.FollowUp(claude, new OfferFixtures.NoRoom()));

        Assert.Empty(claude.Asks);
        Assert.Null(w.Thread().FollowUpSentAtUtc);   // nothing claimed: the next run tries again
        Assert.Equal(new FollowUpSupportResult(1, 0), await w.FollowUp(claude));
    }

    [Fact]
    public async Task A_visitor_is_emailed_at_the_address_they_left_and_sent_to_the_website_chat()
    {
        using var w = new World();
        var id = await w.Say("The hymn finder doesn't hear me.", email: "chidi@example.com");
        w.H.Clock.UtcNow = Now.AddMinutes(30);
        await w.Reply(id, w.Admin(), "Hum close to the microphone for ten seconds.");
        w.H.Clock.UtcNow = Now.AddDays(2).AddHours(1);

        await w.FollowUp(new FakeClaude(Complaint));

        var (to, email) = Assert.Single(w.H.Email.SupportFollowUps);
        Assert.Equal(("chidi@example.com", "Chidi"), (to.Email, to.Name));
        Assert.False(email.HasAccount);
    }
}
