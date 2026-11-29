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

    public static readonly Error NotLinked =
        Error.NotFound("WHATSAPP_NOT_LINKED", "No WhatsApp number is linked to this account.");

    public static readonly Error Off =
        Error.Network("WHATSAPP_OFF", "WhatsApp is not set up.");

    public static readonly Error MediaTooLarge =
        Error.Validation("WHATSAPP_MEDIA_TOO_LARGE", "That file is too large.");

    public static readonly Error MediaUnavailable =
        Error.Network("WHATSAPP_MEDIA_UNAVAILABLE", "The file could not be downloaded from WhatsApp.");
}
