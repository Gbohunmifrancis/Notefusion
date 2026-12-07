using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Carols;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Preview;
using NoteFusion.Application.Preview.Commands;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Practice.Reminders;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Answers the WhatsApp messages the webhook stored, oldest first, a batch a run (<c>WhatsAppWorker</c>). Each is routed
/// (<see cref="WhatsAppRouter"/>) and acted on: the help and its buttons, an account link, STOP and START, a hymn by
/// name with its page and PDF, a chat reply to any other text (<see cref="WhatsAppChatWriter"/>, at most
/// <see cref="WhatsAppSettings.ChatRepliesPerDay"/> a UTC day), a carol's part track (rendered by the worker and sent as a voice note), the last sheet played back ("play", "slow", a
/// part's name: <see cref="WhatsAppPlayback"/>), practice reminders
/// on or off, or a transcription. A recording, a page or a song link is sent as the website or the app
/// sends it, with the same commands and so the same allowances, acting for the contact (<see cref="IActingIdentity"/>:
/// the linked account, or none for the anonymous preview, from the device "whatsapp:" + their id); the sheet goes back
/// when the job settles (<see cref="FollowWhatsAppJobsCommand"/>). WhatsApp's own rules come first
/// (<see cref="WhatsAppLimits"/>: one running per contact, a day's budget of unlinked previews). A contact's very first message is greeted with the
/// help first; past <see cref="WhatsAppSettings.MessagesPerContactPerHour"/> in an hour the rest wait unanswered (one
/// "slow down" an hour); nothing is sent outside the 24-hour window or to someone who sent STOP.
/// </summary>
public sealed record ProcessWhatsAppInboxCommand : IRequest<WhatsAppInboxRun>;

public sealed record WhatsAppInboxRun(int Handled, int Jobs, int Failed);

public sealed class ProcessWhatsAppInboxCommandHandler : IRequestHandler<ProcessWhatsAppInboxCommand, WhatsAppInboxRun>
{
    public const int Batch = 20;

    /// <summary>The largest file of each kind read: WhatsApp's own audio limit, the API's photo and PDF limits.</summary>
    public const long MaxAudioBytes = 16 * 1024 * 1024;
    public const long MaxImageBytes = 5 * 1024 * 1024;
    public const long MaxPdfBytes = 20 * 1024 * 1024;

    /// <summary>The device a contact's transcriptions are counted on, before it is hashed as any device id is.</summary>
    public static string DeviceOf(WhatsAppContact contact) => "whatsapp:" + contact.UserKey;

    private readonly IApplicationDbContext _db;
    private readonly IWhatsAppClient _client;
    private readonly ISender _sender;
    private readonly IActingIdentity _acting;
    private readonly IDateTimeProvider _clock;
    private readonly ISecureTokenGenerator _tokens;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<ProcessWhatsAppInboxCommandHandler> _logger;
    private readonly ITranscriptionApi _worker;
    private readonly WhatsAppReplier _reply;
    private readonly WhatsAppChatWriter _chat;
    private readonly WhatsAppPlayback _playback;
    private WhatsAppSwitches _switches = WhatsAppControls.AllOn;

    /// <summary>An outgoing row's kind for a part track sent: what the day's cap counts.</summary>
    public const string PartTrackKind = "part_track";

    public ProcessWhatsAppInboxCommandHandler(
        IApplicationDbContext db, IWhatsAppClient client, ISender sender, IActingIdentity acting, IDateTimeProvider clock,
        ISecureTokenGenerator tokens, WhatsAppSettings settings, ITranscriptionApi worker, WhatsAppChatWriter chat,
        ILogger<ProcessWhatsAppInboxCommandHandler> logger)
    {
        _chat = chat;
        _worker = worker;
        _db = db;
        _client = client;
        _sender = sender;
        _acting = acting;
        _clock = clock;
        _tokens = tokens;
        _settings = settings;
        _logger = logger;
        _reply = new WhatsAppReplier(db, client, clock);
        _playback = new WhatsAppPlayback(db, worker, client, _reply, clock, settings, logger);
    }

    public async Task<WhatsAppInboxRun> Handle(ProcessWhatsAppInboxCommand request, CancellationToken ct)
    {
        var due = await _db.WhatsAppMessages
            .Where(m => m.Direction == WhatsAppDirection.In && m.Status == WhatsAppMessageStatus.Received)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(Batch)
            .ToListAsync(ct);

        int handled = 0, jobs = 0, failed = 0;
        if (due.Count > 0)
            _switches = await WhatsAppControls.ReadAsync(_db, ct);
        foreach (var row in due)
        {
            // The number's minute of sends is full: the rest wait, as received, for the next run.
            if (await WhatsAppLimits.OutboundBusyAsync(_db, _settings, _clock.UtcNow, ct))
                break;
            var contact = await _db.WhatsAppContacts.FirstAsync(c => c.Id == row.ContactId, ct);
            row.Begin(_clock.UtcNow);
            try
            {
                await HandleAsync(row, contact, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "A WhatsApp message could not be handled ({MessageId}).", row.Id);
                row.Fail(_clock.UtcNow, "ERROR");
            }
            finally
            {
                _acting.UserId = null;
                _acting.DeviceId = null;
            }
            await _db.SaveChangesAsync(ct);

            handled++;
            if (row.Status == WhatsAppMessageStatus.Waiting) jobs++;
            if (row.Status == WhatsAppMessageStatus.Failed) failed++;
        }
        return new WhatsAppInboxRun(handled, jobs, failed);
    }

    private async Task HandleAsync(WhatsAppMessage row, WhatsAppContact contact, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // Blocked by an admin: nothing it sends is answered, not even STOP (it is sent nothing to stop).
        if (contact.Blocked)
        {
            row.Skip(now, WhatsAppControls.BlockedReason);
            return;
        }
        var intent = WhatsAppRouter.Route(row, contact.OptedOut);
        if (intent.Kind == WhatsAppIntentKind.Ignore)
        {
            row.Skip(now, "opted out");
            return;
        }
        // Answers paused from the console: the message is kept, and only STOP and START are still honoured.
        if (!_switches.AnswerMessages && intent.Kind is not (WhatsAppIntentKind.Stop or WhatsAppIntentKind.Start))
        {
            row.Skip(now, WhatsAppControls.PausedReason);
            return;
        }
        if (!contact.InWindow(now))
        {
            // Stored while we were down for more than a day: a free-form reply may no longer be sent.
            row.Skip(now, "window closed");
            return;
        }

        if (intent.Kind is not (WhatsAppIntentKind.Stop or WhatsAppIntentKind.Start) && await OverCapAsync(row, contact, ct))
        {
            var hourAgo = now.AddHours(-1);
            var told = await _db.WhatsAppMessages.AnyAsync(
                m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out && m.Type == "slow_down" && m.CreatedAtUtc >= hourAgo, ct);
            if (!told)
                await _reply.TextAsync(contact, WhatsAppReplies.SlowDown, "slow_down", ct);
            row.Skip(now, CapReason);
            return;
        }

        // The code that finishes a link the website opened ("link 123456", or the six digits while one waits).
        if (row.Type == "text" && WhatsAppLinkCode.Read(row.Text) is { } code && (code.Named || contact.PendingLinkUserId is not null))
        {
            // The website's link this number opened comes first; with none waiting, "link 123456" is a code an account was
            // shown in the app or on the web (StartWhatsAppLinkCommand).
            if (code.Named && !contact.AwaitsLink(now))
                await ConfirmAccountCodeAsync(row, contact, code.Code, ct);
            else
                await ConfirmLinkAsync(row, contact, code.Code, ct);
            return;
        }

        // Someone new is told what this is before their first message is answered.
        if (intent.Kind is not (WhatsAppIntentKind.Help or WhatsAppIntentKind.Stop or WhatsAppIntentKind.Start)
            && !await _db.WhatsAppMessages.AnyAsync(m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out, ct))
            await _reply.ButtonsAsync(contact, WhatsAppReplies.Help(), WhatsAppReplies.HelpButtons, "welcome", ct);

        switch (intent.Kind)
        {
            case WhatsAppIntentKind.Help:
                Answered(row, await _reply.ButtonsAsync(contact, WhatsAppReplies.Help(), WhatsAppReplies.HelpButtons, "help", ct));
                break;
            case WhatsAppIntentKind.Link:
                var url = WhatsAppReplier.IssueLink(contact, _tokens, _settings, now);
                Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.LinkAccount(url), "link", ct));
                break;
            case WhatsAppIntentKind.Unlink:
                var wasLinked = WhatsAppLinks.Unlink(_db, contact, WhatsAppLinkChangeBy.Chat, now) is not null;
                Answered(row, await _reply.TextAsync(contact, wasLinked ? WhatsAppReplies.Unlinked : WhatsAppReplies.NotLinkedHere, "unlinked", ct));
                break;
            case WhatsAppIntentKind.Stop:
                contact.OptOut(now);
                await _reply.TextAsync(contact, WhatsAppReplies.Stopped, "stop", ct);
                row.MarkReplied(now); // opted out whether or not the confirmation went: never sent again
                break;
            case WhatsAppIntentKind.Start:
                contact.OptIn();
                Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.Started, "start", ct));
                break;
            case WhatsAppIntentKind.Thanks:
                Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.Thanks, "thanks", ct));
                break;
            case WhatsAppIntentKind.Unsupported:
                Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.Unsupported, "unsupported", ct));
                break;
            case WhatsAppIntentKind.HymnLookup:
                await HymnAsync(row, contact, intent.Query!, ct);
                break;
            case WhatsAppIntentKind.Chat:
                await ChatAsync(row, contact, intent.Query!, ct);
                break;
            case WhatsAppIntentKind.AudioJob or WhatsAppIntentKind.ScoreJob:
                await MediaJobAsync(row, contact, intent, ct);
                break;
            case WhatsAppIntentKind.LinkJob:
                await LinkJobAsync(row, contact, intent.Url!, ct);
                break;
            case WhatsAppIntentKind.PartTrack:
                await PartTrackAsync(row, contact, intent, ct);
                break;
            case WhatsAppIntentKind.Playback:
                await PlaybackAsync(row, contact, intent, ct);
                break;
            case WhatsAppIntentKind.RemindersOn:
                await RemindersOnAsync(row, contact, ct);
                break;
            case WhatsAppIntentKind.RemindersOff:
                contact.RemindersOff();
                Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.RemindersOff, "reminders_off", ct));
                break;
        }
    }

    /// <summary>A message held back by the hourly cap: its row's reason, which the console counts.</summary>
    public const string CapReason = "hourly cap";

    /// <summary>
    /// Whether the contact has had their hour's allowance already: messages of the last hour answered before this one
    /// (those held back by the cap itself not counted, so the allowance comes back as the hour moves on).
    /// </summary>
    private async Task<bool> OverCapAsync(WhatsAppMessage row, WhatsAppContact contact, CancellationToken ct)
    {
        var hourAgo = _clock.UtcNow.AddHours(-1);
        var handled = await _db.WhatsAppMessages.CountAsync(
            m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.In && m.Id != row.Id && m.CreatedAtUtc >= hourAgo
                 && m.Status != WhatsAppMessageStatus.Received && m.Status != WhatsAppMessageStatus.Processing
                 && (m.Error == null || m.Error != CapReason), ct);
        return handled >= Math.Max(1, _settings.MessagesPerContactPerHour);
    }

    /// <summary>A reply that went answers the row; one that did not puts it back for the next run, three times at most.</summary>
    private void Answered(WhatsAppMessage row, Result sent)
    {
        if (sent.IsSuccess)
        {
            row.MarkReplied(_clock.UtcNow);
            return;
        }
        if (!row.SendFailed(_clock.UtcNow, sent.Error.Code))
            row.Requeue();
    }

    // ------------------------------------------------------------------ finishing a link

    /// <summary>A link-code row whose code was wrong (the waiting link is dropped: one try) or had run out.</summary>
    public const string LinkCodeWrongCode = "WA_LINK_CODE_WRONG";
    public const string LinkCodeExpiredCode = "WA_LINK_CODE_EXPIRED";

    /// <summary>
    /// The number sent a link code: the account waiting on it is linked when the code is the one the website showed it, in
    /// its ten minutes, the account still active and the number still free to move (<see cref="WhatsAppLimits"/>). One
    /// try: a wrong code drops the waiting link, so six digits cannot be guessed at.
    /// </summary>
    private async Task ConfirmLinkAsync(WhatsAppMessage row, WhatsAppContact contact, string code, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        if (!contact.AwaitsLink(now) || contact.PendingLinkUserId is not { } userId)
        {
            contact.ClearPendingLink();
            await _reply.TextAsync(contact, WhatsAppReplies.LinkCodeExpired, "link_code", ct);
            row.Fail(now, LinkCodeExpiredCode);
            return;
        }
        var right = contact.CanConfirmLink(WhatsAppLinkCode.Hash(contact, code), now);
        contact.ClearPendingLink();
        if (!right)
        {
            await _reply.TextAsync(contact, WhatsAppReplies.LinkCodeWrong, "link_code", ct);
            row.Fail(now, LinkCodeWrongCode);
            return;
        }
        if (!await _db.Users.AnyAsync(u => u.Id == userId && u.IsActive, ct) || (contact.UserId is { } other && other != userId))
        {
            await _reply.TextAsync(contact, WhatsAppReplies.LinkCodeExpired, "link_code", ct);
            row.Fail(now, LinkCodeExpiredCode);
            return;
        }
        if (await WhatsAppLimits.LinkRefusalAsync(_db, _settings, contact, userId, now, ct) is { } refused)
        {
            await _reply.TextAsync(contact, refused.Message, WhatsAppLimits.LinkRefusedKind, ct);
            row.Fail(now, refused.Code);
            return;
        }
        // In the place of the account's number, if it has one (one number an account); the change is kept for the notices.
        await WhatsAppLinks.LinkAsync(_db, _settings, contact, userId, WhatsAppLinkChangeBy.App, now, ct);
        Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.Linked(), "linked", ct));
    }

    /// <summary>A "link 123456" that matched no account's live code, or came from a number that kept guessing.</summary>
    public const string LinkCodeUnknownCode = "WA_LINK_CODE_UNKNOWN";

    /// <summary>
    /// The number sent "link 123456" with no website link waiting: the account whose live connect code it is gets the number
    /// (the code spent), on the same terms as the website's link (an active account, the number not another account's,
    /// <see cref="WhatsAppLimits"/>). A number with <see cref="WhatsAppLinkCode.WrongTriesPerDay"/> unknown codes in a day
    /// is answered without a look, so six digits cannot be guessed at.
    /// </summary>
    private async Task ConfirmAccountCodeAsync(WhatsAppMessage row, WhatsAppContact contact, string code, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        contact.ClearPendingLink(); // a website link that ran out
        var dayAgo = now.AddDays(-1);
        var guesses = await _db.WhatsAppMessages.CountAsync(
            m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.In && m.Error == LinkCodeUnknownCode
                 && m.CreatedAtUtc >= dayAgo, ct);
        var hash = WhatsAppLinkCode.StartHash(code);
        var user = guesses >= WhatsAppLinkCode.WrongTriesPerDay
            ? null
            : await _db.Users.FirstOrDefaultAsync(u => u.WhatsAppStartCodeHash == hash && u.WhatsAppStartCodeExpiresAtUtc > now, ct);
        if (user is null)
        {
            await _reply.TextAsync(contact, WhatsAppReplies.LinkCodeUnknown, "link_code", ct);
            row.Fail(now, LinkCodeUnknownCode);
            return;
        }

        user.ClearWhatsAppStartCode();
        if (contact.UserId == user.Id)
        {
            Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.AlreadyConnected, "link_code", ct));
            return;
        }
        if (!user.IsActive || contact.UserId is not null)
        {
            await _reply.TextAsync(contact, WhatsAppReplies.LinkCodeExpired, "link_code", ct);
            row.Fail(now, LinkCodeExpiredCode);
            return;
        }
        if (await WhatsAppLimits.LinkRefusalAsync(_db, _settings, contact, user.Id, now, ct) is { } refused)
        {
            await _reply.TextAsync(contact, refused.Message, WhatsAppLimits.LinkRefusedKind, ct);
            row.Fail(now, refused.Code);
            return;
        }
        await WhatsAppLinks.LinkAsync(_db, _settings, contact, user.Id, WhatsAppLinkChangeBy.App, now, ct);
        Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.Linked(), "linked", ct));
    }

    // ------------------------------------------------------------------ hymns by name

    private async Task HymnAsync(WhatsAppMessage row, WhatsAppContact contact, string query, CancellationToken ct)
    {
        // The router sent it here because it names a hymn: that one first, then up to two others that match.
        if (WhatsAppHymnTitles.Confident(query) is not { } best)
        {
            await ChatAsync(row, contact, query, ct);
            return;
        }

        var others = FindHymns(query).Where(h => h.Slug != best.Slug).Take(2).Select(h => h.Title).ToList();
        var page = $"{_settings.Site}/hymns/{Uri.EscapeDataString(best.Slug)}";
        var text = WhatsAppReplies.Hymn(best.Title, best.FirstLine, page, others);
        var sent = await _reply.TextAsync(contact, text, "hymn", ct);
        Answered(row, sent);
        if (sent.IsSuccess)
            await _reply.DocumentAsync(contact, WhatsAppDocument.FromLink(WhatsAppReplies.HymnPdfUrl(_settings.Site, best.Slug)),
                best.Slug + "-tonic-solfa.pdf", best.Title, "hymn_pdf", ct);
    }

    // ------------------------------------------------------------------ the chat

    /// <summary>How many of the chat's messages of the past day the model is shown.</summary>
    public const int ChatHistoryLines = 10;

    private const string ChatCapReason = "chat cap";

    /// <summary>
    /// A chat reply: at most the day's replies (a UTC day, counted from the outgoing rows:
    /// <see cref="WhatsAppSettings.ChatRepliesPerDay"/> for a linked contact, <see cref="WhatsAppSettings.ChatRepliesPerDayUnlinked"/>
    /// otherwise; a linked contact's counted across every number linked to its account), then one line that day saying what still works and nothing more for chat. The reply is written from
    /// the message, the day's chat so far (what the person wrote, and only the kinds of our replies, whose words are never
    /// kept), the account's first name and plan when linked, and the hymns a topic asks for.
    /// </summary>
    private async Task ChatAsync(WhatsAppMessage row, WhatsAppContact contact, string text, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var dayStart = now.Date;
        var cap = Math.Max(0, contact.UserId is null ? _settings.ChatRepliesPerDayUnlinked : _settings.ChatRepliesPerDay);
        // A linked number shares its account's day with the account's other numbers, so a second one does not double it.
        var numbers = contact.UserId is { } owner
            ? WhatsAppLimits.ContactsOf(_db, owner)
            : _db.WhatsAppContacts.Where(c => c.Id == contact.Id).Select(c => c.Id);
        var used = await _db.WhatsAppMessages.CountAsync(
            m => numbers.Contains(m.ContactId) && m.Direction == WhatsAppDirection.Out && m.CreatedAtUtc >= dayStart
                 && WhatsAppChatKinds.Replies.Contains(m.Type), ct);
        if (used >= cap)
        {
            var told = await _db.WhatsAppMessages.AnyAsync(
                m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out && m.CreatedAtUtc >= dayStart
                     && m.Type == WhatsAppChatKinds.Limit, ct);
            if (!told)
                await _reply.TextAsync(contact, WhatsAppReplies.ChatDayUsed, WhatsAppChatKinds.Limit, ct);
            row.Skip(now, ChatCapReason);
            return;
        }

        string? firstName = null;
        var pro = false;
        if (contact.UserId is { } userId)
        {
            var name = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
            firstName = name?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            pro = await ProStatus.IsProAsync(_db, _clock, userId, ct);
        }

        var ask = new WhatsAppChatAsk(
            text, await ChatHistoryAsync(row, contact, ct), contact.UserId is not null, firstName, pro,
            WhatsAppHymnTitles.ForTopic(text));

        // AI replies switched off from the console: the fixed replies in code answer instead.
        if (!_switches.ChatReplies)
        {
            Answered(row, await _reply.TextAsync(contact, WhatsAppChatRules.Reply(ask), WhatsAppChatKinds.Rules, ct));
            return;
        }
        if (_chat.UsesModel && row.WaMessageId is { } wamid)
            await _client.MarkReadAsync(wamid, typing: true, ct);
        var answer = await _chat.WriteAsync(ask, ct);
        Answered(row, await _reply.TextAsync(contact, answer.Text, answer.Kind, ct));
    }

    /// <summary>The past day's messages before this one, oldest first: their words, or what they sent; our replies by kind.</summary>
    private async Task<IReadOnlyList<WhatsAppChatLine>> ChatHistoryAsync(WhatsAppMessage row, WhatsAppContact contact, CancellationToken ct)
    {
        var since = row.CreatedAtUtc.AddHours(-24);
        var rows = await _db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.ContactId == contact.Id && m.Id != row.Id && m.CreatedAtUtc >= since && m.CreatedAtUtc <= row.CreatedAtUtc)
            .OrderByDescending(m => m.CreatedAtUtc)
            .Take(ChatHistoryLines)
            .Select(m => new { m.Direction, m.Type, m.Text, m.CreatedAtUtc })
            .ToListAsync(ct);
        return rows
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => m.Direction == WhatsAppDirection.In
                ? new WhatsAppChatLine(true, m.Type == "text" && !string.IsNullOrWhiteSpace(m.Text) ? m.Text! : Sent(m.Type))
                : new WhatsAppChatLine(false, Replied(m.Type)))
            .ToList();
    }

    private static string Sent(string type) => type switch
    {
        "audio" => "[sent a voice note or audio]",
        "image" => "[sent a photo]",
        "document" => "[sent a file]",
        "interactive" or "button" => "[tapped a button]",
        _ => "[sent a " + type + "]",
    };

    private static string Replied(string kind) => kind switch
    {
        "welcome" or "help" => "[sent the help menu]",
        "link" => "[sent a link to connect their account]",
        "hymn" => "[sent a hymn's page]",
        "hymn_pdf" => "[sent a hymn's PDF]",
        "writing" => "[said it is writing their music out]",
        "refused" => "[said it could not take that one]",
        "still_writing" => "[said it is still writing out their last one]",
        WhatsAppLimits.LinkRefusedKind => "[said their account could not be linked]",
        PartTrackKind => "[sent a carol part track]",
        WhatsAppPlayback.Kind => "[sent their sheet played as a voice note]",
        WhatsAppPlayback.LockedKind => "[said hearing it played is part of Pro]",
        WhatsAppChatKinds.Claude or WhatsAppChatKinds.Gemini or WhatsAppChatKinds.Rules => "[sent a chat reply]",
        WhatsAppChatKinds.Limit => "[said that was all the chat for today]",
        "slow_down" => "[asked them to slow down]",
        "thanks" => "[said you're welcome]",
        _ => "[sent a message: " + kind + "]",
    };

    public sealed record FoundHymn(string Slug, string Title, string FirstLine);

    private static readonly HashSet<string> QueryStop = ["the", "and", "for", "with", "hymn", "song", "solfa", "tonic", "please", "send", "you"];

    /// <summary>
    /// Up to three hymns or words pages (never a piece, which has no page) whose title or first line holds at least half
    /// of the query's words, so a chat line that merely shares one word with a title is not answered with a hymn.
    /// </summary>
    public static IReadOnlyList<FoundHymn> FindHymns(string query)
    {
        var catalogue = HymnCatalogue.Load();
        var words = Words(query).Where(w => w.Length >= 3 && !QueryStop.Contains(w)).Distinct().ToList();
        var found = new List<FoundHymn>();
        if (catalogue.Find(query, null, null, null, 10) is not JsonArray hits)
            return found;
        foreach (var hit in hits.OfType<JsonObject>())
        {
            var slug = (string?)hit["slug"] ?? "";
            var story = catalogue.Story(slug);
            var kind = story.IsSuccess ? (string?)story.Value["kind"] : null;
            if (kind is not ("hymn" or "words") || string.IsNullOrWhiteSpace((string?)hit["url"]))
                continue;
            var title = (string?)hit["title"] ?? slug;
            var firstLine = (string?)hit["firstLine"] ?? "";
            if (words.Count > 0)
            {
                var have = Words(title + " " + firstLine);
                var matched = words.Count(w => have.Any(h => h.StartsWith(w, StringComparison.Ordinal)));
                if (matched * 2 < words.Count)
                    continue;
            }
            found.Add(new FoundHymn(slug, title, firstLine));
            if (found.Count == 3)
                break;
        }
        return found;
    }

    private static List<string> Words(string text)
        => System.Text.RegularExpressions.Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToList();

    // ------------------------------------------------------------------ part tracks

    /// <summary>
    /// A carol's part track: found by name, allowed by the carol pack's own rule (<see cref="CarolAccess"/>: the free
    /// carol to anyone, every carol to Pro, a choir seat or the pack's owner; an unlinked contact is nobody's account),
    /// at most <see cref="WhatsAppSettings.PartTracksPerContactPerDay"/> a day (and <see cref="WhatsAppSettings.PartTracksPerAccountPerDay"/>
    /// for all the numbers linked to one account), rendered by the worker and sent as a voice
    /// note (an audio file when the worker answers MP3), then a line saying what it is.
    /// </summary>
    private async Task PartTrackAsync(WhatsAppMessage row, WhatsAppContact contact, WhatsAppIntent intent, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var query = intent.Query!;
        var voice = intent.Voice ?? WhatsAppRouter.AllVoices;
        if (WhatsAppCarols.Find(query) is not { } carol)
        {
            Answered(row, await _reply.TextAsync(contact,
                WhatsAppReplies.CarolNotFound(query, WhatsAppCarols.SuggestedTitles(), _settings.Site), "carol_none", ct));
            return;
        }

        if (carol.Slug != CarolCatalogue.FreeSlug
            && !CarolAccess.HasEveryCarol(await CarolAccess.ForAsync(_db, _clock, contact.UserId, ct)))
        {
            var link = contact.UserId is null ? IssueLink(contact) : null;
            await _reply.TextAsync(contact, WhatsAppReplies.CarolNeedsPack(carol.Title, _settings.Site, link), "carol_pack", ct);
            row.Fail(now, CarolErrors.PackRequired.Code);
            return;
        }

        var dayAgo = now.AddDays(-1);
        var today = await _db.WhatsAppMessages.CountAsync(
            m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out && m.Type == PartTrackKind && m.CreatedAtUtc >= dayAgo, ct);
        if (today >= Math.Max(1, _settings.PartTracksPerContactPerDay))
        {
            await _reply.TextAsync(contact, WhatsAppReplies.PartTracksDayUsed, "part_day_used", ct);
            row.Fail(now, WhatsAppLimits.PartTracksContactCode);
            return;
        }
        // ...and the account's, its numbers together, so a second number linked does not double them.
        if (contact.UserId is { } owner)
        {
            var numbers = WhatsAppLimits.ContactsOf(_db, owner);
            var account = await _db.WhatsAppMessages.CountAsync(
                m => numbers.Contains(m.ContactId) && m.Direction == WhatsAppDirection.Out && m.Type == PartTrackKind
                     && m.CreatedAtUtc >= dayAgo, ct);
            if (account >= Math.Max(1, _settings.PartTracksPerAccountPerDay))
            {
                await _reply.TextAsync(contact, WhatsAppReplies.PartTracksDayUsed, "part_day_used", ct);
                row.Fail(now, WhatsAppLimits.PartTracksAccountCode);
                return;
            }
        }

        // A track takes the worker a second or two: "typing…" meanwhile.
        if (row.WaMessageId is { } wamid)
            await _client.MarkReadAsync(wamid, typing: true, ct);
        var rendered = await _worker.RenderPartAsync(WhatsAppCarols.Request(carol, voice), ct);
        if (rendered.IsFailure)
        {
            await _reply.TextAsync(contact, WhatsAppReplies.PartTrackFailed, "part_failed", ct);
            row.Fail(now, rendered.Error.Code);
            return;
        }

        var audio = rendered.Value;
        var sent = await _reply.AudioAsync(contact, audio.Bytes, audio.ContentType, audio.IsVoiceNote, PartTrackKind, ct);
        Answered(row, sent);
        if (sent.IsFailure)
            return;
        var doh = KeyParser.Parse(carol.Key) is { IsSuccess: true } key ? key.Value.DohHeader() : "";
        var note = WhatsAppReplies.PartTrackNote(WhatsAppCarols.VoiceLabel(voice), voice == WhatsAppRouter.AllVoices, carol.Title, doh);
        var told = await _reply.TextAsync(contact, note, "part_note", ct);
        if (told.IsFailure)
            _logger.LogWarning("WhatsApp's part track note for {MessageId} did not go: {Code}.", row.Id, told.Error.Code);
    }

    // ------------------------------------------------------------------ the last sheet played back

    /// <summary>
    /// "play", "slow" or a voice's name: the number's last sheet (<see cref="WhatsAppPlayback.LastSheetAsync"/>) as a voice
    /// note, by the same rules as the one after a ready sheet; no sheet in the last week is said in a line. Refusals (the
    /// day's playbacks used, a render that failed) fail the row with their code for the console; the rest answer it.
    /// </summary>
    private async Task PlaybackAsync(WhatsAppMessage row, WhatsAppContact contact, WhatsAppIntent intent, CancellationToken ct)
    {
        // A reply to a sheet message plays that sheet's part; anything else plays the last sheet, as before.
        var sheet = await _playback.SheetForReplyAsync(contact, row.RepliedToWaMessageId, _sender, ct)
            ?? await _playback.LastSheetAsync(contact, _sender, ct);
        if (sheet is null)
        {
            Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.PlaybackNoSheet, WhatsAppPlayback.NoSheetKind, ct));
            return;
        }
        var (outcome, sent, code) = await _playback.SendAsync(
            contact, sheet, new WhatsAppPlaybackAsk(intent.Voice, intent.Slow), afterSheet: false, row.WaMessageId, ct);
        if (outcome is WhatsAppPlaybackOutcome.DayUsed or WhatsAppPlaybackOutcome.Failed)
            row.Fail(_clock.UtcNow, code ?? "PLAYBACK_FAILED");
        else
            Answered(row, sent);
    }

    // ------------------------------------------------------------------ practice reminders

    /// <summary>Reminders on, for a linked contact (they follow its account's practice); unlinked, the link first.</summary>
    private async Task RemindersOnAsync(WhatsAppMessage row, WhatsAppContact contact, CancellationToken ct)
    {
        if (contact.UserId is not { } userId)
        {
            Answered(row, await _reply.TextAsync(contact,
                WhatsAppReplies.LinkToContinue(WhatsAppReplies.RemindersNeedAccount, IssueLink(contact)), "link", ct));
            return;
        }
        var hour = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.PracticeReminderHour).FirstOrDefaultAsync(ct);
        contact.RemindersOn(_clock.UtcNow);
        Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.RemindersOn(PracticeReminderRules.HourOf(hour)), "reminders_on", ct));
    }

    // ------------------------------------------------------------------ transcriptions

    private async Task MediaJobAsync(WhatsAppMessage row, WhatsAppContact contact, WhatsAppIntent intent, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var linked = contact.UserId;
        if (intent.Kind == WhatsAppIntentKind.ScoreJob && linked is null)
        {
            // The website's anonymous preview reads recordings only.
            await _reply.TextAsync(contact, WhatsAppReplies.LinkToContinue(WhatsAppReplies.PagesNeedAccount, IssueLink(contact)), "link", ct);
            row.Fail(now, "PAGE_NEEDS_ACCOUNT");
            return;
        }
        if (string.IsNullOrWhiteSpace(row.MediaId))
        {
            Answered(row, await _reply.TextAsync(contact, WhatsAppReplies.Unsupported, "unsupported", ct));
            return;
        }
        if (await HeldBackAsync(row, contact, ct))
            return;

        if (row.WaMessageId is { } wamid)
            await _client.MarkReadAsync(wamid, typing: true, ct);

        var mime = (row.MimeType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        var max = intent.Kind == WhatsAppIntentKind.AudioJob
            ? linked is null ? PreviewLimits.MaxUploadBytes : MaxAudioBytes
            : mime == "application/pdf" ? MaxPdfBytes : MaxImageBytes;
        var media = await _client.DownloadMediaAsync(row.MediaId, max, ct);
        if (media.IsFailure)
        {
            var tooLarge = media.Error.Code == WhatsAppErrors.MediaTooLarge.Code;
            await _reply.TextAsync(contact, tooLarge ? WhatsAppReplies.TooLarge(max) : WhatsAppReplies.DownloadFailed, "media_failed", ct);
            row.Fail(now, media.Error.Code);
            return;
        }

        // What the bytes are, never what the sender's phone said they were: a recording goes on only as a recording and a
        // page only as a page, and a picture too large to draw is refused from its header. Downloaded once: a refusal here
        // fails the row rather than putting it back for another run.
        var bytes = media.Value.Bytes;
        var ext = WhatsAppMediaCheck.Sniff(bytes);
        var wanted = intent.Kind == WhatsAppIntentKind.AudioJob ? WhatsAppMediaCheck.AudioExtensions : WhatsAppMediaCheck.PageExtensions;
        if (ext is null || !wanted.Contains(ext))
        {
            await _reply.TextAsync(contact, WhatsAppReplies.Unsupported, "unsupported", ct);
            row.Fail(now, UnreadableMediaCode);
            return;
        }
        if (WhatsAppMediaCheck.ImageTooLarge(bytes, ext))
        {
            await _reply.TextAsync(contact, WhatsAppReplies.PictureTooLarge, "media_failed", ct);
            row.Fail(now, PictureTooLargeCode);
            return;
        }

        var fileName = "whatsapp-" + row.Id.ToString("N")[..8] + ext;
        var contentType = WhatsAppMediaCheck.MimeOf(ext);
        using var stream = new MemoryStream(bytes, writable: false);
        ActAs(contact);
        Result<string> submitted = linked is not null
            ? await _sender.Send(new SubmitTranscriptionCommand(
                stream, fileName, intent.Mode, null, null,
                ContentType: contentType, SizeBytes: bytes.Length,
                IdempotencyKey: IdempotencyKey(row), SolfaPage: intent.SolfaPage), ct)
            : await _sender.Send(new SubmitPreviewCommand(
                stream, fileName, Mode: intent.Mode, ContentType: contentType, SizeBytes: bytes.Length), ct);
        await SubmittedAsync(row, contact, submitted, ct);
    }

    private async Task LinkJobAsync(WhatsAppMessage row, WhatsAppContact contact, string url, CancellationToken ct)
    {
        if (await HeldBackAsync(row, contact, ct))
            return;
        if (row.WaMessageId is { } wamid)
            await _client.MarkReadAsync(wamid, typing: true, ct);
        ActAs(contact);
        Result<string> submitted = contact.UserId is not null
            ? await _sender.Send(new SubmitLinkTranscriptionCommand(url, Core.Enums.TranscriptionMode.Melody, null, null), ct)
            : await _sender.Send(new SubmitPreviewLinkCommand(url), ct);
        await SubmittedAsync(row, contact, submitted, ct);
    }

    /// <summary>
    /// The WhatsApp rules a transcription meets before anything is downloaded or sent (<see cref="WhatsAppLimits"/>): one
    /// running per contact, and an unlinked number's preview only while WhatsApp's previews for the day are not spent.
    /// Held back, the person is told in a line, the row fails with the rule's code and nothing is charged. True when held.
    /// </summary>
    private async Task<bool> HeldBackAsync(WhatsAppMessage row, WhatsAppContact contact, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        if (await WhatsAppLimits.StillWritingAsync(_db, contact, row.Id, now, ct))
        {
            await _reply.TextAsync(contact, WhatsAppReplies.StillWriting, "still_writing", ct);
            row.Fail(now, WhatsAppLimits.StillWritingCode);
            return true;
        }
        if (contact.UserId is null && await WhatsAppLimits.PreviewsBusyAsync(_db, _settings, now, ct))
        {
            await _reply.TextAsync(contact, WhatsAppReplies.LinkToContinue(WhatsAppReplies.PreviewsBusy, IssueLink(contact)), "link", ct);
            row.Fail(now, WhatsAppLimits.PreviewsBusyCode);
            return true;
        }
        return false;
    }

    private async Task SubmittedAsync(WhatsAppMessage row, WhatsAppContact contact, Result<string> submitted, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        if (submitted.IsSuccess)
        {
            row.WaitFor(submitted.Value, isPreview: contact.UserId is null, now);
            await _reply.TextAsync(contact, WhatsAppReplies.Writing, "writing", ct);
            return;
        }

        var error = submitted.Error;
        // The free try is spent (or this device has an account's jobs): the way on is an account.
        var reply = contact.UserId is null && error.Code == TranscriptionErrors.PreviewLimitReached.Code
            ? WhatsAppReplies.LinkToContinue(WhatsAppReplies.FreeTryUsed, IssueLink(contact))
            : error.Message; // every refusal is a plain sentence written for the person
        await _reply.TextAsync(contact, reply, "refused", ct);
        row.Fail(now, error.Code);
    }

    private string IssueLink(WhatsAppContact contact) => WhatsAppReplier.IssueLink(contact, _tokens, _settings, _clock.UtcNow);

    /// <summary>
    /// The submit commands read the caller off the acting identity while no request is in flight: the linked account,
    /// or nobody, on the contact's own device.
    /// </summary>
    private void ActAs(WhatsAppContact contact)
    {
        _acting.UserId = contact.UserId;
        _acting.DeviceId = DeviceOf(contact);
    }

    /// <summary>A redelivered or retried message is handed the job its first submit started, never a second.</summary>
    private static string? IdempotencyKey(WhatsAppMessage row)
        => row.WaMessageId is { } id ? "wa:" + id : null;

    /// <summary>A file whose bytes are not the recording or page it was sent as (or nothing we read).</summary>
    public const string UnreadableMediaCode = "WA_MEDIA_UNREADABLE";

    /// <summary>A picture whose header says it is too large to draw.</summary>
    public const string PictureTooLargeCode = "WA_PICTURE_TOO_LARGE";
}
