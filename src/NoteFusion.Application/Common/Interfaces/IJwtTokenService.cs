using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>An issued access token and its lifetime.</summary>
public sealed record AccessToken(string Value, int ExpiresInSeconds, DateTime ExpiresAtUtc);

/// <summary>Signs RS256 JWT access tokens from a user's identity and role.</summary>
public interface IJwtTokenService
{
    /// <param name="client">
    /// Which client the sign-in came from (<c>ClientKinds</c>), written as the <c>nf_client</c> claim: the admin policy
    /// asks a phone's token for its unlocked Admin pass. Null writes none.
    /// </param>
    /// <param name="sessionId">The admin session the token belongs to, written as the <c>sid</c> claim; null writes none.</param>
    /// <param name="signedInAtUtc">
    /// When the person last proved who they are on this chain, written as OpenID's <c>auth_time</c> (Unix seconds); null
    /// writes none, which reads as a sign-in long ago.
    /// </param>
    AccessToken GenerateAccessToken(User user, string? client = null, Guid? sessionId = null, DateTime? signedInAtUtc = null);
}
