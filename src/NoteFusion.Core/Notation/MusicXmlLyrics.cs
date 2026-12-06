using System.Xml;
using System.Xml.Linq;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Notation;

/// <summary>
/// Lays a sheet's words under its staff: one <c>&lt;lyric&gt;</c> under each note's first head, the way the
/// worker lays the words it heard (<c>server/app/pipeline/lyrics.py</c> <c>attach_to_musicxml</c>) and the clients
/// read them back (<c>musicxml.js</c> <c>wordsFor</c>), so the staff, the PDF and the downloaded MusicXML carry the
/// same words as the solfa grid after the owner corrects them.
/// </summary>
public static class MusicXmlLyrics
{
    /// <summary>
    /// The words as one entry a note, as the clients read them (<c>choir.js</c> <c>syllabify</c>): a syllable with a
    /// trailing <c>-</c> when another of its word follows, <c>_</c> where a syllable is held over one more note, and
    /// <c>""</c> for a blank note.
    /// </summary>
    public static IReadOnlyList<string> Syllables(string? lyrics)
    {
        var output = new List<string>();
        foreach (var word in (lyrics ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = word.Split('-', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < pieces.Length; i++)
            {
                var holds = pieces[i].Split('_');
                for (int j = 0; j < holds.Length; j++)
                    output.Add(j == 0 ? (i < pieces.Length - 1 ? holds[j] + "-" : holds[j]) : "_");
            }
        }
        return output;
    }

    /// <summary>
    /// <paramref name="musicXml"/> with its words replaced by <paramref name="lyrics"/>: every <c>&lt;lyric&gt;</c> of the
    /// first part removed, then syllable k laid under the k-th head (in document order, skipping rests, chord tones,
    /// grace notes and heads tied on from an earlier one), notes past the last syllable left without one. Returned
    /// unchanged when it is not a score, cannot be read, or its heads do not number the sheet's
    /// <paramref name="noteCount"/> notes: a word under the wrong note is worse than the words it had.
    /// </summary>
    public static string Lay(string musicXml, string? lyrics, int noteCount)
    {
        Guard.NotNull(musicXml);
        int at = musicXml.IndexOf("<score-partwise", StringComparison.Ordinal);
        if (at < 0)
            return musicXml;

        XElement root;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(musicXml[at..]), settings);
            root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return musicXml;
        }

        var part = root.Element("part");
        if (part is null)
            return musicXml;
        var heads = part.Elements("measure").Elements("note")
            .Where(n => n.Element("rest") is null && n.Element("chord") is null && n.Element("grace") is null
                        && !n.Elements("tie").Any(t => (string?)t.Attribute("type") == "stop"))
            .ToList();
        if (heads.Count != noteCount)
            return musicXml;

        var old = part.Descendants("lyric").ToList();
        var syllables = Syllables(lyrics);
        if (old.Count == 0 && syllables.Count == 0)
            return musicXml;
        old.ForEach(l => l.Remove());

        bool wordOpen = false;
        for (int k = 0; k < heads.Count && k < syllables.Count; k++)
        {
            string entry = syllables[k];
            if (entry.Length == 0 || entry == "_")
            {
                wordOpen = false;
                continue;
            }
            string text, syllabic;
            if (entry.EndsWith('-'))
            {
                (text, syllabic) = (entry[..^1], wordOpen ? "middle" : "begin");
                wordOpen = true;
            }
            else
            {
                (text, syllabic) = (entry, wordOpen ? "end" : "single");
                wordOpen = false;
            }
            if (text.Length == 0)
                continue;
            Place(heads[k], new XElement("lyric", new XAttribute("number", "1"),
                new XElement("syllabic", syllabic), new XElement("text", text)));
        }
        return musicXml[..at] + root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>MusicXML's order inside a note puts the lyrics after the notations and before <c>play</c> and <c>listen</c>.</summary>
    private static void Place(XElement note, XElement lyric)
    {
        var after = note.Elements().FirstOrDefault(e => e.Name.LocalName is "play" or "listen");
        if (after is null)
            note.Add(lyric);
        else
            after.AddBeforeSelf(lyric);
    }
}
