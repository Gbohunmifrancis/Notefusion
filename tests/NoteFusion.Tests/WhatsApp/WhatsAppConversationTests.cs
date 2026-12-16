using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Api.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.WhatsApp;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The conversation: a message answered (help, a link, a hymn, a transcription sent as the website's preview or as the
/// linked account's own job), the sheet sent back when the job settles (text, PDF, hymn book version), and the rules
/// around it: the link that opens once and for a day, the 24-hour window, STOP, and the hourly cap.
/// </summary>
public class WhatsAppConversationTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;

    // ---------------------------------------------------------------- transcriptions

    [Fact]
    public async Task An_unlinked_voice_note_is_the_websites_preview_greeted_and_acknowledged()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Voice("wamid.V1"));

        var run = await w.ProcessAsync();

        Assert.Equal((1, 1, 0), (run.Handled, run.Jobs, run.Failed));
        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.V1");
        Assert.Equal((WhatsAppMessageStatus.Waiting, "job-1", true), (row.Status, row.JobId, row.IsPreview));

        var preview = await w.H.Db.PreviewJobs.SingleAsync();
        Assert.Equal("job-1", preview.JobId);
        Assert.Equal(RequestDeviceFingerprint.Hash("whatsapp:" + WhatsAppWorld.Bsuid), preview.DeviceFingerprint);
        Assert.Empty(await w.H.Db.TranscriptionJobs.ToListAsync());

        var (kind, fileName, options) = Assert.Single(w.Worker.Submits);
        Assert.Equal("audio", kind);
        Assert.EndsWith(".ogg", fileName);
        Assert.Equal(TranscribePriority.Preview, options.Priority);

        // A first message: what this is (the "What I can do" list), then that it is being written out; marked read with "typing…".
        var welcome = Assert.Single(w.Client.Lists).List;
        Assert.Equal((WhatsAppReplies.Help(), WhatsAppReplies.CapabilitiesButton), (welcome.Body, welcome.Button));
        Assert.True(welcome.Fits());
        Assert.Empty(w.Client.Buttons);
        Assert.Equal(WhatsAppReplies.Writing, Assert.Single(w.Client.Texts).Body);
        Assert.Equal(("wamid.V1", true), Assert.Single(w.Client.Read));
        Assert.Equal(("media-voice", 10L * 1024 * 1024), Assert.Single(w.Client.Downloads));
        Assert.Equal(new WhatsAppRecipient(WhatsAppWorld.Phone, WhatsAppWorld.Bsuid), w.Client.Texts[0].To);

        // Nobody is left acting once the run is done.
        Assert.Null(w.Acting.UserId);
        Assert.Null(w.Acting.DeviceId);
    }

    [Fact]
    public async Task A_linked_contacts_voice_note_is_the_accounts_own_job_keyed_by_the_message()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        w.Contact(linkedTo: user.Id);
        await w.IngestAsync(Payloads.Voice("wamid.V2"));

        await w.ProcessAsync();

        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.V2");
        Assert.Equal((WhatsAppMessageStatus.Waiting, false), (row.Status, row.IsPreview));
        var job = await w.H.Db.TranscriptionJobs.SingleAsync();
        Assert.Equal((user.Id, row.JobId, "wa:wamid.V2"), (job.UserId, job.JobId, job.IdempotencyKey));
        Assert.Equal(RequestDeviceFingerprint.Hash("whatsapp:" + WhatsAppWorld.Bsuid), job.DeviceFingerprint);
        Assert.Empty(await w.H.Db.PreviewJobs.ToListAsync());
        Assert.Equal(("media-voice", 16L * 1024 * 1024), Assert.Single(w.Client.Downloads));
    }

    [Fact]
    public async Task A_linked_contacts_photo_of_a_solfa_page_goes_as_a_page()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        w.Contact(linkedTo: user.Id);
        w.Client.Media = new WhatsAppMedia([0xFF, 0xD8, 0xFF], "image/jpeg");
        await w.IngestAsync(Payloads.Image("wamid.I1", "the score"));

        await w.ProcessAsync();

        var (kind, fileName, _) = Assert.Single(w.Worker.Submits);
        Assert.Equal("score", kind);
        Assert.EndsWith(".jpg", fileName);
        Assert.Equal(5L * 1024 * 1024, Assert.Single(w.Client.Downloads).MaxBytes);
    }

    [Fact]
    public async Task A_second_preview_is_refused_with_a_link_to_an_account()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        var used = PreviewJob.Record("job-old", "upload", RequestDeviceFingerprint.Hash("whatsapp:" + WhatsAppWorld.Bsuid), null, Now.AddDays(-2));
        used.Complete(true, null, Now.AddDays(-2));
        w.H.Db.PreviewJobs.Add(used);
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, "help", "wamid.out.0", Now.AddDays(-2)));
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Voice("wamid.V3"));

        await w.ProcessAsync();

        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.V3");
        Assert.Equal((WhatsAppMessageStatus.Failed, "PREVIEW_LIMIT_REACHED"), (row.Status, row.Error));
        var text = Assert.Single(w.Client.Texts).Body;
        Assert.StartsWith(WhatsAppReplies.FreeTryUsed, text);
        Assert.Contains("https://notefusion.studio/app?wa=", text);
        Assert.Empty(w.Client.Lists); // answered before: no welcome
        Assert.NotNull((await w.H.Db.WhatsAppContacts.SingleAsync()).LinkTokenHash);
        Assert.Empty(w.Worker.Submits);
    }

    [Fact]
    public async Task An_unlinked_page_is_answered_with_a_link_to_an_account_and_nothing_is_downloaded()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Pdf("wamid.P1"));

        await w.ProcessAsync();

        Assert.Contains(w.Client.Texts, t => t.Body.StartsWith(WhatsAppReplies.PagesNeedAccount, StringComparison.Ordinal));
        Assert.Empty(w.Client.Downloads);
        Assert.Empty(w.Worker.Submits);
    }

    [Fact]
    public async Task A_song_link_from_an_unlinked_contact_is_the_link_preview()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Text("wamid.L1", "https://www.youtube.com/watch?v=abc123XYZ00"));

        await w.ProcessAsync();

        var (kind, url, _) = Assert.Single(w.Worker.Submits);
        Assert.Equal(("link", "https://www.youtube.com/watch?v=abc123XYZ00"), (kind, url));
        Assert.True((await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.L1")).IsPreview);
    }

    [Fact]
    public async Task A_file_too_large_is_said_so()
    {
        using var w = new WhatsAppWorld();
        w.Client.Media = NoteFusion.Application.Common.Errors.WhatsAppErrors.MediaTooLarge;
        await w.IngestAsync(Payloads.Voice("wamid.BIG"));

        await w.ProcessAsync();

        Assert.Contains(w.Client.Texts, t => t.Body == WhatsAppReplies.TooLarge(10L * 1024 * 1024));
        Assert.Equal(WhatsAppMessageStatus.Failed, (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.BIG")).Status);
    }

    // ---------------------------------------------------------------- words

    [Fact]
    public async Task A_hymns_name_is_answered_with_its_page_and_pdf()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Text("wamid.H1", "Amazing Grace"));

        await w.ProcessAsync();

        var text = w.Client.Texts.Single().Body;
        Assert.StartsWith("*Amazing Grace*", text);
        Assert.Contains("https://notefusion.studio/hymns/amazing-grace", text);
        var doc = Assert.Single(w.Client.Documents);
        Assert.Equal("https://notefusion.studio/hymns/amazing-grace/amazing-grace-tonic-solfa.pdf", doc.Document.Link);
        Assert.Equal("amazing-grace-tonic-solfa.pdf", doc.FileName);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.H1")).Status);
    }

    [Fact]
    public async Task Words_that_name_no_hymn_are_the_chat_not_a_hymn_search()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Text("wamid.H2", "zzqx flurb wobble"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppChatRules.Fallback, w.Client.Texts.Single().Body);
        Assert.Empty(w.Client.Documents);
    }

    [Fact]
    public void A_hymn_search_never_offers_a_piece_or_a_title_sharing_one_word_of_three()
    {
        Assert.Equal("abide-with-me", ProcessWhatsAppInboxCommandHandler.FindHymns("abide with me")[0].Slug);
        Assert.Empty(ProcessWhatsAppInboxCommandHandler.FindHymns("grace bicycle tuesday"));
    }

    [Fact]
    public async Task Stop_silences_everything_but_start()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Text("wamid.S1", "STOP"));
        await w.ProcessAsync();
        Assert.True((await w.H.Db.WhatsAppContacts.SingleAsync()).OptedOut);
        Assert.Equal(WhatsAppReplies.Stopped, w.Client.Texts.Single().Body);

        await w.IngestAsync(Payloads.Voice("wamid.S2"));
        await w.ProcessAsync();
        Assert.Single(w.Client.Texts);
        Assert.Equal(WhatsAppMessageStatus.Skipped, (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.S2")).Status);
        Assert.Empty(w.Worker.Submits);

        await w.IngestAsync(Payloads.Text("wamid.S3", "start"));
        await w.ProcessAsync();
        Assert.False((await w.H.Db.WhatsAppContacts.SingleAsync()).OptedOut);
        Assert.Equal(WhatsAppReplies.Started, w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task Past_the_hourly_cap_the_rest_wait_with_one_slow_down()
    {
        using var w = new WhatsAppWorld();
        w.Settings = new WhatsAppSettings
        {
            Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
            MessagesPerContactPerHour = 2,
        };
        for (var i = 0; i < 5; i++)
            await w.IngestAsync(Payloads.Text($"wamid.C{i}", "thanks"));

        await w.ProcessAsync();

        var rows = await w.H.Db.WhatsAppMessages.Where(m => m.Direction == WhatsAppDirection.In).ToListAsync();
        Assert.Equal(2, rows.Count(r => r.Status == WhatsAppMessageStatus.Replied));
        Assert.Equal(3, rows.Count(r => r.Status == WhatsAppMessageStatus.Skipped));
        Assert.Single(w.Client.Texts, t => t.Body == WhatsAppReplies.SlowDown);
    }

    [Fact]
    public async Task A_reply_that_does_not_go_is_tried_again_three_times_in_all()
    {
        using var w = new WhatsAppWorld();
        w.Client.Refuse = Error.Failure("WHATSAPP_REFUSED", "no");
        await w.IngestAsync(Payloads.Text("wamid.R1", "help"));

        for (var i = 0; i < 3; i++)
            await w.ProcessAsync();

        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.R1");
        Assert.Equal((WhatsAppMessageStatus.Failed, 3), (row.Status, row.Attempts));
    }

    // ---------------------------------------------------------------- the link to an account

    [Fact]
    public async Task The_link_opens_once_for_a_day_and_never_for_someone_else()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var bayo = w.Account("bayo@example.com");
        var contact = w.Contact();

        var token = Token(WhatsAppReplier.IssueLink(contact, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();
        Assert.Equal(64, contact.LinkTokenHash!.Length);
        Assert.DoesNotContain(token, contact.LinkTokenHash);

        // Opening it links nothing yet: the website shows a code the number itself must send.
        var opened = await Link(w, ada.Id, token);
        Assert.True(opened.IsSuccess);
        Assert.Equal((false, "+155 •••• 1111"), (opened.Value.Linked, opened.Value.Number));
        Assert.Matches("^[0-9]{6}$", opened.Value.ConfirmCode);
        Assert.Equal("https://wa.me/2349157581398?text=link%20" + opened.Value.ConfirmCode, opened.Value.ConfirmUrl);
        Assert.Equal(Now + WhatsAppContact.PendingLinkLifetime, opened.Value.ConfirmByUtc);
        Assert.Null(contact.UserId);
        Assert.Equal(WhatsAppReplies.SendLinkCode, w.Client.Texts.Single().Body);
        Assert.DoesNotContain(opened.Value.ConfirmCode!, contact.PendingLinkCodeHash);

        // Single use.
        Assert.Equal("WHATSAPP_LINK_INVALID", (await Link(w, ada.Id, token)).Error.Code);

        // The number sends the code: linked.
        await w.IngestAsync(Payloads.Text("wamid.code", "link " + opened.Value.ConfirmCode));
        await w.ProcessAsync();
        Assert.Equal(ada.Id, contact.UserId);
        Assert.Null(contact.PendingLinkUserId);
        Assert.Equal(WhatsAppReplies.Linked(), w.Client.Texts[^1].Body);

        // A fresh link for a contact linked to Ada cannot be taken by Bayo.
        var again = Token(WhatsAppReplier.IssueLink(contact, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();
        Assert.Equal("WHATSAPP_LINK_TAKEN", (await Link(w, bayo.Id, again)).Error.Code);

        // A day later it has expired.
        var late = Token(WhatsAppReplier.IssueLink(contact, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();
        w.H.Clock.UtcNow = Now + WhatsAppContact.LinkTokenLifetime + TimeSpan.FromMinutes(1);
        Assert.Equal("WHATSAPP_LINK_INVALID", (await Link(w, ada.Id, late)).Error.Code);
        Assert.Equal("WHATSAPP_LINK_INVALID", (await Link(w, ada.Id, "made-up")).Error.Code);

        // What the account sees, and unlinking.
        var mine = await new GetMyWhatsAppQueryHandler(w.H.Db, new StubCurrentUser(ada.Id), w.Settings).Handle(new GetMyWhatsAppQuery(), default);
        Assert.True(mine.Value.Linked);
        Assert.True((await new UnlinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(ada.Id), w.H.Clock, w.Settings).Handle(new UnlinkWhatsAppCommand(), default)).IsSuccess);
        Assert.False((await new GetMyWhatsAppQueryHandler(w.H.Db, new StubCurrentUser(ada.Id), w.Settings).Handle(new GetMyWhatsAppQuery(), default)).Value.Linked);
    }

    [Fact]
    public async Task Link_in_the_chat_sends_a_link_whose_token_is_kept_only_as_its_hash()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Button("wamid.K1", "link"));

        await w.ProcessAsync();

        var text = w.Client.Texts.Single().Body;
        var token = Token(text.Split('\n')[1]);
        var contact = await w.H.Db.WhatsAppContacts.SingleAsync();
        Assert.Equal(WhatsAppReplier.HashToken(token), contact.LinkTokenHash);
    }

    private static string Token(string url) => Uri.UnescapeDataString(url[(url.IndexOf("?wa=", StringComparison.Ordinal) + 4)..].Trim());

    private static Task<Result<WhatsAppLinkDto>> Link(WhatsAppWorld w, Guid userId, string token)
        => new LinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(userId), w.H.Clock, w.Client, w.H.Tokens, w.Settings,
                NullLogger<LinkWhatsAppCommandHandler>.Instance)
            .Handle(new LinkWhatsAppCommand(token), default);

    // ---------------------------------------------------------------- the sheet sent back

    [Fact]
    public async Task A_settled_account_job_is_sent_as_text_a_pdf_and_the_hymn_book_version()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-7", preview: false);
        var job = TranscriptionJob.Record("job-7", user.Id, Now.AddMinutes(-2), "device");
        job.Settle(TranscriptionResultCache.Serialize(Result(hymn: true)), Now.AddMinutes(-1));
        w.H.Db.TranscriptionJobs.Add(job);
        await w.H.Db.SaveChangesAsync();

        var run = await w.FollowAsync();

        Assert.Equal(1, run.Replied);
        var sheet = w.Client.Texts[0].Body;
        Assert.StartsWith("🎵 *Amazing Grace*\nDoh is G · 3/4 · 92 BPM\n\n```", sheet);
        Assert.DoesNotContain("Doh is G  3/4", sheet); // the worker's header line is not repeated
        Assert.Contains("| d :- :m |", sheet);
        Assert.EndsWith("https://notefusion.studio/app?job=job-7", sheet);

        var pdf = w.Client.Documents[0];
        Assert.Equal(("amazing-grace-tonic-solfa.pdf", FollowWhatsAppJobsCommandHandler.PdfCaption), (pdf.FileName, pdf.Caption));
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf.Document.Bytes!, 0, 5));

        Assert.Equal(WhatsAppReplies.HymnMatch("Amazing Grace", "https://notefusion.studio/hymns/amazing-grace"), w.Client.Texts[1].Body);
        Assert.Equal("https://notefusion.studio/hymns/amazing-grace/amazing-grace-tonic-solfa.pdf", w.Client.Documents[1].Document.Link);
        // The week's free sheet is locked: one line about Pro, no voice note.
        Assert.Equal(WhatsAppReplies.PlaybackLocked("https://notefusion.studio"), w.Client.Texts[^1].Body);
        Assert.Empty(w.Client.Audios);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Direction == WhatsAppDirection.In)).Status);
    }

    [Fact]
    public async Task A_settled_preview_is_read_from_the_worker_and_points_to_an_account()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        Waiting(w, contact, "job-9", preview: true);
        var preview = PreviewJob.Record("job-9", "upload", "device", null, Now.AddMinutes(-2));
        preview.Complete(true, null, Now.AddMinutes(-1));
        w.H.Db.PreviewJobs.Add(preview);
        await w.H.Db.SaveChangesAsync();
        w.Worker.Jobs["job-9"] = new TranscriptionJobDto("job-9", TranscriptionStatus.Done, 1, Result(hymn: false));

        await w.FollowAsync();

        var sheet = w.Client.Texts[0].Body;
        Assert.StartsWith("🎵 *Your tune*", sheet);
        Assert.EndsWith(WhatsAppReplies.PreviewLinkLine("https://notefusion.studio"), sheet);
        Assert.Single(w.Client.Documents);
        // A visitor's preview is never locked: the tune follows as a voice note and its line.
        Assert.Single(w.Client.Audios);
        Assert.StartsWith("▶ *Your tune*", w.Client.Texts[1].Body);
    }

    [Fact]
    public async Task A_job_still_running_waits_and_one_settled_after_the_window_closed_is_skipped()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id, lastSeen: Now.AddHours(-25));
        var row = Waiting(w, contact, "job-3", preview: false);
        var job = TranscriptionJob.Record("job-3", user.Id, Now.AddMinutes(-2), "device");
        w.H.Db.TranscriptionJobs.Add(job);
        await w.H.Db.SaveChangesAsync();

        Assert.Equal(1, (await w.FollowAsync()).Waiting);
        Assert.Empty(w.Client.Texts);

        job.Settle(TranscriptionResultCache.Serialize(Result(hymn: false)), Now);
        await w.H.Db.SaveChangesAsync();
        await w.FollowAsync();

        Assert.Equal((WhatsAppMessageStatus.Skipped, "window closed"), (row.Status, row.Error));
        Assert.Empty(w.Client.Texts);
    }

    [Fact]
    public async Task A_failed_job_is_answered_with_what_makes_a_good_take()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id);
        var row = Waiting(w, contact, "job-4", preview: false);
        var job = TranscriptionJob.Record("job-4", user.Id, Now.AddMinutes(-2), "device");
        job.Settle(null, Now, "no_notes");
        w.H.Db.TranscriptionJobs.Add(job);
        await w.H.Db.SaveChangesAsync();

        await w.FollowAsync();

        Assert.Equal(WhatsAppReplies.JobFailed, w.Client.Texts.Single().Body);
        Assert.Equal((WhatsAppMessageStatus.Failed, "no_notes"), (row.Status, row.Error));
    }

    // ---------------------------------------------------------------- the words of the sheet

    [Fact]
    public void A_long_sheet_is_cut_at_a_whole_line_and_the_rest_left_to_the_pdf()
    {
        var lines = Enumerable.Range(1, 400).Select(i => $"| d :r :m | f :s :l | bar {i:000} |").ToList();
        var text = WhatsAppReplies.Sheet("Long", "Doh is C · 4/4 · 100 BPM", lines, "link line");

        Assert.True(text.Length < WhatsAppReplies.SheetTextLimit);
        Assert.Contains(WhatsAppReplies.RestInPdf, text);
        Assert.EndsWith("\n\nlink line", text);
        var shown = text.Split('\n').Where(l => l.Contains("bar ")).Select(l => l.Trim('`')).ToList();
        Assert.All(shown, l => Assert.Contains(l, lines)); // whole lines only
        Assert.Equal(lines.Take(shown.Count), shown);

        var shortText = WhatsAppReplies.Sheet("Short", "", lines.Take(3).ToList(), "link line");
        Assert.DoesNotContain(WhatsAppReplies.RestInPdf, shortText);
    }

    [Fact]
    public void The_subtitle_names_the_doh_as_the_key_signature_spells_it()
    {
        Assert.Equal("Doh is Bb · 4/4 · 76 BPM", WhatsAppReplies.Subtitle(Result(hymn: false) with { Key = "Bb major", TimeSignature = "4/4", Tempo = 76 }));
        Assert.Equal("Doh is C · 6/8", WhatsAppReplies.Subtitle(Result(hymn: false) with { Key = "A minor", TimeSignature = "6/8", Tempo = 0 }));
        Assert.Equal("3/4 · 92 BPM", WhatsAppReplies.Subtitle(Result(hymn: false) with { Key = "not a key" }));
    }

    [Theory]
    [InlineData("Amazing Grace", "amazing-grace-tonic-solfa.pdf")]
    [InlineData("Ẹ ṣé o, Olúwa! — Choir", "e-se-o-oluwa-choir-tonic-solfa.pdf")]
    [InlineData("???", "notefusion-tonic-solfa.pdf")]
    public void Pdf_names_are_plain(string title, string file) => Assert.Equal(file, WhatsAppReplies.PdfFileName(title));

    [Theory]
    [InlineData("4F67675300", ".ogg")]
    [InlineData("0000002066747970", ".m4a")]
    [InlineData("4944330400", ".mp3")]
    [InlineData("FFFB9000", ".mp3")]
    [InlineData("FFF15080", ".aac")]
    [InlineData("2321414D520A", ".amr")]
    [InlineData("52494646000000005741564566", ".wav")]
    [InlineData("664C614300", ".flac")]
    [InlineData("1A45DFA300", ".webm")]
    [InlineData("FFD8FFE000", ".jpg")]
    [InlineData("89504E470D0A1A0A00", ".png")]
    [InlineData("524946460000000057454250", ".webp")]
    [InlineData("255044462D312E37", ".pdf")]
    [InlineData("504B030414", null)] // a zip
    [InlineData("4D5A9000", null)] // a Windows program
    [InlineData("3C68746D6C3E", null)] // "<html>"
    [InlineData("", null)]
    public void Files_are_named_for_what_their_bytes_are(string hex, string? ext)
        => Assert.Equal(ext, WhatsAppMediaCheck.Sniff(Convert.FromHexString(hex)));

    // ---------------------------------------------------------------- the PDF

    [Fact]
    public void The_pdf_is_a_pdf_and_a_long_sheet_runs_to_a_second_page()
    {
        var pdf = new SolfaSheetPdf();
        var one = pdf.Build("Short", "Doh is G · 3/4", ["| d :- :m | s :- :- |"]);
        var two = pdf.Build("Long", "Doh is G · 3/4", Enumerable.Range(0, 80).Select(i => $"| d :- :m | s :- :- | line {i} |").ToList());

        Assert.Equal("%PDF-", Encoding.ASCII.GetString(one, 0, 5));
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(two, 0, 5));
        Assert.Equal(1, Pages(one));
        Assert.Equal(2, Pages(two));

        static int Pages(byte[] pdf)
            => System.Text.RegularExpressions.Regex.Matches(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page\b").Count;
    }

    // ---------------------------------------------------------------- fixtures

    private static WhatsAppMessage Waiting(WhatsAppWorld w, WhatsAppContact contact, string jobId, bool preview)
    {
        var row = WhatsAppMessage.Inbound(contact.Id, "wamid." + jobId, "audio", null, "media", "audio/ogg", null, true, Now.AddMinutes(-3));
        row.Begin(Now.AddMinutes(-3));
        row.WaitFor(jobId, preview, Now.AddMinutes(-3));
        w.H.Db.WhatsAppMessages.Add(row);
        w.H.Db.SaveChanges();
        return row;
    }

    private static TranscriptionResultDto Result(bool hymn)
        => new("G major", 0.9, 92, "3/4", "<score/>", "",
            [new NoteEventDto(67, 0, 2, 1, "d", "", 0.9), new NoteEventDto(71, 2, 1, 3, "m", "", 0.9)],
            ["Doh is G  3/4", "| d :- :m |", "| s :- :- |"], 0.85,
            HymnMatch: hymn
                ? new HymnMatchDto("amazing-grace", "Amazing Grace", "NEW BRITAIN", "https://notefusion.studio/hymns/amazing-grace",
                    "book", "Public domain", "Words by John Newton", "score", 0.9)
                : null);
}
