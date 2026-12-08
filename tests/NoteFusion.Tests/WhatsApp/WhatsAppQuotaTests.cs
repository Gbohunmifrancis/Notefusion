using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Api.Common;
using NoteFusion.Application.Common;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.WhatsApp;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// WhatsApp is no way round a plan's allowance (<see cref="WhatsAppLimits"/>): a number counts as one device whatever
/// account it is linked to, one transcription runs per number at a time, unlinked numbers share a day's budget of
/// previews, an account has at most two numbers and a number moves between accounts once in 30 days, and the part
/// tracks and chat replies of an account's numbers are counted together. Each refusal is a line in the chat, nothing
/// is charged, and the console counts it.
/// </summary>
public class WhatsAppQuotaTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;
    private const string OtherBsuid = "US.20000000000000000002";
    private const string ThirdBsuid = "US.30000000000000000003";

    // ---------------------------------------------------------------- the number is the device

    [Fact]
    public async Task Moving_a_number_to_a_fresh_account_brings_back_no_trial()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var contact = w.Contact(linkedTo: ada.Id);
        await w.IngestAsync(Payloads.Voice("wamid.A1"));
        await w.ProcessAsync();
        var first = await w.H.Db.TranscriptionJobs.SingleAsync();
        Assert.True(first.IsTrial);
        (await Row(w, "wamid.A1")).MarkReplied(Now); // its sheet went back; the job itself still holds the trial
        contact.Unlink();
        var bayo = w.Account("bayo@example.com");
        contact.Link(bayo.Id, Now);
        await w.H.Db.SaveChangesAsync();

        await w.IngestAsync(Payloads.Voice("wamid.A2"));
        await w.ProcessAsync();

        var second = await w.H.Db.TranscriptionJobs.SingleAsync(j => j.UserId == bayo.Id);
        Assert.False(second.IsTrial); // the week's free one: the trial was the number's
        Assert.Equal(RequestDeviceFingerprint.Hash("whatsapp:" + WhatsAppWorld.Bsuid), second.DeviceFingerprint);
        Assert.Equal(FreeTier.UploadSeconds, w.Worker.Submits[^1].Options.MaxSeconds);
    }

    [Fact]
    public async Task A_number_that_worked_for_an_account_gets_no_preview_once_unlinked()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var contact = w.Contact(linkedTo: ada.Id);
        await w.IngestAsync(Payloads.Voice("wamid.B1"));
        await w.ProcessAsync();
        (await Row(w, "wamid.B1")).MarkReplied(Now);
        contact.Unlink();
        await w.H.Db.SaveChangesAsync();

        await w.IngestAsync(Payloads.Voice("wamid.B2"));
        await w.ProcessAsync();

        Assert.Equal("PREVIEW_LIMIT_REACHED", (await Row(w, "wamid.B2")).Error);
        Assert.Single(w.Worker.Submits);
        Assert.Empty(await w.H.Db.PreviewJobs.ToListAsync());
    }

    // ---------------------------------------------------------------- pay per song

    [Fact]
    public async Task Unlinked_WhatsApp_number_is_asked_to_link_and_nothing_is_submitted()
    {
        using var w = new WhatsAppWorld { Pricing = new PricingSettings { PayPerSong = true } };
        w.Contact();

        await w.IngestAsync(Payloads.Voice("wamid.U1"));
        await w.IngestAsync(Payloads.Text("wamid.U2", "https://youtu.be/dQw4w9WgXcQ"));
        await w.ProcessAsync();

        // No preview: a take is shown only to an account, so the way on is to link one.
        Assert.Empty(w.Worker.Submits);
        Assert.Empty(await w.H.Db.PreviewJobs.ToListAsync());
        Assert.Empty(w.Client.Downloads);
        foreach (var wamid in new[] { "wamid.U1", "wamid.U2" })
            Assert.Equal(ProcessWhatsAppInboxCommandHandler.NeedsAccountCode, (await Row(w, wamid)).Error);
        Assert.Equal(2, w.Client.Texts.Count(t => t.Body.StartsWith(WhatsAppReplies.TakesNeedAccount, StringComparison.Ordinal)));
        Assert.All(w.Client.Texts.Where(t => t.Body.StartsWith(WhatsAppReplies.TakesNeedAccount, StringComparison.Ordinal)),
            t => Assert.Contains("?wa=", t.Body));
    }

    [Fact]
    public async Task Linked_number_follows_the_accounts_rules()
    {
        using var w = new WhatsAppWorld { Pricing = new PricingSettings { PayPerSong = true } };
        var ada = w.Account();
        w.Contact(linkedTo: ada.Id);

        await w.IngestAsync(Payloads.Voice("wamid.L1"));
        await w.ProcessAsync();

        // The account's take: the month's free part, read whole up to Pro's fifteen minutes.
        var job = await w.H.Db.TranscriptionJobs.SingleAsync();
        Assert.Equal(ada.Id, job.UserId);
        Assert.Equal(SongAccess.FreePart, job.Access);
        Assert.Equal(PayPerSong.FreeSeconds, w.Worker.Submits[^1].Options.FreePartSeconds);
        Assert.Equal(SongCredits.ProMaxSeconds, w.Worker.Submits[^1].Options.MaxSeconds);
        Assert.Empty(await w.H.Db.PreviewJobs.ToListAsync());
    }

    // ---------------------------------------------------------------- one at a time

    [Fact]
    public async Task A_second_voice_note_while_the_first_is_written_out_waits_its_turn()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        w.Contact(linkedTo: ada.Id);
        await w.IngestAsync(Payloads.Voice("wamid.C1"));
        await w.IngestAsync(Payloads.Voice("wamid.C2"));

        await w.ProcessAsync();

        Assert.Single(w.Worker.Submits);
        Assert.Single(await w.H.Db.TranscriptionJobs.ToListAsync());
        var held = await Row(w, "wamid.C2");
        Assert.Equal((WhatsAppMessageStatus.Failed, WhatsAppLimits.StillWritingCode), (held.Status, held.Error));
        Assert.Equal(WhatsAppReplies.StillWriting, w.Client.Texts[^1].Body);
        Assert.Empty(w.Client.Templates);

        // Once it is back, the next goes.
        (await Row(w, "wamid.C1")).MarkReplied(Now);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Voice("wamid.C3"));
        await w.ProcessAsync();
        Assert.Equal(2, w.Worker.Submits.Count);
        Assert.Equal(WhatsAppMessageStatus.Waiting, (await Row(w, "wamid.C3")).Status);
    }

    [Fact]
    public async Task A_song_link_while_a_voice_note_is_written_out_waits_too()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        w.Contact(linkedTo: ada.Id);
        await w.IngestAsync(Payloads.Voice("wamid.L1"));
        await w.IngestAsync(Payloads.Text("wamid.L2", "https://youtu.be/dQw4w9WgXcQ"));

        await w.ProcessAsync();

        Assert.Single(w.Worker.Submits);
        Assert.Equal(WhatsAppLimits.StillWritingCode, (await Row(w, "wamid.L2")).Error);
    }

    [Fact]
    public async Task A_job_given_up_hours_ago_holds_nothing()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var contact = w.Contact(linkedTo: ada.Id);
        var old = WhatsAppMessage.Inbound(contact.Id, "wamid.old", "audio", null, "m", "audio/ogg", null, true,
            Now - FollowWhatsAppJobsCommandHandler.GiveUpAfter - TimeSpan.FromMinutes(1));
        old.WaitFor("job-old", false, old.CreatedAtUtc);
        w.H.Db.WhatsAppMessages.Add(old);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Voice("wamid.D1"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppMessageStatus.Waiting, (await Row(w, "wamid.D1")).Status);
    }

    // ---------------------------------------------------------------- unlinked numbers' previews

    [Fact]
    public async Task Past_the_days_whatsapp_previews_an_unlinked_number_is_asked_to_link()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Settings(previewsPerDay: 2);
        var other = w.Contact(bsuid: OtherBsuid, phone: "15550002222");
        var third = w.Contact(bsuid: ThirdBsuid, phone: "15550003333");
        Preview(w, other, "job-p1", Now.AddHours(-3), settled: true);
        Preview(w, third, "job-p2", Now.AddHours(-2), settled: true);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Voice("wamid.P1"));

        await w.ProcessAsync();

        var row = await Row(w, "wamid.P1");
        Assert.Equal((WhatsAppMessageStatus.Failed, WhatsAppLimits.PreviewsBusyCode), (row.Status, row.Error));
        Assert.Empty(w.Worker.Submits);
        Assert.Empty(w.Client.Downloads);
        var text = w.Client.Texts[^1].Body;
        Assert.StartsWith(WhatsAppReplies.PreviewsBusy, text);
        Assert.Contains("https://notefusion.studio/app?wa=", text);
        Assert.Empty(await w.H.Db.PreviewJobs.ToListAsync());

        // A day later the budget has come back.
        w.H.Clock.UtcNow = Now.AddHours(22);
        await w.IngestAsync(Payloads.Voice("wamid.P2"));
        // The contact's window runs from its latest message, which the payload stamps at Now: still open.
        await w.ProcessAsync();
        Assert.Equal(WhatsAppMessageStatus.Waiting, (await Row(w, "wamid.P2")).Status);
    }

    [Fact]
    public async Task Whatsapp_previews_never_fill_the_websites_places()
    {
        using var w = new WhatsAppWorld();
        for (var i = 0; i < WhatsAppLimits.PreviewsInFlight; i++)
            Preview(w, w.Contact(bsuid: $"US.4000000000000000000{i}", phone: $"1555000400{i}"), $"job-f{i}", Now.AddMinutes(-5), settled: false);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.F1", "https://youtu.be/dQw4w9WgXcQ"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppLimits.PreviewsBusyCode, (await Row(w, "wamid.F1")).Error);
        Assert.Empty(w.Worker.Submits);
    }

    [Fact]
    public async Task No_previews_at_all_when_the_budget_is_nought_but_a_linked_number_is_not_held()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Settings(previewsPerDay: 0);
        await w.IngestAsync(Payloads.Voice("wamid.Z1"));
        await w.ProcessAsync();
        Assert.Equal(WhatsAppLimits.PreviewsBusyCode, (await Row(w, "wamid.Z1")).Error);

        var contact = await w.H.Db.WhatsAppContacts.SingleAsync();
        contact.Link(w.Account().Id, Now);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Voice("wamid.Z2"));
        await w.ProcessAsync();
        Assert.Equal(WhatsAppMessageStatus.Waiting, (await Row(w, "wamid.Z2")).Status);
    }

    // ---------------------------------------------------------------- linking

    [Fact]
    public async Task Set_to_two_numbers_an_account_links_two_and_a_third_is_refused_until_it_makes_room()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Settings(maxNumbers: 2); // the old rule, kept for a setting above one
        var ada = w.Account();
        w.Contact(linkedTo: ada.Id, bsuid: OtherBsuid, phone: "15550002222");
        w.Contact(linkedTo: ada.Id, bsuid: ThirdBsuid, phone: "15550003333");
        var third = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(third, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();

        var refused = await Link(w, ada.Id, token);

        Assert.Equal("WHATSAPP_LINK_TOO_MANY", refused.Error.Code);
        Assert.Contains("2 WhatsApp numbers", refused.Error.Message);
        Assert.Null(third.UserId);
        Assert.Equal(refused.Error.Message, Assert.Single(w.Client.Texts).Body); // told in the chat too
        Assert.Contains(await w.H.Db.WhatsAppMessages.ToListAsync(), m => m.Type == WhatsAppLimits.LinkRefusedKind);

        // Unlinked (every number, as the account page does), the same link now works.
        Assert.True((await new UnlinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(ada.Id), w.H.Clock, w.Settings)
            .Handle(new UnlinkWhatsAppCommand(), default)).IsSuccess);
        Assert.True((await LinkAndConfirm(w, ada.Id, token, "wamid.k1")).IsSuccess);
        Assert.Equal(ada.Id, third.UserId);
    }

    [Fact]
    public async Task A_number_moves_to_one_other_account_but_not_a_third_within_the_cooldown()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var bayo = w.Account("bayo@example.com");
        var chidi = w.Account("chidi@example.com");
        var contact = w.Contact();
        Worked(w, contact, ada.Id, "job-a", Now.AddDays(-20));

        // First move, Ada's to Bayo's: allowed.
        var token = Token(WhatsAppReplier.IssueLink(contact, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();
        Assert.True((await LinkAndConfirm(w, bayo.Id, token, "wamid.k2")).IsSuccess);
        Assert.Equal(bayo.Id, contact.UserId);
        Worked(w, contact, bayo.Id, "job-b", Now.AddDays(-1));
        contact.Unlink();
        await w.H.Db.SaveChangesAsync();

        // A third account within 30 days: refused.
        token = Token(WhatsAppReplier.IssueLink(contact, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();
        var refused = await Link(w, chidi.Id, token);
        Assert.Equal("WHATSAPP_RELINK_TOO_SOON", refused.Error.Code);
        Assert.Null(contact.UserId);

        // Back to one it worked for: allowed.
        Assert.True((await Link(w, ada.Id, token)).IsSuccess);
        contact.Unlink();
        await w.H.Db.SaveChangesAsync();

        // Once Ada's work is over 30 days old, Chidi may have it.
        w.H.Clock.UtcNow = Now.AddDays(11);
        token = Token(WhatsAppReplier.IssueLink(contact, w.H.Tokens, w.Settings, w.H.Clock.UtcNow));
        await w.H.Db.SaveChangesAsync();
        Assert.True((await Link(w, chidi.Id, token)).IsSuccess);
    }

    // ---------------------------------------------------------------- an account's numbers together

    [Fact]
    public async Task Part_tracks_are_counted_across_an_accounts_numbers()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Settings(partTracksPerAccount: 3);
        var ada = w.Account();
        var first = w.Contact(linkedTo: ada.Id, bsuid: OtherBsuid, phone: "15550002222");
        for (var i = 0; i < 3; i++)
            w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(first.Id, ProcessWhatsAppInboxCommandHandler.PartTrackKind,
                $"wamid.out.t{i}", Now.AddHours(-i - 1)));
        w.Contact(linkedTo: ada.Id);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.T1", "alto silent night"));

        await w.ProcessAsync();

        Assert.Empty(w.Worker.Renders);
        Assert.Equal(WhatsAppReplies.PartTracksDayUsed, w.Client.Texts[^1].Body);
        Assert.Equal(WhatsAppLimits.PartTracksAccountCode, (await Row(w, "wamid.T1")).Error);
    }

    [Fact]
    public async Task A_number_of_its_own_still_gets_its_tracks()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Settings(partTracksPerAccount: 3);
        var ada = w.Account();
        var bayo = w.Account("bayo@example.com");
        var hers = w.Contact(linkedTo: ada.Id, bsuid: OtherBsuid, phone: "15550002222");
        for (var i = 0; i < 3; i++)
            w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(hers.Id, ProcessWhatsAppInboxCommandHandler.PartTrackKind,
                $"wamid.out.t{i}", Now.AddHours(-i - 1)));
        w.Contact(linkedTo: bayo.Id);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.T2", "alto silent night"));

        await w.ProcessAsync();

        Assert.Single(w.Worker.Renders);
    }

    [Fact]
    public async Task Chat_replies_are_counted_across_an_accounts_numbers()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Settings(chatPerDay: 2);
        var claude = new FakeClaude("""{"reply":"Hello from Claude.","hymns":[]}""");
        w.Claude = claude;
        var ada = w.Account();
        var first = w.Contact(linkedTo: ada.Id, bsuid: OtherBsuid, phone: "15550002222");
        for (var i = 0; i < 2; i++)
            w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(first.Id, WhatsAppChatKinds.Claude, $"wamid.out.c{i}", Now.Date.AddMinutes(i)));
        w.Contact(linkedTo: ada.Id);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.Q1", "tell me about harmony"));

        await w.ProcessAsync();

        Assert.Empty(claude.Asks);
        Assert.Equal(WhatsAppReplies.ChatDayUsed, w.Client.Texts[^1].Body);
    }

    // ---------------------------------------------------------------- the console and the settings

    [Fact]
    public async Task The_console_counts_what_the_limits_held_back()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        w.Contact(linkedTo: ada.Id);
        await w.IngestAsync(Payloads.Voice("wamid.E1"));
        await w.IngestAsync(Payloads.Voice("wamid.E2"));
        await w.ProcessAsync();

        var page = (await new GetWhatsAppAnalyticsQueryHandler(w.H.Db, w.H.Clock, w.Settings)
            .Handle(new GetWhatsAppAnalyticsQuery(), default)).Value;

        Assert.Equal(new WhatsAppLimitsDto(1, 0, 0, 0, 0), page.Limits);
    }

    [Fact]
    public void The_settings_read_their_variables_and_keep_the_defaults_when_unset()
    {
        var defaults = WhatsAppDependencyInjection.ResolveSettings(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["WhatsApp:MaxNumbersPerAccount"] = "" }).Build());
        Assert.Equal((1, 30, 100, 10, 10),
            (defaults.MaxNumbersPerAccount, defaults.RelinkCooldownDays, defaults.PreviewsPerDay,
                defaults.PartTracksPerAccountPerDay, defaults.PartTracksPerContactPerDay));

        var set = WhatsAppDependencyInjection.ResolveSettings(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["WhatsApp:MaxNumbersPerAccount"] = "1",
                ["WhatsApp:RelinkCooldownDays"] = "0",
                ["WhatsApp:PreviewsPerDay"] = "0",
                ["WhatsApp:PartTracksPerAccountPerDay"] = "4",
                ["WhatsApp:PartTracksPerContactPerDay"] = "3",
            }).Build());
        Assert.Equal((1, 0, 0, 4, 3),
            (set.MaxNumbersPerAccount, set.RelinkCooldownDays, set.PreviewsPerDay,
                set.PartTracksPerAccountPerDay, set.PartTracksPerContactPerDay));
    }

    // ---------------------------------------------------------------- helpers

    internal static WhatsAppSettings Settings(int previewsPerDay = 100, int partTracksPerAccount = 10, int chatPerDay = 30, int maxNumbers = 1) => new()
    {
        Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
        PreviewsPerDay = previewsPerDay, PartTracksPerAccountPerDay = partTracksPerAccount, ChatRepliesPerDay = chatPerDay,
        MaxNumbersPerAccount = maxNumbers,
    };

    private static Task<WhatsAppMessage> Row(WhatsAppWorld w, string wamid)
        => w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == wamid);

    /// <summary>An unlinked number's preview sent from WhatsApp at <paramref name="at"/>, settled or still running.</summary>
    private static void Preview(WhatsAppWorld w, WhatsAppContact contact, string jobId, DateTime at, bool settled)
    {
        var row = WhatsAppMessage.Inbound(contact.Id, "wamid." + jobId, "audio", null, "m", "audio/ogg", null, true, at);
        row.WaitFor(jobId, isPreview: true, at);
        if (settled)
            row.MarkReplied(at.AddMinutes(1));
        w.H.Db.WhatsAppMessages.Add(row);
    }

    /// <summary>A transcription the number sent for <paramref name="userId"/> at <paramref name="at"/>, answered since.</summary>
    private static void Worked(WhatsAppWorld w, WhatsAppContact contact, Guid userId, string jobId, DateTime at)
    {
        var row = WhatsAppMessage.Inbound(contact.Id, "wamid." + jobId, "audio", null, "m", "audio/ogg", null, true, at);
        row.WaitFor(jobId, isPreview: false, at);
        row.MarkReplied(at.AddMinutes(1));
        w.H.Db.WhatsAppMessages.Add(row);
        w.H.Db.TranscriptionJobs.Add(TranscriptionJob.Record(jobId, userId, at, "device", false));
        w.H.Db.SaveChanges();
    }

    private static string Token(string url) => Uri.UnescapeDataString(url[(url.IndexOf("?wa=", StringComparison.Ordinal) + 4)..].Trim());

    /// <summary>Opens a link on the website for <paramref name="userId"/> (nothing is linked yet: a code is handed back).</summary>
    internal static Task<Result<WhatsAppLinkDto>> Link(WhatsAppWorld w, Guid userId, string token)
        => new LinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(userId), w.H.Clock, w.Client, w.H.Tokens, w.Settings,
                NullLogger<LinkWhatsAppCommandHandler>.Instance)
            .Handle(new LinkWhatsAppCommand(token), default);

    /// <summary>Opens the link, then sends its code from the number (the world's own contact), as a person does.</summary>
    internal static async Task<Result<WhatsAppLinkDto>> LinkAndConfirm(WhatsAppWorld w, Guid userId, string token, string wamid)
    {
        var opened = await Link(w, userId, token);
        if (opened.IsFailure)
            return opened;
        await w.IngestAsync(Payloads.Text(wamid, "link " + opened.Value.ConfirmCode));
        await w.ProcessAsync();
        return opened;
    }
}
