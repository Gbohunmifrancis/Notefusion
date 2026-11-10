namespace NoteFusion.Application.Common.Settings;

/// <summary>Auth token lifetimes, bound from configuration (JWT_* / Auth section).</summary>
public sealed class AuthSettings
{
    /// <summary>
    /// <c>Auth__AccessTokenMinutes</c>: how long an access token works. It is a bearer token with no revocation
    /// list, so this is also how long a copied one, or a suspended account's last one, stays good. Every client
    /// swaps its refresh token for a new pair when it runs out, so a short life signs nobody out.
    /// </summary>
    public int AccessTokenMinutes { get; set; } = 15;

    /// <summary><c>Auth__RefreshTokenDays</c>: a refresh token's life. Single use: each refresh hands back a new one.</summary>
    public int RefreshTokenDays { get; set; } = 7;

    /// <summary>
    /// Where an emailed password-reset link points. The one-time token is appended as a query string, so
    /// this must be a page we control — it is set here rather than taken from the request precisely so a
    /// caller cannot choose where a real reset token gets delivered.
    /// </summary>
    /// <remarks>
    /// The marketing site, because the person following this link is an app user and the link arrives in
    /// their inbox. It used to point at the admin console's Vercel alias — a random-suffix hostname running
    /// a staff tool — which asked a customer to type a new password into a domain that has no visible
    /// relationship to the product. That is indistinguishable from a phishing mail, and teaching users to
    /// trust it is worse than the inconvenience it saved. <c>web-site/reset-password/</c> is the page this
    /// resolves to. Override with <c>Auth__ResetPasswordUrl</c>.
    /// </remarks>
    public string ResetPasswordUrl { get; set; } = "https://notefusion.studio/reset-password";

    /// <summary>Where an emailed account deletion confirmation link points.</summary>
    public string DeleteAccountUrl { get; set; } = "https://notefusion.studio/delete-account";

    /// <summary>Server-side cryptographic pepper mixed into account deletion tokens to prevent offline forgery.</summary>
    /// <remarks>
    /// Override with <c>Auth__DeletionSecret</c>. Left empty — or set to <see cref="PublishedDeletionSecret"/>,
    /// which is in the public repository and so protects nothing — the composition root derives one from the
    /// JWT signing key instead, which is server-only and already configured on every deploy.
    /// </remarks>
    public string DeletionSecret { get; set; } = string.Empty;

    /// <summary>
    /// The value <see cref="DeletionSecret"/> used to default to. It shipped in source, so anyone could mint a
    /// deletion link with it; it is kept only to be recognised as "not set".
    /// </summary>
    public const string PublishedDeletionSecret = "nf-deletion-pepper-v1-static-salt";

    /// <summary>True when <see cref="DeletionSecret"/> holds something a caller could not know.</summary>
    public bool HasOwnDeletionSecret
        => !string.IsNullOrWhiteSpace(DeletionSecret) && DeletionSecret.Trim() != PublishedDeletionSecret;
}
