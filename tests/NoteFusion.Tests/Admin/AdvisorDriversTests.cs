using System.Text.Json;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// "What drives paying": the exact test and the rows it labels, the cohort read from seeded rows (each person's own first
/// week, only what came before they paid, the same 30 days for everyone), and the week's decisions Claude writes on it
/// (never on too few people, kept a day, once a week by itself, counted among the day's asks).
/// </summary>
public class AdvisorDriversTests
{
    // Wednesday 25 November 2026, midday UTC.
    private static readonly DateTime Now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    private const string DecisionsJson =
        """{"headline":"Get new people to a practice drill in week one","decisions":[{"title":"Offer a drill after the first sheet","evidence":"12 of 20 who practised paid, 0 of 20 who did not.","do":"Put the practice card on the result screen.","measure":"Share who practise in week one.","confidence":"high"}],"cautions":["Forty people."]}""";

    [Fact]
    public void The_exact_test_matches_the_textbook_tables()
    {
        // Fisher's tea-tasting table: 3 of 4 right. Two-sided p = 34/70.
        Assert.Equal(34d / 70, AdvisorDriverMath.Fisher(3, 1, 1, 3), 6);
        // Every table is as likely as the one seen when nothing differs.
        Assert.Equal(1, AdvisorDriverMath.Fisher(5, 5, 5, 5), 6);
        // A complete split of 8 against 8: the two extreme tables of C(16, 8) = 12870.
        Assert.Equal(2d / 12870, AdvisorDriverMath.Fisher(8, 0, 0, 8), 9);
        Assert.Equal(1, AdvisorDriverMath.Fisher(0, 0, 0, 0));
    }

    [Fact]
    public void A_row_says_how_sure_the_difference_is_and_which_way_it_goes()
    {
        // 12 of 20 who did it paid, 2 of 60 who did not: 60% against 3.3%.
        var row = AdvisorDriverMath.Row("practised", "Sang a practice drill", 12, 8, 2, 58);

        Assert.Equal((20, 12, 60, 2), (row.Did, row.DidGot, row.DidNot, row.DidNotGot));
        Assert.Equal(0.25, row.Reach, 6);
        Assert.Equal(0.6, row.RateWith!.Value, 6);
        Assert.Equal(18, row.Lift!.Value, 6);
        Assert.Equal(("clear", "more"), (row.Strength, row.Direction));
        // 60 people at 60% rather than 3.3%: 34 more.
        Assert.Equal(34, row.Extra, 1);
    }

    [Fact]
    public void A_small_group_says_nothing_and_a_behaviour_that_goes_with_leaving_offers_no_lever()
    {
        // Seven people did it, all paid: too few to say, whatever the split.
        Assert.Equal("few", AdvisorDriverMath.Row("x", "x", 7, 0, 3, 90).Strength);

        // Those whose first transcription failed paid less often.
        var failed = AdvisorDriverMath.Row("first_failed", "Their first transcription failed", 1, 39, 20, 40);
        Assert.Equal(("clear", "less", 0d), (failed.Strength, failed.Direction, failed.Extra));

        // No difference at all.
        var same = AdvisorDriverMath.Row("x", "x", 5, 15, 10, 30);
        Assert.Equal(("none", "same"), (same.Strength, same.Direction));
        Assert.Null(AdvisorDriverMath.Row("x", "x", 5, 15, 0, 40).Lift);
    }

    [Fact]
    public void The_surest_differences_come_first_and_paying_reads_only_what_came_before_it()
    {
        var people = new List<DriverPerson>();
        // Twenty practised: twelve of them paid. Twenty did not: none paid. Everyone "played", but the payers only after paying.
        for (var i = 0; i < 20; i++)
        {
            var paid = i < 12;
            people.Add(new DriverPerson(Set("practised", "played"), paid ? Set("practised") : Set("practised", "played"), paid, Stayed: true));
        }
        for (var i = 0; i < 20; i++)
            people.Add(new DriverPerson(Set("played"), Set("played"), Paid: false, Stayed: i < 10));

        var outcomes = AdvisorDriverMath.Outcomes(people, [("played", "Pressed play"), ("practised", "Practised")]);
        var paying = outcomes.Single(o => o.Key == AdvisorDriverMath.Paid);
        var staying = outcomes.Single(o => o.Key == AdvisorDriverMath.Stayed);

        Assert.Equal((40, 12, 0.3), (paying.People, paying.Got, paying.BaseRate));
        Assert.Equal("practised", paying.Drivers[0].Key);
        Assert.Equal("clear", paying.Drivers[0].Strength);
        // Play came after the payment for the twelve who paid: 0 of 28 who played before paying, 12 of 12 who had not.
        var played = paying.Drivers.Single(d => d.Key == "played");
        Assert.Equal((28, 0, "less"), (played.Did, played.DidGot, played.Direction));
        // Coming back reads the whole first week: everyone played, so there is nobody to compare with.
        Assert.Equal("few", staying.Drivers.Single(d => d.Key == "played").Strength);
        Assert.Equal((20, 20, 20, 10), Counts(staying.Drivers.Single(d => d.Key == "practised")));
    }

    [Fact]
    public async Task The_cohort_is_everyone_who_joined_thirty_to_a_hundred_and_twenty_days_ago_read_on_their_own_first_week()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);

        // Practised on day 2, came back on day 12, paid on day 9.
        var ada = Seed(h, "ada", 60);
        Practise(h, ada, day: 2);
        Active(h, ada, day: 12);
        Pay(h, ada, plan, day: 9);
        // Practised only on day 10 (after the first week, so he came back but did not practise in it), paid on day 40 (after the 30).
        var ben = Seed(h, "ben", 80);
        Practise(h, ben, day: 10);
        Active(h, ben, day: 35);
        Pay(h, ben, plan, day: 40);
        // Paid within the hour, then practised: the practice is not why.
        var chi = Seed(h, "chi", 45, source: "mobile");
        Pay(h, chi, plan, day: 0.02);
        Practise(h, chi, day: 1);
        Share(h, chi, day: 3);
        // Too new (joined 10 days ago) and too old (130): neither is read. Nor is the team.
        Practise(h, Seed(h, "new", 10), day: 1);
        Practise(h, Seed(h, "old", 130), day: 1);
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", "hash", Now.AddDays(-60));
        h.Db.Users.Add(admin);
        await h.Db.SaveChangesAsync();

        var read = await AdvisorDriversReader.ReadAsync(h.Db, Now, default);

        Assert.Equal(3, read.People);
        Assert.Equal((Now.AddDays(-120), Now.AddDays(-30)), (read.FromUtc, read.ToUtc));
        var paying = read.Outcomes.Single(o => o.Key == AdvisorDriverMath.Paid);
        var staying = read.Outcomes.Single(o => o.Key == AdvisorDriverMath.Stayed);
        Assert.Equal(2, paying.Got); // Ada and Chi; Ben's came after his thirty days.
        Assert.Equal(2, staying.Got); // Ada and Ben were back between day 8 and day 30; Chi was not.

        // For paying, only Ada practised first; for coming back, Ada and Chi did in their first week.
        Assert.Equal((1, 1, 2, 1), Counts(paying.Drivers.Single(d => d.Key == "practised")));
        Assert.Equal((2, 1, 1, 1), Counts(staying.Drivers.Single(d => d.Key == "practised")));
        // Chi shared and came again only after paying; Ada came on two days before she paid.
        Assert.Equal((0, 1), (paying.Drivers.Single(d => d.Key == "shared").Did, paying.Drivers.Single(d => d.Key == "two_days").Did));
        Assert.Equal(1, staying.Drivers.Single(d => d.Key == "shared").Did);
        Assert.Equal(2, staying.Drivers.Single(d => d.Key == "two_days").Did); // Ada (day 0 and 2) and Chi (0, 1, 3)
        Assert.Equal((1, 1), (paying.Drivers.Single(d => d.Key == "phone").Did, paying.Drivers.Single(d => d.Key == "phone").DidGot));
        Assert.Equal(AdvisorDriversReader.Behaviours.Count, paying.Drivers.Count);
    }

    [Fact]
    public async Task Decisions_are_not_asked_for_on_too_few_people()
    {
        using var h = new TestHarness(Now);
        Practise(h, Seed(h, "ada", 60), day: 2);
        await h.Db.SaveChangesAsync();
        var claude = new FakeClaude(DecisionsJson);

        var result = await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(), default);

        Assert.Equal("ADVISOR_DRIVERS_THIN", result.Error.Code);
        Assert.Empty(claude.Asks);
        var page = (await Decisions(h, claude).Handle(new GetAdvisorDriversQuery(), default)).Value;
        Assert.Equal((1, null), (page.People, page.Decisions));
    }

    [Fact]
    public async Task Claude_writes_the_decisions_from_the_measured_table_and_they_are_kept_for_the_day()
    {
        using var h = new TestHarness(Now);
        await SeedCohortAsync(h);
        var claude = new FakeClaude(DecisionsJson);

        var first = await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(), default);

        Assert.True(first.IsSuccess, first.IsFailure ? first.Error.Message : null);
        Assert.Equal("Get new people to a practice drill in week one", first.Value.Headline);
        var ask = Assert.Single(claude.Asks);
        Assert.Contains("<first_week_drivers>", ask.Text);
        Assert.Contains("Sang a practice drill or exercise", ask.Text);
        Assert.Contains("\"strength\":\"clear\"", ask.Text);
        Assert.DoesNotContain("@", ask.Text); // never an address
        Assert.Equal(1, await AdvisorAsks.TodayAsync(h.Db, Now, default));

        // Asked again the same day: the same decisions, no second ask. The page carries them.
        var again = await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(), default);
        Assert.Equal(first.Value.Headline, again.Value.Headline);
        Assert.Single(claude.Asks);
        var page = (await Decisions(h, claude).Handle(new GetAdvisorDriversQuery(), default)).Value;
        Assert.Equal((40, Now), (page.People, page.DecisionsAtUtc));
        Assert.Single(page.Decisions!.Decisions);

        // A day later a new ask is shown what was decided last time.
        h.Clock.UtcNow += TimeSpan.FromHours(21);
        await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(), default);
        Assert.Equal(2, claude.Asks.Count);
        Assert.Contains("<decisions_written_2026_11_25>", claude.Asks[1].Text);
    }

    [Fact]
    public async Task The_watch_writes_them_once_a_week_and_tells_the_consoles()
    {
        using var h = new TestHarness(Now);
        await SeedCohortAsync(h);
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", "hash", Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
            "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        await h.Db.SaveChangesAsync();
        var claude = new FakeClaude(DecisionsJson);

        var first = await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(Automatic: true), default);
        Assert.True(first.IsSuccess);
        var push = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal("This week: Get new people to a practice drill in week one", push.Notification.Title);
        Assert.Equal(AdvisorDecisionsCopy.Url, push.Notification.Url);

        // Thursday to Sunday of the same week: nothing more.
        h.Clock.UtcNow += TimeSpan.FromDays(4);
        var sameWeek = await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(Automatic: true), default);
        Assert.Equal("ADVISOR_DECISIONS_SKIPPED", sameWeek.Error.Code);
        Assert.Single(claude.Asks);

        // Monday (00:30 in Lagos is still Sunday 23:30 UTC): a new week.
        h.Clock.UtcNow += TimeSpan.FromHours(12);
        Assert.Equal(new DateTime(2026, 11, 29, 23, 0, 0, DateTimeKind.Utc), AdvisorDecisionsHandlers.WeekStart(h.Clock.UtcNow));
        var nextWeek = await Decisions(h, claude).Handle(new WriteAdvisorDecisionsCommand(Automatic: true), default);
        Assert.True(nextWeek.IsSuccess);
        Assert.Equal(2, h.WebPush.SentToConsole.Count);
    }

    [Fact]
    public void The_brief_is_shown_the_drivers_only_when_there_are_enough_people()
    {
        var rows = new[] { AdvisorDriverMath.Row("practised", "Sang a practice drill or exercise", 12, 8, 2, 58) };
        AdvisorDriversDto Drivers(int people) => new(Now.AddDays(-120), Now.AddDays(-30), people,
            [new AdvisorOutcomeDto(AdvisorDriverMath.Paid, "Paid within 30 days", people, 14, 14d / people, rows)]);

        var shown = JsonSerializer.Serialize(AdvisorDecisionsHandlers.ForClaude(Drivers(80)), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"joinedFrom\":\"2026-07-28\"", shown);
        Assert.Contains("\"lift\":18", shown);
        Assert.Contains("\"p\":0", shown);

        var question = AdvisorDecisionsHandlers.Question(Drivers(80), null, Now);
        Assert.EndsWith("Write the week's decisions.", question);
        Assert.DoesNotContain("decisions_written", question);
    }

    private static (int, int, int, int) Counts(AdvisorDriverDto d) => (d.Did, d.DidGot, d.DidNot, d.DidNotGot);

    private static HashSet<string> Set(params string[] keys) => [.. keys];

    private static AdvisorDecisionsHandlers Decisions(TestHarness h, FakeClaude claude, AdvisorSettings? settings = null)
        => new(h.Db, h.Clock, claude, new StubCurrentUser(Guid.NewGuid(), UserRole.Admin), settings ?? new AdvisorSettings(),
            new AdvisorDriversCache(), h.WebPush);

    /// <summary>Forty people who joined 60 days ago: twenty practised in their first week and twelve of those paid; of the other twenty, none.</summary>
    private static async Task SeedCohortAsync(TestHarness h)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        for (var i = 0; i < 40; i++)
        {
            var user = Seed(h, $"p{i}", 60);
            if (i < 20)
                Practise(h, user, day: 2);
            if (i < 12)
                Pay(h, user, plan, day: 9);
        }
        await h.Db.SaveChangesAsync();
    }

    private static User Seed(TestHarness h, string name, int joinedDaysAgo, string source = "web")
    {
        var user = User.Create(name, $"{name}@example.com", "hash", Now.AddDays(-joinedDaysAgo));
        user.RecordCountry("NG");
        if (source != "web")
            user.RecordSignupSource(source);
        h.Db.Users.Add(user);
        h.Db.UserActivities.Add(UserActivity.Record(user.Id, UserActivity.SignUp, null, source == "web" ? "web" : "phone", user.CreatedAt));
        return user;
    }

    private static void Practise(TestHarness h, User user, double day)
    {
        var at = user.CreatedAt.AddDays(day);
        h.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Drill, 82, 5, 1, 0, 0, 12, at, DateOnly.FromDateTime(at), "g1u1-a@C"));
    }

    private static void Active(TestHarness h, User user, double day)
        => h.Db.UserActivities.Add(UserActivity.Record(user.Id, "library.gettranscription", null, "web", user.CreatedAt.AddDays(day)));

    private static void Share(TestHarness h, User user, double day)
        => h.Db.UserActivities.Add(UserActivity.Record(user.Id, "library.share", null, "web", user.CreatedAt.AddDays(day)));

    private static void Pay(TestHarness h, User user, Plan plan, double day)
    {
        var at = user.CreatedAt.AddDays(day);
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, plan.AmountMinor, plan.Currency, at);
        tx.AttachCheckout("ps_" + reference, "https://checkout.example/" + reference, null, at.AddMinutes(1));
        tx.MarkVerified("ps_" + reference, null, at.AddMinutes(5));
        tx.MarkCompleted(at.AddMinutes(5));
        h.Db.PaymentTransactions.Add(tx);
    }
}
