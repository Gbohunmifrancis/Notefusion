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
/// <see cref="ConfirmUrl"/>, the chat with it typed) before <see cref="ConfirmByUtc"/> to finish.
/// </summary>
public sealed record WhatsAppLinkDto(
    bool Linked, string? Number, DateTime? LinkedAtUtc,
    string? ConfirmCode = null, string? ConfirmUrl = null, DateTime? ConfirmByUtc = null);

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

        await TellAsync(contact, WhatsAppReplies.SendLinkCode, CodeAskedKind, now, ct);
        return WhatsAppAccount.Describe(contact) with
        {
            ConfirmCode = code,
            ConfirmUrl = WhatsAppLinkCode.ChatWith(_settings, code),
            ConfirmByUtc = contact.PendingLinkExpiresAtUtc,
        };
    }

    private async Task TellAsync(WhatsAppContact contact, string text, string kind, DateTime now, CancellationToken ct)
    {
        if (!_settings.Ready || !contact.InWindow(now) || contact.OptedOut)
            return;
        var reply = new WhatsAppReplier(_db, _client, _clock);
        var sent = await reply.TextAsync(contact, text, kind, ct);
        if (sent.IsFailure)
            _logger.LogWarning("A WhatsApp link's {Kind} line did not go: {Code}.", kind, sent.Error.Code);
        else
            await _db.SaveChangesAsync(ct);
    }
}

/// <summary>The WhatsApp number linked to the signed-in account, if any (the latest linked, should there be two).</summary>
public sealed record GetMyWhatsAppQuery : IRequest<Result<WhatsAppLinkDto>>;

public sealed class GetMyWhatsAppQueryHandler : IRequestHandler<GetMyWhatsAppQuery, Result<WhatsAppLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetMyWhatsAppQueryHandler(IApplicationDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<WhatsAppLinkDto>> Handle(GetMyWhatsAppQuery request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        var contact = await _db.WhatsAppContacts.AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.LinkedAtUtc)
            .FirstOrDefaultAsync(ct);
        return contact is null ? new WhatsAppLinkDto(false, null, null) : WhatsAppAccount.Describe(contact);
    }
}

/// <summary>Unlinks every WhatsApp contact from the signed-in account; their messages are anonymous again.</summary>
public sealed record UnlinkWhatsAppCommand : IRequest<Result>;

public sealed class UnlinkWhatsAppCommandHandler : IRequestHandler<UnlinkWhatsAppCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;

    public UnlinkWhatsAppCommandHandler(IApplicationDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result> Handle(UnlinkWhatsAppCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        // Linked ones, and any still waiting for a code to link to this account.
        var contacts = await _db.WhatsAppContacts.Where(c => c.UserId == userId || c.PendingLinkUserId == userId).ToListAsync(ct);
        if (contacts.Count == 0)
            return WhatsAppErrors.NotLinked;
        foreach (var contact in contacts)
        {
            if (contact.UserId == userId)
                contact.Unlink();
            else
                contact.ClearPendingLink();
        }
        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>
/// The 6-digit code that finishes a link: shown on the website to the account that opened the link, sent from the number
/// as "link 123456" (the chat link fills it in) or the six digits alone. Kept only as a hash salted by the contact.
/// </summary>
public static class WhatsAppLinkCode
{
    public const int Digits = 6;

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

    /// <summary>"+234 •••• 1234": the country code and the last four digits; the profile name when Meta gave no number.</summary>
    public static string Masked(WhatsAppContact contact)
    {
        var digits = new string((contact.WaId ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length >= 8)
            return $"+{digits[..3]} •••• {digits[^4..]}";
        return string.IsNullOrWhiteSpace(contact.Name) ? "WhatsApp" : contact.Name!;
    }
}
