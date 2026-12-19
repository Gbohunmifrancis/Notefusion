using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

/// <summary>Auth-related error codes (module: auth).</summary>
public static class AuthErrors
{
    public static readonly Error InvalidCredentials =
        Error.Unauthorized("AUTH_INVALID_CREDENTIALS", "Invalid email or password.");

    public static readonly Error AccountInactive =
        Error.Forbidden("AUTH_ACCOUNT_INACTIVE", "This account has been deactivated. Contact support.");

    /// <summary>The owner closed this account; within the grace period only an admin can restore it.</summary>
    public static readonly Error AccountClosed =
        Error.Forbidden("AUTH_ACCOUNT_CLOSED", "This account was closed. Write to hello@notefusion.studio within 30 days of closing it to ask for it back.");

    /// <summary>Why an inactive account cannot sign in: closed by its owner, or suspended.</summary>
    public static Error Inactive(Core.Entities.User user) => user.ClosedAtUtc is null ? AccountInactive : AccountClosed;

    public static readonly Error InvalidRefreshToken =
        Error.Unauthorized("AUTH_INVALID_REFRESH_TOKEN", "The refresh token is invalid or has expired.");

    public static readonly Error CurrentPasswordIncorrect =
        Error.Validation("AUTH_CURRENT_PASSWORD_INCORRECT", "The current password is incorrect.");

    public static readonly Error PasswordTooWeak =
        Error.Validation("AUTH_PASSWORD_WEAK",
            "Password must be at least 8 characters and contain a letter and a number.");

    /// <summary>
    /// Sign-up with a throwaway inbox (<see cref="Auth.Services.DisposableEmailDomains"/>). Such an inbox
    /// passes the emailed code and is gone minutes later, taking the account's receipts and reset links
    /// with it — and each one was a fresh set of free transcriptions.
    /// </summary>
    /// <summary>
    /// Sign-up mail has used its share of the sending quota (<c>EmailBudget.Share</c>): said before an account is made,
    /// for any address alike, rather than promise a code that will not come. 403 so the clients show the sentence.
    /// </summary>
    public static readonly Error EmailBusy =
        Error.Forbidden("AUTH_EMAIL_BUSY",
            "We can't send sign-up codes right now. Continue with Google instead, or try again in a few hours.");

    public static readonly Error DisposableEmail =
        Error.Validation("AUTH_DISPOSABLE_EMAIL",
            "Please use a permanent email address. Temporary inboxes can't receive your NoteFusion sheets.");

    public static readonly Error InvalidGoogleToken =
        Error.Unauthorized("AUTH_INVALID_GOOGLE_TOKEN", "The Google sign-in token is invalid or has expired.");

    public static readonly Error GoogleEmailNotVerified =
        Error.Forbidden("AUTH_GOOGLE_EMAIL_UNVERIFIED",
            "Google has not verified this email address, so it cannot be used to sign in.");

    /// <summary>
    /// Raised when a password-only operation is attempted on an account that signed up
    /// through Google and therefore never set one.
    /// </summary>
    public static readonly Error PasswordNotSet =
        Error.Validation("AUTH_PASSWORD_NOT_SET",
            "This account signs in with Google and has no password set.");

    public static readonly Error ReauthenticationRequired =
        Error.Unauthorized("AUTH_REAUTHENTICATION_REQUIRED",
            "Confirm it is you: supply your password, or a Google token if you sign in with Google.");

    /// <summary>
    /// Returned when the supplied reset token is missing, incorrect, or past its 1-hour window.
    /// Generic phrasing avoids confirming whether the email belongs to any account.
    /// </summary>
    public static readonly Error InvalidResetToken =
        Error.Validation("AUTH_INVALID_RESET_TOKEN",
            "The password-reset link is invalid or has expired. Request a new one.");

    /// <summary>A reset code (sent to WhatsApp) that is wrong, expired, used or guessed at too often; also an unknown address.</summary>
    public static readonly Error PasswordChangeCodeRequired =
        Error.Validation("AUTH_PASSWORD_CHANGE_CODE_REQUIRED",
            "Enter the six-digit code we emailed you to change your password.");

    public static readonly Error InvalidPasswordChangeCode =
        Error.Validation("AUTH_INVALID_PASSWORD_CHANGE_CODE",
            "That code is wrong or has expired. Check the six digits, or ask for a new one.");

    /// <summary>An admin with a passkey changes the password in the console, with the passkey, never with an emailed code.</summary>
    public static readonly Error PasswordChangeInConsole =
        Error.Forbidden("AUTH_PASSWORD_CHANGE_IN_CONSOLE",
            "Change this account's password in the admin console's Settings, with your passkey.");

    public static readonly Error InvalidResetCode =
        Error.Validation("AUTH_INVALID_RESET_CODE",
            "That code is wrong or has expired. Check the six digits, or ask for a new one.");

    /// <summary>
    /// Returned by login when the password was correct but the address has never been confirmed. The
    /// client routes on this code to the code-entry screen, and the handler has already mailed a fresh
    /// code by the time it is returned — so the user arrives there with something to type.
    /// </summary>
    /// <remarks>
    /// Only ever raised <em>after</em> the password check. Raising it first would be faster and would
    /// turn login into a way to ask "is this address registered?" without knowing any password.
    /// </remarks>
    public static readonly Error EmailNotVerified =
        Error.Forbidden("AUTH_EMAIL_NOT_VERIFIED",
            "Confirm your email address to finish setting up your account. We've sent you a new code.");

    /// <summary>
    /// One answer for a code that is wrong, expired, already used, or has run out of attempts. Which of
    /// those it was is exactly what someone guessing wants to know.
    /// </summary>
    public static readonly Error InvalidVerificationCode =
        Error.Validation("AUTH_INVALID_VERIFICATION_CODE",
            "That code is incorrect or has expired. Request a new one to try again.");
}
