using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

public static class WhatsAppErrors
{
    /// <summary>A link from the chat that is unknown, already used or more than a day old.</summary>
    public static readonly Error LinkInvalid =
        Error.Validation("WHATSAPP_LINK_INVALID", "That WhatsApp link has expired or was already used. Send \"link\" to NoteFusion on WhatsApp for a new one.");

    /// <summary>The WhatsApp contact is linked to another NoteFusion account.</summary>
    public static readonly Error LinkTaken =
        Error.Conflict("WHATSAPP_LINK_TAKEN", "That WhatsApp number is already linked to another NoteFusion account.");

    /// <summary>The account already has as many WhatsApp numbers linked as one account may (<c>WhatsApp__MaxNumbersPerAccount</c>).</summary>
    public static Error LinkTooMany(int max) =>
        Error.Conflict("WHATSAPP_LINK_TOO_MANY",
            $"This account already has {Numbers(max)} linked, the most one account can have. Unlink WhatsApp in your account first, then open the link from the chat again.");

    /// <summary>The number worked for another account and then another within <c>WhatsApp__RelinkCooldownDays</c>.</summary>
    public static Error RelinkTooSoon(int days) =>
        Error.Conflict("WHATSAPP_RELINK_TOO_SOON",
            $"This WhatsApp number has already moved between NoteFusion accounts in the last {days} days. Link it to one of those accounts, or try again later.");

    private static string Numbers(int n) => n == 1 ? "a WhatsApp number" : $"{n} WhatsApp numbers";

    /// <summary>More connect codes asked for in an hour than <c>WhatsAppLinkCode.StartsPerHour</c>.</summary>
    public static readonly Error StartTooMany =
        Error.Validation("WHATSAPP_START_TOO_MANY", "That's a lot of codes for one hour. Use the last one you were shown, or try again in an hour.");

    public static readonly Error NotLinked =
        Error.NotFound("WHATSAPP_NOT_LINKED", "No WhatsApp number is linked to this account.");

    public static readonly Error Off =
        Error.Network("WHATSAPP_OFF", "WhatsApp is not set up.");

    public static readonly Error MediaTooLarge =
        Error.Validation("WHATSAPP_MEDIA_TOO_LARGE", "That file is too large.");

    public static readonly Error MediaUnavailable =
        Error.Network("WHATSAPP_MEDIA_UNAVAILABLE", "The file could not be downloaded from WhatsApp.");
}
