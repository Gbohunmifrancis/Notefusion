using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

/// <summary>Refusals from the console's Choir leads page (module: admin).</summary>
public static class ChoirLeadErrors
{
    public static readonly Error NotFound =
        Error.NotFound("CHOIR_LEAD_NOT_FOUND", "That choir lead no longer exists. Reload the list.");

    public static readonly Error NotesTooLong =
        Error.Validation("CHOIR_LEAD_NOTES_TOO_LONG", $"Notes are at most {ChoirLead.NotesMaxLength} characters.");

    public static readonly Error UnknownStatus =
        Error.Validation("CHOIR_LEAD_UNKNOWN_STATUS", "That is not a choir lead status.");

    public static readonly Error NothingToChange =
        Error.Validation("CHOIR_LEAD_NOTHING_TO_CHANGE", "Send a status or notes to change.");
}
