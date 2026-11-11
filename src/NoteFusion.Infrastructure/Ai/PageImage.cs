using NoteFusion.Application.Assistant;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Shared.Results;
using SkiaSharp;

namespace NoteFusion.Infrastructure.Ai;

/// <summary>
/// A page as Claude is sent it, for the solfa page reader and Notes alike: a photo turned the way its camera saw it and made at
/// most <see cref="LongestSide"/> pixels on its longest side (Claude reads no more detail than about that, and the request stays
/// small), as a JPEG; a PDF as it is.
/// </summary>
internal static class PageImage
{
    public const int LongestSide = 2000;
    public const string Pdf = "application/pdf";
    public const string Jpeg = "image/jpeg";

    /// <summary>The page ready to send; null for a photo that is no picture (or too many pixels to decode).</summary>
    public static (byte[] Data, string MediaType)? Prepare(byte[] data, string mediaType)
    {
        if (string.Equals(mediaType, Pdf, StringComparison.OrdinalIgnoreCase))
            return (data, Pdf);
        if (data.Length == 0)
            return null;

        using var bytes = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(bytes);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height > AvatarImage.MaxPixels)
            return null;
        using var stored = SKBitmap.Decode(codec);
        if (stored is null || stored.Width == 0 || stored.Height == 0)
            return null;
        using var turned = AvatarImage.Upright(stored, codec.EncodedOrigin);
        var upright = turned ?? stored;
        var scale = Math.Min(1.0, (double)LongestSide / Math.Max(upright.Width, upright.Height));
        using var sized = scale < 1.0
            ? upright.Resize(new SKImageInfo((int)Math.Round(upright.Width * scale), (int)Math.Round(upright.Height * scale)), SKSamplingOptions.Default)
            : null;
        using var image = SKImage.FromBitmap(sized ?? upright);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        return encoded is null ? null : (encoded.ToArray(), Jpeg);
    }
}

/// <summary><see cref="IPageImages"/> on <see cref="PageImage"/>, with Notes' PDF limit.</summary>
internal sealed class PageImages : IPageImages
{
    /// <summary>
    /// The most a PDF sent to Claude may be: it goes as base64, a third larger, and is sent again with the next turn, while the
    /// Messages API takes 32 MB a request.
    /// </summary>
    public const int MaxPdfBytes = 20 * 1024 * 1024;

    public Result<PreparedPage> Prepare(byte[] data, string mediaType)
    {
        if (string.Equals(mediaType, PageImage.Pdf, StringComparison.OrdinalIgnoreCase))
        {
            // Read for what it is, as a photo is decoded: a file named .pdf that is not one is no page.
            if (!data.AsSpan().StartsWith("%PDF-"u8))
                return AssistantErrors.PageType;
            if (data.Length > MaxPdfBytes)
                return AssistantErrors.PageTooLarge;
        }
        return PageImage.Prepare(data, mediaType) is { } page ? new PreparedPage(page.Data, page.MediaType) : AssistantErrors.PageType;
    }
}
