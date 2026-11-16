using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

public static class CarolErrors
{
    public static readonly Error NotFound =
        Error.NotFound("CAROL_NOT_FOUND", "That carol isn't in the Christmas carol pack.");

    /// <summary>A carol's parts asked for by an account (or a visitor) without the pack or Pro. The free carol never is.</summary>
    public static readonly Error PackRequired =
        Error.Forbidden("CAROL_PACK_REQUIRED", "This carol's part tracks come with the Christmas carol pack or Pro.");
}
