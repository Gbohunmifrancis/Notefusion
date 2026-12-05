using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ChoirLeads;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's Choir leads page: the startup seed (every embedded lead once, a re-run adds nothing and never touches
/// an admin's status or notes), the list's filters and counts, and the update (status, notes, Contacted's stamp, the
/// audit trail).
/// </summary>
public sealed class ChoirLeadTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);

    private static User Admin(TestHarness h)
    {
        var admin = User.CreateAdmin("Francis Admin", "francis@notefusion.studio", "hash", Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        return admin;
    }

    private static UpdateChoirLeadCommandHandler Updater(TestHarness h, User admin)
        => new(h.Db, h.AuditAs(admin), h.Clock);

    [Fact]
    public void The_embedded_list_reads_with_unique_websites_and_inboxes()
    {
        var leads = ChoirLeadSeed.Leads;
        Assert.Equal(366, leads.Count);
        Assert.Equal(leads.Count, leads.Select(l => l.Website).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var emails = leads.Where(l => l.Email is not null).Select(l => l.Email!.ToLowerInvariant()).ToList();
        Assert.Equal(129, emails.Count);
        Assert.Equal(emails.Count, emails.Distinct().Count());
    }

    [Fact]
    public async Task The_seed_adds_every_lead_once_and_a_rerun_keeps_an_admins_status_and_notes()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        Assert.Equal(366, await ChoirLeadSeed.RunAsync(h.Db, Now));
        Assert.Equal(366, h.Db.ChoirLeads.Count());
        Assert.Equal(129, h.Db.ChoirLeads.Count(l => l.Email != null));
        Assert.All(h.Db.ChoirLeads.AsNoTracking(), l => Assert.Equal(ChoirLeadStatus.New, l.Status));

        var lead = h.Db.ChoirLeads.AsNoTracking().OrderBy(l => l.Website).First();
        var changed = await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id, ChoirLeadStatus.Replied, "Spoke to the director."), default);
        Assert.True(changed.IsSuccess);

        h.Db.ChangeTracker.Clear();
        h.Clock.UtcNow = Now.AddDays(1);
        Assert.Equal(0, await ChoirLeadSeed.RunAsync(h.Db, h.Clock.UtcNow));
        Assert.Equal(366, h.Db.ChoirLeads.Count());

        var kept = h.Db.ChoirLeads.AsNoTracking().Single(l => l.Id == lead.Id);
        Assert.Equal(ChoirLeadStatus.Replied, kept.Status);
        Assert.Equal("Spoke to the director.", kept.Notes);
    }

    [Fact]
    public async Task The_seed_adds_only_new_websites_and_never_takes_an_inbox_another_lead_holds()
    {
        using var h = new TestHarness(Now);
        SeedLead Lead(string name, string website, string? email) => new(
            name, "church", "Lagos", "Nigeria", "Africa", "High", "hymns", "yes", "", website, "", "Reads solfa.", email,
            email is null ? null : website, "en");

        Assert.Equal(1, await ChoirLeadSeed.RunAsync(h.Db, [Lead("First", "https://a.example", "Choir@A.example")], Now));
        var added = await ChoirLeadSeed.RunAsync(h.Db,
            [Lead("First again", "https://a.example", null), Lead("Second", "https://b.example", "choir@a.example")], Now);

        Assert.Equal(1, added);
        var rows = h.Db.ChoirLeads.AsNoTracking().OrderBy(l => l.Website).ToList();
        Assert.Equal(["First", "Second"], rows.Select(r => r.Name));
        Assert.Equal("choir@a.example", rows[0].Email);
        Assert.Null(rows[1].Email);
        Assert.Null(rows[0].Size); // blank in the file is none
    }

    [Fact]
    public async Task Marking_contacted_stamps_when_and_every_change_is_audited()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        await ChoirLeadSeed.RunAsync(h.Db, Now);
        var lead = h.Db.ChoirLeads.AsNoTracking().First(l => l.Email != null);

        h.Clock.UtcNow = Now.AddHours(2);
        var contacted = await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id, ChoirLeadStatus.Contacted), default);
        Assert.True(contacted.IsSuccess);
        Assert.Equal(ChoirLeadStatus.Contacted, contacted.Value.Status);
        Assert.Equal(Now.AddHours(2), contacted.Value.LastContactedAtUtc);
        Assert.Null(contacted.Value.Notes);

        h.Clock.UtcNow = Now.AddHours(3);
        var noted = await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id, Notes: "  Asked for a demo.  "), default);
        Assert.Equal("Asked for a demo.", noted.Value.Notes);
        Assert.Equal(ChoirLeadStatus.Contacted, noted.Value.Status);
        Assert.Equal(Now.AddHours(2), noted.Value.LastContactedAtUtc);

        h.Clock.UtcNow = Now.AddHours(4);
        var interested = await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id, ChoirLeadStatus.Interested, ""), default);
        Assert.Equal(ChoirLeadStatus.Interested, interested.Value.Status);
        Assert.Null(interested.Value.Notes);
        Assert.Equal(Now.AddHours(2), interested.Value.LastContactedAtUtc);

        // The same again changes nothing and writes nothing.
        await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id, ChoirLeadStatus.Interested), default);

        var trail = h.Db.AdminAuditLogs.AsNoTracking().OrderBy(a => a.OccurredAtUtc).ToList();
        Assert.Equal(3, trail.Count);
        Assert.All(trail, a => Assert.Equal(AdminAuditAction.UpdateChoirLead, a.Action));
        Assert.Contains("New → Contacted", trail[0].Summary);
        Assert.Contains("notes changed", trail[1].Summary);
        Assert.Contains("notes cleared", trail[2].Summary);
    }

    [Fact]
    public async Task An_update_is_refused_for_a_missing_lead_long_notes_or_nothing_to_change()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        await ChoirLeadSeed.RunAsync(h.Db, Now);
        var lead = h.Db.ChoirLeads.AsNoTracking().First();

        Assert.Equal("CHOIR_LEAD_NOT_FOUND",
            (await Updater(h, admin).Handle(new UpdateChoirLeadCommand(Guid.NewGuid(), ChoirLeadStatus.Replied), default)).Error.Code);
        Assert.Equal("CHOIR_LEAD_NOTES_TOO_LONG",
            (await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id, Notes: new string('a', 2001)), default)).Error.Code);
        Assert.Equal("CHOIR_LEAD_NOTHING_TO_CHANGE",
            (await Updater(h, admin).Handle(new UpdateChoirLeadCommand(lead.Id), default)).Error.Code);
        Assert.Empty(h.Db.AdminAuditLogs);
    }

    [Fact]
    public async Task The_list_filters_and_counts_the_whole_list_by_status_and_region()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        await ChoirLeadSeed.RunAsync(h.Db, Now);
        var nigerian = h.Db.ChoirLeads.AsNoTracking().First(l => l.Country == "Nigeria");
        await Updater(h, admin).Handle(new UpdateChoirLeadCommand(nigerian.Id, ChoirLeadStatus.Contacted), default);

        var handler = new GetChoirLeadsQueryHandler(h.Db);
        var all = (await handler.Handle(new GetChoirLeadsQuery(), default)).Value;
        Assert.Equal((366, 366, 129), (all.Total, all.Matching, all.WithEmail));
        Assert.Equal(1, all.ByStatus.Single(s => s.Status == ChoirLeadStatus.Contacted).Count);
        Assert.Equal(366, all.ByRegion.Sum(r => r.Count));
        Assert.Equal("High", all.Leads[0].Priority);

        var contacted = (await handler.Handle(new GetChoirLeadsQuery(Status: ChoirLeadStatus.Contacted), default)).Value;
        Assert.Equal([nigerian.Id], contacted.Leads.Select(l => l.Id));
        Assert.Equal(366, contacted.Total);

        var withEmail = (await handler.Handle(new GetChoirLeadsQuery(Region: "africa", HasEmail: true), default)).Value;
        Assert.All(withEmail.Leads, l => Assert.True(l.Region == "Africa" && l.Email is not null));

        var search = (await handler.Handle(new GetChoirLeadsQuery(Q: "nigeria"), default)).Value;
        Assert.NotEmpty(search.Leads);
        Assert.All(search.Leads, l => Assert.True(
            l.Country.Contains("Nigeria") || l.Name.Contains("Nigeria", StringComparison.OrdinalIgnoreCase)
            || (l.City ?? "").Contains("Nigeria", StringComparison.OrdinalIgnoreCase)));
    }
}
