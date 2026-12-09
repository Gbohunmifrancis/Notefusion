namespace NoteFusion.Application.Music;

/// <summary>A style or feel a person may pick: its id on the wire, its name, and the English words the plan is built from.</summary>
public sealed record MusicPreset(string Id, string Name, IReadOnlyList<string> Styles);

/// <summary>
/// The song styles and groove feels offered (the spec's lists, in code). Each preset's words are plain English description,
/// never an artist, song, album or label name (the licence forbids them in prompts). "custom" is no preset: its words are the
/// person's own, passed through Claude.
/// </summary>
public static class MusicPresets
{
    /// <summary>The id of a style or feel the person describes themselves.</summary>
    public const string Custom = "custom";

    public static readonly IReadOnlyList<MusicPreset> SongStyles =
    [
        new("afro-gospel", "Afro gospel",
            ["Nigerian Afro gospel", "warm live band", "talking drum and shaker", "joyful call and response feel", "uplifting"]),
        new("highlife", "Highlife",
            ["West African highlife", "bright clean guitar with rolling picking", "horn stabs", "relaxed swaying groove", "warm and festive"]),
        new("hymn-organ", "Hymn with organ",
            ["traditional church hymn", "pipe organ", "steady stately pace", "reverent", "plain four-square phrases"]),
        new("worship-ballad", "Worship ballad",
            ["contemporary worship ballad", "soft piano and pads", "gentle build", "heartfelt", "spacious"]),
        new("afrobeats", "Afrobeats",
            ["Afrobeats", "syncopated percussion", "log drum and light synth bass", "smooth laid-back groove", "modern and bright"]),
        new("juju", "Jùjú",
            ["Yoruba jùjú music", "interlocking guitars", "talking drum and sekere", "gentle rolling rhythm", "warm and communal"]),
        new("choir-anthem", "Choir anthem feel",
            ["grand choral anthem feel carried by one solo voice", "full piano and strings", "broad sweeping melody", "triumphant", "stately build"]),
    ];

    public static readonly IReadOnlyList<MusicPreset> GrooveFeels =
    [
        new("highlife", "Highlife",
            ["highlife drum kit pattern", "relaxed swaying feel", "woodblock and shaker", "soft kick and snare"]),
        new("afrobeats", "Afrobeats",
            ["Afrobeats drum pattern", "syncopated kick", "tight hi-hat", "rimshot and shaker", "smooth groove"]),
        new("afro-gospel", "Afro gospel",
            ["Afro gospel drum pattern", "talking drum accents", "shaker", "joyful steady kick and snare"]),
        new("juju", "Jùjú",
            ["jùjú percussion", "sekere and conga", "gentle rolling rhythm", "light kit"]),
        new("church-3-4", "Church 3/4",
            ["gentle church waltz feel", "soft kick on one", "brushed snare on two and three", "unhurried"]),
        new("simple-kit", "Simple kit",
            ["plain rock drum kit", "kick and snare", "closed hi-hat on every beat", "steady and unfussy"]),
        new("brushes-ballad", "Brushes ballad",
            ["ballad drum kit played with brushes", "soft brushed snare", "light kick", "quiet and even"]),
    ];

    /// <summary>The languages a song's words may be sung in.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> Languages = [("en", "English"), ("yo", "Yorùbá")];

    public static MusicPreset? Song(string? id) => SongStyles.FirstOrDefault(p => p.Id == id);

    public static MusicPreset? Groove(string? id) => GrooveFeels.FirstOrDefault(p => p.Id == id);
}
