using System.Globalization;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>Notes' expected failures. While it is off or not allowed, every route answers <see cref="Off"/> as a bare 404.</summary>
public static class AssistantErrors
{
    public static readonly Error Off = Error.NotFound("ASSISTANT_OFF", "Notes isn't available.");

    public static readonly Error DailyLimit = Error.Forbidden(
        "ASSISTANT_DAILY_LIMIT", "That's as much as Notes answers in one day. Please ask again tomorrow.");

    /// <summary>An admin switched Notes off on this account (<c>AssistantRestriction</c>): no message is taken.</summary>
    public static readonly Error Blocked = Error.Forbidden(
        "ASSISTANT_BLOCKED", "Notes is switched off on your account. If you think that's a mistake, chat with us.");

    /// <summary>Claude declined too many of this account's requests lately (<see cref="AssistantAbuse"/>): no message is taken for now.</summary>
    public static readonly Error Paused = Error.Forbidden(
        "ASSISTANT_PAUSED", "Notes is paused on your account for now. If you think that's a mistake, chat with us.");

    public static readonly Error NotFound = Error.NotFound("ASSISTANT_NOT_FOUND", "We couldn't find that.");

    public static readonly Error PageType = Error.Validation(
        "ASSISTANT_PAGE_TYPE", "Send a photo (JPG, PNG or WebP) or a PDF.");

    /// <summary>A PDF over 20 MB, which Claude could not be sent (the page type's code, in words that say why).</summary>
    public static readonly Error PageTooLarge = Error.Validation(
        PageType.Code, "A PDF can be at most 20 MB. Send a photo of the page, or a PDF of just that page.");

    /// <summary>A free account's message names no phone, so its free credits could not be counted per phone.</summary>
    public static readonly Error DeviceRequired = Error.Validation(
        "ASSISTANT_DEVICE_REQUIRED", "Please update the app to keep using Notes' free credits.");

    /// <summary>The code a refused request body has always answered with (the API's validation failures).</summary>
    public const string ValidationCode = "Validation.Failed";

    public static readonly Error EmptyMessage = Error.Validation(ValidationCode, "Write a message first.");

    public static readonly Error MessageTooLong = Error.Validation(ValidationCode, "A message is at most 2,000 characters.");

    public static readonly Error Notation = Error.Validation(ValidationCode, "Say whether the page is staff or tonic solfa.");

    public static readonly Error TooManyEdits = Error.Validation(
        "ASSISTANT_TOO_MANY_EDITS", "Offer at most 10 changes, each a short phrase.");

    public static readonly Error TooLong = Error.Failure(
        "ASSISTANT_TOO_LONG", "That needed more steps than Notes takes for one answer. Try asking in smaller parts.");

    /// <summary>A page (or any transcription) the engine has not finished; the sheet goes to the Library when it has.</summary>
    public static readonly Error StillReading = Error.Failure(
        "ASSISTANT_STILL_READING", "That is still being read. The sheet will be in the Library when it's ready.");

    /// <summary>A transcription that ended without a sheet.</summary>
    public static readonly Error NotRead = Error.Failure("ASSISTANT_NOT_READ", "That couldn't be read into a sheet.");

    /// <summary><c>read_page</c> in a conversation no page was sent in.</summary>
    public static readonly Error NoPage = Error.NotFound("ASSISTANT_NO_PAGE", "No photo or PDF was sent in this conversation.");

    /// <summary>A tool that broke (threw) rather than answering; Claude is told and the turn goes on.</summary>
    public static readonly Error ToolFailed = Error.Failure("ASSISTANT_TOOL_FAILED", "That tool failed; try another way.");

    /// <summary>A call past <see cref="AssistantSettings.MaxCallsPerReply"/> in one reply: not run.</summary>
    public static readonly Error TooManyCalls = Error.Validation(
        "ASSISTANT_TOO_MANY_CALLS", $"Too many calls at once; ask for at most {AssistantSettings.MaxCallsPerReply}.");

    /// <summary>A call of <paramref name="tool"/> past what one turn may make of it (<see cref="AssistantTools.TurnLimit"/>): not run.</summary>
    public static Error EnoughOf(string tool) => Error.Validation(
        "ASSISTANT_TOOL_LIMIT", $"That is enough {tool} for this message; answer with what you have.");

    /// <summary>A conversation is not deleted while one of its turns is being answered (or is claimed as the delete is written).</summary>
    public static readonly Error Busy = Error.Conflict(
        "ASSISTANT_BUSY", "Wait for Notes to finish answering, then delete it.");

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
