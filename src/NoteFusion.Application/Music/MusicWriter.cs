using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>
/// Claude's part of "Write a song" and "Practice grooves" (prompt <c>music-writer.md</c>): a song drafted from a person's
/// words and/or idea, and the style words of a custom groove feel. A person's words are checked in code: a draft whose lines,
/// joined, are not those words (whitespace aside) is asked for once more, then refused with <see cref="MusicErrors.Failed"/>
/// (a retry costs only a Claude call, while sending altered words to the singer would be wrong whatever came of it).
/// Nothing the person wrote and nothing Claude answered is logged.
/// </summary>
public sealed class MusicWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex ClosingTag = new(@"</(?=\s*(words|idea|style|feel|request)\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IClaude _claude;

    public MusicWriter(IClaude claude) => _claude = claude;

    public async Task<Result<SongDraft>> DraftSongAsync(SongRequestDto req, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var words = string.IsNullOrWhiteSpace(req.Words) ? null : req.Words;
        var ask = new ClaudeAsk(MusicPrompt.System, Question(req, words), SongSchema(), Effort: "medium", MaxTokens: 6000);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var answer = await _claude.AskAsync(ask, ct);
            if (answer.IsFailure)
                return answer.Error;
            var draft = Parse(answer.Value);
            if (draft is null)
                return MusicErrors.Failed;
            if (words is null || SameWords(draft, words))
                return draft;
        }
        return MusicErrors.Failed;
    }

    public async Task<Result<IReadOnlyList<string>>> GrooveStylesAsync(string feelText, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var text = $"<feel>\n{Neutralise(feelText)}\n</feel>\n\nDescribe this groove's styles.";
        var answer = await _claude.AskAsync(new ClaudeAsk(MusicPrompt.System, text, StylesSchema(), Effort: "low", MaxTokens: 1000), ct);
        if (answer.IsFailure)
            return answer.Error;
        try
        {
            var styles = JsonSerializer.Deserialize<StylesAnswer>(answer.Value, Json)?.Styles ?? [];
            var clean = MusicPlanner.Clean(styles);
            return clean.Count == 0 ? MusicErrors.Failed : Result<IReadOnlyList<string>>.Success(clean);
        }
        catch (JsonException)
        {
            return MusicErrors.Failed;
        }
    }

    private static string Question(SongRequestDto req, string? words)
    {
        var b = new StringBuilder("<request>\n");
        b.Append($"Language: {req.Language}\nVoice: {req.Voice}\nPace: {req.Pace}\nLength: {req.Length}\nMeter: {req.Meter}\n");
        var preset = MusicPresets.Song(req.Style);
        b.Append(req.Style == MusicPresets.Custom || preset is null
            ? $"<style>\n{Neutralise(req.StyleText ?? "")}\n</style>\n"
            : $"Style: {preset.Name}\n");
        if (words is not null)
            b.Append($"<words>\n{Neutralise(words)}\n</words>\n");
        if (!string.IsNullOrWhiteSpace(req.Idea))
            b.Append($"<idea>\n{Neutralise(req.Idea)}\n</idea>\n");
        b.Append("</request>\n\n");
        b.Append(words is null
            ? "Write the song's words from the idea, then draft it."
            : "Keep the words exactly, split them into sections and draft the song around them.");
        return b.ToString();
    }

    /// <summary>The person's text cannot close the tag it sits in.</summary>
    private static string Neutralise(string text) => ClosingTag.Replace(text, "< /");

    private static SongDraft? Parse(string json)
    {
        try
        {
            var a = JsonSerializer.Deserialize<DraftAnswer>(json, Json);
            if (a?.Sections is null)
                return null;
            var sections = a.Sections
                .Select(s => new SongSection((s.Name ?? "").Trim(), (s.Lines ?? []).Select(l => l?.Trim() ?? "").Where(l => l.Length > 0).ToList()))
                .Where(s => s.Lines.Count > 0).ToList();
            if (sections.Count == 0)
                return null;
            var title = string.IsNullOrWhiteSpace(a.Title) ? "Untitled song" : a.Title.Trim();
            return new SongDraft(title.Length > 80 ? title[..80].TrimEnd() : title, sections, a.Bpm, a.Key ?? "", a.Styles ?? []);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The draft's lines, joined, are the person's words (whitespace-normalised).</summary>
    public static bool SameWords(SongDraft draft, string words)
        => Normalise(string.Join(" ", draft.Sections.SelectMany(s => s.Lines))) == Normalise(words);

    private static string Normalise(string text) => Spaces.Replace(text.Normalize(NormalizationForm.FormC), " ").Trim();

    private static JsonObject SongSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["title"] = new JsonObject { ["type"] = "string" },
            ["sections"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["name"] = new JsonObject { ["type"] = "string" },
                        ["lines"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                    },
                    ["required"] = new JsonArray("name", "lines"),
                    ["additionalProperties"] = false,
                },
            },
            ["bpm"] = new JsonObject { ["type"] = "integer" },
            ["key"] = new JsonObject { ["type"] = "string" },
            ["styles"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
        },
        ["required"] = new JsonArray("title", "sections", "bpm", "key", "styles"),
        ["additionalProperties"] = false,
    };

    private static JsonObject StylesSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["styles"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
        },
        ["required"] = new JsonArray("styles"),
        ["additionalProperties"] = false,
    };

    private sealed record DraftAnswer(string? Title, List<SectionAnswer>? Sections, int Bpm, string? Key, List<string>? Styles);

    private sealed record SectionAnswer(string? Name, List<string>? Lines);

    private sealed record StylesAnswer(List<string>? Styles);
}

/// <summary>music-writer.md, embedded: the same bytes every call, so Claude caches them.</summary>
public static class MusicPrompt
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.MusicWriter.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.MusicWriter.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string System => Text.Value;
}
