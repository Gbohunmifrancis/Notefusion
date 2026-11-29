using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Me;

/// <summary>
/// "Security codes on WhatsApp too": <paramref name="Available"/> when WhatsApp codes are set up and the account has a
/// linked number that has not sent STOP (the switch is shown only then); <paramref name="Enabled"/> when it is on for that
/// number; <paramref name="Number"/> masked ("+234 •••• 1234").
/// </summary>
public sealed record SecurityCodesDto(bool Available, bool Enabled, string? Number);

public static class SecurityCodesErrors
{
    public static readonly Error Unavailable = Error.Conflict(
        "WHATSAPP_CODES_UNAVAILABLE", "Link your WhatsApp number to NoteFusion first, then turn this on.");
}

public sealed record GetMySecurityCodesQuery : IRequest<Result<SecurityCodesDto>>;

public sealed class GetMySecurityCodesQueryHandler : IRequestHandler<GetMySecurityCodesQuery, Result<SecurityCodesDto>>
{
    private readonly ICurrentUser _currentUser;
    private readonly WhatsAppSecurityCodes _codes;

    public GetMySecurityCodesQueryHandler(ICurrentUser currentUser, WhatsAppSecurityCodes codes)
    {
        _currentUser = currentUser;
        _codes = codes;
    }

    public async Task<Result<SecurityCodesDto>> Handle(GetMySecurityCodesQuery request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        var contact = await _codes.NumberAsync(userId, ct);
        return contact is null
            ? new SecurityCodesDto(false, false, null)
            : new SecurityCodesDto(true, contact.WantsSecurityCodes, WhatsAppAccount.Masked(contact));
    }
}

/// <summary>
/// Turns the account's security codes on WhatsApp on (409 <c>WHATSAPP_CODES_UNAVAILABLE</c> while there is no linked
/// number to send them to) or off. Turning it on tells the account's inbox, as a code sent to a new place is worth knowing
/// about if someone else did it; off is quiet, and turns it off on every number the account ever linked.
/// </summary>
public sealed record SetMySecurityCodesCommand(bool Enabled) : IRequest<Result<SecurityCodesDto>>;

public sealed class SetMySecurityCodesCommandHandler : IRequestHandler<SetMySecurityCodesCommand, Result<SecurityCodesDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSecurityCodes _codes;
    private readonly IEmailSender _email;

    public SetMySecurityCodesCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, WhatsAppSecurityCodes codes,
        IEmailSender email)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _codes = codes;
        _email = email;
    }

    public async Task<Result<SecurityCodesDto>> Handle(SetMySecurityCodesCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        if (!request.Enabled)
        {
            var linked = await _db.WhatsAppContacts.Where(c => c.UserId == userId && c.SecurityCodesFromUtc != null).ToListAsync(ct);
            foreach (var each in linked)
                each.SecurityCodesOff();
            if (linked.Count > 0)
                await _db.SaveChangesAsync(ct);
            var now = await _codes.NumberAsync(userId, ct);
            return new SecurityCodesDto(now is not null, false, now is null ? null : WhatsAppAccount.Masked(now));
        }

        var contact = await _codes.NumberAsync(userId, ct);
        if (contact is null)
            return SecurityCodesErrors.Unavailable;

        var wasOn = contact.WantsSecurityCodes;
        contact.SecurityCodesOn(_clock.UtcNow);
        await _db.SaveChangesAsync(ct);

        var number = WhatsAppAccount.Masked(contact);
        if (!wasOn
            && await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Email, u.FullName })
                .FirstOrDefaultAsync(ct) is { } user)
        {
            await _email.SendSecurityNoticeAsync(
                new EmailRecipient(user.Email, user.FullName),
                subject: "Your security codes now go to WhatsApp too",
                heading: "Security codes on WhatsApp",
                bodyHtml: $"From now on, the security codes we send you, such as the code to reset your password, also go to your WhatsApp number {number}. Email still gets everything it did.\n\nDidn't turn this on? Reset your password, then turn it off in your account settings, or write to hello@notefusion.studio.",
                ctaText: "Open NoteFusion",
                ctaUrl: "https://notefusion.studio/app",
                ct: ct);
        }

        return new SecurityCodesDto(true, true, number);
    }
}
