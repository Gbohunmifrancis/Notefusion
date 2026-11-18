using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

public static class LiveSolfaErrors
{
    /// <summary>Live Tonic Solfa asked for by an account that is not on Pro (its own or a choir seat).</summary>
    public static readonly Error ProOnly =
        Error.Forbidden("LIVE_SOLFA_PRO_ONLY", "Live Tonic Solfa is part of Pro.");

    /// <summary>The day's live minutes are used; they come back at the member's midnight.</summary>
    public static readonly Error DayUsed =
        Error.Forbidden("LIVE_SOLFA_DAY_USED", $"You've used today's {LiveSolfa.LiveSolfaRules.DailySeconds / 60} live minutes. They come back at midnight.");

    public static readonly Error NotFound =
        Error.NotFound("LIVE_SOLFA_NOT_FOUND", "That live session isn't running.");
}
