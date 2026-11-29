using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>Ambient identity of the caller, resolved from the validated JWT and request context.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    UserRole? Role { get; }
    string? Email { get; }
    string? FullName { get; }

    /// <summary>The admin session the caller's token names (<c>AdminSession.Claim</c>); null for everyone else.</summary>
    Guid? SessionId => null;

    /// <summary>
    /// When the caller last proved who they are (the access token's <c>auth_time</c>, carried from the sign-in through
    /// every refresh); null when the token carries none (one from before it was written), which counts as long ago.
    /// </summary>
    DateTime? SignedInAtUtc => null;
}
