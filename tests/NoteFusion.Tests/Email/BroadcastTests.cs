using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Broadcasts;
using NoteFusion.Application.Inbox.Templates;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Outreach;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Email;

/// <summary>
/// "Send to everyone": who it is for (never someone who turned email off, a closed, suspended or unverified account, nor
/// the team unless ticked), Send's refusals and audit, and the worker: each person's own sending hours, the quota holding
/// optional mail, a second check at each person's turn, and Stop.
/// </summary>
public sealed class BroadcastTests
{
    /// <summary>Thu 26 Nov 2026 10:00 UTC: 11:00 in Lagos (inside its hours), 02:00 in Los Angeles (outside).</summary>
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);

    private const string Postal = "NoteFusion Ltd, 651 N Broad Street, Middletown, DE 19709, USA";

    private static BroadcastSettings Settings(string postal = Postal) => new() { PostalAddress = postal };

    private static User Account(TestHarness h, string email, bool verified = true, string? zone = null, DateTime? seen = null)
    {
        var user = User.Create("Ada Obi", email, "hash", Now.AddDays(-60));
        if (verified) h.MarkEmailVerified(user);
        if (seen is { } at) user.MarkSeen(at);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        if (zone is not null)
        {
            h.Db.Entry(user).Property(u => u.TimeZone).CurrentValue = zone;
            h.Db.SaveChanges();
        }
        return user;
    }

    private static User Admin(TestHarness h)
    {
        var admin = User.CreateAdmin("Francis Admin", "francis@notefusion.studio", "hash", Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        return admin;
    }

    private static Task<NoteFusion.Shared.Results.Result<BroadcastDto>> Send(
        TestHarness h, User admin, bool includeTeam = false, string? image = "1k-pop", BroadcastSettings? settings = null, string template = EmailTemplates.ThousandUsers)
    {
        var t = EmailTemplates.Find(template)!;
        return new CreateBroadcastCommandHandler(
                h.Db, new StubCurrentUser(admin.Id, UserRole.Admin, admin.Email), h.AuditAs(admin), h.Clock, settings ?? Settings(), EmailBudget.Unlimited)
            .Handle(new CreateBroadcastCommand(t.Key, image, t.Subject, t.Heading, t.Body, includeTeam), default);
    }

    private static Task<int> Run(TestHarness h, IEmailQuota? quota = null, int batch = 100)
        => new BroadcastService(h.Db, h.Clock, h.Email, new BroadcastSettings { PostalAddress = Postal, BatchSize = batch },
                new HmacEmailUnsubscribeTokens(h.Keys), quota: quota)
            .RunAsync(default);

    private static EmailBroadcastRecipient Row(TestHarness h, User user)
        => h.Db.EmailBroadcastRecipients.AsNoTracking().Single(r => r.UserId == user.Id);

    [Fact]
    public async Task The_audience_leaves_out_who_turned_email_off_closed_suspended_and_unverified_accounts_and_the_team()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var ada = Account(h, "ada@example.com");
        var off = Account(h, "off@example.com");
        var closed = Account(h, "closed@example.com");
        var suspended = Account(h, "suspended@example.com");
        Account(h, "unverified@example.com", verified: false);
        var team = Account(h, "team@notefusion.studio");
        team.SetInternal(true);
        closed.Close(Now.AddDays(-1));
        suspended.Suspend();
        h.Db.EmailOptOuts.Add(EmailOptOut.Create(off.Id, Now.AddDays(-2)));
        h.Db.SaveChanges();

        var everyone = await BroadcastAudience.ReadAsync(h.Db, includeTeam: false, default);
        Assert.Equal([ada.Id], everyone.UserIds);
        Assert.Equal((1, 2), (everyone.OptedOut, everyone.Team));

        var withTeam = await BroadcastAudience.ReadAsync(h.Db, includeTeam: true, default);
        Assert.Equal(new[] { ada.Id, admin.Id, team.Id }.OrderBy(i => i), withTeam.UserIds.OrderBy(i => i));
    }

    [Fact]
    public async Task Send_queues_one_copy_each_is_audited_and_is_refused_without_the_postal_address_or_twice()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        Account(h, "ada@example.com");
        Account(h, "bola@example.com");

        var noAddress = await Send(h, admin, settings: Settings(postal: ""));
        Assert.Equal("BROADCAST_POSTAL_ADDRESS_MISSING", noAddress.Error.Code);
        Assert.Equal("EMAIL_IMAGE_NOT_ALLOWED", (await Send(h, admin, image: "xmas-cap")).Error.Code);

        var sent = await Send(h, admin);
        Assert.True(sent.IsSuccess, sent.IsFailure ? sent.Error.Message : null);
        Assert.Equal((2, 2, 0), (sent.Value.Total, sent.Value.Queued, sent.Value.Sent));
        Assert.Equal(2, h.Db.EmailBroadcastRecipients.Count());
        var audit = h.Db.AdminAuditLogs.AsNoTracking().Single();
        Assert.Equal(AdminAuditAction.SendBroadcast, audit.Action);
        Assert.Contains("to everyone: 2 people", audit.Summary);

        Assert.Equal("BROADCAST_ALREADY_SENT", (await Send(h, admin)).Error.Code);
        Assert.True((await Send(h, admin, template: EmailTemplates.MerryChristmas, image: "xmas-cap")).IsSuccess);
    }

    [Fact]
    public async Task The_worker_sends_in_each_persons_hours_as_optional_mail_with_the_unsubscribe_and_checks_each_again()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var lagos = Account(h, "ada@example.com", seen: Now.AddHours(-1));
        var night = Account(h, "la@example.com", zone: "America/Los_Angeles");
        var changedMind = Account(h, "off@example.com");
        var closedSince = Account(h, "closed@example.com");
        Assert.True((await Send(h, admin)).IsSuccess);

        h.Db.EmailOptOuts.Add(EmailOptOut.Create(changedMind.Id, Now));
        h.Db.Users.Single(u => u.Id == closedSince.Id).Close(Now);
        h.Db.SaveChanges();

        Assert.Equal(1, await Run(h));

        var (to, email, kind) = Assert.Single(h.Email.Announcements);
        Assert.Equal("ada@example.com", to.Email);
        Assert.Equal(EmailKind.Announcement, kind);
        Assert.Equal("1k-pop", email.Image?.Key);
        Assert.Equal(Postal, email.PostalAddress);
        Assert.Equal(lagos.Id, new HmacEmailUnsubscribeTokens(h.Keys).Read(email.UnsubscribeUrl!.Split("token=")[1]));
        Assert.Equal(BroadcastRecipientStatus.Sent, Row(h, lagos).Status);
        Assert.Equal(BroadcastRecipientStatus.Queued, Row(h, night).Status); // 02:00 in Los Angeles: their morning comes
        Assert.Equal((BroadcastRecipientStatus.Skipped, BroadcastSkipReason.OptedOut), (Row(h, changedMind).Status, Row(h, changedMind).SkipReason));
        Assert.Equal(BroadcastSkipReason.NoLongerEligible, Row(h, closedSince).SkipReason);

        h.Clock.UtcNow = Now.AddHours(8); // 10:00 in Los Angeles
        Assert.Equal(1, await Run(h));
        Assert.Equal(BroadcastRecipientStatus.Sent, Row(h, night).Status);
    }

    [Fact]
    public async Task The_quota_holds_the_rest_for_a_later_run_and_Stop_skips_what_is_left()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var users = Enumerable.Range(1, 4).Select(i => Account(h, $"user{i}@example.com")).ToList();
        var sent = await Send(h, admin);

        var quota = new Quota(allow: 2);
        Assert.Equal(2, await Run(h, quota));
        Assert.Equal(2, h.Db.EmailBroadcastRecipients.Count(r => r.Status == BroadcastRecipientStatus.Queued));

        h.Email.AnnouncementError = EmailBudget.Held;
        Assert.Equal(0, await Run(h));
        Assert.Equal(2, h.Db.EmailBroadcastRecipients.Count(r => r.Status == BroadcastRecipientStatus.Queued)); // no try spent
        Assert.All(h.Db.EmailBroadcastRecipients.AsNoTracking().Where(r => r.Status == BroadcastRecipientStatus.Queued), r => Assert.Equal(0, r.Attempts));
        h.Email.AnnouncementError = null;

        var stopped = await new StopBroadcastCommandHandler(
                h.Db, new StubCurrentUser(admin.Id, UserRole.Admin, admin.Email), h.AuditAs(admin), h.Clock, Settings())
            .Handle(new StopBroadcastCommand(sent.Value.Id), default);
        Assert.Equal((0, 2, 2), (stopped.Value.Queued, stopped.Value.Skipped, stopped.Value.Sent));
        Assert.NotNull(stopped.Value.StoppedAtUtc);
        Assert.Equal(0, await Run(h));
        Assert.Contains(h.Db.AdminAuditLogs.AsNoTracking(), a => a.Action == AdminAuditAction.StopBroadcast);
    }

    [Fact]
    public void The_estimate_reads_the_quotas_room_for_optional_mail_a_day()
    {
        Assert.Null(BroadcastRules.PerDay([]));
        Assert.Equal(58, BroadcastRules.PerDay([new EmailWindowUsage("day", 10, 100, 60), new EmailWindowUsage("month", 10, 3000, 1800)]));
        Assert.Equal(60, BroadcastRules.PerDay([new EmailWindowUsage("day", 10, 100, 60)]));
    }

    private sealed class Quota(int allow) : IEmailQuota
    {
        private int _left = allow;

        public Task<bool> AllowsOptionalAsync(EmailKind kind, CancellationToken ct) => Task.FromResult(_left-- > 0);
        public Task RecordSentAsync(EmailKind kind, string? recipient = null, string? provider = null) => Task.CompletedTask;
        public Task<IReadOnlyList<EmailWindowUsage>> ReadUsageAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<EmailWindowUsage>>([]);
    }
}
