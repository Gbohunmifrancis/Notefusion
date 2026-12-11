using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Admin.Status;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Email;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's Status page and its alerts: two bad looks in a row open an incident and email every admin at the
/// highest priority, once; two good looks end it and say so; a look that could not be made moves nothing; and a dead
/// database neither takes the run down nor sends anything it cannot claim.
/// </summary>
public class ServiceStatusTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

    // ------------------------------------------------------------------- rules

    [Fact]
    public void Two_bad_looks_open_an_incident_and_one_does_not()
    {
        var one = ServiceStatusRules.Next(new(0, 0), ServiceState.Down);
        Assert.False(ServiceStatusRules.Opens(one, open: false));
        var two = ServiceStatusRules.Next(one, ServiceState.Degraded);
        Assert.True(ServiceStatusRules.Opens(two, open: false));
        Assert.False(ServiceStatusRules.Opens(two, open: true));
    }

    [Fact]
    public void A_look_that_could_not_be_made_moves_nothing_and_off_counts_as_fine()
    {
        var bad = new ServiceStatusRules.Streak(1, 0);
        Assert.Equal(bad, ServiceStatusRules.Next(bad, ServiceState.Unknown));
        Assert.Equal(new ServiceStatusRules.Streak(0, 1), ServiceStatusRules.Next(bad, ServiceState.Off));
    }

    [Fact]
    public void Two_good_looks_end_an_open_incident()
    {
        var once = ServiceStatusRules.Next(new(3, 0), ServiceState.Healthy);
        Assert.False(ServiceStatusRules.Closes(once, open: true));
        Assert.True(ServiceStatusRules.Closes(ServiceStatusRules.Next(once, ServiceState.Healthy), open: true));
    }

    [Theory]
    [InlineData(200, 300, ServiceState.Healthy)]
    [InlineData(301, 300, ServiceState.Healthy)]
    [InlineData(404, 300, ServiceState.Degraded)]
    [InlineData(502, 300, ServiceState.Down)]
    [InlineData(200, 9000, ServiceState.Degraded)]
    public void A_site_is_judged_by_its_answer_and_its_time(int code, int ms, string expected)
        => Assert.Equal(expected, ServiceStatusRules.Site(new SiteProbe(code, ms, null)).Status);

    [Fact]
    public void A_site_that_never_answers_is_down_and_a_keyed_endpoint_only_has_to_answer()
    {
        Assert.Equal(ServiceState.Down, ServiceStatusRules.Site(new SiteProbe(null, 15000, "timed out")).Status);
        Assert.Equal(ServiceState.Healthy, ServiceStatusRules.Reachable(new SiteProbe(404, 200, null)).Status);
        Assert.Equal(ServiceState.Down, ServiceStatusRules.Reachable(new SiteProbe(503, 200, null)).Status);
    }

    [Fact]
    public void An_outside_service_is_down_while_its_breaker_is_open_and_unhealthy_when_it_keeps_tripping()
    {
        Assert.Equal(ServiceState.Down, ServiceStatusRules.Breaker(open: true, trips: 1).Status);
        Assert.Equal(ServiceState.Degraded, ServiceStatusRules.Breaker(open: false, trips: 3).Status);
        Assert.Equal(ServiceState.Healthy, ServiceStatusRules.Breaker(open: false, trips: 2).Status);
    }

    [Fact]
    public void Uptime_counts_only_the_time_down_within_the_week()
    {
        var week = TimeSpan.FromDays(7);
        var incidents = new (DateTime, DateTime?, string)[]
        {
            (Now.AddDays(-8), Now.AddDays(-7).AddHours(7), ServiceState.Down), // 7 h inside the week
            (Now.AddDays(-1), Now.AddDays(-1).AddHours(5), ServiceState.Degraded), // unhealthy is not down
            (Now.AddHours(-2), null, ServiceState.Down), // still down
        };
        Assert.Equal(1 - 9.0 / (7 * 24), ServiceStatusRules.Uptime(incidents, Now, week), 6);
    }

    // -------------------------------------------------------------------- words

    [Fact]
    public void The_alert_says_what_is_down_first_and_never_uses_a_dash_as_punctuation()
    {
        var news = new[]
        {
            new StatusNews(StatusNews.Recovered, "Website", ServiceState.Down, "", Now.AddMinutes(-14), Now),
            new StatusNews(StatusNews.Opened, "Transcription worker", ServiceState.Down, "Not answering.", Now.AddMinutes(-2), null),
        };
        var subject = ServiceStatusCopy.Subject(news);
        Assert.Equal("[NoteFusion] 🔴 DOWN: Transcription worker and 1 more", subject);
        Assert.Equal("✅ Recovered: Website (down 14 min)", ServiceStatusCopy.Headline(news[0]));

        var body = ServiceStatusCopy.BodyHtml(news, Now);
        foreach (var text in new[] { subject, body, ServiceStatusCopy.Heading(news) })
        {
            Assert.DoesNotContain(" - ", text);
            Assert.DoesNotContain("—", text);
            Assert.DoesNotContain("–", text);
        }
    }

    [Fact]
    public void The_highest_priority_is_marked_only_with_x_headers_which_cloudflare_accepts()
        => Assert.All(EmailSender.HighestPriority.Keys, k => Assert.StartsWith("X-", k));

    [Fact]
    public void Status_mail_is_essential_with_a_daily_ceiling_of_its_own()
    {
        Assert.False(EmailBudget.IsOptional(EmailKind.AdminStatus));
        Assert.Equal(EmailBudget.AdminStatusPerDay, EmailBudget.DailyCeiling(EmailKind.AdminStatus));
    }

    // ------------------------------------------------------------------- runs

    [Fact]
    public async Task A_site_down_two_looks_running_emails_every_admin_once_and_its_return_once()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h, "ops@example.com");
        var sites = new StubSites { ["https://notefusion.studio/"] = new SiteProbe(503, 120, null) };
        var memory = new ServiceStatusMemory();

        await Run(h, sites, memory);
        Assert.Empty(h.Email.CustomEmails);
        Assert.Empty(h.Db.ServiceIncidents);

        h.Clock.UtcNow = Now.AddMinutes(1);
        await Run(h, sites, memory);
        var down = Assert.Single(h.Email.CustomEmails);
        Assert.Equal(admin.Email, down.To.Email);
        Assert.Equal("[NoteFusion] 🔴 DOWN: Website (notefusion.studio)", down.Subject);
        var incident = Assert.Single(h.Db.ServiceIncidents.AsNoTracking());
        Assert.True(incident.IsOpen);
        Assert.Equal(Now, incident.StartedAtUtc);

        h.Clock.UtcNow = Now.AddMinutes(2);
        await Run(h, sites, memory);
        Assert.Single(h.Email.CustomEmails);

        sites["https://notefusion.studio/"] = new SiteProbe(200, 120, null);
        h.Clock.UtcNow = Now.AddMinutes(3);
        await Run(h, sites, memory);
        h.Clock.UtcNow = Now.AddMinutes(4);
        await Run(h, sites, memory);

        Assert.Equal(2, h.Email.CustomEmails.Count);
        Assert.StartsWith("[NoteFusion] ✅ Recovered: Website", h.Email.CustomEmails[1].Subject);
        Assert.False(h.Db.ServiceIncidents.AsNoTracking().Single().IsOpen);
    }

    [Fact]
    public async Task A_service_still_down_is_said_again_after_the_reminder_time_and_not_before()
    {
        using var h = new TestHarness(Now);
        Admin(h, "ops@example.com");
        var sites = new StubSites { ["https://admin.notefusion.studio/"] = new SiteProbe(null, 15000, "timed out") };
        var memory = new ServiceStatusMemory();

        for (var minute = 0; minute <= 60; minute++)
        {
            h.Clock.UtcNow = Now.AddMinutes(minute);
            await Run(h, sites, memory);
        }
        Assert.Single(h.Email.CustomEmails);

        h.Clock.UtcNow = Now.AddHours(6).AddMinutes(2);
        await Run(h, sites, memory);
        Assert.Equal(2, h.Email.CustomEmails.Count);
        Assert.StartsWith("[NoteFusion] 🔴 Still down: Admin console", h.Email.CustomEmails[1].Subject);
    }

    [Fact]
    public async Task A_dead_database_is_shown_but_nothing_is_sent_that_could_not_be_claimed()
    {
        using var h = new TestHarness(Now);
        Admin(h, "ops@example.com");
        var memory = new ServiceStatusMemory();
        var database = new SystemHealthTests.StubDatabaseHealth { Result = new DatabaseHealth(null, 0, "connection refused") };

        await Run(h, new StubSites(), memory, database);
        h.Clock.UtcNow = Now.AddMinutes(1);
        var run = await Run(h, new StubSites(), memory, database);

        Assert.Contains(memory.Checks, c => c.Key == "database" && c.Status == ServiceState.Down);
        Assert.Contains(memory.Checks, c => c.Key == "backups" && c.Status == ServiceState.Unknown);
        Assert.True(run.Bad >= 1);
    }

    [Fact]
    public async Task The_page_lists_every_group_and_the_incidents_of_the_week()
    {
        using var h = new TestHarness(Now);
        Admin(h, "ops@example.com");
        var sites = new StubSites { ["https://notefusion.studio/app"] = new SiteProbe(500, 100, null) };
        var memory = new ServiceStatusMemory();
        await Run(h, sites, memory);
        h.Clock.UtcNow = Now.AddMinutes(1);
        await Run(h, sites, memory);

        var page = await new GetServiceStatusQueryHandler(h.Db, Runner(h, sites, memory), memory, new ServiceStatusSettings(), h.Clock)
            .Handle(new GetServiceStatusQuery(), CancellationToken.None);

        Assert.True(page.IsSuccess);
        Assert.Equal(ServiceState.Down, page.Value.Status);
        Assert.Equal(ServiceGroups.Order, page.Value.Groups.Select(g => g.Name));
        var app = page.Value.Groups.SelectMany(g => g.Services).Single(s => s.Key == "web-app");
        Assert.Equal(Now, app.BadSinceUtc);
        Assert.Single(page.Value.Incidents);
        Assert.Equal(1, page.Value.AdminsAlerted);
    }

    // ------------------------------------------------------------------ helpers

    private static User Admin(TestHarness h, string email)
    {
        var user = User.Create("Ops Admin", email, h.Hasher.Hash("pw"), Now.AddDays(-30));
        user.PromoteToAdmin();
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static Task<ServiceStatusRun> Run(TestHarness h, StubSites sites, ServiceStatusMemory memory, IDatabaseHealth? database = null)
        => Runner(h, sites, memory, database).RunAsync(CancellationToken.None);

    private static ServiceStatusRunner Runner(TestHarness h, StubSites sites, ServiceStatusMemory memory, IDatabaseHealth? database = null)
    {
        var settings = new ServiceStatusSettings();
        var checks = new ServiceChecks(h.Db, database ?? new SystemHealthTests.StubDatabaseHealth(),
            new SystemHealthTests.StubTranscriptionApi(), sites, ProviderHealth.AlwaysAvailable, settings, new EmailQuotaSettings());
        return new ServiceStatusRunner(h.Db, checks, memory, settings, h.Email, h.WebPush, h.Push, h.Clock,
            NullLogger<ServiceStatusRunner>.Instance);
    }

    /// <summary>Every address answers 200 quickly unless a test says otherwise.</summary>
    private sealed class StubSites : Dictionary<string, SiteProbe>, ISiteProbe
    {
        public Task<SiteProbe> ProbeAsync(string url, CancellationToken ct)
            => Task.FromResult(TryGetValue(url, out var probe) ? probe : new SiteProbe(200, 80, null));
    }
}
