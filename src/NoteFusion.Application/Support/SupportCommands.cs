using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Support;

// Live support: a customer's thread (the chat widget on the website, the web app and the phone) and the admin console
// that answers it. A signed-in person is known by their account; a website visitor by a random key their browser keeps
// (sent as X-Support-Key; only its SHA-256 is stored). Every new message is told live: to the customer's open chat
// (IJobEvents key "support:{id}") and to the console (AdminLiveFeed "support"), and pushed to whoever is not looking.

/// <summary>
/// One message; <c>Automatic</c> is the assistant's (an answer while no one was in, a follow-up note), named
/// <see cref="SupportRules.AssistantName"/>. <c>Picture</c> is the size of the picture it carries (fetched apart, by the
/// message's id), and its <c>Body</c> may then be empty. <c>Seen</c>: the other side has read it (for a message from us,
/// the customer has had the chat open since; for the customer's, an admin has opened the thread since).
/// </summary>
public sealed record SupportMessageDto(
    Guid Id, bool FromAdmin, string? AdminName, string Body, DateTime CreatedAtUtc, bool Automatic = false, SupportPictureDto? Picture = null,
    bool Seen = false)
{
    /// <summary>The message as one line of words, a picture named: for Claude's transcript, an email, a push.</summary>
    public string Said => SupportPictureRules.Said(Body, Picture is not null);
}

/// <summary>
/// The customer's thread. <c>TeamOnline</c>: someone from the team used the console in the last few minutes;
/// <c>TeamLastSeenAtUtc</c>: the last time anyone from the team did (null before the first).
/// </summary>
public sealed record SupportThreadDto(
    Guid? ConversationId, bool Closed, IReadOnlyList<SupportMessageDto> Messages, bool TeamOnline = false, DateTime? TeamLastSeenAtUtc = null);

public sealed record AdminSupportRowDto(
    Guid Id, Guid? UserId, string Name, string? Email, string Source, string? LastMessage, bool LastFromAdmin,
    DateTime LastMessageAtUtc, bool Unread, bool Closed);

/// <summary>
/// One thread for the console. <c>CustomerOnline</c>: their chat is open and in sight now; <c>CustomerLastSeenAtUtc</c>:
/// the last time they had it open.
/// </summary>
public sealed record AdminSupportThreadDto(
    Guid Id, Guid? UserId, string Name, string? Email, string Source, string? Path, bool IsPro, string? Country,
    DateTime CreatedAtUtc, bool Closed, IReadOnlyList<SupportMessageDto> Messages,
    bool CustomerOnline = false, DateTime? CustomerLastSeenAtUtc = null);

public static class SupportErrors
{
    public static readonly Error NoCaller = Error.Validation(
        "SUPPORT_NO_CALLER", "Open the chat again to start a conversation.");

    public static readonly Error Empty = Error.Validation("SUPPORT_EMPTY", "Write a message first.");

    public static readonly Error TooFast = Error.Validation(
        "SUPPORT_TOO_FAST", "That's a lot of messages at once. Give us a moment to read them.");

    /// <summary>Too many website visitors started a chat in the last hour (<see cref="SupportRules.VisitorThreadsPerHour"/>).</summary>
    public static readonly Error Busy = Error.Validation(
        "SUPPORT_BUSY", "The chat is busy right now. Email hello@notefusion.studio, or try again in a little while.");

    public static readonly Error NotFound = Error.NotFound("SUPPORT_NOT_FOUND", "That conversation is gone.");

    public static readonly Error PictureType = Error.Validation(
        "SUPPORT_PICTURE_TYPE", "Send a photo or screenshot as a JPEG, PNG or WebP picture.");

    public static readonly Error PictureTooLarge = Error.Validation(
        "SUPPORT_PICTURE_TOO_LARGE", "That picture is over 5 MB. Send a smaller one, or a screenshot of the part that matters.");

    /// <summary>A customer's pictures for the day (<see cref="SupportPictureRules.PerCustomerPerDay"/>).</summary>
    public static readonly Error PictureLimit = Error.Validation(
        "SUPPORT_PICTURE_LIMIT", "That's all the pictures for today. Tell us in words, and we'll ask if we need to see more.");

    /// <summary>Website visitors' pictures for the day, in all (<see cref="SupportPictureRules.VisitorsPerDay"/>).</summary>
    public static readonly Error PictureBusy = Error.Validation(
        "SUPPORT_PICTURE_BUSY", "Pictures can't be sent right now. Tell us in words, or sign in and send it from your account.");

    public static readonly Error PictureNotFound = Error.NotFound("SUPPORT_PICTURE_NOT_FOUND", "That picture is gone.");

    /// <summary>The file store is off or did not answer: nothing was sent.</summary>
    public static readonly Error PictureUnavailable = Error.Failure(
        "SUPPORT_PICTURE_UNAVAILABLE", "Pictures can't be sent right now. Tell us in words, or try again in a little while.");
}

public static class SupportRules
{
    /// <summary>A customer's messages in <see cref="BurstWindow"/> before the next is refused (a script, not a person).</summary>
    public const int BurstLimit = 15;

    /// <summary>
    /// New chats from website visitors in an hour, in all. A visitor is only a key the browser made up, so a script
    /// can be as many visitors as it likes; each new thread pushes the admins and has the assistant read it. Past
    /// this a visitor is told the chat is busy. An account's thread is never counted or refused.
    /// </summary>
    public const int VisitorThreadsPerHour = 30;
    public static readonly TimeSpan BurstWindow = TimeSpan.FromMinutes(5);

    /// <summary>A thread shows its newest this many messages.</summary>
    public const int ThreadLength = 200;

    /// <summary>Admins are pushed at most this often for one thread's run of messages.</summary>
    public static readonly TimeSpan AdminPushQuiet = TimeSpan.FromMinutes(2);

    /// <summary>The key a visitor's browser makes: 32 random bytes as base64url, 43 characters; anything far off is not one.</summary>
    public const int MinKeyLength = 20, MaxKeyLength = 128;

    public static string EventKey(Guid conversationId) => $"support:{conversationId}";

    /// <summary>The name the assistant's messages carry, so a customer always knows a person did not write them.</summary>
    public const string AssistantName = "NoteFusion assistant";

    /// <summary>The ask that puts support-writer.md in its "answer by yourself" mode.</summary>
    public const string AnswerAlone = "Mode: answer by yourself. Your answer goes to the customer now.";

    /// <summary>The assistant's words when it hands a thread to a person and Claude gave none of its own.</summary>
    public const string PersonWillReply = "Thanks for your message. Someone from the team will look at this and reply here.";

    /// <summary>The ask that puts support-writer.md in its "is it still open" mode.</summary>
    public const string StillOpen = "Mode: still open? The customer has not written since our last answer.";

    /// <summary>
    /// Tells everyone of an answer from our side: the thread's own stream and the console live, and the customer's phone
    /// (an account's) and web app when their chat is not open.
    /// </summary>
    public static async Task TellCustomerAsync(
        IJobEvents events, IPushSender push, IWebPushSender webPush, SupportConversation conversation, string title, string body, CancellationToken ct)
    {
        var key = EventKey(conversation.Id);
        var looking = events.IsWatched(key);
        events.Publish(key, new JobEvent(SupportEvents.Message));
        AdminLiveFeed.Tell(events, SupportEvents.ConsoleFeed);
        if (looking || conversation.UserId is not { } userId)
            return;
        var line = body.Length <= 140 ? body : body[..137] + "…";
        await push.SendAsync([userId], new PushMessage(
            title, line, new Dictionary<string, string> { ["screen"] = "SupportChat" }, Sound: "default"), ct);
        await webPush.SendAsync(userId, new WebPushNotification(title, line, "nf-support", "/app?support=1", "support"), ct);
    }

    public static string? HashKey(string? key)
        => key is { Length: >= MinKeyLength and <= MaxKeyLength } ? AdminPhoneLockRules.Hash(key.Trim()) : null;

    /// <summary>The thread, each message marked <c>Seen</c> by the conversation's read stamps.</summary>
    public static Task<List<SupportMessageDto>> ThreadAsync(IApplicationDbContext db, SupportConversation conversation, CancellationToken ct)
        => ThreadAsync(db, conversation.Id, ct, conversation.CustomerReadAtUtc, conversation.AdminReadAtUtc);

    public static async Task<List<SupportMessageDto>> ThreadAsync(
        IApplicationDbContext db, Guid conversationId, CancellationToken ct, DateTime? customerReadAt = null, DateTime? adminReadAt = null)
    {
        var rows = await db.SupportMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .OrderByDescending(m => m.CreatedAtUtc).Take(ThreadLength)
            .Select(m => new
            {
                m.Id, m.AdminId, m.Automatic, m.Body, m.CreatedAtUtc, m.PictureWidth, m.PictureHeight,
                Admin = db.Users.Where(u => u.Id == m.AdminId).Select(u => u.FullName).FirstOrDefault(),
            })
            .ToListAsync(ct);
        // Admins sign with their first name only; the assistant as itself.
        return rows.OrderBy(m => m.CreatedAtUtc)
            .Select(m => new SupportMessageDto(
                m.Id, m.AdminId != null || m.Automatic, m.Automatic ? AssistantName : m.Admin?.Split(' ')[0], m.Body, m.CreatedAtUtc, m.Automatic,
                PictureOf(m.PictureWidth, m.PictureHeight),
                (m.AdminId != null || m.Automatic ? customerReadAt : adminReadAt) is { } readAt && readAt >= m.CreatedAtUtc))
            .ToList();
    }

    /// <summary>A minute's grace: someone who used the console this recently is still there.</summary>
    public static readonly TimeSpan TeamOnlineWithin = TimeSpan.FromMinutes(5);

    /// <summary>When anyone from the team was last seen (the console's own calls keep it fresh), and whether that is now.</summary>
    public static async Task<(bool Online, DateTime? LastSeen)> TeamPresenceAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var last = await db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.IsActive)
            .MaxAsync(u => u.LastSeenAtUtc, ct);
        return (last is { } at && now - at <= TeamOnlineWithin, last);
    }

    public static SupportPictureDto? PictureOf(int? width, int? height)
        => width is { } w && height is { } h ? new SupportPictureDto(w, h) : null;

    /// <summary>The DTO of a message just written (its sender's side: no admin name to read).</summary>
    public static SupportMessageDto Dto(SupportMessage m, string? adminName = null)
        => new(m.Id, m.FromAdmin, adminName, m.Body, m.CreatedAtUtc, m.Automatic, PictureOf(m.PictureWidth, m.PictureHeight));

    /// <summary>
    /// The message to keep for words and an optional picture: the picture checked and made afresh first (it is refused
    /// for what it is, whoever sent it), then the message and the picture's row added to <paramref name="db"/> unsaved.
    /// </summary>
    internal static async Task<Result<SupportMessage>> AddAsync(
        IApplicationDbContext db, ISupportPictureMaker pictures, ISupportPictureStore store, SupportConversation conversation, Guid? adminId,
        string? body, byte[]? upload, DateTime now, CancellationToken ct)
    {
        var conversationId = conversation.Id;
        if (upload is null)
        {
            if (SupportMessage.Create(conversationId, adminId, body, now) is not { } words)
                return SupportErrors.Empty;
            db.SupportMessages.Add(words);
            return words;
        }

        if (upload.Length > SupportPictureRules.MaxUploadBytes)
            return SupportErrors.PictureTooLarge;
        if (!SupportPictureRules.LooksLikeAllowedPicture(upload))
            return SupportErrors.PictureType;
        var made = await pictures.MakeAsync(upload, ct);
        if (made.IsFailure)
            return made.Error;

        var stored = await store.SaveAsync(SupportPictureRules.FolderOf(conversation), made.Value.Jpeg, ct);
        if (stored.IsFailure)
            return stored.Error;
        var message = SupportMessage.WithPicture(conversationId, adminId, body, stored.Value, made.Value.Width, made.Value.Height, now);
        db.SupportMessages.Add(message);
        return message;
    }

    /// <summary>Saves a new message; a picture stored for it is deleted again when the save fails, so no file is left unnamed.</summary>
    internal static async Task SaveAsync(IApplicationDbContext db, ISupportPictureStore store, SupportMessage message, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch when (message.PictureKey is { } key)
        {
            await store.DeleteAsync([key], CancellationToken.None);
            throw;
        }
    }
}

// ── The customer's side ──────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The caller's thread (an account's, or the visitor key's), newest 200. <paramref name="MarkRead"/>: the customer is looking
/// at it (the chat open and in sight), so it is marked read, and the console told when that made our answers "Seen"; a
/// look from a closed chat (the button's unread dot) or a hidden tab marks nothing. Empty when there is none.
/// </summary>
public sealed record GetSupportThreadQuery(string? VisitorKey, bool MarkRead = true) : IRequest<Result<SupportThreadDto>>;

public sealed class GetSupportThreadQueryHandler : IRequestHandler<GetSupportThreadQuery, Result<SupportThreadDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents? _events;

    public GetSupportThreadQueryHandler(IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IJobEvents? events = null)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _events = events;
    }

    public async Task<Result<SupportThreadDto>> Handle(GetSupportThreadQuery request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var conversation = await SupportCaller.FindAsync(_db, _caller.UserId, request.VisitorKey, ct);
        var (teamOnline, teamLastSeen) = await SupportRules.TeamPresenceAsync(_db, now, ct);
        if (conversation is null)
            return new SupportThreadDto(null, false, [], teamOnline, teamLastSeen);
        if (request.MarkRead)
        {
            var readBefore = conversation.CustomerReadAtUtc;
            var newsFromUs = await _db.SupportMessages.AnyAsync(
                m => m.ConversationId == conversation.Id && (m.AdminId != null || m.Automatic)
                     && (readBefore == null || m.CreatedAtUtc > readBefore), ct);
            conversation.ReadByCustomer(now);
            await _db.SaveChangesAsync(ct);
            // Our answers turned "Seen": the console's open thread reads again.
            if (newsFromUs && _events is not null)
                AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);
        }
        return new SupportThreadDto(
            conversation.Id, conversation.IsClosed, await SupportRules.ThreadAsync(_db, conversation, ct), teamOnline, teamLastSeen);
    }
}

/// <summary>
/// A customer's message: starts their thread or adds to it (and opens it again if it was closed), tells the console
/// live, and pushes the admins unless they have been told about this thread in the last two minutes.
/// </summary>
public sealed record SendSupportMessageCommand(
    string? Body, string? VisitorKey, string Source, string? Path = null, string? Name = null, string? Email = null,
    byte[]? Picture = null)
    : IRequest<Result<SupportMessageDto>>;

public sealed class SendSupportMessageCommandHandler : IRequestHandler<SendSupportMessageCommand, Result<SupportMessageDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;
    private readonly IPushSender _push;
    private readonly IWebPushSender _webPush;
    private readonly ISupportPictureMaker _pictures;
    private readonly ISupportPictureStore _store;

    public SendSupportMessageCommandHandler(
        IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IJobEvents events, IPushSender push, IWebPushSender webPush,
        ISupportPictureMaker pictures, ISupportPictureStore store)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _events = events;
        _push = push;
        _webPush = webPush;
        _pictures = pictures;
        _store = store;
    }

    public async Task<Result<SupportMessageDto>> Handle(SendSupportMessageCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        if (string.IsNullOrWhiteSpace(request.Body) && request.Picture is null)
            return SupportErrors.Empty;

        var conversation = await SupportCaller.FindAsync(_db, _caller.UserId, request.VisitorKey, ct);
        if (conversation is null)
        {
            if (_caller.UserId is { } userId)
                conversation = SupportConversation.ForAccount(userId, now);
            else if (SupportRules.HashKey(request.VisitorKey) is { } hash)
            {
                var hourAgo = now.AddHours(-1);
                if (await _db.SupportConversations.CountAsync(c => c.UserId == null && c.CreatedAtUtc > hourAgo, ct)
                    >= SupportRules.VisitorThreadsPerHour)
                    return SupportErrors.Busy;
                conversation = SupportConversation.ForVisitor(hash, now);
            }
            else
                return SupportErrors.NoCaller;
            _db.SupportConversations.Add(conversation);
        }
        else
        {
            var since = now - SupportRules.BurstWindow;
            var recent = await _db.SupportMessages.CountAsync(
                m => m.ConversationId == conversation.Id && m.AdminId == null && !m.Automatic && m.CreatedAtUtc > since, ct);
            if (recent >= SupportRules.BurstLimit)
                return SupportErrors.TooFast;
        }

        // A picture's limits are counted before it is decoded, so a refused one costs nothing.
        if (request.Picture is not null)
        {
            var dayAgo = now.AddDays(-1);
            var customerPictures = _db.SupportMessages
                .Where(m => m.PictureKey != null && m.AdminId == null && !m.Automatic && m.CreatedAtUtc > dayAgo);
            if (await customerPictures.CountAsync(m => m.ConversationId == conversation.Id, ct) >= SupportPictureRules.PerCustomerPerDay)
                return SupportErrors.PictureLimit;
            if (conversation.UserId is null
                && await customerPictures.CountAsync(
                    m => _db.SupportConversations.Any(c => c.Id == m.ConversationId && c.UserId == null), ct) >= SupportPictureRules.VisitorsPerDay)
                return SupportErrors.PictureBusy;
        }

        var lastToldAt = conversation.LastCustomerMessageAtUtc;
        var adminHadRead = !conversation.UnreadByAdmin;
        var added = await SupportRules.AddAsync(_db, _pictures, _store, conversation, null, request.Body, request.Picture, now, ct);
        if (added.IsFailure)
            return added.Error;
        var message = added.Value;
        conversation.CustomerWrote(request.Source, request.Path, request.Name, request.Email, now);
        await SupportRules.SaveAsync(_db, _store, message, ct);

        _events.Publish(SupportRules.EventKey(conversation.Id), new JobEvent(SupportEvents.Message));
        AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);

        // A run of messages is one push: a new thread, or one the admins had read, or a pause of two minutes.
        if (lastToldAt is null || adminHadRead || now - lastToldAt >= SupportRules.AdminPushQuiet)
            await TellAdminsAsync(conversation, SupportPictureRules.Said(message.Body, message.HasPicture), ct);

        return SupportRules.Dto(message);
    }

    private async Task TellAdminsAsync(SupportConversation conversation, string body, CancellationToken ct)
    {
        var who = conversation.UserId is { } userId
            ? await _db.Users.Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            : conversation.Name;
        var title = $"Support · {(string.IsNullOrWhiteSpace(who) ? "A visitor" : who!.Trim())}";
        var line = body.Length <= 120 ? body : body[..117] + "…";

        await AdminConsolePush.SendToAdminsAsync(_db, _webPush,
            new WebPushNotification(title, line, $"nf-support-{conversation.Id}", $"/support?c={conversation.Id}", "support"), ct);

        var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
        if (phones.Count > 0)
            await _push.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                title, line,
                new Dictionary<string, string> { ["screen"] = "AdminSupport", ["conversationId"] = conversation.Id.ToString() },
                Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: 3600), ct);
    }
}

public static class SupportEvents
{
    /// <summary>The customer's chat: a new message (theirs from another device, or an answer); it asks for the thread.</summary>
    public const string Message = "message";

    /// <summary>The console's live feed: a support thread changed.</summary>
    public const string ConsoleFeed = "support";

    /// <summary>The customer's chat: an admin opened the thread, so their messages are "Seen"; it asks for the thread.</summary>
    public const string Read = "read";

    /// <summary>
    /// Someone is typing: on the customer's chat, our side (<c>{ name }</c>: an admin's first name, or the assistant's);
    /// on the console's feed, a customer (<c>{ conversationId }</c>). Shown for <see cref="SupportTyping.ShownFor"/> unless
    /// said again, and cleared by the message that follows.
    /// </summary>
    public const string Typing = "typing";

    /// <summary>The console's feed event for a customer typing (its own name, so the feed's other followers ignore it).</summary>
    public const string ConsoleTyping = "support-typing";
}

internal static class SupportCaller
{
    /// <summary>The caller's thread: the account's when signed in, else the visitor key's; null when there is none yet.</summary>
    public static async Task<SupportConversation?> FindAsync(IApplicationDbContext db, Guid? userId, string? visitorKey, CancellationToken ct)
    {
        if (userId is { } id)
            return await db.SupportConversations.FirstOrDefaultAsync(c => c.UserId == id, ct);
        return SupportRules.HashKey(visitorKey) is { } hash
            ? await db.SupportConversations.FirstOrDefaultAsync(c => c.VisitorKeyHash == hash, ct)
            : null;
    }
}

// ── The console's side ───────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The support inbox: open threads first by their last message (unread first among them), then closed ones.</summary>
public sealed record GetSupportInboxQuery(bool IncludeClosed = true, int Take = 100) : IRequest<Result<IReadOnlyList<AdminSupportRowDto>>>;

public sealed class GetSupportInboxQueryHandler : IRequestHandler<GetSupportInboxQuery, Result<IReadOnlyList<AdminSupportRowDto>>>
{
    private readonly IApplicationDbContext _db;

    public GetSupportInboxQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<AdminSupportRowDto>>> Handle(GetSupportInboxQuery request, CancellationToken ct)
    {
        var rows = await _db.SupportConversations.AsNoTracking()
            .Where(c => request.IncludeClosed || c.ClosedAtUtc == null)
            .OrderByDescending(c => c.LastMessageAtUtc)
            .Take(Math.Clamp(request.Take, 1, 500))
            .Select(c => new
            {
                c.Id, c.UserId, c.Name, c.Email, c.Source, c.LastMessageAtUtc, c.LastCustomerMessageAtUtc, c.AdminReadAtUtc, c.ClosedAtUtc,
                Account = _db.Users.Where(u => u.Id == c.UserId).Select(u => new { u.FullName, u.Email }).FirstOrDefault(),
                Last = _db.SupportMessages.Where(m => m.ConversationId == c.Id).OrderByDescending(m => m.CreatedAtUtc)
                    .Select(m => new { m.Body, FromUs = m.AdminId != null || m.Automatic, Picture = m.PictureWidth != null }).FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows
            .Select(r => new AdminSupportRowDto(
                r.Id, r.UserId, r.Account?.FullName ?? r.Name ?? "Visitor", r.Account?.Email ?? r.Email, r.Source,
                r.Last is { } last ? SupportPictureRules.Said(last.Body, last.Picture) : null, r.Last?.FromUs == true, r.LastMessageAtUtc,
                r.LastCustomerMessageAtUtc is { } at && (r.AdminReadAtUtc is null || r.AdminReadAtUtc < at),
                r.ClosedAtUtc != null))
            .OrderBy(r => r.Closed).ThenByDescending(r => r.Unread).ThenByDescending(r => r.LastMessageAtUtc)
            .ToList();
    }
}

/// <summary>Threads with something no admin has read: the console's nav badge.</summary>
public sealed record GetSupportUnreadQuery : IRequest<Result<int>>;

public sealed class GetSupportUnreadQueryHandler : IRequestHandler<GetSupportUnreadQuery, Result<int>>
{
    private readonly IApplicationDbContext _db;

    public GetSupportUnreadQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<int>> Handle(GetSupportUnreadQuery request, CancellationToken ct)
        => await _db.SupportConversations.CountAsync(
            c => c.LastCustomerMessageAtUtc != null && (c.AdminReadAtUtc == null || c.AdminReadAtUtc < c.LastCustomerMessageAtUtc), ct);
}

/// <summary>One thread for the console, with who it is; opening it marks it read.</summary>
public sealed record GetSupportConversationQuery(Guid Id) : IRequest<Result<AdminSupportThreadDto>>;

public sealed class GetSupportConversationQueryHandler : IRequestHandler<GetSupportConversationQuery, Result<AdminSupportThreadDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;

    public GetSupportConversationQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, IJobEvents events)
    {
        _db = db;
        _clock = clock;
        _events = events;
    }

    public async Task<Result<AdminSupportThreadDto>> Handle(GetSupportConversationQuery request, CancellationToken ct)
    {
        var c = await _db.SupportConversations.FirstOrDefaultAsync(x => x.Id == request.Id, ct);
        if (c is null)
            return SupportErrors.NotFound;
        if (c.UnreadByAdmin)
        {
            c.ReadByAdmin(_clock.UtcNow);
            await _db.SaveChangesAsync(ct);
            AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);   // the other consoles' badges
            _events.Publish(SupportRules.EventKey(c.Id), new JobEvent(SupportEvents.Read));   // their messages turned "Seen"
        }

        var account = c.UserId is { } userId
            ? await _db.Users.Where(u => u.Id == userId).Select(u => new { u.FullName, u.Email, u.Country }).FirstOrDefaultAsync(ct)
            : null;
        var isPro = c.UserId is { } id && await Common.ProStatus.IsProAsync(_db, _clock, id, ct);
        return new AdminSupportThreadDto(
            c.Id, c.UserId, account?.FullName ?? c.Name ?? "Visitor", account?.Email ?? c.Email, c.Source, c.Path, isPro,
            account?.Country, c.CreatedAtUtc, c.IsClosed, await SupportRules.ThreadAsync(_db, c, ct),
            _events.IsLooking(SupportRules.EventKey(c.Id)), c.CustomerSeenAtUtc);
    }
}

/// <summary>An admin's answer: told live to the customer's open chat, and pushed to their phone and web app when it is not open.</summary>
public sealed record ReplySupportCommand(Guid Id, string? Body, byte[]? Picture = null) : IRequest<Result<SupportMessageDto>>;

public sealed class ReplySupportCommandHandler : IRequestHandler<ReplySupportCommand, Result<SupportMessageDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;
    private readonly IPushSender _push;
    private readonly IWebPushSender _webPush;
    private readonly ISupportPictureMaker _pictures;
    private readonly ISupportPictureStore _store;

    public ReplySupportCommandHandler(
        IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IJobEvents events, IPushSender push, IWebPushSender webPush,
        ISupportPictureMaker pictures, ISupportPictureStore store)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _events = events;
        _push = push;
        _webPush = webPush;
        _pictures = pictures;
        _store = store;
    }

    public async Task<Result<SupportMessageDto>> Handle(ReplySupportCommand request, CancellationToken ct)
    {
        if (_caller.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        var conversation = await _db.SupportConversations.FirstOrDefaultAsync(c => c.Id == request.Id, ct);
        if (conversation is null)
            return SupportErrors.NotFound;
        var now = _clock.UtcNow;
        var added = await SupportRules.AddAsync(_db, _pictures, _store, conversation, adminId, request.Body, request.Picture, now, ct);
        if (added.IsFailure)
            return added.Error;
        var message = added.Value;
        conversation.AdminWrote(now);
        conversation.Reopen();
        await SupportRules.SaveAsync(_db, _store, message, ct);

        var adminName = await _db.Users.Where(u => u.Id == adminId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var first = adminName?.Split(' ')[0];
        var title = string.IsNullOrWhiteSpace(first) ? "NoteFusion support" : $"{first} from NoteFusion";
        await SupportRules.TellCustomerAsync(_events, _push, _webPush, conversation, title, SupportPictureRules.Said(message.Body, message.HasPicture), ct);
        return SupportRules.Dto(message, first);
    }
}

/// <summary>Closes or reopens a thread (the customer writing opens it again by itself).</summary>
public sealed record SetSupportClosedCommand(Guid Id, bool Closed) : IRequest<Result>;

public sealed class SetSupportClosedCommandHandler : IRequestHandler<SetSupportClosedCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;

    public SetSupportClosedCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, IJobEvents events)
    {
        _db = db;
        _clock = clock;
        _events = events;
    }

    public async Task<Result> Handle(SetSupportClosedCommand request, CancellationToken ct)
    {
        var conversation = await _db.SupportConversations.FirstOrDefaultAsync(c => c.Id == request.Id, ct);
        if (conversation is null)
            return SupportErrors.NotFound;
        if (request.Closed)
            conversation.Close(_clock.UtcNow);
        else
            conversation.Reopen();
        await _db.SaveChangesAsync(ct);
        AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);
        return Result.Success();
    }
}

/// <summary>
/// How quickly customers are answered, for the chat's "We typically reply in …": the median wait, in minutes, from the
/// first customer message after an answer (or the thread's start) to the next answer, over the last
/// <see cref="WindowDays"/> days. Null until <see cref="MinimumAnswered"/> waits have been answered.
/// </summary>
public sealed record SupportInfoDto(int? TypicalReplyMinutes, int Answered);

public sealed record GetSupportInfoQuery : IRequest<Result<SupportInfoDto>>
{
    public const int WindowDays = 60;
    public const int MinimumAnswered = 5;
}

public sealed class GetSupportInfoQueryHandler : IRequestHandler<GetSupportInfoQuery, Result<SupportInfoDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;

    public GetSupportInfoQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<SupportInfoDto>> Handle(GetSupportInfoQuery request, CancellationToken ct)
    {
        var since = _clock.UtcNow.AddDays(-GetSupportInfoQuery.WindowDays);
        var messages = await _db.SupportMessages.AsNoTracking()
            // A person's answers only: the assistant's would make the typical wait look shorter than a person's.
            .Where(m => m.CreatedAtUtc >= since && !m.Automatic)
            .Select(m => new { m.ConversationId, FromAdmin = m.AdminId != null, m.CreatedAtUtc })
            .ToListAsync(ct);

        var waits = new List<double>();
        foreach (var thread in messages.GroupBy(m => m.ConversationId))
        {
            DateTime? waitingSince = null;
            foreach (var m in thread.OrderBy(m => m.CreatedAtUtc))
            {
                if (!m.FromAdmin)
                    waitingSince ??= m.CreatedAtUtc;
                else if (waitingSince is { } start)
                {
                    waits.Add((m.CreatedAtUtc - start).TotalMinutes);
                    waitingSince = null;
                }
            }
        }

        if (waits.Count < GetSupportInfoQuery.MinimumAnswered)
            return new SupportInfoDto(null, waits.Count);
        waits.Sort();
        var middle = waits.Count / 2;
        var median = waits.Count % 2 == 1 ? waits[middle] : (waits[middle - 1] + waits[middle]) / 2;
        return new SupportInfoDto((int)Math.Ceiling(median), waits.Count);
    }
}
