using System.Text.Json;
using System.Text.RegularExpressions;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Admin.Studio;

/// <summary>
/// The product description drafted for the ArrangeMe upload form, and the files' name. ArrangeMe's own advice
/// (blog.arrangeme.com, "How to write a product description"; help center: titles with no description are
/// taken down from Sheet Music Plus after two years without a sale): say what the arrangement is, for whom, its
/// key and level, in words buyers search for; no emojis and no links (both break their processing). A draft:
/// the admin edits it before pasting.
/// </summary>
public static partial class StudioDescription
{
    public static string For(StudioProject p)
    {
        var title = string.IsNullOrWhiteSpace(p.Title) ? "this song" : p.Title.Trim();
        var by = string.IsNullOrWhiteSpace(p.Artist) ? "" : $" by {p.Artist.Trim()}";
        var (key, pages) = Summary(p.SummaryJson);
        var inKey = key is null ? "" : $" in {key}";
        var length = pages is > 0 ? $" {pages} {(pages == 1 ? "page" : "pages")}." : "";
        return p.Format switch
        {
            "easy_piano" =>
                $"An easy piano arrangement of {title}{by}, with the melody in the right hand and simple left-hand chords " +
                $"that follow the song. Written{inKey} with chord symbols above the staff, for beginner and early " +
                $"intermediate pianists, piano students and teachers who want to play the song as it sounds on the record.{length}",
            _ =>
                $"An SATB choir arrangement of {title}{by} for mixed choir, a cappella. The tune is in the soprano with alto, " +
                $"tenor and bass voiced underneath, the words under every part and a held close at the end. Written{inKey} " +
                $"in comfortable ranges for school, community and church choirs looking for popular repertoire.{length}",
        };
    }

    /// <summary>"calm-down-satb" style: the title's letters and digits, then the format.</summary>
    public static string FileStem(StudioProject p)
    {
        var stem = NonWord().Replace(p.Title.ToLowerInvariant(), "-").Trim('-');
        if (stem.Length > 60)
            stem = stem[..60].Trim('-');
        return (stem.Length == 0 ? "arrangement" : stem) + "-" + (p.ArrangedFormat ?? p.Format).Replace('_', '-');
    }

    private static (string? Key, int? Pages) Summary(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var key = root.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            int? pages = root.TryGetProperty("pages", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
            return (key, pages);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonWord();
}
