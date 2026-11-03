using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Blog.Drafting;

/// <summary>What a cover shows: the post's title, its keyword above it, and a line of solfa (the hymn the post quotes, else the scale).</summary>
public sealed record BlogCoverRequest(string Slug, string Title, string Keyword, string Solfa, string? SolfaCaption);

/// <summary>A cover stored where the site can show it (a public https address), with its alt text and size.</summary>
public sealed record BlogCoverImage(string Url, string Alt, int Width, int Height);

/// <summary>
/// Draws a post's cover (1200×630, the size link previews use, so it is the page's share image too) in the brand's colours
/// and stores it (Infrastructure: <c>BlogCoverArt</c>, the R2 bucket under <c>blog/</c>). Not ready without R2: posts then
/// go without, as before.
/// </summary>
public interface IBlogCoverArt
{
    bool Ready { get; }

    Task<Result<BlogCoverImage>> DrawAsync(BlogCoverRequest request, CancellationToken ct);
}

public static class BlogCovers
{
    public const string Scale = "d  r  m  f  s  l  t  d'";

    /// <summary>The cover for a post: the first hymn its body quotes gives the solfa line, else the scale.</summary>
    public static BlogCoverRequest For(string slug, string title, string? keyword, string body, BlogCatalogue? catalogue)
    {
        var hymn = SolfaBlocks.HymnsCited(body)
            .Select(h => catalogue?.Hymns.FirstOrDefault(c => c.Slug == h))
            .FirstOrDefault(h => h is not null);
        var solfa = hymn is null ? Scale : Squeeze(hymn.FirstLine.Solfa);
        return new BlogCoverRequest(slug, title, (keyword ?? string.Empty).Trim(), solfa, hymn?.Title);
    }

    /// <summary>What a reader who cannot see the cover is told it shows.</summary>
    public static string Alt(BlogCoverRequest r)
    {
        var line = r.SolfaCaption is { } hymn ? $"the opening of {hymn} in Tonic Solfa" : "the solfa scale d r m f s l t d'";
        var alt = $"{r.Title}: NoteFusion cover with {line}";
        return alt.Length > Core.Entities.BlogPost.CoverAltMaxLength ? alt[..Core.Entities.BlogPost.CoverAltMaxLength] : alt;
    }

    /// <summary>The engine's line with its spacing evened, short enough for one line on the card.</summary>
    internal static string Squeeze(string solfa)
    {
        var text = string.Join(' ', solfa.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length <= 64)
            return text;
        var cut = text.LastIndexOf('|', 64);
        return cut > 20 ? text[..(cut + 1)] : text[..64];
    }
}
