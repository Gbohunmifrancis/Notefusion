using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>What happened to an account's WhatsApp link.</summary>
public enum WhatsAppLinkChangeKind
{
    /// <summary>A number was linked to an account that had none.</summary>
    Connected = 1,

    /// <summary>A number was unlinked and none took its place.</summary>
    Disconnected = 2,

    /// <summary>A number was linked in place of the one the account had (one number an account).</summary>
    Replaced = 3,
}

/// <summary>Where the change was made.</summary>
public enum WhatsAppLinkChangeBy
{
    /// <summary>The account itself, on the website or in the app (opening a link, Disconnect).</summary>
    App = 1,

    /// <summary>The number, in the chat ("unlink", or the code that finished a link).</summary>
    Chat = 2,

    /// <summary>An admin, for the account.</summary>
    Admin = 3,
}

/// <summary>
/// One change to an account's WhatsApp link, kept so every client can tell the person once ("WhatsApp connected",
/// "WhatsApp changed", "WhatsApp disconnected"), wherever it was made. The numbers are kept masked only
/// ("+234 •••• 1234"), never in full. <see cref="NoticeSentAtUtc"/> marks the notices that follow a change (the
/// inbox's security notice, a line to the number that was let go) as dealt with, so each goes once. Gone with the
/// account. STOP is not a change: the number stays linked, it is only not written to.
/// </summary>
public class WhatsAppLinkChange : BaseEntity
{
    private WhatsAppLinkChange() { } // EF Core

    public const int NumberMaxLength = 100;

    public Guid UserId { get; private set; }
    public WhatsAppLinkChangeKind Kind { get; private set; }
    public WhatsAppLinkChangeBy By { get; private set; }

    /// <summary>The number linked now (connected, replaced) or the one let go (disconnected), masked.</summary>
    public string Number { get; private set; } = string.Empty;

    /// <summary>For a replacement, the number the account had before, masked.</summary>
    public string? PreviousNumber { get; private set; }

    /// <summary>The contact that was let go (replaced or disconnected), to tell it in the chat; null for a connection.</summary>
    public Guid? PreviousContactId { get; private set; }

    public DateTime AtUtc { get; private set; }

    /// <summary>When the notices that follow it were dealt with; null while they wait.</summary>
    public DateTime? NoticeSentAtUtc { get; private set; }

    public static WhatsAppLinkChange Connected(Guid userId, string number, WhatsAppLinkChangeBy by, DateTime utcNow)
        => Make(userId, WhatsAppLinkChangeKind.Connected, by, number, null, null, utcNow);

    public static WhatsAppLinkChange Replaced(
        Guid userId, string number, string previousNumber, Guid previousContactId, WhatsAppLinkChangeBy by, DateTime utcNow)
        => Make(userId, WhatsAppLinkChangeKind.Replaced, by, number, Guard.NotNullOrWhiteSpace(previousNumber), previousContactId, utcNow);

    public static WhatsAppLinkChange Disconnected(Guid userId, string number, Guid contactId, WhatsAppLinkChangeBy by, DateTime utcNow)
        => Make(userId, WhatsAppLinkChangeKind.Disconnected, by, number, null, contactId, utcNow);

    public void NoticeSent(DateTime utcNow) => NoticeSentAtUtc ??= utcNow;

    private static WhatsAppLinkChange Make(
        Guid userId, WhatsAppLinkChangeKind kind, WhatsAppLinkChangeBy by, string number, string? previous, Guid? previousContactId,
        DateTime utcNow)
        => new()
        {
            UserId = Guard.AgainstEmpty(userId),
            Kind = kind,
            By = by,
            Number = Clip(Guard.NotNullOrWhiteSpace(number)),
            PreviousNumber = previous is null ? null : Clip(previous),
            PreviousContactId = previousContactId,
            AtUtc = utcNow,
        };

    private static string Clip(string text) => text.Length <= NumberMaxLength ? text : text[..NumberMaxLength];
}
