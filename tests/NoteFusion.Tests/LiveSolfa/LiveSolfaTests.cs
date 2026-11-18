using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.LiveSolfa;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.LiveSolfa;

/// <summary>
/// Live Tonic Solfa is Pro's, and metered: a session runs 3 minutes at most, a member 30 minutes a local day, counted on
/// the server's clock from each session's start to its latest beat; one session at a time; nothing for anyone else.
/// </summary>
public class LiveSolfaTests
{
    // 12:00 UTC is 13:00 in Lagos.
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_free_account_is_told_it_is_pros_and_cannot_start()
    {
        using var h = new TestHarness(Now);
        var free = Account(h);

        var status = (await Status(h, free.Id)).Value;
        Assert.False(status.Pro);
        Assert.Equal((180, 1800, 1800), (status.SessionSeconds, status.DailySeconds, status.SecondsLeftToday));

        var refused = await Start(h, free.Id);
        Assert.Equal(("LIVE_SOLFA_PRO_ONLY", ErrorType.Forbidden), (refused.Error.Code, refused.Error.Type));
        Assert.Empty(h.Db.LiveSolfaSessions);
    }

    [Fact]
    public async Task A_session_runs_three_minutes_on_the_servers_clock_then_stops()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h);

        var session = (await Start(h, member.Id)).Value;
        Assert.Equal((180, 1800, 15), (session.AllowedSeconds, session.SecondsLeftToday, session.BeatSeconds));

        h.Clock.UtcNow = Now.AddSeconds(15);
        var beat = (await Beat(h, member.Id, session.Id)).Value;
        Assert.Equal((true, 165, 1785, (string?)null), (beat.Go, beat.SecondsLeft, beat.SecondsLeftToday, beat.Stopped));

        // A beat long after (the client's clock or a lost minute) still counts no more than the session's three minutes.
        h.Clock.UtcNow = Now.AddMinutes(10);
        beat = (await Beat(h, member.Id, session.Id)).Value;
        Assert.Equal((false, 0, 1620, "session"), (beat.Go, beat.SecondsLeft, beat.SecondsLeftToday, beat.Stopped));

        // Ended: further beats change nothing.
        h.Clock.UtcNow = Now.AddMinutes(11);
        beat = (await Beat(h, member.Id, session.Id)).Value;
        Assert.Equal((false, "session", 1620), (beat.Go, beat.Stopped, beat.SecondsLeftToday));
    }

    [Fact]
    public async Task Stopping_counts_to_now_and_a_new_session_ends_the_old_one()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h);

        var first = (await Start(h, member.Id)).Value;
        h.Clock.UtcNow = Now.AddSeconds(30);
        Assert.True((await Beat(h, member.Id, first.Id)).Value.Go);

        // Another tab starts: the first is ended where its last beat left it, and its beats are told so.
        h.Clock.UtcNow = Now.AddSeconds(50);
        var second = (await Start(h, member.Id)).Value;
        Assert.Equal(1770, second.SecondsLeftToday);
        var old = (await Beat(h, member.Id, first.Id)).Value;
        Assert.Equal((false, "ended"), (old.Go, old.Stopped));

        h.Clock.UtcNow = Now.AddSeconds(70);
        var ended = (await End(h, member.Id, second.Id)).Value;
        Assert.Equal((false, "ended", 1750), (ended.Go, ended.Stopped, ended.SecondsLeftToday));
        Assert.Equal(1750, (await Status(h, member.Id)).Value.SecondsLeftToday);
        Assert.All(h.Db.LiveSolfaSessions.AsNoTracking(), s => Assert.NotNull(s.EndedAtUtc));
    }

    [Fact]
    public async Task Thirty_minutes_a_day_then_none_until_the_members_midnight()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h);

        // Nine full sessions and one of 100 s: 1720 s used, 80 left.
        for (var i = 0; i < 10; i++)
        {
            var at = Now.AddMinutes(i * 5);
            h.Clock.UtcNow = at;
            var s = (await Start(h, member.Id)).Value;
            h.Clock.UtcNow = at.AddSeconds(i < 9 ? 180 : 100);
            await End(h, member.Id, s.Id);
        }
        h.Clock.UtcNow = Now.AddHours(1);
        Assert.Equal(80, (await Status(h, member.Id)).Value.SecondsLeftToday);

        // The last session is given what is left, and stops as the day's.
        var last = (await Start(h, member.Id)).Value;
        Assert.Equal(80, last.AllowedSeconds);
        h.Clock.UtcNow = Now.AddHours(1).AddSeconds(90);
        var beat = (await Beat(h, member.Id, last.Id)).Value;
        Assert.Equal((false, "day", 0), (beat.Go, beat.Stopped, beat.SecondsLeftToday));

        var refused = await Start(h, member.Id);
        Assert.Equal("LIVE_SOLFA_DAY_USED", refused.Error.Code);
        // Midnight in Lagos is 23:00 UTC; the status says so, and the day's minutes are back after it.
        Assert.Equal(new DateTime(2026, 11, 20, 23, 0, 0, DateTimeKind.Utc), (await Status(h, member.Id)).Value.ResetsAtUtc);
        h.Clock.UtcNow = new DateTime(2026, 11, 20, 23, 0, 1, DateTimeKind.Utc);
        Assert.Equal(180, (await Start(h, member.Id)).Value.AllowedSeconds);
    }

    [Fact]
    public async Task A_session_ends_when_pro_does_and_nobody_else_can_beat_it()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, endsAt: Now.AddSeconds(20));
        var stranger = Member(h);

        var session = (await Start(h, member.Id)).Value;
        Assert.Equal("LIVE_SOLFA_NOT_FOUND", (await Beat(h, stranger.Id, session.Id)).Error.Code);

        h.Clock.UtcNow = Now.AddSeconds(30);
        var beat = (await Beat(h, member.Id, session.Id)).Value;
        Assert.Equal((false, "pro"), (beat.Go, beat.Stopped));
    }

    // ---------------------------------------------------------------- helpers

    private static Task<Result<LiveSolfaDto>> Status(TestHarness h, Guid user)
        => new GetLiveSolfaQueryHandler(h.Db, new StubCurrentUser(user), h.Clock, new StubClientTimeZone()).Handle(new GetLiveSolfaQuery(), default);

    private static Task<Result<LiveSolfaSessionDto>> Start(TestHarness h, Guid user)
        => new StartLiveSolfaCommandHandler(h.Db, new StubCurrentUser(user), h.Clock, new StubClientTimeZone()).Handle(new StartLiveSolfaCommand(), default);

    private static Task<Result<LiveSolfaBeatDto>> Beat(TestHarness h, Guid user, Guid session)
        => new BeatLiveSolfaCommandHandler(h.Db, new StubCurrentUser(user), h.Clock).Handle(new BeatLiveSolfaCommand(session), default);

    private static Task<Result<LiveSolfaBeatDto>> End(TestHarness h, Guid user, Guid session)
        => new BeatLiveSolfaCommandHandler(h.Db, new StubCurrentUser(user), h.Clock).Handle(new BeatLiveSolfaCommand(session, End: true), default);

    private static async Task SeedPlans(TestHarness h)
    {
        var services = new ServiceCollection();
        services.AddSingleton(h.Db);
        services.AddSingleton<IDateTimeProvider>(h.Clock);
        await new BillingSeeder(services.BuildServiceProvider(), NullLogger<BillingSeeder>.Instance).StartAsync(default);
    }

    private static User Account(TestHarness h)
    {
        var user = User.Create("Ada Singer", $"{Guid.NewGuid():N}@example.com", "hash", Now.AddDays(-60));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static User Member(TestHarness h, DateTime? endsAt = null)
    {
        var user = Account(h);
        var monthly = h.Db.Plans.Single(p => p.Code == "pro_monthly_ngn");
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, monthly.Id, PaymentProvider.Paystack, Now.AddDays(-10), endsAt ?? Now.AddDays(20), null, Now.AddDays(-10)));
        h.Db.SaveChanges();
        return user;
    }
}
