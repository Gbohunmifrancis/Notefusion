using System.Reflection;
using NoteFusion.Application.Social.Drafting;
using SkiaSharp;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// Draws carousel slides as 1080×1350 JPEGs (Instagram's 4:5 portrait) in NoteFusion's colours: the brand mark and the
/// slide's place at the top, its title (Archivo, shrunk until it fits) and words (Instrument Sans), and the site's address
/// and a line of solfa at the foot. The first slide is the cover: its title alone, large. Themes: blue (white on the brand
/// blue), night (on the Night canvas) and paper (ink on the light canvas). Fonts are embedded (SIL OFL 1.1), so the
/// container needs none installed.
/// </summary>
internal sealed class SkiaSlideRenderer : ISlideRenderer
{
    public const int Width = 1080;
    public const int Height = 1350;
    private const float Margin = 96;

    private sealed record Theme(SKColor Background, SKColor Ink, SKColor Accent, SKColor Soft);

    private static readonly Dictionary<string, Theme> Themes = new()
    {
        ["blue"] = new(new SKColor(0x25, 0x63, 0xEB), SKColors.White, new SKColor(0xDB, 0xE7, 0xFF), new SKColor(0xFF, 0xFF, 0xFF, 0x70)),
        ["night"] = new(new SKColor(0x0B, 0x11, 0x20), SKColors.White, new SKColor(0x60, 0xA5, 0xFA), new SKColor(0xFF, 0xFF, 0xFF, 0x55)),
        ["paper"] = new(new SKColor(0xF4, 0xF7, 0xFC), new SKColor(0x0F, 0x17, 0x2A), new SKColor(0x25, 0x63, 0xEB), new SKColor(0x0F, 0x17, 0x2A, 0x55)),
    };

    private static readonly Lazy<SKTypeface> Display = new(() => Load("NoteFusion.Fonts.Archivo.ttf"));
    private static readonly Lazy<SKTypeface> Sans = new(() => Load("NoteFusion.Fonts.InstrumentSans.ttf"));

    /// <summary>The embedded faces, for the blog's covers too.</summary>
    internal static SKTypeface DisplayFace => Display.Value;
    internal static SKTypeface SansFace => Sans.Value;

    private static SKTypeface Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The embedded font {name} is missing.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException($"{name} is not a font.");
    }

    public IReadOnlyList<MemoryStream> Render(IReadOnlyList<SocialSlide> slides, string theme)
    {
        var t = Themes.GetValueOrDefault(theme) ?? Themes["blue"];
        return slides.Select((s, i) => Draw(s, i, slides.Count, t)).ToList();
    }

    private static MemoryStream Draw(SocialSlide slide, int index, int count, Theme t)
    {
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        var canvas = surface.Canvas;
        canvas.Clear(t.Background);
        using var ink = new SKPaint { Color = t.Ink, IsAntialias = true };
        using var accent = new SKPaint { Color = t.Accent, IsAntialias = true };
        using var soft = new SKPaint { Color = t.Soft, IsAntialias = true };

        // The mark and the slide's place.
        using (var mark = new SKFont(Sans.Value, 38) { Embolden = true })
        {
            canvas.DrawText("NoteFusion", Margin, Margin + 20, SKTextAlign.Left, mark, accent);
            if (count > 1) // a flyer is one card: no place to show
                canvas.DrawText($"{index + 1}/{count}", Width - Margin, Margin + 20, SKTextAlign.Right, mark, soft);
        }

        var width = Width - 2 * Margin;
        var cover = index == 0 && count > 1; // a flyer lays out like a card: its title, then its words
        var top = cover ? 360f : 300f;
        var bottom = Height - 240f;

        // The title: as large as fits (the cover larger), then the words under it.
        var titleSize = cover ? 124f : 92f;
        List<string> titleLines;
        while (true)
        {
            using var f = new SKFont(Display.Value, titleSize) { Embolden = true };
            titleLines = Wrap(slide.Title, f, width);
            var bodyRoom = slide.Body.Length == 0 || cover ? 0 : 260;
            if (titleLines.Count * titleSize * 1.12f <= bottom - top - bodyRoom || titleSize <= 48)
                break;
            titleSize -= 6;
        }

        // The words' size and lines, so the whole block (title, gap, words) can be centred between the mark and the foot.
        var bodySize = cover ? 50f : 52f;
        var bodyLines = new List<string>();
        if (slide.Body.Length > 0)
        {
            while (true)
            {
                using var f = new SKFont(Sans.Value, bodySize);
                bodyLines = Wrap(slide.Body, f, width);
                if (titleLines.Count * titleSize * 1.12f + 60 + bodyLines.Count * bodySize * 1.38f <= bottom - top || bodySize <= 30)
                    break;
                bodySize -= 3;
            }
        }
        var block = titleLines.Count * titleSize * 1.12f + (bodyLines.Count > 0 ? 60 + bodyLines.Count * bodySize * 1.38f : 0);
        var y = Math.Max(top, (Height - block) / 2);

        using (var f = new SKFont(Display.Value, titleSize) { Embolden = true })
        {
            foreach (var line in titleLines)
            {
                y += titleSize;
                canvas.DrawText(line, Margin, y, SKTextAlign.Left, f, ink);
                y += titleSize * 0.12f;
            }
        }

        if (bodyLines.Count > 0)
        {
            y += 60;
            using var bodyFont = new SKFont(Sans.Value, bodySize);
            using var bodyPaint = new SKPaint { Color = t.Ink.WithAlpha(0xE6), IsAntialias = true };
            foreach (var line in bodyLines)
            {
                y += bodySize * 1.38f;
                canvas.DrawText(line, Margin, y, SKTextAlign.Left, bodyFont, bodyPaint);
            }
        }

        // The foot: the site, and the scale the app writes in.
        using (var foot = new SKFont(Sans.Value, 36) { Embolden = true })
            canvas.DrawText("notefusion.studio", Margin, Height - Margin, SKTextAlign.Left, foot, accent);
        using (var solfa = new SKFont(Sans.Value, 36))
            canvas.DrawText("d  r  m  f  s  l  t  d'", Width - Margin, Height - Margin, SKTextAlign.Right, solfa, soft);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92);
        var output = new MemoryStream();
        data.SaveTo(output);
        output.Position = 0;
        return output;
    }

    /// <summary>The text in lines no wider than <paramref name="width"/> (a word too long for a line has one of its own).</summary>
    internal static List<string> Wrap(string text, SKFont font, float width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", string.Empty).Split('\n'))
        {
            var line = string.Empty;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = line.Length == 0 ? word : $"{line} {word}";
                if (line.Length > 0 && font.MeasureText(next) > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                {
                    line = next;
                }
            }
            if (line.Length > 0)
                lines.Add(line);
        }
        return lines;
    }
}
