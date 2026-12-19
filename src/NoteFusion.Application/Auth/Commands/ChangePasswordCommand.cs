using NoteFusion.Application.Admin.Security;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Auth.Dtos;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Auth.Commands;

public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : IRequest<Result<ChangePasswordResponse>>;

public sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8);
    }
}

public sealed class ChangePasswordCommandHandler : IRequestHandler<ChangePasswordCommand, Result<ChangePasswordResponse>>
{
    private readonly IApplicationDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly ITokenIssuer _tokenIssuer;
    private readonly IDateTimeProvider _clock;
    private readonly ICurrentUser _currentUser;
    private readonly IEmailSender _email;
    private readonly IQuotaGate _gate;
    private readonly AdminFailedSignInRecorder? _failures;

    public ChangePasswordCommandHandler(
        IApplicationDbContext db, IPasswordHasher hasher, ITokenIssuer tokenIssuer,
        IDateTimeProvider clock, ICurrentUser currentUser, IEmailSender email, IQuotaGate gate, AdminFailedSignInRecorder? failures = null)
    {
        _failures = failures;
        _db = db;
        _hasher = hasher;
        _tokenIssuer = tokenIssuer;
        _clock = clock;
        _currentUser = currentUser;
        _email = email;
        _gate = gate;
    }

    public async Task<Result<ChangePasswordResponse>> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return AuthErrors.InvalidCredentials;

        var email = await _db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync(cancellationToken);
        if (email is null)
            return AuthErrors.CurrentPasswordIncorrect;

        // A stolen session must not be a way to guess the password: the same one-at-a-time count and lockout as
        // the sign-in form, so five wrong guesses here lock the password for everyone just as they would there.
        await using var lease = await _gate.AcquireAsync(QuotaGateExtensions.SignInKey(email), cancellationToken);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return AuthErrors.CurrentPasswordIncorrect;

        // The caller is already authenticated as this user, so naming the real reason
        // leaks nothing and lets the client offer "set a password" instead.
        if (user.PasswordHash is null)
            return AuthErrors.PasswordNotSet;

        var now = _clock.UtcNow;
        var matches = _hasher.Verify(request.CurrentPassword, user.PasswordHash);
        if (user.IsLockedOut(now))
            return AuthErrors.CurrentPasswordIncorrect;

        if (!matches)
        {
            user.RecordFailedLogin(now);
            _failures?.Note(user, "password change", now);
            await _db.SaveChangesAsync(cancellationToken);
            return AuthErrors.CurrentPasswordIncorrect;
        }

        user.ChangePassword(_hasher.Hash(request.NewPassword), _clock.UtcNow);

        // Every other session ends with the old password. Revoked before the fresh pair is issued, so the
        // one this caller gets back is the only one left standing.
        await RefreshTokenRevocation.RevokeAllAsync(_db, user.Id, _clock.UtcNow, cancellationToken);
        // An admin's remembered browsers and phone keys open the console without the password: they go with it.
        if (user.Role == UserRole.Admin)
            await AdminCredentials.RevokeDevicesAsync(_db, user.Id, _clock.UtcNow, cancellationToken);
        // The caller's admin session goes on with the new pair (AdminSessions), so the Security page still lists it.
        // The current password was just proved, so the new chain starts as a fresh sign-in.
        var tokens = _tokenIssuer.Issue(user, null, user.Role == UserRole.Admin ? _currentUser.SessionId : null, now);
        await _db.SaveChangesAsync(cancellationToken);

        // Security notice, sent whether or not the user expected it: if the change was not theirs, this
        // email is how they find out. Post-commit and best-effort — the password has already changed.
        await _email.SendPasswordChangedAsync(new EmailRecipient(user.Email, user.FullName), cancellationToken);

        return new ChangePasswordResponse(tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresIn);
    }
}
