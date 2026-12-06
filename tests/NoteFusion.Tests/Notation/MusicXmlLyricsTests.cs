using System.Xml.Linq;
using NoteFusion.Core.Notation;

namespace NoteFusion.Tests.Notation;

/// <summary>
/// The owner's corrected words laid under the staff the way the worker lays the words it heard
/// (<c>lyrics.attach_to_musicxml</c>): one lyric a note's first head, the old words gone, and nothing moved when the
/// heads do not number the notes.
/// </summary>
public class MusicXmlLyricsTests
{
    // Five notes: C, D (a chord tone over it), a rest, E tied into the next bar, then G and a grace note before it.
    private const string Score = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE score-partwise PUBLIC "-//Recordare//DTD MusicXML 4.0 Partwise//EN" "http://www.musicxml.org/dtds/partwise.dtd">
        <score-partwise version="4.0">
          <part id="P1">
            <measure number="1">
              <note><pitch><step>C</step><octave>4</octave></pitch><duration>1</duration><lyric number="1"><syllabic>single</syllabic><text>heard</text></lyric></note>
              <note><pitch><step>D</step><octave>4</octave></pitch><duration>1</duration><lyric number="1"><syllabic>begin</syllabic><text>Whis</text></lyric></note>
              <note><chord/><pitch><step>F</step><octave>4</octave></pitch><duration>1</duration></note>
              <note><rest/><duration>1</duration></note>
              <note><pitch><step>E</step><octave>4</octave></pitch><duration>1</duration><tie type="start"/><notations><tied type="start"/></notations><lyric number="1"><syllabic>end</syllabic><text>per</text></lyric></note>
            </measure>
            <measure number="2">
              <note><pitch><step>E</step><octave>4</octave></pitch><duration>1</duration><tie type="stop"/><notations><tied type="stop"/></notations></note>
              <note><grace/><pitch><step>A</step><octave>4</octave></pitch></note>
              <note><pitch><step>G</step><octave>4</octave></pitch><duration>1</duration><play><mute>off</mute></play></note>
              <note><pitch><step>C</step><octave>5</octave></pitch><duration>1</duration></note>
            </measure>
          </part>
        </score-partwise>
        """;

    private static List<(string Syllabic, string Text)?> Words(string xml)
        => XDocument.Parse(xml).Descendants("note")
            .Where(n => n.Element("rest") is null && n.Element("chord") is null && n.Element("grace") is null
                        && !n.Elements("tie").Any(t => (string?)t.Attribute("type") == "stop"))
            .Select(n => n.Element("lyric") is { } l
                ? ((string Syllabic, string Text)?)(l.Element("syllabic")!.Value, l.Element("text")!.Value)
                : null)
            .ToList();

    [Fact]
    public void Syllables_are_read_as_the_clients_read_them()
    {
        Assert.Equal(["A-", "ma-", "zing", "grace", "_", "", "_", "how"], MusicXmlLyrics.Syllables("  A-ma-zing grace_ _\nhow "));
        Assert.Empty(MusicXmlLyrics.Syllables(""));
        Assert.Empty(MusicXmlLyrics.Syllables(null));
    }

    [Fact]
    public void The_corrected_words_replace_the_heard_ones_one_a_head()
    {
        var laid = MusicXmlLyrics.Lay(Score, "A-ma-zing grace", 5);

        Assert.Equal([("begin", "A"), ("middle", "ma"), ("end", "zing"), ("single", "grace"), null], Words(laid));
        var doc = XDocument.Parse(laid);
        Assert.Equal(4, doc.Descendants("lyric").Count()); // the heard words are gone, none on a chord, rest, tie or grace
        Assert.Contains("<!DOCTYPE score-partwise", laid);   // the head of the document is kept as it was
    }

    [Fact]
    public void A_held_syllable_and_a_blank_get_no_lyric_and_close_the_word()
    {
        var laid = MusicXmlLyrics.Lay(Score, "Glo_ _ ry", 5);

        Assert.Equal([("single", "Glo"), null, null, null, ("single", "ry")], Words(laid));
    }

    [Fact]
    public void A_lyric_goes_before_play_as_the_schema_orders_a_note()
    {
        var laid = MusicXmlLyrics.Lay(Score, "a b c d", 5);

        var g = XDocument.Parse(laid).Descendants("note").Single(n => n.Element("pitch")?.Element("step")?.Value == "G");
        Assert.Equal(["pitch", "duration", "lyric", "play"], g.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void Empty_words_take_the_old_words_away()
    {
        var laid = MusicXmlLyrics.Lay(Score, "  ", 5);

        Assert.Empty(XDocument.Parse(laid).Descendants("lyric"));
    }

    [Fact]
    public void Heads_that_do_not_number_the_notes_leave_the_score_untouched()
    {
        Assert.Same(Score, MusicXmlLyrics.Lay(Score, "A-ma-zing grace", 4));
        Assert.Same(Score, MusicXmlLyrics.Lay(Score, "A-ma-zing grace", 6));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<score/>")]
    [InlineData("<score-partwise><part id=\"P1\"><measure>")]
    public void What_is_not_a_readable_score_is_left_as_it_is(string xml)
    {
        Assert.Same(xml, MusicXmlLyrics.Lay(xml, "A-ma-zing grace", 0));
    }

    [Fact]
    public void A_score_without_words_given_none_is_left_as_it_is()
    {
        const string bare = "<score-partwise><part id=\"P1\"><measure number=\"1\"><note><pitch><step>C</step><octave>4</octave></pitch></note></measure></part></score-partwise>";
        Assert.Same(bare, MusicXmlLyrics.Lay(bare, "", 1));
    }
}
