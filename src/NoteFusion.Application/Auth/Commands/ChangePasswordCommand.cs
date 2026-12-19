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

/// <summary>
/// Changes the signed-in account's password: the current one, and the six-digit code emailed to the account's own inbox
/// (<see cref="SendPasswordChangeCodeCommand"/>), so that whoever has the password alone cannot lock the owner out.
/// </summary>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword, string? Code = null) : IRequest<Result<ChangePasswordResponse>>;

/// <summary>
/// The console's password change for an admin (<c>POST /api/admin/security/password</c>, behind a fresh unlock): the
/// unlock, a passkey for an admin who has one, stands in for the emailed code.
/// </summary>
public sealed record ChangeAdminPasswordCommand(string CurrentPassword, string NewPassword) : IRequest<Result<ChangePasswordResponse>>;

public sealed class ChangeAdminPasswordCommandValidator : AbstractValidator<ChangeAdminPasswordCommand>
{
    public ChangeAdminPasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8);
    }
}

public sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8);
    }
}

public sealed class ChangePasswordCommandHandler
    : IRequestHandler<ChangePasswordCommand, Result<ChangePasswordResponse>>,
      IRequestHandler<ChangeAdminPasswordCommand, Result<ChangePasswordResponse>>
{
    private readonly IApplicationDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly ITokenIssuer _tokenIssuer;
    private readonly IDateTimeProvider _clock;
    private readonly ICurrentUser _currentUser;
    private readonly IEmailSender _email;
    private readonly IQuotaGate _gate;
    private readonly AdminFailedSignInRecorder? _failures;
    private readonly ConsolePasskeyRule _passkeys;
    private readonly IAuditLogger? _audit;

    public ChangePasswordCommandHandler(
        IApplicationDbContext db, IPasswordHasher hasher, ITokenIssuer tokenIssuer,
        IDateTimeProvider clock, ICurrentUser currentUser, IEmailSender email, IQuotaGate gate, AdminFailedSignInRecorder? failures = null,
        ConsolePasskeyRule? passkeys = null, IAuditLogger? audit = null)
    {
        _audit = audit;
        _failures = failures;
        _passkeys = passkeys ?? new ConsolePasskeyRule(db);
        _db = db;
        _hasher = hasher;
        _tokenIssuer = tokenIssuer;
        _clock = clock;
        _currentUser = currentUser;
        _email = email;
        _gate = gate;
    }

    public Task<Result<ChangePasswordResponse>> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.CurrentPassword, request.NewPassword, request.Code, inConsole: false, cancellationToken);

    public Task<Result<ChangePasswordResponse>> Handle(ChangeAdminPasswordCommand request, CancellationToken cancellationToken)
        => ChangeAsync(request.CurrentPassword, request.NewPassword, null, inConsole: true, cancellationToken);

    private async Task<Result<ChangePasswordResponse>> ChangeAsync(
        string currentPassword, string newPassword, string? code, bool inConsole, CancellationToken cancellationToken)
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
        var matches = _hasher.Verify(currentPassword, user.PasswordHash);
        if (user.IsLockedOut(now))
            return AuthErrors.CurrentPasswordIncorrect;

        if (!matches)
        {
            user.RecordFailedLogin(now);
            _failures?.Note(user, "password change", now);
            await _db.SaveChangesAsync(cancellationToken);
            return AuthErrors.CurrentPasswordIncorrect;
        }

        // The second proof. In the console it is the fresh unlock the route demands (an admin's passkey, when they have
        // one); everywhere else the code emailed to the account's own inbox. An admin with a passkey is sent to the
        // console: an emailed code would be weaker than the key they already hold.
        if (inConsole)
        {
            if (user.Role != UserRole.Admin)
                return AuthErrors.InvalidCredentials;
            _audit?.Record(AdminAuditAction.ChangeOwnPassword, user, "Changed their own password from the console.");
        }
        else
        {
            if (user.Role == UserRole.Admin && !await _passkeys.PasswordOpensConsoleAsync(user.Id, cancellationToken))
                return AuthErrors.PasswordChangeInConsole;
            if (string.IsNullOrWhiteSpace(code))
                return AuthErrors.PasswordChangeCodeRequired;
            if (!user.SpendPasswordChangeCode(ForgotPasswordCommandHandler.HashToken(code.Trim()), now))
            {
                await _db.SaveChangesAsync(cancellationToken);
                return AuthErrors.InvalidPasswordChangeCode;
            }
        }

        user.ChangePassword(_hasher.Hash(newPassword), _clock.UtcNow);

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

/// <summary>
/// Emails the signed-in account the six-digit code <see cref="ChangePasswordCommand"/> asks for (15 minutes, five tries;
/// a new one replaces the last). An admin with a passkey is told to use the console instead.
/// </summary>
public sealed record SendPasswordChangeCodeCommand : IRequest<Result>;

public sealed class SendPasswordChangeCodeCommandHandler : IRequestHandler<SendPasswordChangeCodeCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly ISecureTokenGenerator _tokens;
    private readonly IEmailSender _email;
    private readonly IDateTimeProvider _clock;
    private readonly ConsolePasskeyRule _passkeys;

    public SendPasswordChangeCodeCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, ISecureTokenGenerator tokens, IEmailSender email,
        IDateTimeProvider clock, ConsolePasskeyRule? passkeys = null)
    {
        _db = db;
        _currentUser = currentUser;
        _tokens = tokens;
        _email = email;
        _clock = clock;
        _passkeys = passkeys ?? new ConsolePasskeyRule(db);
    }

    public async Task<Result> Handle(SendPasswordChangeCodeCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return AuthErrors.InvalidCredentials;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return AuthErrors.InvalidCredentials;
        if (user.PasswordHash is null)
            return AuthErrors.PasswordNotSet;
        if (user.Role == UserRole.Admin && !await _passkeys.PasswordOpensConsoleAsync(user.Id, cancellationToken))
            return AuthErrors.PasswordChangeInConsole;

        var code = _tokens.GenerateNumericCode();
        user.SetPasswordChangeCode(ForgotPasswordCommandHandler.HashToken(code), _clock.UtcNow);
        // Saved before it goes, so a code is never in an inbox that the account does not hold.
        await _db.SaveChangesAsync(cancellationToken);
        await _email.SendPasswordChangeCodeAsync(new EmailRecipient(user.Email, user.FullName), code, cancellationToken);
        return Result.Success();
    }
}
