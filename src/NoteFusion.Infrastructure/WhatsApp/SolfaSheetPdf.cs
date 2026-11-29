using System.Reflection;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Infrastructure.Social;
using SkiaSharp;

namespace NoteFusion.Infrastructure.WhatsApp;

/// <summary>
/// The solfa sent on WhatsApp as a PDF (Skia's PDF backend, A4 in points): the wordmark top left in NoteFusion's blue,
/// the title centred in the brand's sans, the doh, meter and pace under it in grey, then the solfa lines in JetBrains
/// Mono (SIL OFL 1.1, embedded) so every bar line stands under the one above; a page break when the page is full, and a
/// footer on every page with the page's number. A pure function of its three inputs.
/// </summary>
internal sealed class SolfaSheetPdf : ISolfaSheetPdf
{
    private const float PageWidth = 595;
    private const float PageHeight = 842;
    private const float Margin = 48;
    private const float LineSize = 10;
    private const float LineHeight = 16;
    private const float FooterY = PageHeight - 28;

    private static readonly SKColor Blue = new(0x25, 0x63, 0xEB);
    private static readonly SKColor Ink = new(0x0F, 0x17, 0x2A);
    private static readonly SKColor Grey = new(0x64, 0x74, 0x8B);

    private static readonly Lazy<SKTypeface> Mono = new(() => Load("NoteFusion.Fonts.JetBrainsMono.ttf"));

    private static SKTypeface Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The embedded font {name} is missing.");
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException($"{name} is not a font.");
    }

    public byte[] Build(string title, string subtitle, IReadOnlyList<string> lines)
    {
        using var sans = new SKFont(SkiaSlideRenderer.SansFace, 10);
        using var display = new SKFont(SkiaSlideRenderer.DisplayFace, 20) { Embolden = true };
        using var mono = new SKFont(Mono.Value, LineSize);
        using var paint = new SKPaint { IsAntialias = true };

        var pages = Paginate(lines, display, title);
        using var output = new MemoryStream();
        using (var document = SKDocument.CreatePdf(output, new SKDocumentPdfMetadata
               {
                   Title = title,
                   Creator = "NoteFusion",
                   Producer = "NoteFusion",
               }))
        {
            for (var p = 0; p < pages.Count; p++)
            {
                var canvas = document.BeginPage(PageWidth, PageHeight);
                var y = Margin;

                paint.Color = Blue;
                sans.Size = 11;
                sans.Embolden = true;
                canvas.DrawText("NoteFusion", Margin, y, SKTextAlign.Left, sans, paint);
                sans.Embolden = false;
                y += 30;

                if (p == 0)
                {
                    paint.Color = Ink;
                    foreach (var titleLine in Wrap(title, display, PageWidth - 2 * Margin))
                    {
                        canvas.DrawText(titleLine, PageWidth / 2, y, SKTextAlign.Center, display, paint);
                        y += 26;
                    }
                    if (subtitle.Length > 0)
                    {
                        paint.Color = Grey;
                        sans.Size = 11;
                        canvas.DrawText(subtitle, PageWidth / 2, y, SKTextAlign.Center, sans, paint);
                        y += 20;
                    }
                    y += 14;
                }

                paint.Color = Ink;
                foreach (var line in pages[p])
                {
                    canvas.DrawText(line, Margin, y, SKTextAlign.Left, mono, paint);
                    y += LineHeight;
                }

                paint.Color = Grey;
                sans.Size = 8.5f;
                canvas.DrawText("Written out by NoteFusion · notefusion.studio", Margin, FooterY, SKTextAlign.Left, sans, paint);
                canvas.DrawText($"{p + 1} / {pages.Count}", PageWidth - Margin, FooterY, SKTextAlign.Right, sans, paint);
                document.EndPage();
            }
            document.Close();
        }
        return output.ToArray();
    }

    /// <summary>The lines each page holds: the first page fewer, under the title. A line too wide is shrunk by nothing but
    /// split at the page's width, so nothing runs off the paper.</summary>
    private static List<List<string>> Paginate(IReadOnlyList<string> lines, SKFont display, string title)
    {
        var columns = (int)Math.Floor((PageWidth - 2 * Margin) / (LineSize * 0.6f));
        var fitted = new List<string>();
        foreach (var line in lines)
        {
            var rest = line;
            while (rest.Length > columns)
            {
                fitted.Add(rest[..columns]);
                rest = "  " + rest[columns..];
            }
            fitted.Add(rest);
        }

        var titleLines = Wrap(title, display, PageWidth - 2 * Margin).Count;
        var top = Margin + 30;
        var firstStart = top + titleLines * 26 + 20 + 14;
        var bottom = FooterY - 24;
        var firstRoom = Math.Max(1, (int)((bottom - firstStart) / LineHeight));
        var room = Math.Max(1, (int)((bottom - top) / LineHeight));

        var pages = new List<List<string>> { new() };
        foreach (var line in fitted)
        {
            var limit = pages.Count == 1 ? firstRoom : room;
            if (pages[^1].Count >= limit)
                pages.Add([]);
            pages[^1].Add(line);
        }
        return pages;
    }

    private static List<string> Wrap(string text, SKFont font, float width)
    {
        var result = new List<string>();
        var current = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length > 0 && font.MeasureText(candidate) > width)
            {
                result.Add(current);
                current = word;
            }
            else
                current = candidate;
        }
        if (current.Length > 0 || result.Count == 0)
            result.Add(current);
        return result.Take(3).ToList();
    }
}
