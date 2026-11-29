using NoteFusion.Application.Auth.Dtos;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Auth.Services;

/// <summary>
/// Issues a new access token plus a rotated refresh token for a user, persisting the hashed refresh
/// token to the change tracker. Callers are responsible for SaveChanges.
/// </summary>
public interface ITokenIssuer
{
    /// <param name="client">
    /// The client the sign-in came from (<see cref="ClientKinds"/>); null reads it off the request. A refresh passes the
    /// spent token's own, so a token keeps the client it was first issued to.
    /// </param>
    /// <param name="sessionId">
    /// The admin session the tokens belong to (<see cref="AdminSession"/>): written as the access token's <c>sid</c> and
    /// kept on the refresh token, so ending the session refuses both. A refresh passes the spent token's own.
    /// </param>
    TokenPairResponse Issue(User user, string? client = null, Guid? sessionId = null, DateTime? signedInAtUtc = null);

    /// <summary>
    /// <see cref="Issue"/> for a fresh sign-in, recorded in the account's activity (<see cref="UserActivity.SignIn"/>,
    /// with how and from which client): a refresh or a password change issues tokens too, but only a sign-in is one. An
    /// admin's sign-in also starts an <see cref="AdminSession"/>, which every token of the chain names.
    /// </summary>
    /// <param name="method">"password", "google", "passkey" or "email_code".</param>
    /// <param name="newAccount">The sign-in also created the account (Google's first sign-in): a sign-up is recorded too.</param>
    TokenPairResponse IssueForSignIn(User user, string method, bool newAccount = false);
}
