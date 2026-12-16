namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// What a sheet or a part track may be played on, as the web's player has them (<c>web-site/assets/instruments.js</c>):
/// the piano everyone's, and saxophone, trumpet, violin, cello and guitar Pro's; the orchestra (the web's preset of
/// that name) puts a violin on the tune, a trumpet on the alto, a sax on the tenor and a cello on the bass. Pure: the
/// words a person types for each, their names, and what the worker (<c>part_audio.INSTRUMENTS</c>) plays per voice.
/// </summary>
public static class WhatsAppInstruments
{
    public const string Piano = "piano";
    public const string Sax = "sax";
    public const string Trumpet = "trumpet";
    public const string Violin = "violin";
    public const string Cello = "cello";
    public const string Guitar = "guitar";

    /// <summary>Not one instrument: the web's Orchestra, one a voice.</summary>
    public const string Orchestra = "orchestra";

    /// <summary>The instruments, the piano first, in the order the list offers them.</summary>
    public static readonly IReadOnlyList<string> All = [Piano, Sax, Trumpet, Violin, Cello, Guitar];

    /// <summary>The orchestra's instrument per voice; a tune alone is the violin's, as the web's preset plays it.</summary>
    public static readonly IReadOnlyDictionary<string, string> OrchestraParts = new Dictionary<string, string>
    {
        ["soprano"] = Violin, ["alto"] = Trumpet, ["tenor"] = Sax, ["bass"] = Cello,
    };

    /// <summary>The words that name each (a whole word of the message; "bass" is always the voice, never an instrument).</summary>
    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["piano"] = Piano, ["pianos"] = Piano, ["keyboard"] = Piano,
        ["sax"] = Sax, ["saxes"] = Sax, ["saxophone"] = Sax, ["saxophones"] = Sax,
        ["trumpet"] = Trumpet, ["trumpets"] = Trumpet,
        ["violin"] = Violin, ["violins"] = Violin, ["fiddle"] = Violin,
        ["cello"] = Cello, ["cellos"] = Cello,
        ["guitar"] = Guitar, ["guitars"] = Guitar,
        ["orchestra"] = Orchestra,
    };

    /// <summary>The instrument a word names, or null.</summary>
    public static string? FromWord(string word) => Words.TryGetValue(word, out var id) ? id : null;

    /// <summary>Whether <paramref name="id"/> is one the worker plays (or the orchestra).</summary>
    public static bool Known(string? id) => id is not null && (id == Orchestra || All.Contains(id));

    /// <summary>Only the piano is everyone's.</summary>
    public static bool IsPro(string id) => id != Piano;

    /// <summary>"Saxophone", "Orchestra".</summary>
    public static string Label(string id) => id switch
    {
        Piano => "Piano",
        Sax => "Saxophone",
        Trumpet => "Trumpet",
        Violin => "Violin",
        Cello => "Cello",
        Guitar => "Guitar",
        Orchestra => "Orchestra",
        _ => "Piano",
    };

    /// <summary>"the violin", "the orchestra": how a line names it.</summary>
    public static string Named(string id) => "the " + Label(id).ToLowerInvariant();

    /// <summary>
    /// What the worker plays: one instrument for every voice, and for the orchestra each voice's own (a voice it does not
    /// name, the tune alone included, on the violin).
    /// </summary>
    public static (string Instrument, IReadOnlyDictionary<string, string>? ByVoice) ForWorker(string id, IEnumerable<string> voices)
    {
        if (id != Orchestra)
            return (All.Contains(id) ? id : Piano, null);
        return (Violin, voices.ToDictionary(v => v, v => OrchestraParts.TryGetValue(v, out var i) ? i : Violin));
    }
}
