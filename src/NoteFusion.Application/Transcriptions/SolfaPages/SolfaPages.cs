using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.SolfaPages;

/// <summary>One note as read off a page of tonic solfa: its syllable ("rest" for a rest), octave mark and length in beats.</summary>
public sealed record SolfaPageNote(string Syllable, int Octave, double Beats);

/// <summary>
/// What Claude read off a page (solfa-reader.md, solfa-reader.schema.json): whether it is tonic solfa at all, the title,
/// the doh, the bar's length and pickup, the tune's notes, the first verse's words and anything it could not read.
/// </summary>
public sealed record SolfaPageRead(
    string Notation,
    string Title,
    string Doh,
    int BeatsPerBar,
    double PickupBeats,
    IReadOnlyList<SolfaPageNote> Notes,
    string Words,
    string Unclear)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool IsStaff => Notation == "staff";

    /// <summary>
    /// How sure the reader was of this reading (0 to 1): our own reader's confidence when its reading was taken, null for
    /// Claude's (which gives none). Sent to the worker, whose sheet then says it rather than a flat figure. Never read
    /// from an answer's JSON.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ReaderConfidence { get; init; }

    /// <summary>Claude's answer read as a page; null when it is not one.</summary>
    public static SolfaPageRead? Parse(string json)
    {
        try
        {
            var read = JsonSerializer.Deserialize<SolfaPageRead>(json, Json);
            return read is null ? null : (read with
            {
                Notation = read.Notation ?? "none",
                Title = read.Title ?? "",
                Doh = read.Doh ?? "",
                Notes = read.Notes ?? [],
                Words = read.Words ?? "",
                Unclear = read.Unclear ?? "",
            }).PickupFromBlanks();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A pickup printed as a full-width first bar with its opening beats blank, read as rests: the blanks are the pickup's
    /// missing beats, not rests. Rests before the first note are dropped and the pickup is what is left of their bar
    /// (whatever pickup came with them, which was either the same thing or the blanks counted); rests after the last note
    /// (the last bar's blanks) are dropped too. A tune read with no rests at either end is left as it is.
    /// </summary>
    public SolfaPageRead PickupFromBlanks()
    {
        var lead = Notes.TakeWhile(n => n.Syllable == "rest").ToList();
        var trail = Notes.Skip(lead.Count).Reverse().TakeWhile(n => n.Syllable == "rest").Count();
        if (lead.Count == 0 && trail == 0 || lead.Count == Notes.Count)
            return this;
        var pickup = PickupBeats;
        if (lead.Count > 0)
        {
            var bar = BeatsPerBar is >= 1 and <= 12 ? BeatsPerBar : 4;
            var blank = lead.Sum(n => n.Beats) % bar;
            pickup = blank > 0.001 && bar - blank > 0.001 ? bar - blank : 0;
        }
        return this with { PickupBeats = pickup, Notes = Notes.Skip(lead.Count).Take(Notes.Count - lead.Count - trail).ToList() };
    }
}

/// <summary>
/// Reads a photo or PDF of a page of tonic solfa with Claude (its image made small enough to send): the Infrastructure's
/// <c>ClaudeSolfaPageReader</c>.
/// </summary>
public interface ISolfaPageReader
{
    Task<Result<SolfaPageRead>> ReadAsync(byte[] file, string fileName, CancellationToken ct);
}

/// <summary>
/// The worker's own reader of a solfa page (server/app/pipeline/solfa_page.py, <c>POST /v1/solfa/read</c>): the same
/// answer Claude gives, with how sure the reader is of it (0 to 1).
/// </summary>
public interface ISolfaPageWorker
{
    Task<Result<WorkerSolfaPageRead>> ReadSolfaPageAsync(byte[] file, string fileName, CancellationToken ct);
}

/// <summary>A page as the worker read it, and how sure it is (0 to 1).</summary>
public sealed record WorkerSolfaPageRead(SolfaPageRead Read, double Confidence);

/// <summary>Which reader reads a solfa page first (<c>SolfaPages__Reader</c>).</summary>
public sealed class SolfaPageReaderOptions
{
    public const string Section = "SolfaPages";

    /// <summary>
    /// "own" (the default): the worker's reader, with Claude asked only when the worker is not sure of a page
    /// (<see cref="SureAbove"/>) or cannot answer, and Claude is set up. "claude": Claude alone, as before.
    /// </summary>
    public string Reader { get; set; } = "own";

    /// <summary>The worker's confidence at or above which its reading is taken without asking Claude.</summary>
    public double SureAbove { get; set; } = 0.8;
}

/// <summary>A page read, written as a score the worker's score path takes: ABC text, its doh as the key, and the meter.</summary>
public sealed record SolfaScoreFile(string Abc, string Doh, string TimeSignature, string Words, int Notes);

/// <summary>
/// Writes what was read off a solfa page as an ABC score. Each syllable is placed on the page's doh (movable doh: d is
/// the doh, the chromatics a semitone up or down, the octave marks whole octaves), the whole tune then moved by octaves
/// so it sits around middle C to an octave above (the octave of a solfa page is relative). Every note carries its own
/// accidental, so ABC's carrying of accidentals through a bar never applies; a pickup is a rest before it, so the first
/// full bar starts on its bar line; the doh goes to the worker as the key, and the worker labels the notes afresh with
/// the solfa engine.
/// </summary>
public static class SolfaScore
{
    /// <summary>A page read as fewer notes than this is not a tune.</summary>
    public const int MinNotes = 4;

    /// <summary>Semitones above doh, by syllable as the hymn books write it.</summary>
    public static readonly IReadOnlyDictionary<string, int> Semitones = new Dictionary<string, int>
    {
        ["d"] = 0, ["de"] = 1, ["ra"] = 1, ["r"] = 2, ["re"] = 3, ["ma"] = 3, ["m"] = 4, ["f"] = 5, ["fe"] = 6, ["sa"] = 6,
        ["s"] = 7, ["se"] = 8, ["la"] = 8, ["l"] = 9, ["le"] = 10, ["ta"] = 10, ["t"] = 11,
    };

    private static readonly string[] Names = ["=C", "^C", "=D", "^D", "=E", "=F", "^F", "=G", "^G", "=A", "^A", "=B"];

    public static Result<SolfaScoreFile> Write(SolfaPageRead read)
    {
        if (read.Notation != "solfa")
            return SolfaPageErrors.NotSolfa;
        if (DohKey(read.Doh) is not { } doh)
            return SolfaPageErrors.NoDoh;
        var notes = read.Notes.Where(n => n.Beats > 0 && double.IsFinite(n.Beats) && (n.Syllable == "rest" || Semitones.ContainsKey(n.Syllable)))
            .ToList();
        if (notes.Count(n => n.Syllable != "rest") < MinNotes)
            return SolfaPageErrors.TooFew;
        var bar = read.BeatsPerBar is >= 1 and <= 12 ? read.BeatsPerBar : 4;

        // Each note's pitch on the page's doh, then the tune moved by octaves to sit around C4 to C5.
        var pitches = notes.Select(n => n.Syllable == "rest" ? (int?)null
            : 60 + doh.PitchClass + Semitones[n.Syllable] + 12 * Math.Clamp(n.Octave, -3, 3)).ToList();
        var sounding = pitches.Where(p => p is not null).Select(p => p!.Value).OrderBy(p => p).ToList();
        var middle = sounding[sounding.Count / 2];
        var shift = 12 * (int)Math.Round((66 - middle) / 12.0);

        var b = new StringBuilder();
        b.Append("X:1\n");
        b.Append("T:").Append(Clean(read.Title, "Read from a page")).Append('\n');
        b.Append(CultureInfo.InvariantCulture, $"M:{bar}/4\nL:1/4\nK:C\n");
        if (read.PickupBeats > 0 && read.PickupBeats < bar)
            b.Append('z').Append(Length(bar - read.PickupBeats)).Append(' ');
        for (var i = 0; i < notes.Count; i++)
        {
            b.Append(pitches[i] is { } p ? Note(p + shift) : "z").Append(Length(notes[i].Beats)).Append(' ');
        }
        b.Append("|]\n");
        return new SolfaScoreFile(b.ToString(), doh.Name, $"{bar}/4", Clean(read.Words, ""), sounding.Count);
    }

    /// <summary>The doh as the key the worker takes ("G", "Bb", "F#"), from "G", "B flat", "F♯", "Doh is E♭"; null when none.</summary>
    public static (string Name, int PitchClass)? DohKey(string? text)
    {
        var t = (text ?? "").Replace("♭", "b").Replace("♯", "#").Replace("flat", "b", StringComparison.OrdinalIgnoreCase)
            .Replace("sharp", "#", StringComparison.OrdinalIgnoreCase).Replace(" ", "");
        if (t.StartsWith("dohis", StringComparison.OrdinalIgnoreCase))
            t = t[5..];
        if (t.Length == 0 || "ABCDEFG".IndexOf(char.ToUpperInvariant(t[0])) < 0)
            return null;
        var letter = char.ToUpperInvariant(t[0]);
        var pc = letter switch { 'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, _ => 11 };
        var accidental = t.Length > 1 ? t[1] switch { '#' => "#", 'b' => "b", _ => "" } : "";
        pc = (pc + (accidental == "#" ? 1 : accidental == "b" ? 11 : 0)) % 12;
        return ($"{letter}{accidental}", pc);
    }

    /// <summary>A MIDI pitch as ABC: its own accidental always, C4 as "C", C5 as "c", commas below and primes above.</summary>
    public static string Note(int midi)
    {
        var name = Names[((midi % 12) + 12) % 12];
        var octave = (int)Math.Floor(midi / 12.0) - 1;
        var accidental = name[0];
        var letter = name[1];
        return octave >= 5
            ? $"{accidental}{char.ToLowerInvariant(letter)}{new string('\'', octave - 5)}"
            : $"{accidental}{letter}{new string(',', Math.Max(0, 4 - octave))}";
    }

    /// <summary>A length in beats as ABC's multiple of a quarter (L:1/4), to the nearest 24th of a beat: "", "2", "1/2", "3/4".</summary>
    public static string Length(double beats)
    {
        var n = Math.Max(1, (int)Math.Round(beats * 24));
        var d = 24;
        var g = Gcd(n, d);
        n /= g;
        d /= g;
        return d == 1 ? (n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture)) : $"{n}/{d}";
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    /// <summary>One line of plain text, at most 200 characters, nothing ABC reads as a field or a comment.</summary>
    private static string Clean(string? text, string fallback)
    {
        var line = string.Join(' ', (text ?? "").Split((char[])['\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
            .Replace("%", "").Replace("\\", "").Trim();
        if (line.Length > 200)
            line = line[..200];
        return line.Length == 0 ? fallback : line;
    }
}

public static class SolfaPageErrors
{
    public static readonly Error NotSolfa = Error.Validation(
        "TRANS_NOT_SOLFA", "We couldn't find tonic solfa in that picture. Take the photo straight on, with the whole page flat and in good light.");

    public static readonly Error NoDoh = Error.Validation(
        "TRANS_SOLFA_NO_DOH", "We couldn't read the page's doh (\"Doh is G\"). Include the top of the page in the photo, or choose the key before sending it.");

    public static readonly Error ReaderUnavailable = Error.Network(
        "TRANS_SOLFA_READER_UNAVAILABLE", "We couldn't read the page just now. Try again in a minute.");

    public static readonly Error TooFew = Error.Validation(
        "TRANS_SOLFA_TOO_FEW", "We could read only a few notes on that page. Take the photo closer, straight on and in good light.");
}

/// <summary>The reader's rules (solfa-reader.md) and its answer's schema (solfa-reader.schema.json), embedded; the accuracy
/// bench (server/tests/accuracy/solfa_pages.py) reads the same two files.</summary>
public static class SolfaReaderPrompt
{
    private static readonly Lazy<string> Text = new(() => Read("NoteFusion.SolfaReader.md"));
    private static readonly Lazy<string> SchemaText = new(() => Read("NoteFusion.SolfaReader.schema.json"));

    public static string System => Text.Value;

    public static JsonObject Schema() => JsonNode.Parse(SchemaText.Value)!.AsObject();

    /// <summary>How hard Claude thinks reading a page: reading notes right matters more than seconds.</summary>
    public const string Effort = "medium";

    private static string Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The embedded {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
