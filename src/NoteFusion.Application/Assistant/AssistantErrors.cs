using System.Globalization;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>Notes' expected failures. While it is off or not allowed, every route answers <see cref="Off"/> as a bare 404.</summary>
public static class AssistantErrors
{
    public static readonly Error Off = Error.NotFound("ASSISTANT_OFF", "Notes isn't available.");

    public static readonly Error DailyLimit = Error.Forbidden(
        "ASSISTANT_DAILY_LIMIT", "That's as much as Notes answers in one day. Please ask again tomorrow.");

    public static readonly Error NotFound = Error.NotFound("ASSISTANT_NOT_FOUND", "We couldn't find that.");

    public static readonly Error PageType = Error.Validation(
        "ASSISTANT_PAGE_TYPE", "Send a photo (JPG, PNG or WebP) or a PDF.");

    public static readonly Error TooManyEdits = Error.Validation(
        "ASSISTANT_TOO_MANY_EDITS", "Offer at most 10 changes, each a short phrase.");

    public static readonly Error TooLong = Error.Failure(
        "ASSISTANT_TOO_LONG", "That needed more steps than Notes takes for one answer. Try asking in smaller parts.");

    public static readonly Error Stalled = Error.Failure(
        "ASSISTANT_STALLED", "That answer didn't finish. Nothing was charged; please ask again.");

    /// <summary>
    /// Out of credits. <paramref name="resetsAtUtc"/> is when Pro's month comes back (<see cref="AssistantBalance.ResetsAtUtc"/>),
    /// named as the UTC date; a free account's never come back, so it is null and nothing more is said.
    /// </summary>
    public static Error NoCredits(DateTime? resetsAtUtc)
        => Error.Forbidden(
            "ASSISTANT_NO_CREDITS",
            resetsAtUtc is { } at
                ? $"You've used your Notes credits. They come back on {at.ToString("d MMMM", CultureInfo.InvariantCulture)}."
                : "You've used your Notes credits.");
}
