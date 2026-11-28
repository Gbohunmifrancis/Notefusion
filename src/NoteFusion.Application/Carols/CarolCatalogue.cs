using System.Text.Json;
using System.Text.Json.Serialization;

namespace NoteFusion.Application.Carols;

/// <summary>
/// The Christmas carol pack: every carol in the site's hymn pack with the four parts NoteFusion's own harmoniser writes
/// under it (<c>server/tools/carol_parts.py</c> writes <c>Carols/carol-parts.json</c>; embedded here). The parts are what
/// the pack sells, so they live only in the API and are handed out by <see cref="Queries.GetCarolPartsQuery"/> to an
/// account with access (<see cref="CarolAccess"/>), or for <see cref="FreeSlug"/> to anyone.
/// </summary>
public sealed class CarolCatalogue
{
    public const string ResourceName = "NoteFusion.Carols.Parts.json";

    /// <summary>The one carol everyone may rehearse, so the pack is heard before it is bought.</summary>
    public const string FreeSlug = "silent-night";

    public static readonly IReadOnlyList<string> Voices = ["soprano", "alto", "tenor", "bass"];

    private static readonly Lazy<CarolCatalogue> Instance = new(ReadEmbedded);

    private readonly Dictionary<string, Carol> _bySlug;

    private CarolCatalogue(IReadOnlyList<Carol> carols)
    {
        Carols = carols;
        _bySlug = carols.ToDictionary(c => c.Slug, StringComparer.Ordinal);
    }

    public static CarolCatalogue Load() => Instance.Value;

    /// <summary>For tests: a catalogue from a file's text.</summary>
    internal static CarolCatalogue Parse(string json)
    {
        var file = JsonSerializer.Deserialize<CarolFile>(json, Options)
                   ?? throw new InvalidOperationException("The carol pack's parts file is empty.");
        return new CarolCatalogue(file.Carols);
    }

    public IReadOnlyList<Carol> Carols { get; }

    public Carol? Find(string slug) => _bySlug.GetValueOrDefault(slug);

    private static CarolCatalogue ReadEmbedded()
    {
        using var stream = typeof(CarolCatalogue).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    private sealed record CarolFile(int Format, string? PackVersion, int Count, List<Carol> Carols);
}

/// <summary>
/// One carol of the pack: its book key, meter, tempo and pickup, the credit, each part as
/// <c>[pitchMidi, startBeat, durBeats]</c> rows in that key, and the words for its printed sheet: the tune's underlay
/// (one syllable a note) and every verse's lines.
/// </summary>
public sealed record Carol(
    string Slug,
    string Title,
    string FirstLine,
    string Key,
    string Time,
    int Tempo,
    double Pickup,
    string Credit,
    string Url,
    [property: JsonPropertyName("parts")] Dictionary<string, double[][]> Parts,
    string? Words = null,
    List<string[]>? Verses = null);
