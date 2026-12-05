using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Me.Commands;

/// <summary>
/// Self-service account closure (<see cref="AccountClosure"/>): shut out at once, erased after the grace period unless an
/// admin restores it or a legal hold keeps it. The caller re-proves who they are:
/// a valid access token alone is a weaker signal than intent (an unlocked handset is
/// enough for the former, not the latter).
///
/// Exactly one proof is required. Password accounts send <paramref name="Password"/>;
/// Google accounts have none, so they send a freshly minted <paramref name="GoogleIdToken"/>
/// instead — obtaining one means completing Google's sign-in flow again, which carries the
/// same "prove it is you, now" weight as retyping a password.
/// </summary>
public sealed record DeleteMyAccountCommand(string? Password, string? GoogleIdToken) : IRequest<Result>;

public sealed class DeleteMyAccountCommandValidator : AbstractValidator<DeleteMyAccountCommand>
{
    public DeleteMyAccountCommandValidator()
    {
        RuleFor(x => x)
            .Must(x => !string.IsNullOrWhiteSpace(x.Password) || !string.IsNullOrWhiteSpace(x.GoogleIdToken))
            .WithMessage("Either a password or a Google ID token is required to close the account.");
    }
}

public sealed class DeleteMyAccountCommandHandler : IRequestHandler<DeleteMyAccountCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IGoogleTokenValidator _googleTokenValidator;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider? _clock;
    private readonly IBachsSubscriptions? _bachs;

    public DeleteMyAccountCommandHandler(
        IApplicationDbContext db,
        IPasswordHasher hasher,
        IGoogleTokenValidator googleTokenValidator,
        ICurrentUser currentUser,
        IDateTimeProvider? clock = null,
        IBachsSubscriptions? bachs = null)
    {
        _bachs = bachs;
        _db = db;
        _hasher = hasher;
        _googleTokenValidator = googleTokenValidator;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Result> Handle(DeleteMyAccountCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return UserErrors.NotFound;

        var reauthenticated = await IsReauthenticatedAsync(user, request, cancellationToken);
        if (!reauthenticated)
            return AuthErrors.ReauthenticationRequired;

        // Closed, not erased: kept for AccountClosure.GraceDays, in which only an admin can restore it, then erased
        // unless a legal hold keeps it.
        await AccountClosure.CloseAsync(_db, user, "app", _clock?.UtcNow ?? DateTime.UtcNow, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        // A plan that renews by itself is charged nothing more (after the close is saved: closing never waits on Bachs).
        await Billing.BachsRenewals.StopForClosedAccountAsync(
            _db, _bachs, user.Id, _clock?.UtcNow ?? DateTime.UtcNow, cancellationToken);

        return Result.Success();
    }

    /// <summary>
    /// Accepts a password only when the account actually has one, and a Google token only
    /// when it resolves to the very account being deleted — otherwise anyone holding a valid
    /// token for <em>some</em> Google account could close <em>this</em> one.
    /// </summary>
    private async Task<bool> IsReauthenticatedAsync(
        Core.Entities.User user, DeleteMyAccountCommand request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.Password) && user.PasswordHash is not null)
            return _hasher.Verify(request.Password, user.PasswordHash);

        if (!string.IsNullOrWhiteSpace(request.GoogleIdToken) && user.GoogleId is not null)
        {
            var identity = await _googleTokenValidator.ValidateAsync(request.GoogleIdToken, cancellationToken);
            return identity is not null && identity.SubjectId == user.GoogleId;
        }

        return false;
    }
}
