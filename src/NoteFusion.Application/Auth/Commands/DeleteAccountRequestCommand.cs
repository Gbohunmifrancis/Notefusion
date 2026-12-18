using NoteFusion.Application.Admin.Security;
using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Sent;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Auth.Commands;

/// <summary>
/// Public web-initiated account deletion command satisfying Google Play Data Safety policy requirements.
/// Handles immediate deletion with valid password, token confirmation from emailed link, or dispatches
/// a secure single-use confirmation link if no credentials are provided.
/// </summary>
public sealed record DeleteAccountRequestCommand(
    string Email,
    string? Password = null,
    string? Token = null,
    string? Reason = null) : IRequest<Result<DeleteAccountResponse>>;

public sealed record DeleteAccountResponse(
    bool Success,
    bool Confirmed,
    string Message);

public sealed class DeleteAccountRequestCommandValidator : AbstractValidator<DeleteAccountRequestCommand>
{
    public DeleteAccountRequestCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(254);
    }
}

public sealed class DeleteAccountRequestCommandHandler
    : IRequestHandler<DeleteAccountRequestCommand, Result<DeleteAccountResponse>>
{
    private readonly IApplicationDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IEmailSender _email;
    private readonly IDateTimeProvider _clock;
    private readonly AuthSettings _authSettings;
    private readonly IQuotaGate _gate;
    private readonly ILogger<DeleteAccountRequestCommandHandler> _logger;
    private readonly IBachsSubscriptions? _bachs;
    private readonly AdminFailedSignInRecorder? _failures;

    public DeleteAccountRequestCommandHandler(
        IApplicationDbContext db,
        IPasswordHasher hasher,
        IEmailSender email,
        IDateTimeProvider clock,
        AuthSettings authSettings,
        IQuotaGate gate,
        ILogger<DeleteAccountRequestCommandHandler> logger,
        IBachsSubscriptions? bachs = null,
        AdminFailedSignInRecorder? failures = null)
    {
        _failures = failures;
        _bachs = bachs;
        _gate = gate;
        _db = db;
        _hasher = hasher;
        _email = email;
        _clock = clock;
        _authSettings = authSettings;
        _logger = logger;
    }

    /// <summary>
    /// What a password attempt that deleted nothing is told — the same words whether the address is unknown,
    /// the password wrong, or the account locked, because on this anonymous page any difference between those
    /// is an answer to "is this address registered?".
    /// </summary>
    public const string NotDeletedMessage =
        "We couldn't delete an account with those details. Check the email and password, or leave the password blank and we'll email a confirmation link if an account exists.";

    /// <summary>What a request for an emailed link is told, whether or not there was anyone to email.</summary>
    public const string LinkSentMessage =
        "If an account exists for this email address, a deletion confirmation link has been sent to it. Click the link within 24 hours to complete deletion. You can also delete your account anytime from within the NoteFusion mobile app.";

    private static readonly Error InvalidToken = Error.Validation(
        "auth.invalid_token",
        "The deletion link is invalid or has expired. Please submit a new deletion request.");

    private static DeleteAccountResponse NotDeleted => new(Success: true, Confirmed: false, Message: NotDeletedMessage);

    private static DeleteAccountResponse LinkSent => new(Success: true, Confirmed: false, Message: LinkSentMessage);

    public async Task<Result<DeleteAccountResponse>> Handle(
        DeleteAccountRequestCommand request, CancellationToken cancellationToken)
    {
        // Set at composition (DeletionSecretFallback) whenever the deploy has none; reaching here without one
        // means a host skipped that, and signing with an empty or published key would make links forgeable.
        if (!_authSettings.HasOwnDeletionSecret)
            throw new InvalidOperationException("AuthSettings.DeletionSecret was not resolved before use.");

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        // A password guess shares login's per-account lease, so parallel guesses run one at a time and each reads
        // the failed-attempt count the last one wrote; without it the lockout could be raced.
        await using var lease = string.IsNullOrWhiteSpace(request.Password) || !string.IsNullOrWhiteSpace(request.Token)
            ? null
            : await _gate.AcquireAsync(QuotaGateExtensions.SignInKey(normalizedEmail), cancellationToken);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);

        // Security: answer an unknown address exactly as a known one with the wrong proof is answered.
        if (user is null)
        {
            if (!string.IsNullOrWhiteSpace(request.Token))
                return Result.Failure<DeleteAccountResponse>(InvalidToken);

            if (!string.IsNullOrWhiteSpace(request.Password))
            {
                // The same bcrypt work a real account costs, so the answer's timing says nothing either.
                DummyPasswordCheck.Verify(_hasher, request.Password);
                return Result.Success(NotDeleted);
            }

            return Result.Success(LinkSent);
        }

        // Case 1: Token confirmation via emailed link
        if (!string.IsNullOrWhiteSpace(request.Token))
        {
            if (!ValidateDeletionToken(user, request.Token, _clock.UtcNow, _authSettings.DeletionSecret))
                return Result.Failure<DeleteAccountResponse>(InvalidToken);

            await ExecuteAccountDeletionAsync(user, request.Reason, cancellationToken);

            return Result.Success(new DeleteAccountResponse(
                Success: true,
                Confirmed: true,
                Message: "Your NoteFusion account is closed. It is kept for 30 days, then it and all your saved transcriptions are deleted. Changed your mind? Write to hello@notefusion.studio within 30 days."));
        }

        // Case 2: Direct password verification. A password check anyone can reach without signing in, so it
        // carries login's lockout — without it this page was an unthrottled way around that lockout.
        if (!string.IsNullOrWhiteSpace(request.Password))
        {
            var now = _clock.UtcNow;
            if (user.PasswordHash is null)
            {
                DummyPasswordCheck.Verify(_hasher, request.Password);
                return Result.Success(NotDeleted);
            }

            var passwordMatches = _hasher.Verify(request.Password, user.PasswordHash);
            // Checked after the (constant-cost) verify so timing does not reveal a lock, and before acting on it.
            if (user.IsLockedOut(now))
                return Result.Success(NotDeleted);

            if (!passwordMatches)
            {
                user.RecordFailedLogin(now);
                _failures?.Note(user, "account deletion", now);
                await _db.SaveChangesAsync(cancellationToken);
                return Result.Success(NotDeleted);
            }

            await ExecuteAccountDeletionAsync(user, request.Reason, cancellationToken);

            return Result<DeleteAccountResponse>.Success(new DeleteAccountResponse(
                Success: true,
                Confirmed: true,
                Message: "Your NoteFusion account is closed. It is kept for 30 days, then it and all your saved transcriptions are deleted. Changed your mind? Write to hello@notefusion.studio within 30 days."));
        }

        // Case 3: No password or token provided (e.g. Google auth or forgot password).
        // Generate secure 24-hour token and send email verification link.
        var expiryUtc = _clock.UtcNow.AddHours(24);
        var token = CreateDeletionToken(user, expiryUtc, _authSettings.DeletionSecret);

        var baseUrl = _authSettings.DeleteAccountUrl.TrimEnd('/');
        var confirmationUrl = $"{baseUrl}?email={Uri.EscapeDataString(user.Email)}&token={token}";

        try
        {
            await _email.SendAccountDeletionAsync(
                new EmailRecipient(user.Email, user.FullName),
                subject: SentMailPrivacy.DeletionConfirmSubject,
                heading: "Confirm your account deletion",
                bodyHtml: "We received a request to delete your NoteFusion account and all its transcriptions and recordings.\n\nTo confirm, use the button below. Your account closes at once and is kept for 30 days, then it and all its data are deleted. Within those 30 days you can write to hello@notefusion.studio to ask for it back.\n\nDidn't ask for this? Ignore this email. Your account and data stay safe.",
                ctaText: "Confirm deletion",
                ctaUrl: confirmationUrl,
                ct: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send account deletion confirmation email to {Email}", user.Email);
        }

        return Result.Success(LinkSent);
    }

    private async Task ExecuteAccountDeletionAsync(User user, string? reason, CancellationToken ct)
    {
        // Closed, not erased: kept for AccountClosure.GraceDays, in which only an admin can restore it (DeleteMyAccountCommand).
        await Me.AccountClosure.CloseAsync(_db, user, "web", _clock.UtcNow, ct);
        await _db.SaveChangesAsync(ct);
        if (!await Billing.BachsRenewals.StopForClosedAccountAsync(_db, _bachs, user.Id, _clock.UtcNow, ct))
            _logger.LogWarning("User {UserId}'s renewing plan could not be stopped at closing; its next Bachs event stops it.", user.Id);

        _logger.LogInformation("User {UserId} ({Email}) closed their account via the web portal. Reason: {Reason}",
            user.Id, user.Email, reason ?? "None specified");

        try
        {
            await _email.SendAccountDeletionAsync(
                new EmailRecipient(user.Email, user.FullName),
                subject: "Your NoteFusion account is closed",
                heading: "Your account is closed",
                bodyHtml: "Your NoteFusion account is closed, as you asked, and you have been signed out everywhere. It is kept for 30 days. After that your account, profile and all saved transcriptions and recordings are deleted from our servers.\n\nChanged your mind, or didn't make this request? Write to hello@notefusion.studio within 30 days and we can restore it.",
                ctaText: "Visit NoteFusion",
                ctaUrl: "https://notefusion.studio",
                ct: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send account deleted confirmation email to {Email}", user.Email);
        }
    }

    private static string CreateDeletionToken(User user, DateTime expiryUtc, string secret)
    {
        var expiryTicks = expiryUtc.Ticks;
        var raw = $"{user.Id}:{user.Email.ToLowerInvariant()}:{expiryTicks}";
        var keyBytes = Encoding.UTF8.GetBytes(secret + ":" + user.CreatedAt.Ticks + ":" + (user.PasswordHash ?? "oauth") + ":" + user.Id);
        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(raw));
        var hashString = Convert.ToHexString(hash);
        var tokenPayload = $"{user.Id}:{expiryTicks}:{hashString}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(tokenPayload))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static bool ValidateDeletionToken(User user, string token, DateTime utcNow, string secret)
    {
        try
        {
            var padded = token.Replace('-', '+').Replace('_', '/');
            switch (padded.Length % 4)
            {
                case 2: padded += "=="; break;
                case 3: padded += "="; break;
            }
            var rawPayload = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var parts = rawPayload.Split(':');
            if (parts.Length != 3) return false;

            if (!Guid.TryParse(parts[0], out var userId) || userId != user.Id) return false;
            if (!long.TryParse(parts[1], out var expiryTicks)) return false;

            var expiry = new DateTime(expiryTicks, DateTimeKind.Utc);
            if (expiry < utcNow) return false;

            var expectedRaw = $"{user.Id}:{user.Email.ToLowerInvariant()}:{expiryTicks}";
            var keyBytes = Encoding.UTF8.GetBytes(secret + ":" + user.CreatedAt.Ticks + ":" + (user.PasswordHash ?? "oauth") + ":" + user.Id);
            using var hmac = new HMACSHA256(keyBytes);
            var expectedHash = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(expectedRaw)));

            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(parts[2]),
                Encoding.UTF8.GetBytes(expectedHash));
        }
        catch
        {
            return false;
        }
    }
}
