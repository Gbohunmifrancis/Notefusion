using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// What the account's page says of WhatsApp: whether a number is linked, shown masked, and since when. After a link is
/// opened, nothing is linked yet: <see cref="ConfirmCode"/> is the code the person sends from that number (by
/// <see cref="ConfirmUrl"/>, the chat with it typed) before <see cref="ConfirmByUtc"/> to finish, and
/// <see cref="Replaces"/> is the number it will take the place of (one number an account), masked. <see cref="LastChange"/>
/// is the account's latest change to its link, which each client shows once; <see cref="ChatUrl"/> opens the chat.
/// <see cref="Available"/>: WhatsApp is set up, so the app and the web show their WhatsApp row and Connect can work.
/// </summary>
public sealed record WhatsAppLinkDto(
    bool Linked, string? Number, DateTime? LinkedAtUtc,
    string? ConfirmCode = null, string? ConfirmUrl = null, DateTime? ConfirmByUtc = null,
    string? Replaces = null, WhatsAppLinkChangeDto? LastChange = null, string? ChatUrl = null, bool Available = false);

/// <summary>
/// A change to the account's WhatsApp link: <see cref="Kind"/> "connected", "disconnected" or "replaced";
/// <see cref="Number"/> the number linked now (or the one let go), <see cref="PreviousNumber"/> the one a replacement
/// took the place of, both masked; <see cref="By"/> "app", "chat" or "admin".
/// </summary>
public sealed record WhatsAppLinkChangeDto(string Kind, DateTime AtUtc, string Number, string? PreviousNumber, string By)
{
    public static WhatsAppLinkChangeDto From(WhatsAppLinkChange change)
        => new(change.Kind.ToString().ToLowerInvariant(), DateTime.SpecifyKind(change.AtUtc, DateTimeKind.Utc), change.Number,
            change.PreviousNumber, change.By.ToString().ToLowerInvariant());
}

/// <summary>
/// Opens the WhatsApp link that was sent <paramref name="Token"/> (the <c>?wa=</c> link from the chat) for the signed-in
/// account. It does not link yet: the link may have been forwarded, and whoever opens it must also hold the number. So
/// the account is put waiting on the contact (<see cref="WhatsAppContact.AwaitLink"/>) and handed a 6-digit code to send
/// from that number within ten minutes (<see cref="ProcessWhatsAppInboxCommand"/> links them when it comes, one try). The
/// link opens once and for a day; a contact linked to someone else is refused, and so is one past
/// <see cref="WhatsAppLimits.LinkRefusalAsync"/> (the account's numbers, a number's moves). The contact is told in the
/// chat, while its window is open, that a code is on its way to them; never whose account it is.
/// </summary>
public sealed record LinkWhatsAppCommand(string Token) : IRequest<Result<WhatsAppLinkDto>>;

public sealed class LinkWhatsAppCommandHandler : IRequestHandler<LinkWhatsAppCommand, Result<WhatsAppLinkDto>>
{
    /// <summary>The outgoing row's kind for the line asking the number for the website's code.</summary>
    public const string CodeAskedKind = "link_code_asked";

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IWhatsAppClient _client;
    private readonly ISecureTokenGenerator _tokens;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<LinkWhatsAppCommandHandler> _logger;

    public LinkWhatsAppCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IWhatsAppClient client,
        ISecureTokenGenerator tokens, WhatsAppSettings settings, ILogger<LinkWhatsAppCommandHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _client = client;
        _tokens = tokens;
        _settings = settings;
        _logger = logger;
    }

    public async Task<Result<WhatsAppLinkDto>> Handle(LinkWhatsAppCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        var token = (request.Token ?? string.Empty).Trim();
        if (token.Length is 0 or > 200)
            return WhatsAppErrors.LinkInvalid;

        var now = _clock.UtcNow;
        var hash = WhatsAppReplier.HashToken(token);
        var contact = await _db.WhatsAppContacts.FirstOrDefaultAsync(c => c.LinkTokenHash == hash, ct);
        if (contact is null || !contact.CanLink(hash, now))
            return WhatsAppErrors.LinkInvalid;
        if (contact.UserId is { } other && other != userId)
            return WhatsAppErrors.LinkTaken;
        if (contact.UserId == userId)
            return WhatsAppAccount.Describe(contact);

        // An account has its few numbers, and a number does not hop between accounts (WhatsAppLimits). The token is not
        // spent, so the same link works once the account has made room.
        if (await WhatsAppLimits.LinkRefusalAsync(_db, _settings, contact, userId, now, ct) is { } refused)
        {
            await TellAsync(contact, refused.Message, WhatsAppLimits.LinkRefusedKind, now, ct);
            return refused;
        }

        var code = _tokens.GenerateNumericCode(WhatsAppLinkCode.Digits);
        contact.AwaitLink(userId, WhatsAppLinkCode.Hash(contact, code), now);
        await _db.SaveChangesAsync(ct);

        // One number an account: the code, once sent, puts this number in the place of the one the account has.
        string? replaces = null;
        if (WhatsAppLinks.Replaces(_settings))
        {
            var current = await _db.WhatsAppContacts.AsNoTracking()
                .Where(c => c.UserId == userId && c.Id != contact.Id)
                .OrderByDescending(c => c.LinkedAtUtc)
                .FirstOrDefaultAsync(ct);
            replaces = current is null ? null : WhatsAppAccount.Masked(current);
        }

        await TellAsync(contact, WhatsAppReplies.SendLinkCode, CodeAskedKind, now, ct);
        return WhatsAppAccount.Describe(contact) with
        {
            ConfirmCode = code,
            ConfirmUrl = WhatsAppLinkCode.ChatWith(_settings, code),
            ConfirmByUtc = contact.PendingLinkExpiresAtUtc,
            Replaces = replaces,
        };
    }

    private async Task TellAsync(WhatsAppContact contact, string text, string kind, DateTime now, CancellationToken ct)
    {
        if (!_settings.Ready || !contact.InWindow(now) || contact.OptedOut || contact.Blocked)
            return;
        var reply = new WhatsAppReplier(_db, _client, _clock);
        var sent = await reply.TextAsync(contact, text, kind, ct);
        if (sent.IsFailure)
            _logger.LogWarning("A WhatsApp link's {Kind} line did not go: {Code}.", kind, sent.Error.Code);
        else
            await _db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Connect WhatsApp from the signed-in account (the app's Settings, the web's Account): a 6-digit code for this account,
/// live <see cref="WhatsAppContact.PendingLinkLifetime"/>, kept only as its hash (<see cref="WhatsAppLinkCode.StartHash"/>);
/// the number that sends "link 123456" in that time is linked to the account (<c>ProcessWhatsAppInboxCommand</c>). A new
/// code replaces the account's last; at most <see cref="WhatsAppLinkCode.StartsPerHour"/> an hour; no two live codes alike.
/// </summary>
public sealed record StartWhatsAppLinkCommand : IRequest<Result<WhatsAppLinkDto>>;

public sealed class StartWhatsAppLinkCommandHandler : IRequestHandler<StartWhatsAppLinkCommand, Result<WhatsAppLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly ISecureTokenGenerator _tokens;
    private readonly WhatsAppSettings _settings;

    public StartWhatsAppLinkCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, ISecureTokenGenerator tokens, WhatsAppSettings settings)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _tokens = tokens;
        _settings = settings;
    }

    public async Task<Result<WhatsAppLinkDto>> Handle(StartWhatsAppLinkCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        if (!_settings.Ready)
            return WhatsAppErrors.Off;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return UserErrors.NotFound;

        var now = _clock.UtcNow;
        string code, hash;
        var tries = 0;
        do
        {
            code = _tokens.GenerateNumericCode(WhatsAppLinkCode.Digits);
            hash = WhatsAppLinkCode.StartHash(code);
            var taken = hash;
            if (!await _db.Users.AnyAsync(u => u.Id != userId && u.WhatsAppStartCodeHash == taken && u.WhatsAppStartCodeExpiresAtUtc > now, ct))
                break;
        }
        while (++tries < 10);
        if (tries == 10)
            return WhatsAppErrors.StartTooMany; // ten clashes in a row cannot happen with a working generator

        var expires = now + WhatsAppContact.PendingLinkLifetime;
        if (!user.StartWhatsAppLink(hash, now, expires, WhatsAppLinkCode.StartsPerHour))
            return WhatsAppErrors.StartTooMany;
        await _db.SaveChangesAsync(ct);

        var dto = await WhatsAppAccount.ReadAsync(_db, _settings, userId, ct);
        return dto with
        {
            ConfirmCode = code,
            ConfirmUrl = WhatsAppLinkCode.ChatWith(_settings, code),
            ConfirmByUtc = expires,
            Replaces = dto.Linked && WhatsAppLinks.Replaces(_settings) ? dto.Number : null,
        };
    }
}

/// <summary>
/// The WhatsApp number linked to the signed-in account, if any (the latest linked, should an account from before the
/// one-number rule have two), with the account's latest change to its link and the chat's address.
/// </summary>
public sealed record GetMyWhatsAppQuery : IRequest<Result<WhatsAppLinkDto>>;

public sealed class GetMyWhatsAppQueryHandler : IRequestHandler<GetMyWhatsAppQuery, Result<WhatsAppLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly WhatsAppSettings _settings;

    public GetMyWhatsAppQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, WhatsAppSettings settings)
    {
        _db = db;
        _currentUser = currentUser;
        _settings = settings;
    }

    public async Task<Result<WhatsAppLinkDto>> Handle(GetMyWhatsAppQuery request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        return await WhatsAppAccount.ReadAsync(_db, _settings, userId, ct);
    }
}

/// <summary>
/// Unlinks every WhatsApp contact from the signed-in account; their messages are anonymous again. Each number let go is
/// kept as a change (<see cref="WhatsAppLinkChangeKind.Disconnected"/>, by the app) and told so in its chat while it may
/// be written to (<see cref="SendWhatsAppLinkNoticesCommand"/>). Answers what the account's page now shows.
/// </summary>
public sealed record UnlinkWhatsAppCommand : IRequest<Result<WhatsAppLinkDto>>;

public sealed class UnlinkWhatsAppCommandHandler : IRequestHandler<UnlinkWhatsAppCommand, Result<WhatsAppLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;

    public UnlinkWhatsAppCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, WhatsAppSettings settings)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _settings = settings;
    }

    public async Task<Result<WhatsAppLinkDto>> Handle(UnlinkWhatsAppCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        // Linked ones, and any still waiting for a code to link to this account.
        var contacts = await _db.WhatsAppContacts.Where(c => c.UserId == userId || c.PendingLinkUserId == userId).ToListAsync(ct);
        if (contacts.Count == 0)
            return WhatsAppErrors.NotLinked;
        var now = _clock.UtcNow;
        foreach (var contact in contacts)
        {
            if (contact.UserId == userId)
                WhatsAppLinks.Unlink(_db, contact, WhatsAppLinkChangeBy.App, now);
            else
                contact.ClearPendingLink();
        }
        await _db.SaveChangesAsync(ct);
        return await WhatsAppAccount.ReadAsync(_db, _settings, userId, ct);
    }
}

/// <summary>
/// Linking and unlinking, with each change kept for the clients' notice. One number an account
/// (<see cref="WhatsAppSettings.MaxNumbersPerAccount"/> 1, the default): a number linked to an account that has one takes
/// its place, the old one unlinked in the same save (its reminders and security codes off, any link it was waiting on
/// dropped), so <see cref="WhatsAppLimits.LinkRefusalAsync"/> never refuses it as one too many. Set above 1, an account
/// keeps that many and the next is refused, as before. An account from before the rule with two numbers keeps them until
/// it links again, when both make way.
/// </summary>
public static class WhatsAppLinks
{
    /// <summary>Whether a link takes the place of the account's number rather than being refused at the cap.</summary>
    public static bool Replaces(WhatsAppSettings settings) => Math.Max(1, settings.MaxNumbersPerAccount) == 1;

    /// <summary>
    /// Links <paramref name="contact"/> to <paramref name="userId"/>, replacing the account's number when one number is
    /// the rule, and adds the change, to be saved by the caller in the same save as the link.
    /// </summary>
    public static async Task<WhatsAppLinkChange> LinkAsync(
        IApplicationDbContext db, WhatsAppSettings settings, WhatsAppContact contact, Guid userId, WhatsAppLinkChangeBy by,
        DateTime utcNow, CancellationToken ct)
    {
        var replaced = Replaces(settings)
            ? await db.WhatsAppContacts.Where(c => c.UserId == userId && c.Id != contact.Id)
                .OrderByDescending(c => c.LinkedAtUtc).ToListAsync(ct)
            : [];
        foreach (var old in replaced)
            old.Unlink();
        contact.Link(userId, utcNow);

        var number = WhatsAppAccount.Masked(contact);
        var change = replaced.Count == 0
            ? WhatsAppLinkChange.Connected(userId, number, by, utcNow)
            : WhatsAppLinkChange.Replaced(userId, number, WhatsAppAccount.Masked(replaced[0]), replaced[0].Id, by, utcNow);
        db.WhatsAppLinkChanges.Add(change);
        return change;
    }

    /// <summary>Unlinks <paramref name="contact"/>, adding the change when it was linked; null when it was not.</summary>
    public static WhatsAppLinkChange? Unlink(IApplicationDbContext db, WhatsAppContact contact, WhatsAppLinkChangeBy by, DateTime utcNow)
    {
        if (contact.UserId is not { } userId)
        {
            contact.Unlink();
            return null;
        }
        var change = WhatsAppLinkChange.Disconnected(userId, WhatsAppAccount.Masked(contact), contact.Id, by, utcNow);
        contact.Unlink();
        db.WhatsAppLinkChanges.Add(change);
        return change;
    }
}

/// <summary>
/// The 6-digit code that finishes a link: shown on the website to the account that opened the link, sent from the number
/// as "link 123456" (the chat link fills it in) or the six digits alone. Kept only as a hash salted by the contact.
/// </summary>
public static class WhatsAppLinkCode
{
    public const int Digits = 6;

    /// <summary>Connect codes an account may ask for in an hour.</summary>
    public const int StartsPerHour = 10;

    /// <summary>Wrong "link 123456" tries from one number in 24 hours past which its codes are not looked up.</summary>
    public const int WrongTriesPerDay = 5;

    /// <summary>The stored form of an account's connect code: unsalted, so the number's message can find the account.</summary>
    public static string StartHash(string code) => WhatsAppReplier.HashToken("start:" + code);

    private static readonly System.Text.RegularExpressions.Regex Shape =
        new(@"^\s*(link\s*:?\s*)?(\d{6})\s*[.!]?\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The stored form of <paramref name="code"/> for <paramref name="contact"/>.</summary>
    public static string Hash(WhatsAppContact contact, string code)
        => WhatsAppReplier.HashToken(contact.Id.ToString("N") + ":" + code);

    /// <summary>The code a message holds, and whether "link" was written before it; null when it is not one.</summary>
    public static (string Code, bool Named)? Read(string? text)
    {
        var m = Shape.Match(text ?? string.Empty);
        return m.Success ? (m.Groups[2].Value, m.Groups[1].Success) : null;
    }

    /// <summary>The chat's address with "link 123456" typed in, to send from the phone with one tap.</summary>
    public static string ChatWith(WhatsAppSettings settings, string code)
    {
        var url = settings.ChatUrl;
        var query = url.IndexOf('?');
        return (query < 0 ? url : url[..query]) + "?text=" + Uri.EscapeDataString("link " + code);
    }
}

public static class WhatsAppAccount
{
    public static WhatsAppLinkDto Describe(WhatsAppContact contact)
        => new(contact.UserId is not null, Masked(contact), contact.LinkedAtUtc);

    /// <summary>What <c>GET /api/whatsapp/me</c> answers for <paramref name="userId"/>.</summary>
    public static async Task<WhatsAppLinkDto> ReadAsync(IApplicationDbContext db, WhatsAppSettings settings, Guid userId, CancellationToken ct)
    {
        var contact = await db.WhatsAppContacts.AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.LinkedAtUtc)
            .FirstOrDefaultAsync(ct);
        var last = await db.WhatsAppLinkChanges.AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.AtUtc)
            .FirstOrDefaultAsync(ct);
        var dto = contact is null ? new WhatsAppLinkDto(false, null, null) : Describe(contact);
        return dto with
        {
            LastChange = last is null ? null : WhatsAppLinkChangeDto.From(last), ChatUrl = settings.ChatUrl, Available = settings.Ready,
        };
    }

    /// <summary>"+234 •••• 1234": the country code and the last four digits; the profile name when Meta gave no number.</summary>
    public static string Masked(WhatsAppContact contact)
    {
        var digits = new string((contact.WaId ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length >= 8)
            return $"+{digits[..3]} •••• {digits[^4..]}";
        return string.IsNullOrWhiteSpace(contact.Name) ? "WhatsApp" : contact.Name!;
    }
}
