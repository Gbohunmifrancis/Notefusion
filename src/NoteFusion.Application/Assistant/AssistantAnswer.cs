using System.Text.Json;
using System.Text.Json.Nodes;
using NoteFusion.Application.Assistant.Tools;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// A turn's answer as it is kept (<c>AssistantTurn.AnswerJson</c>): the text, the bars it points at, and only the pictures,
/// proposals and sources this turn's own tools returned, pictures resolved to their records.
/// </summary>
public sealed record StoredAnswer(
    string Answer,
    IReadOnlyList<int> Bars,
    IReadOnlyList<Picture> Pictures,
    IReadOnlyList<Guid> Proposals,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> FollowUps);

/// <summary>The schema Notes answers in, and the reader that keeps only what the turn's tools returned.</summary>
public static class AssistantAnswer
{
    public const int MaxFollowUps = 3;

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>The final answer's schema (strict: every field required, nothing else; limits are kept in code).</summary>
    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["answer"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The answer, in the member's language: plain text in short paragraphs, no web addresses.",
            },
            ["bars"] = List("integer", "The bar numbers the answer talks about, as the tools number them (the pickup is 0)."),
            ["pictures"] = List("string", "Ids of pictures find_picture returned in this turn to show with the answer (p1, p2…)."),
            ["proposals"] = List("string", "Ids of fixes offer_fix returned in this turn."),
            ["sources"] = List("string", "Addresses that wiki_search, wiki_page or hymn_story returned in this turn and the answer draws on."),
            ["followUps"] = List("string", "Up to three short questions the member might ask next, in their words."),
        },
        ["required"] = new JsonArray("answer", "bars", "pictures", "proposals", "sources", "followUps"),
        ["additionalProperties"] = false,
    };

    /// <summary>
    /// Claude's answer, keeping only pictures, proposals and sources <paramref name="seen"/> recorded; bars below 0 and repeats
    /// are dropped. Throws <see cref="JsonException"/> when it is not an answer at all.
    /// </summary>
    public static StoredAnswer Read(string json, TurnLedger seen)
    {
        if (JsonNode.Parse(json) is not JsonObject answer)
            throw new JsonException("The answer is not an object.");
        var text = Text(answer["answer"]);
        if (text is null)
            throw new JsonException("The answer has no text.");

        var bars = Items(answer["bars"])
            .Select(b => b is JsonValue v && v.TryGetValue<int>(out var n) ? n : -1)
            .Where(n => n >= 0)
            .Distinct()
            .ToList();
        var pictures = Strings(answer["pictures"]).Select(seen.PictureFor).OfType<Picture>().Distinct().ToList();
        var proposals = Strings(answer["proposals"])
            .Select(p => Guid.TryParse(p, out var id) ? id : Guid.Empty)
            .Where(seen.Offered)
            .Distinct()
            .ToList();
        var sources = Strings(answer["sources"]).Where(seen.Cited).Distinct().ToList();
        return new StoredAnswer(text, bars, pictures, proposals, sources, [.. Strings(answer["followUps"]).Take(MaxFollowUps)]);
    }

    public static string Serialize(StoredAnswer answer) => JsonSerializer.Serialize(answer, Wire);

    public static StoredAnswer Deserialize(string json)
        => JsonSerializer.Deserialize<StoredAnswer>(json, Wire) ?? throw new JsonException("No answer.");

    /// <summary>The text of a kept answer, or null when there is none to read.</summary>
    public static string? TextOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) is JsonObject answer ? Text(answer["answer"]) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject List(string type, string description) => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["type"] = type },
        ["description"] = description,
    };

    private static IEnumerable<JsonNode?> Items(JsonNode? node) => node as JsonArray ?? [];

    private static IEnumerable<string> Strings(JsonNode? node) => Items(node).Select(Text).OfType<string>();

    private static string? Text(JsonNode? node)
        => node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
