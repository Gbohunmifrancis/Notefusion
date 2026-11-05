using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Feedback;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;

namespace NoteFusion.Tests.Support;

/// <summary>
/// The feedback assistant: feedback that wants an answer is answered at once in the person's chat, answers only, and the
/// admins are emailed when a person is needed (the assistant said so, could not answer, or the day's replies are used).
/// </summary>
public sealed class FeedbackAssistantTests
{
    private static readonly DateTime Now = new(2026, 11, 5, 9, 0, 0, DateTimeKind.Utc);
    private const string Answered = """{"reply":"Thanks! Tap the doh on the result to pick another key.","needsYou":false,"why":""}""";
    private const string NeedsYou = """{"reply":"Thanks for telling us. Someone from the team will look at it and reply here.","needsYou":true,"why":"Asks for a refund for a song link that failed; check the job and the payment."}""";

    private sealed class World : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public InMemoryJobEvents Events { get; } = new();
        public SupportAssistantSettings Settings { get; set; } = new();

        public User Customer(string email = "ada@example.com")
        {
            var user = User.Create("Ada Obi", email, H.Hasher.Hash("pw"), Now.AddDays(-10));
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

        public UserFeedback Add(UserFeedback f)
        {
            H.Db.UserFeedback.Add(f);
            H.Db.SaveChanges();
            return f;
        }

        public Task<int> Run(FakeClaude claude)
            => new AnswerFeedbackCommandHandler(H.Db, H.Clock, claude, Settings, Events, H.Push, H.WebPush, H.Email)
                .Handle(new AnswerFeedbackCommand(), default);

        public UserFeedback Row(Guid id) => H.Db.UserFeedback.AsNoTracking().Single(f => f.Id == id);

        public List<SupportMessageDto> Chat(Guid userId)
        {
            var c = H.Db.SupportConversations.AsNoTracking().Single(x => x.UserId == userId);
            return SupportRules.ThreadAsync(H.Db, c.Id, default).Result.ToList();
        }

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public async Task Feedback_is_answered_in_the_persons_chat_and_no_one_is_emailed_when_the_reply_deals_with_it()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        var f = w.Add(UserFeedback.Feedback(ada.Id, "idea", "How do I change the key?", "app", "1.0.1", "Result", Now.AddMinutes(-1)));
        var claude = new FakeClaude(Answered);

        Assert.Equal(1, await w.Run(claude));

        var ask = Assert.Single(claude.Asks).Text;
        Assert.Contains("How do I change the key?", ask);
        Assert.EndsWith(AnswerFeedbackCommand.Mode, ask);
        var reply = Assert.Single(w.Chat(ada.Id));
        Assert.True(reply.Automatic);
        Assert.StartsWith("About your feedback: “How do I change the key?”", reply.Body);
        Assert.Contains("pick another key", reply.Body);
        var row = w.Row(f.Id);
        Assert.NotNull(row.AssistantRepliedAtUtc);
        Assert.False(row.AssistantNeedsYou);
        Assert.Empty(w.H.Email.CustomEmails);
        Assert.NotEmpty(w.H.Push.Sent);   // the person's phone is told, as for any answer in the chat
    }

    [Fact]
    public async Task When_a_person_is_needed_the_reply_says_so_and_every_admin_is_emailed_why()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        var f = w.Add(UserFeedback.Feedback(ada.Id, "payments", "I paid for a song and it failed, refund me", "app", null, null, Now.AddMinutes(-1)));

        await w.Run(new FakeClaude(NeedsYou));

        Assert.Contains("Someone from the team", Assert.Single(w.Chat(ada.Id)).Body);
        var row = w.Row(f.Id);
        Assert.True(row.AssistantNeedsYou);
        Assert.StartsWith("Asks for a refund", row.AssistantWhy);
        var mail = Assert.Single(w.H.Email.CustomEmails);
        Assert.Equal("francis@notefusion.studio", mail.To.Email);
        Assert.StartsWith("Feedback needs you: Asks for a refund", mail.Subject);
        Assert.Contains("refund me", mail.BodyHtml);
        Assert.Contains("Someone from the team", mail.BodyHtml);
        Assert.Equal(w.Settings.FeedbackConsoleUrl, mail.CtaUrl);
    }

    [Fact]
    public async Task Without_Claude_nothing_is_replied_and_the_admins_are_emailed_that_it_waits_for_them()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        var f = w.Add(UserFeedback.Rate(ada.Id, 2, "Too slow on my phone", "app", null, null, Now.AddMinutes(-1)));

        Assert.Equal(0, await w.Run(new FakeClaude(Answered, ready: false)));
        Assert.Empty(w.H.Db.SupportConversations);
        var row = w.Row(f.Id);
        Assert.Null(row.AssistantRepliedAtUtc);
        Assert.True(row.AssistantNeedsYou);
        Assert.Contains("couldn't answer", Assert.Single(w.H.Email.CustomEmails).Subject);
    }

    [Fact]
    public async Task A_refused_question_is_not_asked_again_and_counts_as_needing_a_person()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        w.Add(UserFeedback.Feedback(ada.Id, "bug", "It crashed", "app", null, null, Now.AddMinutes(-1)));
        var claude = new FakeClaude(_ => Result.Failure<string>(Error.Network("Claude", "down")));

        await w.Run(claude);
        await w.Run(claude);

        Assert.Single(claude.Asks);   // looked at once
        Assert.Single(w.H.Email.CustomEmails);
    }

    [Fact]
    public async Task Feedback_that_wants_no_answer_and_feedback_from_before_the_lookback_are_left_alone()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        w.Add(UserFeedback.Rate(ada.Id, 5, null, "app", null, null, Now.AddMinutes(-1)));
        w.Add(UserFeedback.HeardAbout(ada.Id, "friend", null, "app", null, Now.AddMinutes(-1)));
        w.Add(UserFeedback.Feedback(ada.Id, "idea", "Old one", "app", null, null, Now - AnswerFeedbackCommand.Lookback - TimeSpan.FromHours(1)));
        var claude = new FakeClaude(Answered);

        Assert.Equal(0, await w.Run(claude));
        Assert.Empty(claude.Asks);
        Assert.Empty(w.H.Email.CustomEmails);
    }

    [Fact]
    public async Task Past_the_days_replies_an_account_gets_no_more_answers_and_the_admins_are_emailed()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Admin();
        for (var i = 0; i < AnswerFeedbackCommand.MaxRepliesPerDay + 1; i++)
            w.Add(UserFeedback.Feedback(ada.Id, "idea", $"Idea {i}", "app", null, null, Now.AddMinutes(-10 + i)));
        var claude = new FakeClaude(Answered);

        Assert.Equal(AnswerFeedbackCommand.MaxRepliesPerDay, await w.Run(claude));
        Assert.Equal(AnswerFeedbackCommand.MaxRepliesPerDay, claude.Asks.Count);
        Assert.Contains("waits for you", Assert.Single(w.H.Email.CustomEmails).BodyHtml);
    }

    [Fact]
    public async Task Switched_off_it_does_nothing()
    {
        using var w = new World();
        var ada = w.Customer();
        w.Add(UserFeedback.Feedback(ada.Id, "idea", "Hello", "app", null, null, Now.AddMinutes(-1)));
        w.Settings = new SupportAssistantSettings { FeedbackReplies = false };
        var claude = new FakeClaude(Answered);

        Assert.Equal(0, await w.Run(claude));
        Assert.Empty(claude.Asks);
    }
}
