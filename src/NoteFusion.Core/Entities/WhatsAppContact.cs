using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// Someone who messaged NoteFusion's WhatsApp number. Known by Meta's business-scoped user id (the BSUID,
/// <c>contacts[].user_id</c>), which every message carries even when the phone number is hidden behind a username;
/// the number is kept when Meta sends it, and used to address replies. A contact is not an account: it may be linked to
/// one (<see cref="UserId"/>, by a one-day link the contact opens while signed in, confirmed by sending the code the
/// website then shows from this number), and then its messages are that
/// account's transcriptions; unlinked, it gets the website's one anonymous preview. Linked rows lose the link, not the
/// row, when the account is erased.
/// </summary>
public class WhatsAppContact : BaseEntity
{
    private WhatsAppContact() { } // EF Core

    public const int UserKeyMaxLength = 100;
    public const int WaIdMaxLength = 32;
    public const int NameMaxLength = 100;

    /// <summary>How long a link sent in the chat may be opened: a day, after which "link" asks for a fresh one.</summary>
    public static readonly TimeSpan LinkTokenLifetime = TimeSpan.FromDays(1);

    /// <summary>How long after the person's last message we may write freely (Meta's customer service window).</summary>
    public static readonly TimeSpan ServiceWindow = TimeSpan.FromHours(24);

    /// <summary>Meta's business-scoped user id ("US.13491208655302741918"): who this is, whatever their number shows.</summary>
    public string UserKey { get; private set; } = string.Empty;

    /// <summary>Their WhatsApp number as Meta gives it (digits, country code first); null when they show a username only.</summary>
    public string? WaId { get; private set; }

    /// <summary>Their WhatsApp profile name, as last seen.</summary>
    public string? Name { get; private set; }

    /// <summary>The NoteFusion account this contact is linked to; null until linked (and after the account is erased).</summary>
    public Guid? UserId { get; private set; }

    /// <summary>SHA-256 (hex) of the link token last sent in the chat; the token itself is never kept.</summary>
    public string? LinkTokenHash { get; private set; }

    public DateTime? LinkTokenExpiresAtUtc { get; private set; }
    public DateTime? LinkedAtUtc { get; private set; }

    /// <summary>How long the code shown on the website after opening a link may be sent from this number.</summary>
    public static readonly TimeSpan PendingLinkLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The account that opened this contact's link and waits for the number to confirm it, by sending the 6-digit code the
    /// website showed: only someone holding both the account and the number can link them, so a link forwarded to
    /// someone else never ties their account to this number. Null when nothing waits.
    /// </summary>
    public Guid? PendingLinkUserId { get; private set; }

    /// <summary>SHA-256 (hex) of the contact's id and that code; the code itself is never kept.</summary>
    public string? PendingLinkCodeHash { get; private set; }

    public DateTime? PendingLinkExpiresAtUtc { get; private set; }

    /// <summary>When their latest message was sent: the start of the 24-hour window replies must fall in.</summary>
    public DateTime? LastInboundAtUtc { get; private set; }

    /// <summary>When they sent STOP; nothing but START is answered while set.</summary>
    public DateTime? OptedOutAtUtc { get; private set; }

    /// <summary>
    /// Since when they asked for practice reminders here ("remind me"); null when they have not, or said "reminders off".
    /// Only a linked contact is reminded, on its account's own practice days and hour.
    /// </summary>
    public DateTime? RemindersFromUtc { get; private set; }

    /// <summary>
    /// Since when the account's security codes (a password reset's, an admin's phone code) also come here, as the
    /// account asked in its settings; null when off. Only ever read while the contact is linked and has a number.
    /// </summary>
    public DateTime? SecurityCodesFromUtc { get; private set; }

    /// <summary>
    /// When an admin blocked this number from the console: nothing it sends is answered (STOP and START included) and
    /// nothing is sent to it, sheets, reminders and codes alike, until unblocked. Null when not blocked.
    /// </summary>
    public DateTime? BlockedAtUtc { get; private set; }

    /// <summary>Why the admin blocked it (1–300 characters), shown beside the number in the console.</summary>
    public string? BlockedReason { get; private set; }

    public const int BlockedReasonMaxLength = 300;

    public DateTime CreatedAtUtc { get; private set; }

    public bool OptedOut => OptedOutAtUtc is not null;

    public bool Blocked => BlockedAtUtc is not null;

    public bool WantsReminders => RemindersFromUtc is not null;

    public bool WantsSecurityCodes => SecurityCodesFromUtc is not null;

    public static WhatsAppContact Create(string userKey, DateTime utcNow)
    {
        var key = Guard.NotNullOrWhiteSpace(userKey).Trim();
        if (key.Length > UserKeyMaxLength)
            throw new ArgumentOutOfRangeException(nameof(userKey), "A WhatsApp user id is at most 100 characters.");
        return new WhatsAppContact { UserKey = key, CreatedAtUtc = utcNow };
    }

    /// <summary>
    /// A message from them, sent at <paramref name="sentAtUtc"/>: the window runs from their latest message, so a late
    /// redelivery of an older one never moves it back. The name and number are refreshed when Meta sends them.
    /// </summary>
    public void SeenAt(DateTime sentAtUtc, string? name, string? waId)
    {
        if (LastInboundAtUtc is null || sentAtUtc > LastInboundAtUtc)
            LastInboundAtUtc = sentAtUtc;
        if (!string.IsNullOrWhiteSpace(name))
            Name = Clip(name.Trim(), NameMaxLength);
        if (!string.IsNullOrWhiteSpace(waId) && waId.Trim().Length <= WaIdMaxLength)
            WaId = waId.Trim();
    }

    /// <summary>Keeps the hash of a fresh link token, valid for <see cref="LinkTokenLifetime"/>; any earlier one stops working.</summary>
    public void IssueLinkToken(string tokenHash, DateTime utcNow)
    {
        LinkTokenHash = Guard.NotNullOrWhiteSpace(tokenHash);
        LinkTokenExpiresAtUtc = utcNow + LinkTokenLifetime;
    }

    /// <summary>Whether <paramref name="tokenHash"/> is this contact's current link token and still in date.</summary>
    public bool CanLink(string tokenHash, DateTime utcNow)
        => LinkTokenHash is not null && LinkTokenExpiresAtUtc is { } expires && utcNow < expires
           && string.Equals(LinkTokenHash, tokenHash, StringComparison.Ordinal);

    /// <summary>Links the contact to <paramref name="userId"/>; the token is spent, so the link opens once.</summary>
    public void Link(Guid userId, DateTime utcNow)
    {
        UserId = Guard.AgainstEmpty(userId);
        LinkedAtUtc = utcNow;
        LinkTokenHash = null;
        LinkTokenExpiresAtUtc = null;
        ClearPendingLink();
    }

    /// <summary>
    /// The link was opened by <paramref name="userId"/>: the token is spent (it opens once) and the account waits
    /// <see cref="PendingLinkLifetime"/> for this number to send the code hashed as <paramref name="codeHash"/>.
    /// </summary>
    public void AwaitLink(Guid userId, string codeHash, DateTime utcNow)
    {
        PendingLinkUserId = Guard.AgainstEmpty(userId);
        PendingLinkCodeHash = Guard.NotNullOrWhiteSpace(codeHash);
        PendingLinkExpiresAtUtc = utcNow + PendingLinkLifetime;
        LinkTokenHash = null;
        LinkTokenExpiresAtUtc = null;
    }

    /// <summary>Whether an account waits for this number's code and it has not run out.</summary>
    public bool AwaitsLink(DateTime utcNow)
        => PendingLinkUserId is not null && PendingLinkExpiresAtUtc is { } expires && utcNow < expires;

    /// <summary>Whether <paramref name="codeHash"/> is the waiting link's code and still in date.</summary>
    public bool CanConfirmLink(string codeHash, DateTime utcNow)
        => AwaitsLink(utcNow) && PendingLinkCodeHash is not null
           && string.Equals(PendingLinkCodeHash, codeHash, StringComparison.Ordinal);

    /// <summary>Nothing waits any more: confirmed, a wrong code (one try), unlinked, or a fresh link.</summary>
    public void ClearPendingLink()
    {
        PendingLinkUserId = null;
        PendingLinkCodeHash = null;
        PendingLinkExpiresAtUtc = null;
    }

    /// <summary>Unlinked: its practice reminders stop too, as they are the account's.</summary>
    public void Unlink()
    {
        UserId = null;
        LinkedAtUtc = null;
        RemindersFromUtc = null;
        SecurityCodesFromUtc = null;
        ClearPendingLink();
    }

    public void OptOut(DateTime utcNow) => OptedOutAtUtc ??= utcNow;

    public void OptIn() => OptedOutAtUtc = null;

    /// <summary>An admin's block, with their reason; blocking again keeps the first time and takes the new reason.</summary>
    public void Block(string reason, DateTime utcNow)
    {
        var text = Guard.NotNullOrWhiteSpace(reason).Trim();
        BlockedReason = Clip(text, BlockedReasonMaxLength);
        BlockedAtUtc ??= utcNow;
    }

    public void Unblock()
    {
        BlockedAtUtc = null;
        BlockedReason = null;
    }

    /// <summary>Practice reminders on from now (kept from the first time when asked again).</summary>
    public void RemindersOn(DateTime utcNow) => RemindersFromUtc ??= utcNow;

    public void RemindersOff() => RemindersFromUtc = null;

    /// <summary>Security codes here too, from now (kept from the first time when asked again).</summary>
    public void SecurityCodesOn(DateTime utcNow) => SecurityCodesFromUtc ??= utcNow;

    public void SecurityCodesOff() => SecurityCodesFromUtc = null;

    /// <summary>Whether a free-form reply may be sent now: within 24 hours of their latest message.</summary>
    public bool InWindow(DateTime utcNow) => LastInboundAtUtc is { } last && utcNow - last < ServiceWindow;

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];
}
