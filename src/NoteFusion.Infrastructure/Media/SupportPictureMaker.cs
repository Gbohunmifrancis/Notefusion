using NoteFusion.Application.Support;
using NoteFusion.Shared.Results;
using SkiaSharp;

namespace NoteFusion.Infrastructure.Media;

/// <summary>
/// <see cref="ISupportPictureMaker"/> on Skia: the upload is read only as a JPEG, PNG or WebP (its signature, then Skia's own
/// reading of its format, must agree), its size is checked from its header before a pixel is decoded, a picture with more than
/// one frame is refused, and the one kept is drawn afresh: turned upright, scaled to at most
/// <see cref="SupportPictureRules.LongestSide"/>, flattened onto white and encoded as a new JPEG. The new file carries none of
/// the upload's bytes: no EXIF (a phone's location included), no comment, no trailing data after the picture.
/// </summary>
internal sealed class SupportPictureMaker : ISupportPictureMaker
{
    /// <summary>
    /// Decodes at once: each can hold a picture's pixels (up to about 100 MB at <see cref="SupportPictureRules.MaxPixels"/>), and a
    /// burst of uploads waits its turn rather than taking the server's memory.
    /// </summary>
    private const int AtOnce = 2;

    private static readonly SemaphoreSlim Turn = new(AtOnce, AtOnce);

    public async Task<Result<PreparedSupportPicture>> MakeAsync(byte[] upload, CancellationToken ct)
    {
        await Turn.WaitAsync(ct);
        try
        {
            return Make(upload);
        }
        finally
        {
            Turn.Release();
        }
    }

    internal static Result<PreparedSupportPicture> Make(byte[] upload)
    {
        if (upload.Length == 0 || upload.Length > SupportPictureRules.MaxUploadBytes)
            return upload.Length == 0 ? SupportErrors.PictureType : SupportErrors.PictureTooLarge;
        if (!SupportPictureRules.LooksLikeAllowedPicture(upload))
            return SupportErrors.PictureType;

        using var data = SKData.CreateCopy(upload);
        using var codec = SKCodec.Create(data);
        if (codec is null
            || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp)
            || codec.FrameCount > 1)
            return SupportErrors.PictureType;

        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0
            || info.Width > SupportPictureRules.MaxSide || info.Height > SupportPictureRules.MaxSide
            || (long)info.Width * info.Height > SupportPictureRules.MaxPixels)
            return SupportErrors.PictureType;

        // Decoded into a plain 8-bit RGBA bitmap of the header's size, whatever the file asks for.
        using var stored = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var read = codec.GetPixels(stored.Info, stored.GetPixels());
        if (read is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return SupportErrors.PictureType;

        using var turned = AvatarImage.Upright(stored, codec.EncodedOrigin);
        var upright = turned ?? stored;

        var scale = Math.Min(1.0, (double)SupportPictureRules.LongestSide / Math.Max(upright.Width, upright.Height));
        var width = Math.Max(1, (int)Math.Round(upright.Width * scale));
        var height = Math.Max(1, (int)Math.Round(upright.Height * scale));

        // JPEG has no transparency: what was see-through is drawn on white, as the chat shows it.
        using var flat = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(flat))
        {
            canvas.Clear(SKColors.White);
            using var image = SKImage.FromBitmap(upright);
            canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }

        using var encoded = flat.Encode(SKEncodedImageFormat.Jpeg, SupportPictureRules.JpegQuality);
        if (encoded is null || encoded.Size == 0)
            return SupportErrors.PictureType;
        return new PreparedSupportPicture(encoded.ToArray(), width, height);
    }
}
