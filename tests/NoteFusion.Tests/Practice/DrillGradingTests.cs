using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Api.Controllers;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Commands;
using NoteFusion.Application.Practice.Queries;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>
/// Practice drills end to end through their handlers: the server's own notes are graded, the take is recorded as
/// practice on the singer's calendar, the day's allowance holds, badges come once, and progress reads it all back.
/// </summary>
public class DrillGradingTests
{
    // 19:00 in Lagos, Saturday 17 October.
    private static readonly DateTime Now = new(2026, 10, 17, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 10, 17);

    [Fact]
    public async Task Todays_drill_is_offered_to_a_free_account_with_its_allowance()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        var drill = (await Today_(h, user).Handle(new GetTodayDrillQuery(), default)).Value;

        Assert.Equal(FirstDrill(user.Id).Id, drill.Id);
        Assert.Equal(0, drill.Level);
        Assert.Equal("Doh", drill.LevelName);
        Assert.Equal(Today, drill.Date);
        Assert.Equal((0, PracticeRules.MarkedTakesPerDay), (drill.Allowance.Used, drill.Allowance.Limit));
        Assert.Equal(DrillCatalogue.LegacyLeadInBeats, drill.LeadInBeats); // the older apps' count-in, kept for them
        Assert.Equal("4/4", drill.TimeSignature);
    }

    [Fact]
    public async Task A_drill_is_graded_against_the_servers_own_notes_and_recorded_on_the_singers_day()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(score: 100);
        var drill = FirstDrill(user.Id);

        var result = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(drill.Notes.Select(n => n.PitchMidi), api.LastTarget!.Notes.Select(n => n.PitchMidi));
        Assert.Equal(drill.LegacyLeadInSeconds, api.LastTarget.LeadInSec, 6); // no lead-in sent: an older app's two bars
        Assert.Equal(drill.MaxTakeSeconds, api.LastMaxTakeSeconds);

        var session = Assert.Single(h.Db.PracticeSessions);
        Assert.Equal(PracticeKind.Drill, session.Kind);
        Assert.Equal(drill.Id, session.DrillId);
        Assert.Equal(100, session.Score);
        Assert.Equal(Today, session.LocalDate);
        Assert.Equal(Now, session.CreatedAtUtc);

        var reward = result.Value.Reward!;
        Assert.Equal(20, reward.XpGained);
        Assert.Equal(20, reward.Xp);
        Assert.False(reward.LevelUp);
        Assert.Equal(1, reward.Streak);
        Assert.Equal(new[] { "first_drill", "first_100" }, reward.NewBadges.Select(b => b.Code));
    }

    [Fact]
    public async Task A_take_is_graded_from_the_count_in_the_app_sent_and_an_older_apps_from_its_two_bars()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(90);
        var drill = FirstDrill(user.Id);
        Assert.Equal(72, drill.TempoBpm);

        // A current app at 72 BPM: two beats of the note and a bar of clicks, five seconds (leadInPlan).
        await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id, 5.0), default);
        Assert.Equal(5.0, api.LastTarget!.LeadInSec, 6);
        Assert.Equal(Math.Round(5.0 + drill.PassageSeconds + PracticeRules.DrillTakeTailSeconds, 2), api.LastMaxTakeSeconds);

        // A shipped app that sends none played the old eight beats.
        await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        Assert.Equal(8 * 60.0 / 72, api.LastTarget!.LeadInSec, 6);
        Assert.Equal(drill.MaxTakeSeconds, api.LastMaxTakeSeconds);
        Assert.Equal(2, h.Db.PracticeSessions.Count());
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(7.0)] // past the old two bars at 72 BPM (6.67 s): no app counts in that long
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task A_count_in_no_app_plays_is_refused_without_reaching_the_worker(double leadInSec)
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(90);

        var result = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", FirstDrill(user.Id).Id, leadInSec), default);

        Assert.Equal("PRACTICE_LEAD_IN", result.Error.Code);
        Assert.Null(api.LastTarget);
        Assert.Empty(h.Db.PracticeSessions);
    }

    [Fact]
    public async Task The_route_reads_the_lead_in_as_invariant_seconds_and_none_as_none()
    {
        var sender = new CommandSender();
        var controller = new PracticeController(sender) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        IFormFile Take() => new FormFile(new MemoryStream([1, 2, 3]), 0, 3, "audio", "drill.m4a");
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR"); // "4,5" there
        try
        {
            await controller.GradeDrill(new GradeDrillRequest { Audio = Take(), DrillId = "steps-up@60", LeadInSec = "4.5" }, default);
            await controller.GradeDrill(new GradeDrillRequest { Audio = Take(), DrillId = "steps-up@60" }, default);
            var junk = await controller.GradeDrill(new GradeDrillRequest { Audio = Take(), DrillId = "steps-up@60", LeadInSec = "soon" }, default);

            Assert.Equal(new double?[] { 4.5, null }, sender.Sent.Select(c => c.LeadInSec));
            Assert.Equal(422, Assert.IsType<ObjectResult>(junk).StatusCode);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public async Task The_day_is_the_one_the_client_says_it_is_in()
    {
        using var h = new TestHarness(new DateTime(2026, 10, 18, 1, 0, 0, DateTimeKind.Utc)); // Saturday 21:00 in New York
        var user = Seed(h);
        var drill = FirstDrill(user.Id);

        await Grade(h, user, new RecordingApi(70), zone: "America/New_York").Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.Equal(Today, Assert.Single(h.Db.PracticeSessions).LocalDate);
    }

    [Fact]
    public async Task An_unknown_drill_is_refused_without_reaching_the_worker()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(90);

        var result = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", "made-up@60"), default);

        Assert.Equal("PRACTICE_DRILL_UNKNOWN", result.Error.Code);
        Assert.Null(api.LastTarget);
        Assert.Empty(h.Db.PracticeSessions);
    }

    [Fact]
    public async Task A_free_account_gets_forty_marked_drills_a_day_then_a_warm_sentence()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(60);
        var drill = FirstDrill(user.Id);

        for (var i = 0; i < PracticeRules.MarkedTakesPerDay; i++)
            Assert.True((await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).IsSuccess);
        api.Calls = 0;

        var refused = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.Equal("PRACTICE_DAILY_LIMIT", refused.Error.Code);
        Assert.Equal(ErrorType.Forbidden, refused.Error.Type);
        Assert.Equal("That's all 40 of today's marked drills. Well sung! More from midnight.", refused.Error.Message);
        Assert.Equal(0, api.Calls);
        Assert.Equal(40, PracticeRules.MarkedTakesPerDay);
        Assert.Equal(40, h.Db.PracticeSessions.Count());

        // Tomorrow (Lagos) the allowance is back.
        h.Clock.UtcNow = Now.AddHours(7);
        Assert.True((await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).IsSuccess);
    }

    [Fact]
    public async Task Pro_has_the_same_ceiling()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);
        var api = new RecordingApi(30); // every take under 50: Pro's hearts never run out, only the ceiling stops them
        var drill = FirstDrill(user.Id);

        for (var i = 0; i < PracticeRules.MarkedTakesPerDay; i++)
            Assert.True((await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).IsSuccess);

        var refused = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.Equal("PRACTICE_DAILY_LIMIT", refused.Error.Code);
        // Forty drills at 10 XP each, held to the day's cap.
        Assert.Equal(PracticeRules.DailyXpCap, (await Progress(h, user)).Xp);
    }

    [Fact]
    public async Task A_take_the_worker_refuses_is_not_recorded_and_does_not_count()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var drill = FirstDrill(user.Id);

        var result = await Grade(h, user, new RecordingApi(0) { Refuse = true }).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.True(result.IsFailure);
        Assert.Empty(h.Db.PracticeSessions);
        Assert.Equal(0, (await Progress(h, user)).Drills.Used);
    }

    // ── Hearts ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_take_under_50_on_a_free_account_spends_a_heart()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h, createdDaysAgo: 8);
        var drill = FirstDrill(user.Id);
        Assert.Equal(5, (await Progress(h, user)).Hearts!.Hearts);

        var passed = await Grade(h, user, new RecordingApi(50)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        Assert.Equal(5, passed.Value.Hearts!.Hearts); // 50 is not under 50

        var missed = await Grade(h, user, new RecordingApi(49)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        var spent = Assert.Single(h.Db.PracticeSessions.Where(s => s.HeartSpent));
        Assert.Equal(49, spent.Score);
        Assert.Equal(spent.Id, missed.Value.SessionId);
        Assert.Equal((4, Now.AddHours(4)), (missed.Value.Hearts!.Hearts, missed.Value.Hearts.NextHeartAtUtc));
        Assert.NotNull(missed.Value.Reward); // the mark and its XP still come
        var progress = await Progress(h, user);
        Assert.Equal((4, 5, false), (progress.Hearts!.Hearts, progress.Hearts.Max, progress.Hearts.Unlimited));
    }

    [Fact]
    public async Task The_double_xp_named_is_the_takes_own_xp_not_what_the_chest_and_the_cap_made_of_it()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var drill = FirstDrill(user.Id);

        // Earlier takes today that leave the day's chest one drill short: every quest there is, then drills taken away
        // until it is shut, so the take graded below is the one that opens it.
        var earlier = new List<PracticeFact>();
        earlier.AddRange(Enumerable.Repeat(new PracticeFact(PracticeKind.Game, 95, false, Today, Now.AddHours(-2)), 3));
        earlier.Add(new PracticeFact(PracticeKind.PitchMatch, 95, false, Today, Now.AddHours(-2)));
        earlier.AddRange(Enumerable.Repeat(new PracticeFact(PracticeKind.Drill, 95, false, Today, Now.AddHours(-2)), 6));
        while (DailyQuests.ChestOpened(Today, earlier))
            earlier.RemoveAt(earlier.FindLastIndex(f => f.Kind == PracticeKind.Drill));
        Assert.True(DailyQuests.ChestOpened(Today, [.. earlier, new PracticeFact(PracticeKind.Drill, 100, false, Today, Now)]));
        foreach (var f in earlier)
            h.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, f.Kind, f.Score, 8, 0, 0, 0, 6, f.CreatedAtUtc, Today, drillId: drill.Id));
        h.Db.SaveChanges();

        var result = await Grade(h, user, new RecordingApi(100)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        var baseXp = PracticeRules.BaseXp(PracticeKind.Drill, 100);
        Assert.Equal(baseXp, result.Value.DoubleXp);
        Assert.NotEqual(result.Value.Reward!.XpGained, result.Value.DoubleXp); // the chest's XP rode on this take
        Assert.True(result.Value.Reward.XpGained >= PracticeRules.QuestChestXp);

        // A take under 80 cannot be doubled, and says so.
        var low = await Grade(h, user, new RecordingApi(79)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        Assert.Null(low.Value.DoubleXp);
    }

    [Fact]
    public async Task At_zero_hearts_a_take_is_refused_before_marking()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(30);
        var drill = FirstDrill(user.Id);
        for (var i = 0; i < PracticeRules.MaxHearts; i++)
            Assert.True((await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).IsSuccess);
        api.Calls = 0;

        var refused = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.Equal("PRACTICE_NO_HEARTS", refused.Error.Code);
        Assert.Equal(ErrorType.Forbidden, refused.Error.Type);
        // The first loss at 19:00 in Lagos: the next heart at 23:00 there.
        Assert.Equal("You're out of hearts. The next one comes back at 23:00.", refused.Error.Message);
        Assert.Equal(0, api.Calls);
        Assert.Equal(PracticeRules.MaxHearts, h.Db.PracticeSessions.Count());
        Assert.Equal(PracticeRules.MaxHearts, (await Progress(h, user)).Drills.Used); // the refusal is not counted

        // In the singer's own time; and four hours on, a heart is back.
        var inNewYork = await Grade(h, user, api, zone: "America/New_York").Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        Assert.Equal("You're out of hearts. The next one comes back at 18:00.", inNewYork.Error.Message);
        h.Clock.UtcNow = Now.AddHours(4);
        Assert.True((await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).IsSuccess);
    }

    [Fact]
    public void Without_a_next_heart_the_refusal_says_only_that_they_are_out()
    {
        Assert.Equal("You're out of hearts.", Application.Common.Errors.PracticeErrors.NoHearts(null, null).Message);
        Assert.Equal("You're out of hearts. The next one comes back at 15:40.",
            Application.Common.Errors.PracticeErrors.NoHearts(new DateTime(2026, 11, 14, 14, 40, 0, DateTimeKind.Utc), null).Message);
    }

    [Fact]
    public async Task Two_takes_at_one_heart_mark_only_one()
    {
        // Each take on its own context, as each request has, over one database file; the worker slow enough that they overlap.
        var path = Path.Combine(Path.GetTempPath(), $"nf-hearts-{Guid.NewGuid():N}.db");
        ApplicationDbContext Open() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={path};Default Timeout=30").Options);
        try
        {
            var clock = new FixedClock(Now);
            var gate = new InProcessQuotaGate();
            Guid userId;
            await using (var db = Open())
            {
                db.Database.EnsureCreated();
                db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
                var user = User.Create("Chorister", "soprano@example.com", "hash", Now.AddDays(-30));
                db.Users.Add(user);
                for (var i = 0; i < PracticeRules.MaxHearts - 1; i++)
                {
                    var lost = PracticeSession.Record(user.Id, PracticeKind.Drill, 20, 0, 0, 3, 0, 3, Now.AddMinutes(-60 + i), Today, "d");
                    lost.MarkHeartSpent();
                    db.PracticeSessions.Add(lost);
                }
                await db.SaveChangesAsync();
                userId = user.Id;
            }
            var drill = FirstDrill(userId);
            var api = new RecordingApi(30) { DelayMs = 100 };

            using var start = new ManualResetEventSlim();
            var takes = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                start.Wait();
                await using var db = Open();
                return await new GradeDrillCommandHandler(api, db, new StubCurrentUser(userId), clock, new StubClientTimeZone(), gate, new PracticeRecorder(db))
                    .Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
            })).ToArray();
            start.Set();
            var results = await Task.WhenAll(takes);

            Assert.Single(results, r => r.IsSuccess);
            Assert.Equal("PRACTICE_NO_HEARTS", Assert.Single(results, r => r.IsFailure).Error.Code);
            Assert.Equal(1, api.Calls);
            await using var check = Open();
            Assert.Equal(PracticeRules.MaxHearts, check.PracticeSessions.Count(s => s.HeartSpent));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            {
                try { File.Delete(file); } catch (IOException) { /* a temp file; the OS will have it */ }
            }
        }
    }

    [Fact]
    public async Task Pro_and_first_week_spend_nothing()
    {
        using var h = new TestHarness(Now);
        var pro = Seed(h);
        GoPro(h, pro);
        var newcomer = Seed(h, createdDaysAgo: 3, email: "alto@example.com");

        foreach (var user in new[] { pro, newcomer })
        {
            var drill = FirstDrill(user.Id);
            for (var i = 0; i < PracticeRules.MaxHearts + 1; i++)
                Assert.True((await Grade(h, user, new RecordingApi(10)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).IsSuccess);
        }

        Assert.DoesNotContain(h.Db.PracticeSessions, s => s.HeartSpent);
        var proHearts = (await Progress(h, pro)).Hearts!;
        Assert.Equal((5, true), (proHearts.Hearts, proHearts.Unlimited));
        var newHearts = (await Progress(h, newcomer)).Hearts!;
        Assert.Equal((5, false, Now.AddDays(4)), (newHearts.Hearts, newHearts.Unlimited, newHearts.FirstWeekUntilUtc));
    }

    [Fact]
    public async Task A_badge_is_awarded_once()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var drill = FirstDrill(user.Id);

        var first = await Grade(h, user, new RecordingApi(50)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        var second = await Grade(h, user, new RecordingApi(50)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);

        Assert.Contains(first.Value.Reward!.NewBadges, b => b.Code == "first_drill");
        Assert.Empty(second.Value.Reward!.NewBadges);
        Assert.Single(h.Db.Achievements.Where(a => a.UserId == user.Id && a.Code == "first_drill"));
    }

    [Fact]
    public async Task Ten_drills_and_a_three_day_streak_unlock_their_badges_on_the_take_that_reaches_them()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(60);

        var unlocked = new List<string>();
        for (var day = 0; day < 3; day++)
        {
            h.Clock.UtcNow = Now.AddDays(day);
            var drill = FirstDrill(user.Id);
            for (var i = 0; i < 4; i++)
            {
                var result = await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
                unlocked.AddRange(result.Value.Reward!.NewBadges.Select(b => b.Code));
            }
        }

        Assert.Equal(new[] { "first_drill", "streak_3", "drills_10" }, unlocked);
        Assert.Equal(3, h.Db.Achievements.Count());
    }

    [Fact]
    public async Task Crossing_a_level_is_a_level_up_and_the_path_not_the_level_picks_the_drill()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new RecordingApi(100); // 20 XP a drill

        // Four days of five perfect drills, each the path's next: 100 XP a day.
        var levelUps = 0;
        for (var day = 0; day < 4; day++)
        {
            for (var i = 0; i < 5; i++)
            {
                h.Clock.UtcNow = Now.AddDays(day).AddMinutes(i);
                var drill = (await Today_(h, user).Handle(new GetTodayDrillQuery(), default)).Value;
                var reward = (await Grade(h, user, api).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).Value.Reward!;
                if (reward.LevelUp) levelUps++;
            }
        }

        var progress = await Progress(h, user);
        // 100 XP a day, and the day's chest on the days five perfect drills did all three of its quests.
        var chests = h.Db.PracticeSessions.AsEnumerable().GroupBy(r => r.LocalDate).Count(day =>
            DailyQuests.ChestOpened(day.Key, day.Select(r => new PracticeFact(r.Kind, r.Score, false, r.LocalDate, r.CreatedAtUtc)).ToList()));
        Assert.Equal(400 + chests * PracticeRules.QuestChestXp, progress.Xp);
        Assert.Equal("Me", progress.Level.Name); // 250 <= 400 + chests < 500
        Assert.Equal(2, levelUps); // Ray on day 1, Me on day 3

        // Twenty perfect takes (pairs of 90+ skipping ahead) have finished Grade 1 and moved into Grade 2: where the
        // singer is comes from the takes, not the level.
        h.Clock.UtcNow = Now.AddDays(4);
        var next = (await Today_(h, user).Handle(new GetTodayDrillQuery(), default)).Value;
        Assert.Equal(2, next.Level);
        Assert.Equal("Grade 2", next.Grade);
        Assert.Equal(1, DrillCatalogue.Find(next.Id)!.Pattern.Tier);
        Assert.Equal(1, progress.Path!.GradesComplete);
    }

    [Fact]
    public async Task Levelling_up_part_way_through_a_unit_does_not_move_the_singer_to_another_grade()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        // 95 XP yesterday: Doh, five short of Ray.
        for (var i = 0; i < 5; i++)
            h.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Drill, 85, 3, 0, 0, 0, 3, Now.AddDays(-1), Today.AddDays(-1)));
        h.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Part, 50, 3, 0, 0, 0, 3, Now.AddDays(-1), Today.AddDays(-1)));
        h.Db.SaveChanges();

        var before = (await Today_(h, user).Handle(new GetTodayDrillQuery(), default)).Value;
        await Grade(h, user, new RecordingApi(100)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", before.Id), default);
        var after = (await Today_(h, user).Handle(new GetTodayDrillQuery(), default)).Value;

        Assert.Equal("Ray", (await Progress(h, user)).Level.Name);
        Assert.Equal(1, after.Level);
        Assert.NotEqual(before.Id, after.Id); // passed: on to the unit's second drill
        Assert.Equal(("Grade 1", 1, 2), (after.Grade, after.UnitIndex, after.DrillIndex));
    }

    [Fact]
    public async Task Progress_reads_back_streak_week_and_badges()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var drill = FirstDrill(user.Id);
        h.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Drill, 70, 3, 0, 0, 0, 3, Now.AddDays(-1), Today.AddDays(-1)));
        h.Db.SaveChanges();

        var before = await Progress(h, user);
        Assert.True(before.Streak.AtRisk);
        Assert.Equal(1, before.Streak.Current);

        await Grade(h, user, new RecordingApi(80)).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        var after = await Progress(h, user);

        Assert.Equal(Today, after.Today);
        Assert.Equal(25, after.Xp);
        Assert.Equal(15, after.XpToday);
        Assert.Equal(2, after.Streak.Current);
        Assert.True(after.Streak.TodayDone);
        Assert.False(after.Streak.AtRisk);
        Assert.Equal(2, after.WeeklyGoal.DaysDone); // Friday and Saturday
        Assert.Equal((1, PracticeRules.MarkedTakesPerDay), (after.Drills.Used, after.Drills.Limit));
        Assert.True(after.Badges.Single(b => b.Code == "first_drill").Earned);
        Assert.Equal(2, after.Badges.Single(b => b.Code == "streak_3").Progress);
        Assert.Equal("done", after.LastSevenDays[^1].Status);
    }

    // ── The route ───────────────────────────────────────────────────────────

    [Fact]
    public void The_drill_routes_are_signed_in_and_grading_is_limited_before_the_take_is_read()
    {
        var controller = typeof(PracticeController);
        Assert.NotNull(controller.GetCustomAttribute<AuthorizeAttribute>());
        var grade = controller.GetMethod(nameof(PracticeController.GradeDrill))!;
        Assert.NotNull(grade.GetCustomAttribute<PracticeDrillRateLimitAttribute>());
        Assert.Equal("drills/grade", grade.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.True(grade.GetCustomAttribute<RequestSizeLimitAttribute>() is not null);
    }

    [Fact]
    public void A_device_gets_a_few_drills_a_minute_and_a_ceiling_a_day()
    {
        using var limiter = new PracticeDrillLimiter(new RateLimitSettings
        {
            TrustedProxyHops = 0, PracticeDrillPermits = 100, PracticeDrillDeviceDailyPermits = 3, PracticeDrillAddressDailyPermits = 100,
        });

        for (var i = 0; i < 3; i++)
            Assert.True(Try(limiter, $"10.0.0.{i}", "the-same-phone-1234"));
        Assert.False(Try(limiter, "10.0.0.99", "the-same-phone-1234"));
        Assert.True(Try(limiter, "10.0.0.99", "another-phone-5678"));
    }

    [Fact]
    public void An_address_has_a_days_ceiling_whatever_devices_it_claims()
    {
        using var limiter = new PracticeDrillLimiter(new RateLimitSettings
        {
            TrustedProxyHops = 0, PracticeDrillPermits = 100, PracticeDrillDeviceDailyPermits = 100, PracticeDrillAddressDailyPermits = 2,
        });

        Assert.True(Try(limiter, "1.2.3.4", "phone-number-0001"));
        Assert.True(Try(limiter, "1.2.3.4", null));
        Assert.False(Try(limiter, "1.2.3.4", "phone-number-0002"));
        Assert.True(Try(limiter, "5.6.7.8", null));
    }

    [Fact]
    public async Task The_drill_cap_goes_to_the_worker_and_a_part_take_sends_none()
    {
        var handler = new StubHttpMessageHandler((_, _) => StubHttpMessageHandler.Respond(HttpStatusCode.OK,
            """{"score":90,"hits":3,"near":0,"wrong":0,"missed":0,"tuningCents":2,"offsetSec":0.1,"octaveShift":0,"summary":"Good.","notes":[]}"""));
        var client = new TranscriptionApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);
        var target = new GradeTargetDto([new(60, 0, 1)], 72, 6.67);

        await client.GradeAsync(new MemoryStream([1, 2, 3]), "take.m4a", target, 14.5);
        await client.GradeAsync(new MemoryStream([1, 2, 3]), "take.m4a", target);

        Assert.Contains("\"maxSec\":14.5", handler.Requests[0].Body);
        Assert.DoesNotContain("maxSec", handler.Requests[1].Body);
    }

    private static bool Try(PracticeDrillLimiter limiter, string address, string? device)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        if (device is not null)
            http.Request.Headers["X-Device-Id"] = device;
        using var lease = limiter.Acquire(http);
        return lease.IsAcquired;
    }

    // ── Harness ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_marked_drill_carries_a_coach_id_its_singer_trades_once_for_dohs_tip()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var drill = FirstDrill(user.Id);
        var claude = new NoteFusion.Tests.Ai.FakeClaude("""{"tip":"Lovely and in tune. Try it from memory next time."}""");
        var takes = new NoteFusion.Infrastructure.Practice.InMemoryPracticeCoachTakes(h.Clock);
        var coach = new Application.Practice.Coach.PracticeCoaching(takes, claude, h.Db);
        var handler = new GradeDrillCommandHandler(new RecordingApi(score: 96), h.Db, new StubCurrentUser(user.Id), h.Clock,
            new StubClientTimeZone(), h.QuotaGate, new PracticeRecorder(h.Db), coach);

        var marks = (await handler.Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default)).Value;

        Assert.NotNull(marks.CoachId);
        var tip = await new Application.Practice.Coach.GetPracticeTipCommandHandler(takes, new StubCurrentUser(user.Id), claude)
            .Handle(new Application.Practice.Coach.GetPracticeTipCommand(marks.CoachId), default);
        Assert.Equal("Lovely and in tune. Try it from memory next time.", tip.Value.Tip);
        var ask = Assert.Single(claude.Asks);
        Assert.Contains($"Exercise: {drill.Pattern.Title}", ask.Text);
        Assert.Contains($"1. {drill.Notes[0].Solfa}{drill.Notes[0].OctaveMark}: hit +3 cents", ask.Text);
        // Once: the take is forgotten when its tip is written.
        Assert.Equal("PRACTICE_TIP_GONE", (await new Application.Practice.Coach.GetPracticeTipCommandHandler(takes, new StubCurrentUser(user.Id), claude)
            .Handle(new Application.Practice.Coach.GetPracticeTipCommand(marks.CoachId), default)).Error.Code);

        // Without Claude set up the marks carry no id, so the apps ask for no tip.
        var off = new Application.Practice.Coach.PracticeCoaching(takes, new NoteFusion.Tests.Ai.FakeClaude("{}", ready: false), h.Db);
        var plain = await new GradeDrillCommandHandler(new RecordingApi(score: 96), h.Db, new StubCurrentUser(user.Id), h.Clock,
            new StubClientTimeZone(), h.QuotaGate, new PracticeRecorder(h.Db), off).Handle(new GradeDrillCommand(Stream.Null, "take.m4a", drill.Id), default);
        Assert.Null(plain.Value.CoachId);
    }

    private static GradeDrillCommandHandler Grade(TestHarness h, User user, ITranscriptionApi api, string? zone = null)
        => new(api, h.Db, new StubCurrentUser(user.Id), h.Clock, new StubClientTimeZone(zone), h.QuotaGate, new PracticeRecorder(h.Db));

    /// <summary>A new singer's first drill on the path (no track).</summary>
    private static Drill FirstDrill(Guid userId)
        => PracticePath.Next(userId, null, PracticePath.Read(userId, [], _ => 0), 0).Drill;

    private static GetTodayDrillQueryHandler Today_(TestHarness h, User user)
        => new(h.Db, new StubCurrentUser(user.Id), h.Clock, new StubClientTimeZone());

    private static async Task<Application.Practice.Dtos.PracticeProgressDto> Progress(TestHarness h, User user)
        => (await new GetPracticeProgressQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, new StubClientTimeZone())
            .Handle(new GetPracticeProgressQuery(), default)).Value;

    private static User Seed(TestHarness h, int createdDaysAgo = 30, string email = "soprano@example.com")
    {
        var user = User.Create("Chorister", email, h.Hasher.Hash("password123"), Now.AddDays(-createdDaysAgo));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void GoPro(TestHarness h, User user)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_usd", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-3), Now.AddDays(27), "prov-sub-1", Now.AddDays(-3)));
        h.Db.SaveChanges();
    }

    /// <summary>Keeps each drill take the route sends on, and answers as if the drill were gone.</summary>
    private sealed class CommandSender : MediatR.ISender
    {
        public List<GradeDrillCommand> Sent { get; } = [];

        public Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add((GradeDrillCommand)(object)request);
            return Task.FromResult((TResponse)(object)Result.Failure<GradeResultDto>(Application.Common.Errors.PracticeErrors.DrillNotFound));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : MediatR.IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(MediatR.IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingApi(int score) : ITranscriptionApi
    {
        public GradeTargetDto? LastTarget { get; private set; }
        public double? LastMaxTakeSeconds { get; private set; }
        private int _calls;
        public int Calls { get => _calls; set => _calls = value; }
        public bool Refuse { get; init; }

        /// <summary>How long the worker takes to mark, so takes sent together overlap.</summary>
        public int DelayMs { get; init; }

        public async Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _calls);
            LastTarget = target;
            LastMaxTakeSeconds = maxTakeSeconds;
            if (DelayMs > 0)
                await Task.Delay(DelayMs, ct);
            if (Refuse)
                return Result.Failure<GradeResultDto>(Error.Validation("Api.Grade", "The take could not be read."));
            return Result.Success(new GradeResultDto(score, target.Notes.Count, 0, 0, 0, 3.0, 0.1, 0, "Good.",
                target.Notes.Select((n, i) => new GradeNoteDto(i, n.PitchMidi, n.PitchMidi, 3.0, "hit")).ToList()));
        }

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result.Success(1));
    }
}
