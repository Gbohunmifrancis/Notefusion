using System.Security.Cryptography;
using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Infrastructure.Social;
using NoteFusion.Shared.Results;
using SkiaSharp;

namespace NoteFusion.Infrastructure.Blog;

/// <summary>
/// The blog's covers: 1200×630 JPEGs (the size link previews use, so the cover is the page's share image as well) in one of
/// three brand looks picked by the slug, so the blog's index does not repeat one card: the mark, the keyword small above
/// the title (Archivo, shrunk until it fits three lines), and a band at the foot with a real line of solfa — the opening
/// of the hymn the post quotes, as NoteFusion's engine wrote it, or the scale. Stored in the R2 bucket under
/// <c>blog/covers/{slug}-{stamp}.jpg</c> (a year's cache: a new cover is a new address) and shown from its public domain.
/// </summary>
internal sealed class BlogCoverArt : IBlogCoverArt
{
    public const int Width = 1200;
    public const int Height = 630;
    internal const string HttpClientName = "r2-blog";
    private const float Margin = 72;

    private sealed record Look(SKColor Background, SKColor Ink, SKColor Accent, SKColor Soft, SKColor Band, SKColor BandInk);

    private static readonly Look[] Looks =
    [
        new(new SKColor(0x25, 0x63, 0xEB), SKColors.White, new SKColor(0xDB, 0xE7, 0xFF), new SKColor(0xFF, 0xFF, 0xFF, 0x99),
            new SKColor(0x0B, 0x11, 0x20, 0x40), SKColors.White),
        new(new SKColor(0x0B, 0x11, 0x20), SKColors.White, new SKColor(0x60, 0xA5, 0xFA), new SKColor(0xFF, 0xFF, 0xFF, 0x80),
            new SKColor(0x1E, 0x29, 0x3B), new SKColor(0xE2, 0xE8, 0xF0)),
        new(new SKColor(0xF4, 0xF7, 0xFC), new SKColor(0x0F, 0x17, 0x2A), new SKColor(0x25, 0x63, 0xEB), new SKColor(0x0F, 0x17, 0x2A, 0x99),
            new SKColor(0xE2, 0xEA, 0xF7), new SKColor(0x0F, 0x17, 0x2A)),
    ];

    private readonly R2Settings _settings;
    private readonly IAmazonS3? _client;
    private readonly ILogger<BlogCoverArt> _logger;

    public BlogCoverArt(R2Settings settings, IHttpClientFactory http, ILogger<BlogCoverArt> logger)
    {
        _settings = settings;
        _logger = logger;
        if (!settings.IsConfigured || string.IsNullOrWhiteSpace(settings.PublicBaseUrl))
            return;
        _client = new AmazonS3Client(
            new BasicAWSCredentials(settings.AccessKeyId, settings.SecretAccessKey),
            new AmazonS3Config
            {
                ServiceURL = settings.ServiceUrl,
                AuthenticationRegion = "auto",
                HttpClientFactory = new PooledHttpClients(http),
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
    }

    public bool Ready => _client is not null;

    public async Task<Result<BlogCoverImage>> DrawAsync(BlogCoverRequest request, CancellationToken ct)
    {
        if (_client is null)
            return Error.Failure("BLOG_COVERS_OFF", "Covers need the R2 bucket (R2__*), which is not set up.");
        try
        {
            using var jpeg = Draw(request);
            var stamp = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
            var key = $"blog/covers/{request.Slug}-{stamp}.jpg";
            await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _settings.BucketName,
                Key = key,
                InputStream = jpeg,
                ContentType = "image/jpeg",
                Headers = { CacheControl = "public, max-age=31536000, immutable", ContentLength = jpeg.Length },
                // R2's requirement, as for the photos (R2ImageStorage).
                DisablePayloadSigning = true,
                DisableDefaultChecksumValidation = true,
                AutoCloseStream = false,
            }, ct);
            var url = $"{_settings.PublicBaseUrl.TrimEnd('/')}/{key}";
            return new BlogCoverImage(url, BlogCovers.Alt(request), Width, Height);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[r2] the cover for /blog/{Slug} was not stored.", request.Slug);
            return Error.Network("BLOG_COVER_FAILED", "The cover could not be stored.");
        }
    }

    /// <summary>The cover as a JPEG (quality 88), the same for the same request.</summary>
    internal static MemoryStream Draw(BlogCoverRequest r)
    {
        var look = Looks[SHA256.HashData(Encoding.UTF8.GetBytes(r.Slug))[0] % Looks.Length];
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        var canvas = surface.Canvas;
        canvas.Clear(look.Background);
        using var ink = new SKPaint { Color = look.Ink, IsAntialias = true };
        using var accent = new SKPaint { Color = look.Accent, IsAntialias = true };
        using var soft = new SKPaint { Color = look.Soft, IsAntialias = true };
        var display = SkiaSlideRenderer.DisplayFace;
        var sans = SkiaSlideRenderer.SansFace;
        var width = Width - 2 * Margin;

        // The mark, and where the post lives.
        using (var mark = new SKFont(sans, 30) { Embolden = true })
            canvas.DrawText("NoteFusion", Margin, Margin + 10, SKTextAlign.Left, mark, accent);
        using (var where = new SKFont(sans, 24))
            canvas.DrawText("notefusion.studio/blog", Width - Margin, Margin + 10, SKTextAlign.Right, where, soft);

        // The band at the foot: a line of solfa and what it is.
        const float bandHeight = 112;
        var bandTop = Height - bandHeight;
        using (var band = new SKPaint { Color = look.Band, IsAntialias = true })
            canvas.DrawRect(0, bandTop, Width, bandHeight, band);
        using (var bandInk = new SKPaint { Color = look.BandInk, IsAntialias = true })
        {
            var caption = r.SolfaCaption is { } hymn ? $"{hymn} · Tonic Solfa" : "Tonic Solfa";
            using var capFont = new SKFont(sans, 22);
            var capWidth = capFont.MeasureText(caption);
            var size = 34f;
            SKFont solfaFont;
            while (true)
            {
                solfaFont = new SKFont(sans, size);
                if (solfaFont.MeasureText(r.Solfa) <= width - capWidth - 40 || size <= 20)
                    break;
                solfaFont.Dispose();
                size -= 2;
            }
            using (solfaFont)
                canvas.DrawText(r.Solfa, Margin, bandTop + bandHeight / 2 + size * 0.35f, SKTextAlign.Left, solfaFont, bandInk);
            using var capPaint = new SKPaint { Color = look.BandInk.WithAlpha(0xB0), IsAntialias = true };
            canvas.DrawText(caption, Width - Margin, bandTop + bandHeight / 2 + 8, SKTextAlign.Right, capFont, capPaint);
        }

        // The keyword, small, then the title as large as fits three lines, centred between the mark and the band.
        var keyword = r.Keyword.ToUpperInvariant();
        using var kwFont = new SKFont(sans, 24) { Embolden = true };
        var kwLines = keyword.Length == 0 ? [] : SkiaSlideRenderer.Wrap(keyword, kwFont, width).Take(1).ToList();
        var top = Margin + 50;
        var bottom = bandTop - 36;
        var titleSize = 76f;
        List<string> titleLines;
        while (true)
        {
            using var f = new SKFont(display, titleSize) { Embolden = true };
            titleLines = SkiaSlideRenderer.Wrap(r.Title, f, width);
            var block = (kwLines.Count > 0 ? 24 + 22 : 0) + titleLines.Count * titleSize * 1.1f;
            if ((titleLines.Count <= 3 && block <= bottom - top) || titleSize <= 40)
                break;
            titleSize -= 4;
        }
        var height = (kwLines.Count > 0 ? 24 + 22 : 0) + titleLines.Count * titleSize * 1.1f;
        var y = top + Math.Max(0, (bottom - top - height) / 2);
        foreach (var line in kwLines)
        {
            y += 24;
            canvas.DrawText(line, Margin, y, SKTextAlign.Left, kwFont, accent);
            y += 22;
        }
        using (var f = new SKFont(display, titleSize) { Embolden = true })
        {
            foreach (var line in titleLines)
            {
                y += titleSize;
                canvas.DrawText(line, Margin, y, SKTextAlign.Left, f, ink);
                y += titleSize * 0.1f;
            }
        }

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 88);
        var output = new MemoryStream();
        data.SaveTo(output);
        output.Position = 0;
        return output;
    }

    private sealed class PooledHttpClients(IHttpClientFactory factory) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => factory.CreateClient(HttpClientName);
        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;
        public override string GetConfigUniqueString(IClientConfig clientConfig) => HttpClientName;
    }
}
