using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>A page as Claude is sent it: the bytes and their media type.</summary>
public sealed record PreparedPage(byte[] Data, string MediaType);

/// <summary>
/// A photo or PDF sent to Notes made ready for Claude before it is kept: a photo turned the way its camera saw it and made at
/// most 2000 pixels on its longest side, as a JPEG (a phone's photo is over the API's 5 MB image limit); a PDF as it is, when it
/// starts as a PDF does, up to 20 MB (<see cref="AssistantErrors.PageTooLarge"/>). Anything else, or a picture that cannot be
/// read, is <see cref="AssistantErrors.PageType"/>.
/// </summary>
public interface IPageImages
{
    /// <param name="mediaType"><c>application/pdf</c> for a PDF; any image type for a photo (the picture is read for what it is).</param>
    Result<PreparedPage> Prepare(byte[] data, string mediaType);
}
