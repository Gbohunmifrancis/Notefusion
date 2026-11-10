using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Feedback;
using NoteFusion.Application.Web.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Analytics;

/// <summary>Feedback, ratings and "where did you hear about us?", their prompts, and the engagement leaderboard.</summary>
public class FeedbackAndEngagementTests
{
    private static readonly DateTime Now = new(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Heard_about_is_asked_until_answered_and_the_first_answer_stands()
    {
        using var h = new TestHarness(Now);
        var ada = Signup(h, "ada@example.com", "Ada");

        Assert.True((await Prompts(h, ada, "web")).AskHeardAbout);
        await Submit(h, ada, new SubmitFeedbackCommand("heard_about", Source: "WhatsApp", Client: "web"));
        await Submit(h, ada, new SubmitFeedbackCommand("heard_about", Source: "tiktok", Client: "app"));

        Assert.False((await Prompts(h, ada, "app")).AskHeardAbout);
        var answer = Assert.Single(h.Db.UserFeedback);
        Assert.Equal("whatsapp", answer.Category);
        Assert.Equal("web", answer.Client);
    }

    [Fact]
    public async Task The_rating_is_asked_in_the_app_after_three_transcriptions_and_respects_not_now()
    {
        using var h = new TestHarness(Now);
        var ada = Signup(h, "ada@example.com", "Ada");

        AddFinishedJobs(h, ada, 2);
        Assert.False((await Prompts(h, ada, "app")).AskRating);

        AddFinishedJobs(h, ada, 1);
        Assert.True((await Prompts(h, ada, "app")).AskRating);
        Assert.False((await Prompts(h, ada, "web")).AskRating); // never on the web

        await Submit(h, ada, new SubmitFeedbackCommand("rating_dismissed"));
        Assert.False((await Prompts(h, ada, "app")).AskRating);

        h.Clock.UtcNow = Now.AddDays(31);
        Assert.True((await Prompts(h, ada, "app")).AskRating); // "not now" lapses after 30 days

        await Submit(h, ada, new SubmitFeedbackCommand("rating", Rating: 5, Message: "Love it"));
        h.Clock.UtcNow = Now.AddDays(120);
        Assert.False((await Prompts(h, ada, "app")).AskRating);
    }

    [Fact]
    public async Task The_summary_averages_ratings_and_ranks_sources_and_the_list_names_the_user()
    {
        using var h = new TestHarness(Now);
        var ada = Signup(h, "ada@example.com", "Ada");
        var bob = Signup(h, "bob@example.com", "Bob");
        await Submit(h, ada, new SubmitFeedbackCommand("rating", Rating: 5));
        await Submit(h, bob, new SubmitFeedbackCommand("rating", Rating: 2, Message: "Missed the high notes"));
        await Submit(h, ada, new SubmitFeedbackCommand("heard_about", Source: "church"));
        await Submit(h, bob, new SubmitFeedbackCommand("heard_about", Source: "church"));
        await Submit(h, bob, new SubmitFeedbackCommand("feedback", Category: "bug", Message: "Export crashed"));

        var summary = (await new GetFeedbackSummaryQueryHandler(h.Db).Handle(new GetFeedbackSummaryQuery(), default)).Value;
        Assert.Equal(3.5, summary.AverageRating);
        Assert.Equal(2, summary.Ratings);
        Assert.Equal(("church", 2), (summary.HeardAbout[0].Label, summary.HeardAbout[0].Count));
        Assert.Equal(1, summary.RatingDistribution.Single(r => r.Label == "5").Count);
        Assert.Equal("bug", Assert.Single(summary.FeedbackByCategory).Label);

        var list = (await new GetFeedbackListQueryHandler(h.Db).Handle(new GetFeedbackListQuery(Kind: "feedback"), default)).Value;
        var row = Assert.Single(list.Items);
        Assert.Equal(("Export crashed", "bob@example.com"), (row.Message, row.UserEmail));
    }

    [Fact]
    public async Task A_transcription_verdict_is_one_per_job_and_stays_out_of_the_app_rating()
    {
        using var h = new TestHarness(Now);
        var ada = Signup(h, "ada@example.com", "Ada");
        await Submit(h, ada, new SubmitFeedbackCommand("rating", Rating: 4));

        await Submit(h, ada, new SubmitFeedbackCommand("transcription", Rating: 3, Category: "key", JobId: "job-1"));
        await Submit(h, ada, new SubmitFeedbackCommand("transcription", Rating: 1, Category: "rhythm", Message: "Too fast", JobId: "job-1"));
        await Submit(h, ada, new SubmitFeedbackCommand("transcription", Rating: 5, Category: "key", JobId: "job-2"));

        var verdicts = h.Db.UserFeedback.Where(f => f.Kind == "transcription").OrderBy(f => f.JobId).ToList();
        Assert.Equal(2, verdicts.Count);
        Assert.Equal(("job-1", 1, "rhythm", "Too fast"), (verdicts[0].JobId, verdicts[0].Rating!.Value, verdicts[0].Category, verdicts[0].Message));
        Assert.Null(verdicts[1].Category); // "spot on" has nothing off

        var summary = (await new GetFeedbackSummaryQueryHandler(h.Db).Handle(new GetFeedbackSummaryQuery(), default)).Value;
        Assert.Equal((4.0, 1), (summary.AverageRating, summary.Ratings));
        Assert.Equal(2, summary.TranscriptionVerdicts);
        Assert.Equal([("spot on", 1), ("close", 0), ("off", 1)], summary.TranscriptionDistribution!.Select(d => (d.Label, d.Count)));
        Assert.Equal("rhythm", Assert.Single(summary.TranscriptionIssues!).Label);

        var validator = new SubmitFeedbackCommandValidator();
        Assert.False(validator.Validate(new SubmitFeedbackCommand("transcription", Rating: 4, JobId: "job-3")).IsValid);
        Assert.False(validator.Validate(new SubmitFeedbackCommand("transcription", Rating: 5)).IsValid);
        Assert.True(validator.Validate(new SubmitFeedbackCommand("transcription", Rating: 5, JobId: "job-3")).IsValid);
    }

    [Fact]
    public async Task Engagement_ranks_the_most_active_users_and_counts_active_users()
    {
        using var h = new TestHarness(Now.AddDays(-3));
        var busy = Signup(h, "busy@example.com", "Busy");
        var quiet = Signup(h, "quiet@example.com", "Quiet");

        AddFinishedJobs(h, busy, 4);                      // 3 days ago
        h.Clock.UtcNow = Now.AddDays(-1);
        AddFinishedJobs(h, busy, 2);                      // yesterday
        await new RecordWebEventsCommandHandler(h.Db, new StubCurrentUser(quiet), h.Clock).Handle(new RecordWebEventsCommand("v", "s",
            [new WebEventInput("action", "Opened plans", "/app", null, null, "desktop", null)]), default);

        foreach (var job in h.Db.TranscriptionJobs.Where(j => j.UserId == busy).OrderBy(j => j.JobId).Take(2).ToList())
            job.ConsumeTrial(job.CreatedAtUtc);
        h.Db.SaveChanges();

        h.Clock.UtcNow = Now;
        var e = (await new GetEngagementQueryHandler(h.Db, h.Clock).Handle(new GetEngagementQuery(), default)).Value;

        Assert.Equal(2, e.ActiveUsers);
        Assert.Equal(2, e.NewActiveUsers);
        Assert.Equal(2, e.Mau);
        Assert.Equal(["Busy", "Quiet"], e.TopUsers.Select(u => u.FullName));
        var top = e.TopUsers[0];
        Assert.Equal((6, 2), (top.Transcriptions, top.ActiveDays));
        // Six finished, two of them charged (the rest ran on Pro, say): the raw count is not the quota.
        Assert.Equal(2, top.Charged);
        Assert.Equal(1, e.TopUsers[1].WebSessions);
        Assert.Equal(1, e.UsersByTranscriptions.Single(b => b.Label == "6–10").Count);
        Assert.Equal(1, e.UsersByTranscriptions.Single(b => b.Label == "0").Count);
        Assert.Equal(6, e.TranscriptionsByHour.Sum(b => b.Count));
    }

    private static void AddFinishedJobs(TestHarness h, Guid userId, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var job = TranscriptionJob.Record($"job-{Guid.NewGuid():N}", userId, h.Clock.UtcNow);
            job.Settle("{}", h.Clock.UtcNow);
            h.Db.TranscriptionJobs.Add(job);
        }
        h.Db.SaveChanges();
    }

    [Fact]
    public async Task Each_answer_says_where_it_was_sent_from_and_the_list_keeps_the_app_apart_from_the_web()
    {
        using var h = new TestHarness(Now);
        var ada = Signup(h, "ada@example.com", "Ada");
        var bob = Signup(h, "bob@example.com", "Bob");
        await new SubmitFeedbackCommandHandler(h.Db, new StubCurrentUser(ada), h.Clock, new StubClientApp("app", "Android app"))
            .Handle(new SubmitFeedbackCommand("feedback", Category: "bug", Message: "Crashed on save"), default);
        h.Clock.UtcNow = Now.AddMinutes(1);   // newest first, so the order is the clock's
        await new SubmitFeedbackCommandHandler(h.Db, new StubCurrentUser(bob), h.Clock, new StubClientApp("web", "Web · Chrome on Android"))
            .Handle(new SubmitFeedbackCommand("feedback", Category: "idea", Message: "Dark staff, please"), default);
        // A row from before the platform was kept: the account's phone names it.
        var old = UserFeedback.Feedback(bob, "other", "Old one", "app", "1.0", "Help", Now.AddDays(-30));
        h.Db.UserFeedback.Add(old);
        h.Db.DeviceTokens.Add(DeviceToken.Create(bob, "ExponentPushToken[bob]", "ios", 1, Now.AddDays(-40)));
        h.Db.SaveChanges();

        var all = (await new GetFeedbackListQueryHandler(h.Db).Handle(new GetFeedbackListQuery(Kind: "feedback"), default)).Value.Items;
        Assert.Equal(["Web · Chrome on Android", "Android app", "iOS app"], all.Select(r => r.Platform));

        var web = (await new GetFeedbackListQueryHandler(h.Db).Handle(new GetFeedbackListQuery(Kind: "feedback", Client: "web"), default)).Value.Items;
        Assert.Equal("Dark staff, please", Assert.Single(web).Message);
        var app = (await new GetFeedbackListQueryHandler(h.Db).Handle(new GetFeedbackListQuery(Kind: "feedback", Client: "app"), default)).Value.Items;
        Assert.Equal(2, app.Count);
    }

    [Theory]
    [InlineData("okhttp/4.12.0", "Android app")]
    [InlineData("NoteFusion/42 CFNetwork/1494.0.7 Darwin/23.4.0", "iOS app")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36", "Web · Chrome on Android")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.4 Mobile/15E148 Safari/604.1", "Web · Safari on iOS")]
    [InlineData("", null)]
    public void The_platform_is_read_off_the_user_agent(string agent, string? label)
        => Assert.Equal(label, NoteFusion.Api.Common.RequestClientApp.Label(agent));

    [Fact]
    public async Task An_account_sending_feedback_as_fast_as_it_can_is_told_to_wait()
    {
        using var h = new TestHarness(Now);
        var ada = Signup(h, "ada@example.com", "Ada Obi");
        var bob = Signup(h, "bob@example.com", "Bob Eze");
        SubmitFeedbackCommandHandler Handler(Guid userId) => new(h.Db, new StubCurrentUser(userId), h.Clock, new StubClientApp("app"));
        var help = new SubmitFeedbackCommand(UserFeedback.FeedbackKind, Message: "Please help, my payment did not go through");

        for (var i = 0; i < FeedbackLimits.PerHour; i++)
            Assert.True((await Handler(ada).Handle(help, default)).IsSuccess);

        Assert.Equal("FEEDBACK_TOO_MANY", (await Handler(ada).Handle(help, default)).Error.Code);
        Assert.Equal(FeedbackLimits.PerHour, h.Db.UserFeedback.Count(f => f.UserId == ada));
        // Someone else's is their own count, and an hour on the first account is heard again.
        Assert.True((await Handler(bob).Handle(help, default)).IsSuccess);
        h.Clock.UtcNow = Now.AddHours(1).AddMinutes(1);
        Assert.True((await Handler(ada).Handle(help, default)).IsSuccess);
    }

    private static async Task<FeedbackPromptsDto> Prompts(TestHarness h, Guid userId, string client)
        => (await new GetFeedbackPromptsQueryHandler(h.Db, new StubCurrentUser(userId), h.Clock)
            .Handle(new GetFeedbackPromptsQuery(client), default)).Value;

    private static async Task Submit(TestHarness h, Guid userId, SubmitFeedbackCommand command)
    {
        var result = await new SubmitFeedbackCommandHandler(h.Db, new StubCurrentUser(userId), h.Clock, new StubClientApp("app"))
            .Handle(command, default);
        Assert.True(result.IsSuccess);
    }

    private static Guid Signup(TestHarness h, string email, string name)
    {
        var user = User.Create(name, email, "hash", h.Clock.UtcNow);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user.Id;
    }
}
