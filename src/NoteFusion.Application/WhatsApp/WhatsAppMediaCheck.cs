using System.Buffers.Binary;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// What a downloaded WhatsApp file really is, read off its first bytes, never off the type the sender's phone declared
/// (Meta passes that on as it was given): a recording only goes on as a recording and a page as a page, so an "audio"
/// that is a PDF or a zip, or a "photo" that is a script, is refused here before the worker sees it. A picture's size is
/// read from its header, so one too large to draw (a decompression bomb) is refused before a pixel is decoded. Pure, so
/// every shape is a test.
/// </summary>
public static class WhatsAppMediaCheck
{
    /// <summary>A picture's longest side and its pixels, past which it is refused (a phone's photo is a tenth of it).</summary>
    public const int MaxImageSide = 12000;
    public const long MaxImagePixels = 40_000_000;

    public static readonly IReadOnlySet<string> AudioExtensions =
        new HashSet<string> { ".ogg", ".m4a", ".mp3", ".aac", ".amr", ".wav", ".flac", ".webm" };

    public static readonly IReadOnlySet<string> PageExtensions = new HashSet<string> { ".jpg", ".png", ".webp", ".pdf" };

    /// <summary>The file's extension by its contents, or null when it is nothing we read.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (StartsWith(b, "OggS"u8)) return ".ogg";
        if (StartsWith(b, "#!AMR"u8)) return ".amr";
        if (StartsWith(b, "fLaC"u8)) return ".flac";
        if (StartsWith(b, [0x1A, 0x45, 0xDF, 0xA3])) return ".webm";
        if (StartsWith(b, "%PDF-"u8)) return ".pdf";
        if (StartsWith(b, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return ".png";
        if (StartsWith(b, [0xFF, 0xD8, 0xFF])) return ".jpg";
        if (b.Length >= 12 && StartsWith(b, "RIFF"u8))
        {
            if (b.Slice(8, 4).SequenceEqual("WAVE"u8)) return ".wav";
            if (b.Slice(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
            return null;
        }
        if (b.Length >= 8 && b.Slice(4, 4).SequenceEqual("ftyp"u8)) return ".m4a";
        if (StartsWith(b, "ID3"u8)) return ".mp3";
        if (b.Length >= 2 && b[0] == 0xFF)
        {
            if ((b[1] & 0xF6) == 0xF0) return ".aac"; // ADTS: sync, MPEG-4/2, layer 00
            if ((b[1] & 0xE0) == 0xE0 && (b[1] & 0x06) != 0) return ".mp3"; // an MPEG audio frame's sync and a layer
        }
        return null;
    }

    /// <summary>The media type the worker is told, from the sniffed extension.</summary>
    public static string MimeOf(string ext) => ext switch
    {
        ".ogg" => "audio/ogg",
        ".amr" => "audio/amr",
        ".flac" => "audio/flac",
        ".webm" => "audio/webm",
        ".wav" => "audio/wav",
        ".m4a" => "audio/mp4",
        ".mp3" => "audio/mpeg",
        ".aac" => "audio/aac",
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" => "image/jpeg",
        ".webp" => "image/webp",
        _ => "application/octet-stream",
    };

    /// <summary>A picture whose header says it is too large to draw; false when it fits or its size cannot be read.</summary>
    public static bool ImageTooLarge(ReadOnlySpan<byte> b, string ext)
        => ImageSize(b, ext) is { } size
           && (size.Width > MaxImageSide || size.Height > MaxImageSide || (long)size.Width * size.Height > MaxImagePixels);

    /// <summary>A PNG's, JPEG's or WebP's width and height from its header, or null.</summary>
    public static (int Width, int Height)? ImageSize(ReadOnlySpan<byte> b, string ext)
    {
        switch (ext)
        {
            case ".png" when b.Length >= 24:
                return ((int)BinaryPrimitives.ReadUInt32BigEndian(b[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(b[20..]));
            case ".jpg":
                return JpegSize(b);
            case ".webp" when b.Length >= 30:
                var chunk = b.Slice(12, 4);
                if (chunk.SequenceEqual("VP8X"u8))
                    return (1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
                if (chunk.SequenceEqual("VP8 "u8))
                    return (BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF);
                if (chunk.SequenceEqual("VP8L"u8) && b.Length >= 25)
                {
                    var bits = BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
                    return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
                }
                return null;
            default:
                return null;
        }
    }

    // The first start-of-frame marker's height and width; markers walked by their lengths.
    private static (int, int)? JpegSize(ReadOnlySpan<byte> b)
    {
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) return null;
            var marker = b[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
            var length = b[i + 2] << 8 | b[i + 3];
            if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
                return (b[i + 7] << 8 | b[i + 8], b[i + 5] << 8 | b[i + 6]);
            if (length < 2) return null;
            i += 2 + length;
        }
        return null;
    }

    private static bool StartsWith(ReadOnlySpan<byte> b, ReadOnlySpan<byte> prefix) => b.Length >= prefix.Length && b[..prefix.Length].SequenceEqual(prefix);
}
