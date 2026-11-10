using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// "Ask the Advisor": a question answered from the business's numbers and the facts of anyone it names (never an
/// address), a follow-up read with the admin's own last questions, each kept, listed and counted among the day's asks.
/// </summary>
public class AdvisorAskTests
{
    // Wednesday 25 November 2026, midday UTC.
    private static readonly DateTime Now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    private const string AnswerJson =
        """{"answer":"Ada opened Pro Monthly yesterday and left without paying.","points":["1 unpaid checkout in 30 days","p2","p3","p4","p5","p6","p7"],"actions":[{"title":"Write to Ada","why":"The checkout is a day old."}],"next":["Who else left a checkout?"],"confidence":"certain","missing":""}""";

    [Fact]
    public async Task A_question_is_answered_from_the_numbers_and_the_people_it_names_without_an_address()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var ada = Seed(h, "Ada Obi", "ada@example.com");
        Seed(h, "Adaeze Nwosu", "adaeze@example.com"); // begins the same, a different first name
        var reference = $"NF_{Guid.NewGuid():N}";
        h.Db.PaymentTransactions.Add(PaymentTransaction.Create(ada.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference,
            plan.AmountMinor, plan.Currency, Now.AddDays(-1)));
        await h.Db.SaveChangesAsync();
        var admin = Guid.NewGuid();
        var claude = new FakeClaude(AnswerJson);

        var result = await Ask(h, claude, admin).Handle(new AskAdvisorCommand("  What happened with Ada this week?  "), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("What happened with Ada this week?", result.Value.Question);
        Assert.StartsWith("Ada opened Pro Monthly", result.Value.Answer.Answer);
        // Clipped to what the page shows, and a confidence that is not one of the three reads as low.
        Assert.Equal((6, 1, 1, "low"), (result.Value.Answer.Points.Count, result.Value.Answer.Actions.Count, result.Value.Answer.Next.Count, result.Value.Answer.Confidence));

        var ask = Assert.Single(claude.Asks);
        Assert.Contains("<people_named_in_the_question>", ask.Text);
        Assert.Contains("\"firstName\":\"Ada\"", ask.Text);
        Assert.DoesNotContain("Adaeze", ask.Text);
        Assert.DoesNotContain("@example.com", ask.Text);
        Assert.Contains("<today>", ask.Text);
        Assert.EndsWith("<question>\nWhat happened with Ada this week?\n</question>\n\nAnswer the question.", ask.Text);
        Assert.DoesNotContain("earlier_in_this_conversation", ask.Text);

        var note = Assert.Single(h.Db.AdvisorNotes.Where(n => n.Kind == AdvisorNoteKind.Ask));
        Assert.Equal(admin, note.AdminId);
        Assert.Equal(1, await AdvisorAsks.TodayAsync(h.Db, Now, default));
    }

    [Fact]
    public async Task A_follow_up_is_read_with_the_admins_own_last_questions_and_the_page_lists_them_in_order()
    {
        using var h = new TestHarness(Now);
        var admin = Guid.NewGuid();
        var other = Guid.NewGuid();
        var claude = new FakeClaude(AnswerJson);

        await Ask(h, claude, other).Handle(new AskAdvisorCommand("Which source pays best?"), default);
        h.Clock.UtcNow += TimeSpan.FromMinutes(1);
        await Ask(h, claude, admin).Handle(new AskAdvisorCommand("How many signed up today?"), default);
        h.Clock.UtcNow += TimeSpan.FromMinutes(1);
        await Ask(h, claude, admin).Handle(new AskAdvisorCommand("And a week ago?"), default);

        var last = claude.Asks[^1].Text;
        Assert.Contains("<earlier_in_this_conversation>", last);
        Assert.Contains("How many signed up today?", last);
        Assert.DoesNotContain("Which source pays best?", last); // another admin's conversation

        var mine = (await Ask(h, claude, admin).Handle(new GetAdvisorAsksQuery(), default)).Value;
        Assert.Equal(["How many signed up today?", "And a week ago?"], mine.Select(a => a.Question));

        // Three hours on, a new question starts afresh, though the page still lists the old ones.
        h.Clock.UtcNow += TimeSpan.FromHours(3);
        await Ask(h, claude, admin).Handle(new AskAdvisorCommand("Who should I write to?"), default);
        Assert.DoesNotContain("earlier_in_this_conversation", claude.Asks[^1].Text);
        Assert.Equal(3, (await Ask(h, claude, admin).Handle(new GetAdvisorAsksQuery(), default)).Value.Count);
    }

    [Fact]
    public async Task Nothing_is_asked_without_a_question_with_Claude_off_or_once_the_days_asks_are_spent()
    {
        using var h = new TestHarness(Now);
        var claude = new FakeClaude(AnswerJson);
        var admin = Guid.NewGuid();

        Assert.Equal("ADVISOR_QUESTION_EMPTY", (await Ask(h, claude, admin).Handle(new AskAdvisorCommand("  ?  "), default)).Error.Code);
        Assert.Equal("AI_OFF", (await Ask(h, new FakeClaude("{}", ready: false), admin).Handle(new AskAdvisorCommand("How are we doing?"), default)).Error.Code);

        var one = new AdvisorSettings { AsksPerDay = 1 };
        Assert.True((await Ask(h, claude, admin, one).Handle(new AskAdvisorCommand("How are we doing?"), default)).IsSuccess);
        Assert.Equal("ADVISOR_ASKS_SPENT", (await Ask(h, claude, admin, one).Handle(new AskAdvisorCommand("And yesterday?"), default)).Error.Code);
        Assert.Single(claude.Asks);

        // A question longer than the box holds is cut, not refused.
        var longer = await Ask(h, claude, admin).Handle(new AskAdvisorCommand(new string('a', 700)), default);
        Assert.Equal(AdvisorAskHandlers.QuestionMax, longer.Value.Question.Length);
    }

    private static AdvisorAskHandlers Ask(TestHarness h, FakeClaude claude, Guid admin, AdvisorSettings? settings = null)
        => new(h.Db, h.Clock, claude, new StubCurrentUser(admin, UserRole.Admin), settings ?? new AdvisorSettings(),
            new AdvisorDriversCache(), new AdvisorTests.AdvisorSender(h, claude, settings));

    private static User Seed(TestHarness h, string name, string email)
    {
        var user = User.Create(name, email, "hash", Now.AddDays(-20));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.UserActivities.Add(UserActivity.Record(user.Id, "library.gettranscription", null, "web", Now.AddDays(-1)));
        return user;
    }
}
