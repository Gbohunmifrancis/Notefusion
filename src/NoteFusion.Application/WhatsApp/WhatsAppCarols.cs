using System.Text.RegularExpressions;
using NoteFusion.Application.Carols;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// The carol pack's part tracks on WhatsApp, as pure rules: which carol a name means (<see cref="Find"/>), and what a
/// track plays (<see cref="Request"/>), mirroring the web's tracks (<c>web-site/assets/carol-tracks.js</c>): the voice
/// asked for loud at 1.0 and the others at 0.3, or "all" every part even at 0.8; a bar of count-in clicks first.
/// </summary>
public static partial class WhatsAppCarols
{
    public const double FocusGain = 1.0;
    public const double OtherGain = 0.3;
    public const double EvenGain = 0.8;

    /// <summary>Carols named when a name finds none, the best known first (each in the pack).</summary>
    public static readonly IReadOnlyList<string> Suggested =
        ["silent-night", "o-come-all-ye-faithful", "joy-to-the-world", "hark-the-herald-angels-sing", "o-holy-night"];

    private static readonly HashSet<string> Small = ["the", "a", "an", "o", "oh", "of", "and", "to", "on", "in", "we", "ye", "carol"];

    /// <summary>
    /// The carol whose title holds at least half of the name's words (a word matching a title word's start, so "herald"
    /// finds "Herald" and "angel" "Angels"), the most words matched first, then the title they cover the most of; null for
    /// none. Small words ("the", "o", "of") count only when the name is nothing else.
    /// </summary>
    public static Carol? Find(string query, CarolCatalogue? catalogue = null)
    {
        var all = Words(query);
        var words = all.Where(w => !Small.Contains(w)).Distinct().ToList();
        if (words.Count == 0)
            words = all.Distinct().ToList();
        if (words.Count == 0)
            return null;

        Carol? best = null;
        (int Matched, double Cover, int Shorter) bestScore = default;
        foreach (var carol in (catalogue ?? CarolCatalogue.Load()).Carols)
        {
            var title = Words(carol.Title);
            var matched = words.Count(w => title.Any(t => t.StartsWith(w, StringComparison.Ordinal)));
            if (matched == 0 || matched * 2 < words.Count)
                continue;
            var meaningful = Math.Max(1, title.Count(t => !Small.Contains(t)));
            // The most words matched, then the most of the title covered, then the shorter title.
            (int Matched, double Cover, int Shorter) score = (matched, Math.Min(1.0, (double)matched / meaningful), -title.Count);
            if (best is null || score.CompareTo(bestScore) > 0)
            {
                best = carol;
                bestScore = score;
            }
        }
        return best;
    }

    /// <summary>A few carols' titles to name when a name finds none.</summary>
    public static IReadOnlyList<string> SuggestedTitles(CarolCatalogue? catalogue = null)
    {
        var c = catalogue ?? CarolCatalogue.Load();
        return Suggested.Select(s => c.Find(s)?.Title).OfType<string>().Take(4).ToList();
    }

    /// <summary>Each voice's level in the track for <paramref name="voice"/> (a voice, or <see cref="WhatsAppRouter.AllVoices"/>).</summary>
    public static IReadOnlyDictionary<string, double> Gains(string voice)
        => CarolCatalogue.Voices.ToDictionary(
            v => v,
            v => voice == WhatsAppRouter.AllVoices ? EvenGain : v == voice ? FocusGain : OtherGain);

    /// <summary>
    /// What the worker renders for <paramref name="carol"/>'s <paramref name="voice"/> track, at full speed in the book's
    /// key, on <paramref name="instrument"/> (<see cref="WhatsAppInstruments"/>; the orchestra one a part).
    /// </summary>
    public static PartRenderRequest Request(Carol carol, string voice, string instrument = WhatsAppInstruments.Piano)
    {
        var parts = CarolCatalogue.Voices.Where(carol.Parts.ContainsKey).ToDictionary(v => v, v => carol.Parts[v]);
        var (played, byVoice) = WhatsAppInstruments.ForWorker(instrument, parts.Keys);
        return new(carol.Tempo, carol.Time, carol.Pickup, parts, Gains(voice), CountIn: true, Speed: 1, played, byVoice);
    }

    /// <summary>"Alto", or "All four parts".</summary>
    public static string VoiceLabel(string voice)
        => voice == WhatsAppRouter.AllVoices ? "All four parts" : char.ToUpperInvariant(voice[0]) + voice[1..];

    private static List<string> Words(string text)
        => NotWord().Split(text.ToLowerInvariant()).Where(w => w.Length > 0).ToList();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWord();
}
