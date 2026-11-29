using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>What the account's page says of WhatsApp: whether a number is linked, shown masked, and since when.</summary>
public sealed record WhatsAppLinkDto(bool Linked, string? Number, DateTime? LinkedAtUtc);

/// <summary>
/// Links the WhatsApp contact that was sent <paramref name="Token"/> (the <c>?wa=</c> link from the chat) to the signed-in
/// account: from then on its messages are that account's transcriptions. The link opens once and for a day; a contact
/// linked to someone else is refused, and so is one past <see cref="WhatsAppLimits.LinkRefusalAsync"/> (the account's
/// numbers, a number's moves). The contact is told in the chat when its window is still open.
/// </summary>
public sealed record LinkWhatsAppCommand(string Token) : IRequest<Result<WhatsAppLinkDto>>;

public sealed class LinkWhatsAppCommandHandler : IRequestHandler<LinkWhatsAppCommand, Result<WhatsAppLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IWhatsAppClient _client;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<LinkWhatsAppCommandHandler> _logger;

    public LinkWhatsAppCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IWhatsAppClient client,
        WhatsAppSettings settings, ILogger<LinkWhatsAppCommandHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _client = client;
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

        // An account has its few numbers, and a number does not hop between accounts (WhatsAppLimits). The token is not
        // spent, so the same link works once the account has made room. Said in the chat too, while it may be.
        if (await WhatsAppLimits.LinkRefusalAsync(_db, _settings, contact, userId, now, ct) is { } refused)
        {
            await TellAsync(contact, refused.Message, WhatsAppLimits.LinkRefusedKind, now, ct);
            return refused;
        }

        contact.Link(userId, now);
        await _db.SaveChangesAsync(ct);

        await TellAsync(contact, WhatsAppReplies.Linked(), "linked", now, ct);
        return WhatsAppAccount.Describe(contact);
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
        var contacts = await _db.WhatsAppContacts.Where(c => c.UserId == userId).ToListAsync(ct);
        if (contacts.Count == 0)
            return WhatsAppErrors.NotLinked;
        foreach (var contact in contacts)
            contact.Unlink();
        await _db.SaveChangesAsync(ct);
        return Result.Success();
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
