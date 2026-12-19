using NoteFusion.Application.Admin.Security;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Me;

/// <summary>
/// "Security codes on WhatsApp too": <paramref name="Available"/> when WhatsApp codes are set up and the account has a
/// linked number that has not sent STOP (the switch is shown only then); <paramref name="Enabled"/> when it is on for that
/// number; <paramref name="Number"/> masked ("+234 •••• 1234"); <paramref name="AsksPassword"/> when turning it on wants
/// the account's password (an account without one, Google's, wants a sign-in in the last 10 minutes instead).
/// </summary>
public sealed record SecurityCodesDto(bool Available, bool Enabled, string? Number, bool AsksPassword = false);

public static class SecurityCodesErrors
{
    public static readonly Error Unavailable = Error.Conflict(
        "WHATSAPP_CODES_UNAVAILABLE", "Link your WhatsApp number to NoteFusion first, then turn this on.");

    /// <summary>An account with a password turned it on without typing it.</summary>
    public static readonly Error PasswordRequired = Error.Validation(
        "AUTH_PASSWORD_REQUIRED", "Type your password to turn this on.");

    /// <summary>An account without a password (Google's) whose sign-in is older than <see cref="AuthTime.Fresh"/>.</summary>
    public static readonly Error ReauthRequired = Error.Forbidden(
        "REAUTH_REQUIRED", "Sign in again to turn this on.");

    /// <summary>The number was linked less than <see cref="SetMySecurityCodesCommandHandler.LinkAge"/> ago.</summary>
    public static Error LinkTooNew(string when) => Error.Conflict(
        "WHATSAPP_CODES_TOO_SOON",
        $"This WhatsApp number was linked less than a day ago. Try again tomorrow, from {when}.");
}

public sealed record GetMySecurityCodesQuery : IRequest<Result<SecurityCodesDto>>;

public sealed class GetMySecurityCodesQueryHandler : IRequestHandler<GetMySecurityCodesQuery, Result<SecurityCodesDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly WhatsAppSecurityCodes _codes;

    public GetMySecurityCodesQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, WhatsAppSecurityCodes codes)
    {
        _db = db;
        _currentUser = currentUser;
        _codes = codes;
    }

    public async Task<Result<SecurityCodesDto>> Handle(GetMySecurityCodesQuery request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        var contact = await _codes.NumberAsync(userId, ct);
        if (contact is null)
            return new SecurityCodesDto(false, false, null);
        var asksPassword = await _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.PasswordHash != null, ct);
        return new SecurityCodesDto(true, contact.WantsSecurityCodes, WhatsAppAccount.Masked(contact), asksPassword);
    }
}

/// <summary>
/// Turns the account's security codes on WhatsApp on or off. Off needs nothing more than the session. On proves the
/// person, not just the session, as a code sent to a number lets that number reset the password: the account's password
/// (<paramref name="Password"/>; a wrong one counts toward the sign-in lockout, under the sign-in's own lock), or for an
/// account without one a sign-in in the last <see cref="AuthTime.Fresh"/> (403 <c>REAUTH_REQUIRED</c>). And the number
/// must have been linked at least a day (<c>WHATSAPP_CODES_TOO_SOON</c>), so someone holding a session cannot link their
/// own number and turn it on at once. Turning it on tells the account's inbox.
/// </summary>
public sealed record SetMySecurityCodesCommand(bool Enabled, string? Password = null) : IRequest<Result<SecurityCodesDto>>;

public sealed class SetMySecurityCodesCommandValidator : AbstractValidator<SetMySecurityCodesCommand>
{
    public SetMySecurityCodesCommandValidator()
    {
        RuleFor(x => x.Password).MaximumLength(200);
    }
}

public sealed class SetMySecurityCodesCommandHandler : IRequestHandler<SetMySecurityCodesCommand, Result<SecurityCodesDto>>
{
    /// <summary>How long a number must have been linked before codes may be sent to it.</summary>
    public static readonly TimeSpan LinkAge = TimeSpan.FromDays(1);

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSecurityCodes _codes;
    private readonly IEmailSender _email;
    private readonly IPasswordHasher _hasher;
    private readonly IQuotaGate _gate;
    private readonly AdminFailedSignInRecorder? _failures;

    public SetMySecurityCodesCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, WhatsAppSecurityCodes codes,
        IEmailSender email, IPasswordHasher hasher, IQuotaGate gate, AdminFailedSignInRecorder? failures = null)
    {
        _failures = failures;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _codes = codes;
        _email = email;
        _hasher = hasher;
        _gate = gate;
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
            var still = await _codes.NumberAsync(userId, ct);
            var hasPassword = await _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.PasswordHash != null, ct);
            return new SecurityCodesDto(still is not null, false, still is null ? null : WhatsAppAccount.Masked(still), hasPassword);
        }

        var contact = await _codes.NumberAsync(userId, ct);
        if (contact is null)
            return SecurityCodesErrors.Unavailable;
        var email = await _db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        if (email is null)
            return UserErrors.NotFound;
        var number = WhatsAppAccount.Masked(contact);
        if (contact.WantsSecurityCodes)
            return new SecurityCodesDto(true, true, number, await HasPasswordAsync(userId, ct));

        // Linked a moment ago: a linked contact always has its link time; were one ever missing, the contact's first
        // message (CreatedAtUtc) is the earliest the link can have been made.
        var now = _clock.UtcNow;
        var linkedAt = contact.LinkedAtUtc ?? contact.CreatedAtUtc;
        if (now - linkedAt < LinkAge)
        {
            var timeZone = await _db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).FirstOrDefaultAsync(ct);
            return SecurityCodesErrors.LinkTooNew(FreeTier.ResetWhen(linkedAt + LinkAge, timeZone));
        }

        // The same one-at-a-time count and lockout as the sign-in form (ChangePasswordCommand's rule).
        await using var lease = await _gate.AcquireAsync(QuotaGateExtensions.SignInKey(email), ct);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return UserErrors.NotFound;

        if (user.PasswordHash is not null)
        {
            if (string.IsNullOrEmpty(request.Password))
                return SecurityCodesErrors.PasswordRequired;
            var matches = _hasher.Verify(request.Password, user.PasswordHash);
            if (user.IsLockedOut(now))
                return AuthErrors.CurrentPasswordIncorrect;
            if (!matches)
            {
                user.RecordFailedLogin(now);
                _failures?.Note(user, "WhatsApp codes", now);
                await _db.SaveChangesAsync(ct);
                return AuthErrors.CurrentPasswordIncorrect;
            }
        }
        else if (_currentUser.SignedInAtUtc is not { } signedIn || now - signedIn > AuthTime.Fresh || signedIn > now.AddMinutes(1))
        {
            return SecurityCodesErrors.ReauthRequired;
        }

        contact.SecurityCodesOn(now);
        await _db.SaveChangesAsync(ct);

        await _email.SendSecurityNoticeAsync(
            new EmailRecipient(user.Email, user.FullName),
            subject: "Your security codes now go to WhatsApp too",
            heading: "Security codes on WhatsApp",
            bodyHtml: $"From now on, the security codes we send you, such as the code to reset your password, also go to your WhatsApp number {number}. Email still gets everything it did.\n\nDidn't turn this on? Reset your password, then turn it off in your account settings, or write to hello@notefusion.studio.",
            ctaText: "Open NoteFusion",
            ctaUrl: "https://notefusion.studio/app",
            ct: ct);

        return new SecurityCodesDto(true, true, number, user.PasswordHash is not null);
    }

    private Task<bool> HasPasswordAsync(Guid userId, CancellationToken ct)
        => _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.PasswordHash != null, ct);
}
