using System.Text.Json;
using System.Text.Json.Nodes;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// An account's Notes credits as the header shows them: <c>Remaining</c> across every pool, the allowance (Pro's month or a free
/// account's once-ever ten), bought credits left, when Pro's month comes back (null for a free account), what today still allows,
/// and <c>BoughtTotal</c>, every pack bought less those refunded (100 a pack), which rises when a pack lands.
/// </summary>
public sealed record AssistantCreditsDto(
    bool Pro, int Remaining, int Allowance, int BoughtLeft, DateTime? ResetsAtUtc, int DailyLeft, int BoughtTotal);

/// <summary>A conversation in the list; <c>Title</c> is empty until its first answer names it.</summary>
public sealed record AssistantConversationDto(Guid Id, string Title, Guid? SheetId, DateTime UpdatedAtUtc);

/// <summary>
/// One turn. <c>Status</c> is "queued", "running", "answered" or "failed"; <c>Stage</c> what it is doing while it runs. <c>Answer</c>
/// is the kept answer (<c>answer</c>, <c>bars</c>, <c>sources</c>, <c>followUps</c>) with its pictures as
/// <c>{id, thumbUrl, filePage, author, licence, credit}</c> (ids p1, p2…) and its proposals as
/// <c>{id, sheetId, edits, reason, status}</c> (status "offered", "applied" or "dismissed").
/// </summary>
public sealed record AssistantTurnDto(
    Guid Id, int Index, string Text, string Status, string? Stage, string? PageJobId, JsonNode? Answer, string? ErrorCode,
    int CreditsCharged, DateTime CreatedAtUtc);

/// <summary>
/// Why this account cannot send to Notes now: an admin switched it off (<c>Blocked</c>), or it is paused until
/// <c>PausedUntilUtc</c> (<see cref="AssistantAbuse"/>). Reading and deleting conversations go on either way.
/// </summary>
public sealed record AssistantRestrictionDto(bool Blocked, bool Paused, DateTime? PausedUntilUtc);

/// <summary>
/// <c>GET /api/assistant</c>: the credits, the newest conversations, <c>Restriction</c> while the account may not send (null
/// otherwise), and the messages today still takes (<see cref="AssistantSettings.MessagesPerDay"/> less every message sent this
/// UTC day, whatever came of it; null while there is no cap). <c>ComingSoon</c> while Claude is not set up (<see cref="IClaude.Ready"/>
/// false): the clients show Notes as on its way, with no chat.
/// </summary>
public sealed record AssistantHomeDto(
    AssistantCreditsDto Credits, IReadOnlyList<AssistantConversationDto> Conversations, AssistantRestrictionDto? Restriction,
    int? MessagesLeftToday, bool ComingSoon = false);

/// <summary><c>GET /api/assistant/conversations/{id}</c>: the conversation and its turns, oldest first.</summary>
public sealed record AssistantThreadDto(AssistantConversationDto Conversation, IReadOnlyList<AssistantTurnDto> Turns);

/// <summary>Rows as the wire carries them.</summary>
internal static class AssistantDtoMapping
{
    public static AssistantCreditsDto Credits(AssistantBalance balance, AssistantSettings s)
        => new(balance.Pro, balance.Remaining, balance.Allowance, balance.BoughtLeft, balance.ResetsAtUtc, balance.DailyLeft(s),
            balance.BoughtTotal);

    public static AssistantConversationDto Conversation(AssistantConversation c) => new(c.Id, c.Title, c.SheetId, c.UpdatedAtUtc);

    /// <param name="proposals">The turn's proposals by id; those its answer names are resolved, any other is left out.</param>
    public static AssistantTurnDto Turn(AssistantTurn t, IReadOnlyDictionary<Guid, AssistantProposal> proposals)
        => new(t.Id, t.Index, t.Text, Lower(t.Status), t.Stage, t.PageJobId, Answer(t.AnswerJson, proposals), t.ErrorCode,
            t.CreditsCharged, t.CreatedAtUtc);

    /// <summary>
    /// The kept answer for the client: each picture under the short id it has in this answer (never the Commons file title the
    /// row keeps), each proposal with its edits and where it stands. Null when the turn has none, or it cannot be read.
    /// </summary>
    public static JsonObject? Answer(string? json, IReadOnlyDictionary<Guid, AssistantProposal> proposals)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        StoredAnswer stored;
        try
        {
            stored = AssistantAnswer.Deserialize(json);
        }
        catch (JsonException)
        {
            return null;
        }

        var pictures = new JsonArray();
        for (var i = 0; i < (stored.Pictures?.Count ?? 0); i++)
        {
            var p = stored.Pictures![i];
            pictures.Add(new JsonObject
            {
                ["id"] = "p" + (i + 1),
                ["thumbUrl"] = p.ThumbUrl,
                ["filePage"] = p.FilePage,
                ["author"] = p.Author,
                ["licence"] = p.Licence,
                ["credit"] = p.Credit,
            });
        }

        var offered = new JsonArray();
        foreach (var id in stored.Proposals ?? [])
        {
            if (!proposals.TryGetValue(id, out var p))
                continue;
            offered.Add(new JsonObject
            {
                ["id"] = p.Id.ToString(),
                ["sheetId"] = p.SheetId.ToString(),
                ["edits"] = Edits(p.EditsJson),
                ["reason"] = p.Reason,
                ["status"] = Lower(p.Status),
            });
        }

        return new JsonObject
        {
            ["answer"] = stored.Answer,
            ["bars"] = new JsonArray([.. (stored.Bars ?? []).Select(b => (JsonNode)b)]),
            ["pictures"] = pictures,
            ["proposals"] = offered,
            ["sources"] = new JsonArray([.. (stored.Sources ?? []).Select(s => (JsonNode)s)]),
            ["followUps"] = new JsonArray([.. (stored.FollowUps ?? []).Select(f => (JsonNode)f)]),
        };
    }

    private static JsonArray Edits(string editsJson)
    {
        try
        {
            return JsonNode.Parse(editsJson) as JsonArray ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}
