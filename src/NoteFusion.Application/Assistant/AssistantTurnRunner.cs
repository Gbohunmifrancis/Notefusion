using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// Runs one queued turn: the conversation and the tools go to Claude, every tool it asks for runs and its result goes back, until
/// it answers with the JSON (<see cref="AssistantAnswer"/>) or <see cref="AssistantSettings.MaxToolRounds"/> run out. The turn's
/// progress is told on the conversation's stream after each save, and its credits are charged from what it did: a message or a
/// page, and one more when a Wikipedia, Commons or web lookup found something. A failed turn is charged nothing, and so is a page turn
/// whose page the engine could not read, or had not read by the end of <c>read_page</c>'s wait, and one whose account was blocked
/// or paused while it waited (<see cref="AssistantAbuse"/>), which never reaches Claude. Every save of the turn
/// lands only on the status it was read with: once the sweep has failed it, the next save throws
/// <see cref="DbUpdateConcurrencyException"/> out of <see cref="RunAsync"/> rather than overwrite it.
/// </summary>
public sealed class AssistantTurnRunner(
    IApplicationDbContext db,
    IDateTimeProvider clock,
    IClaude claude,
    AssistantTools tools,
    IAssistantUploads uploads,
    IJobEvents events,
    AssistantSettings settings,
    ILogger<AssistantTurnRunner> log)
{
    public const string AnswerNow = "Answer now with what you have.";

    /// <summary>Answered turns sent whole; older ones live in the conversation's summary.</summary>
    public const int HistoryTurns = AssistantSummary.KeepWhole;

    /// <summary>An untitled conversation is named after the first characters of its first answered question.</summary>
    public const int TitleLength = 60;

    private const string DefaultTimeZone = "Africa/Lagos";

    // Tool results as Claude reads them: d', ọ and – as themselves rather than \u escapes, which cost tokens and read badly.
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>How hard Claude thinks: a page is read and checked at medium effort, everything else at low.</summary>
    public static string EffortFor(bool hasPage) => hasPage ? "medium" : "low";

    public async Task RunAsync(Guid turnId, CancellationToken ct)
    {
        var turn = await db.AssistantTurns.FirstOrDefaultAsync(t => t.Id == turnId, ct);
        if (turn is null || turn.Status is AssistantTurnStatus.Answered or AssistantTurnStatus.Failed)
            return;
        var conversation = await db.AssistantConversations.FirstOrDefaultAsync(c => c.Id == turn.ConversationId, ct);
        if (conversation is null)
            return;
        if (conversation.DeletedAtUtc is not null)
        {
            // Deleted as it waited (its delete ends a waiting turn; this is the backstop): never run, charged nothing, and
            // cleared as the delete clears its turns, the page deleted from the store.
            turn.Fail(AssistantErrors.NotFound.Code, clock.UtcNow);
            turn.Scrub();
            await SaveAndTellAsync(turn, ct);
            await AssistantPages.DeleteAsync(db, uploads, [turn]);
            return;
        }

        // Blocked, or paused (an admin never is), since it was queued (AssistantAbuse): never run, charged nothing.
        var state = await AssistantAbuse.StateAsync(db, turn.UserId, settings, clock.UtcNow, ct);
        if (state.Blocked || state.Paused)
        {
            turn.Fail(state.Blocked ? AssistantErrors.Blocked.Code : AssistantErrors.Paused.Code, clock.UtcNow);
            await SaveAndTellAsync(turn, ct);
            log.LogInformation("Notes turn {TurnId} not run: {Code}", turn.Id, turn.ErrorCode);
            return;
        }

        if (turn.Status == AssistantTurnStatus.Queued)
            turn.Start(clock.UtcNow);
        await SaveAndTellAsync(turn, ct);

        var ledger = new TurnLedger();
        Result<StoredAnswer> answer;
        try
        {
            answer = await ConverseAsync(turn, conversation, ledger, ct);
        }
        // A concurrency conflict is the turn closed under us (the sweep failed it, or its conversation went): it is not ours to
        // fail again, so it goes up to the worker and the turn is left as it now is.
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not DbUpdateConcurrencyException)
        {
            log.LogError(ex, "Notes turn {TurnId} stopped on an error", turn.Id);
            answer = AssistantErrors.Stalled;
        }

        if (answer.IsFailure)
        {
            turn.Fail(answer.Error.Code, clock.UtcNow);
            log.LogWarning("Notes turn {TurnId} failed ({Code}) after tools {Tools}", turn.Id, answer.Error.Code, turn.ToolsUsed);
        }
        else
        {
            // A page the engine could not read, or had not read by the end of the wait, costs nothing at all, lookups included.
            var credits = HasPage(turn) && ledger.PageUnread
                ? 0
                : (HasPage(turn) ? settings.PageCredits : settings.MessageCredits) + (ledger.LookedUp ? settings.LookupCredits : 0);
            turn.Answer(AssistantAnswer.Serialize(answer.Value), credits, clock.UtcNow);
            conversation.Touch(clock.UtcNow);
            if (string.IsNullOrWhiteSpace(conversation.Title) && TitleFrom(turn.Text) is { } title)
                conversation.Rename(title);
            log.LogInformation(
                "Notes turn {TurnId} answered: tools {Tools}, {Credits} credits, {Input} in, {Output} out, {CacheRead} cache read",
                turn.Id, turn.ToolsUsed, turn.CreditsCharged, turn.InputTokens, turn.OutputTokens, turn.CacheReadTokens);
        }
        await SaveAndTellAsync(turn, ct);
    }

    private async Task<Result<StoredAnswer>> ConverseAsync(
        AssistantTurn turn, AssistantConversation conversation, TurnLedger ledger, CancellationToken ct)
    {
        // The system prompt is the same bytes on every call so it stays cached; who is asking opens the newest message.
        var system = AssistantPrompt.Writer;
        await SummariseAsync(turn, conversation, ct);
        var messages = await MessagesAsync(turn, conversation, await MemberAsync(turn, conversation, ct), ct);
        var effort = EffortFor(HasPage(turn));
        var schema = AssistantAnswer.Schema();
        // read_page waits for the page once a turn: a later call answers from what the first got.
        Task<Result<SheetSummary>>? page = null;
        var scope = new ToolScope(turn.UserId, turn.Id, ledger, c => page ??= ReadPageAsync(turn, ledger, c));

        for (var round = 0; ; round++)
        {
            var last = round >= settings.MaxToolRounds;
            if (last)
                ((JsonArray)messages[^1]!["content"]!).Add(Text(AnswerNow));

            // A copy each call: the list grows after it, and each call is sent as it stood.
            var sent = await claude.ChatAsync(
                new ClaudeChat(system, tools.Definitions, (JsonArray)messages.DeepClone(), schema, effort), ct);
            if (sent.IsFailure)
                return sent.Error;
            var reply = sent.Value;
            turn.AddUsage(reply.Usage.Input, reply.Usage.Output, reply.Usage.CacheRead, reply.Usage.CacheWrite);

            if (reply.StopReason == "end_turn")
                return ReadAnswer(reply.Content, ledger);
            if (reply.StopReason != "tool_use")
                return AiErrors.Failed("the answer stopped early.");
            if (last)
                return AssistantErrors.TooLong;

            var calls = reply.Content.OfType<JsonObject>().Where(b => (string?)b["type"] == "tool_use").ToList();
            if (calls.Count == 0)
                return AiErrors.Failed("the answer couldn't be read.");
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = reply.Content.DeepClone() });
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = await RunToolsAsync(turn, calls, scope, ct) });
        }
    }

    /// <summary>
    /// Folds the waiting answered turns (all but the newest <see cref="HistoryTurns"/>, once more than <see cref="AssistantSummary.FoldAbove"/> wait) into the conversation's summary before the messages are
    /// built, so each turn is either in the summary or sent whole. A failure keeps the old summary and the turn goes on. (The
    /// summary call's own tokens are not added to the turn: <see cref="IClaude.AskAsync"/> does not report them.)
    /// </summary>
    private async Task SummariseAsync(AssistantTurn turn, AssistantConversation conversation, CancellationToken ct)
    {
        var from = AssistantSummary.FirstWaiting(conversation);
        var answered = await db.AssistantTurns.AsNoTracking()
            .Where(t => t.ConversationId == turn.ConversationId && t.Index < turn.Index && t.Index >= from
                        && t.Status == AssistantTurnStatus.Answered)
            .OrderBy(t => t.Index)
            .ToListAsync(ct);
        await AssistantSummary.UpdateAsync(db, claude, conversation, answered, clock.UtcNow, ct, log);
    }

    /// <summary>
    /// Every call of one reply, each announced on the turn's stage first; their results go back in one user message. Past
    /// <see cref="AssistantSettings.MaxCallsPerReply"/> a call is not run, and its result says so.
    /// </summary>
    private async Task<JsonArray> RunToolsAsync(AssistantTurn turn, List<JsonObject> calls, ToolScope scope, CancellationToken ct)
    {
        var results = new JsonArray();
        foreach (var call in calls)
        {
            if (results.Count >= AssistantSettings.MaxCallsPerReply)
            {
                results.Add(ToolResult(call, AssistantErrors.TooManyCalls));
                continue;
            }
            var name = (string?)call["name"] ?? "";
            turn.UsedTool(name);
            await StageAsync(turn, AssistantTools.StageFor(name), ct);
            Result<JsonNode> outcome;
            try
            {
                outcome = await tools.RunAsync(name, call["input"] as JsonObject ?? new JsonObject(), scope, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One broken tool is Claude's to work around, not the end of the turn.
                log.LogError(ex, "Notes tool {Tool} threw in turn {TurnId}", name, turn.Id);
                outcome = AssistantErrors.ToolFailed;
            }
            results.Add(ToolResult(call, outcome));
        }
        return results;
    }

    private static JsonObject ToolResult(JsonObject call, Result<JsonNode> outcome)
    {
        var result = new JsonObject
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = (string?)call["id"],
            ["content"] = outcome.IsSuccess ? outcome.Value.ToJsonString(Readable) : outcome.Error.Message,
        };
        if (outcome.IsFailure)
            result["is_error"] = true;
        return result;
    }

    /// <summary>The page's wait; the <paramref name="ledger"/> notes a page the engine could not read or had not read in time.</summary>
    private async Task<Result<SheetSummary>> ReadPageAsync(AssistantTurn turn, TurnLedger ledger, CancellationToken ct)
    {
        var jobId = turn.PageJobId ?? await db.AssistantTurns.AsNoTracking()
            .Where(t => t.ConversationId == turn.ConversationId && t.Index < turn.Index && t.PageJobId != null)
            .OrderByDescending(t => t.Index)
            .Select(t => t.PageJobId)
            .FirstOrDefaultAsync(ct);
        if (jobId is null)
            return AssistantErrors.NoPage;
        var read = await AssistantPages.WaitAsync(
            db, turn.UserId, jobId, TimeSpan.FromSeconds(settings.PageWaitSeconds), stage => StageAsync(turn, stage, ct), ct, clock);
        if (read.IsFailure && (read.Error.Code == AssistantErrors.NotRead.Code || read.Error.Code == AssistantErrors.StillReading.Code))
            ledger.PageNotRead();
        return read;
    }

    /// <summary>
    /// Who is asking: first name, plan, credits left, time zone and the sheet the conversation is about. Never an address: a
    /// name whose first word is an email address gives no first name.
    /// </summary>
    private async Task<string> MemberAsync(AssistantTurn turn, AssistantConversation conversation, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == turn.UserId)
            .Select(u => new { u.FullName, u.TimeZone })
            .FirstOrDefaultAsync(ct);
        var balance = await AssistantCredits.ReadAsync(db, clock, settings, turn.UserId, turn.DeviceFingerprint, ct);

        var b = new StringBuilder("<member>\n");
        var firstName = AdvisorFactsReader.FirstName(user?.FullName ?? "");
        b.Append("First name: ").Append(firstName.Contains('@') ? "" : firstName).Append('\n');
        b.Append("Plan: ").Append(balance.Pro ? "Pro" : "free").Append('\n');
        b.Append("Credits left: ").Append(balance.Remaining).Append('\n');
        b.Append("Time zone: ").Append(string.IsNullOrWhiteSpace(user?.TimeZone) ? DefaultTimeZone : user.TimeZone).Append('\n');
        if (conversation.SheetId is { } sheetId)
            b.Append("This conversation is about the sheet ").Append(sheetId).Append(".\n");
        return b.Append("</member>").ToString();
    }

    /// <summary>
    /// The summary of older turns, the answered turns after it as plain question and answer, then this turn,
    /// opened by the <paramref name="member"/> block. A page goes with its own turn and the turn after it; after that Claude has
    /// the sheet it became.
    /// </summary>
    private async Task<JsonArray> MessagesAsync(
        AssistantTurn turn, AssistantConversation conversation, string member, CancellationToken ct)
    {
        // Every answered turn after the summary's place, newest MaxWhole at most (folds failing for long leaves older ones out).
        var from = AssistantSummary.FirstWaiting(conversation);
        var history = await db.AssistantTurns.AsNoTracking()
            .Where(t => t.ConversationId == turn.ConversationId && t.Index < turn.Index && t.Index >= from
                        && t.Status == AssistantTurnStatus.Answered)
            .OrderByDescending(t => t.Index)
            .Take(AssistantSummary.MaxWhole + 1)
            .ToListAsync(ct);
        if (history.Count > AssistantSummary.MaxWhole)
        {
            history.RemoveAt(history.Count - 1);
            log.LogWarning("Notes conversation {Id} has more than {Max} turns the summary lacks; older ones are left out",
                conversation.Id, AssistantSummary.MaxWhole);
        }
        history.Reverse();

        var messages = new JsonArray();
        foreach (var earlier in history)
        {
            if (AssistantAnswer.TextOf(earlier.AnswerJson) is not { } answer)
                continue;
            var asked = new JsonArray();
            if (earlier == history[^1])
                await AddPageAsync(asked, earlier, ct);
            asked.Add(Question(earlier));
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = asked });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(Text(answer)) });
        }

        var now = new JsonArray(Text(member));
        await AddPageAsync(now, turn, ct);
        now.Add(Question(turn));
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = now });

        if (!string.IsNullOrWhiteSpace(conversation.Summary))
            ((JsonArray)messages[0]!["content"]!).Insert(0, Text(
                "What was said earlier in this conversation, in short:\n<summary>\n" + conversation.Summary + "\n</summary>"));
        return messages;
    }

    private async Task AddPageAsync(JsonArray content, AssistantTurn turn, CancellationToken ct)
    {
        if (turn.PageUploadKey is not { } key || turn.PageMediaType is not { } type)
            return;
        var kind = type == "application/pdf" ? "document" : type.StartsWith("image/", StringComparison.Ordinal) ? "image" : null;
        if (kind is null)
            return;
        var bytes = await uploads.ReadAsync(key, ct);
        if (bytes.IsFailure)
        {
            log.LogWarning("Notes could not read the page of turn {TurnId}: {Code}", turn.Id, bytes.Error.Code);
            return;
        }
        content.Add(new JsonObject
        {
            ["type"] = kind,
            ["source"] = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = type,
                ["data"] = Convert.ToBase64String(bytes.Value),
            },
        });
    }

    private static Result<StoredAnswer> ReadAnswer(JsonArray content, TurnLedger ledger)
    {
        var text = content.OfType<JsonObject>().LastOrDefault(b => (string?)b["type"] == "text") is { } block
            ? (string?)block["text"]
            : null;
        if (string.IsNullOrWhiteSpace(text))
            return AiErrors.Failed("no answer came back.");
        try
        {
            return AssistantAnswer.Read(text, ledger);
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the answer couldn't be read.");
        }
    }

    private async Task StageAsync(AssistantTurn turn, string stage, CancellationToken ct)
    {
        turn.SetStage(stage);
        await SaveAndTellAsync(turn, ct);
    }

    /// <summary>Saves first, so a client that reads the thread on the event finds what it was told of.</summary>
    private async Task SaveAndTellAsync(AssistantTurn turn, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        events.Publish(AssistantEvents.Key(turn.ConversationId), new JobEvent(AssistantEvents.Turn));
    }

    private static bool HasPage(AssistantTurn turn) => turn.PageJobId is not null || turn.PageUploadKey is not null;

    /// <summary>At most <see cref="TitleLength"/> characters of the question, whitespace collapsed, never cut inside a character.</summary>
    public static string? TitleFrom(string question)
    {
        var words = string.Join(' ', question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (words.Length == 0)
            return null;
        var end = 0;
        var characters = StringInfo.GetTextElementEnumerator(words);
        while (characters.MoveNext() && characters.ElementIndex + characters.GetTextElement().Length <= TitleLength)
            end = characters.ElementIndex + characters.GetTextElement().Length;
        return words[..end].Trim();
    }

    private static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };

    // An empty text block is refused by the API; a page can come with no words.
    private static JsonObject Question(AssistantTurn turn)
        => Text(string.IsNullOrWhiteSpace(turn.Text) ? "(A page, with no message.)" : turn.Text);
}

/// <summary>
/// What one turn's tools returned that its answer may point at: pictures by the short id Claude was shown (p1, p2…, the same id
/// for the same file), proposals offered, and source addresses; whether a Wikipedia, Commons or web lookup found anything, whether the
/// page went unread, and how often the turn called each tool it may call only so often.
/// </summary>
public sealed class TurnLedger
{
    private readonly Dictionary<string, Picture> _pictures = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _proposals = [];
    private readonly HashSet<string> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);

    public bool LookedUp { get; private set; }

    /// <summary><c>read_page</c> found the page could not be read, or had not been read by the end of its wait.</summary>
    public bool PageUnread { get; private set; }

    /// <summary>Counts a call of <paramref name="tool"/>; false, and not counted, once the turn has made <paramref name="limit"/> of them.</summary>
    public bool Call(string tool, int limit)
    {
        var made = _calls.GetValueOrDefault(tool);
        if (made >= limit)
            return false;
        _calls[tool] = made + 1;
        return true;
    }

    public void PageNotRead() => PageUnread = true;

    public string AddPicture(Picture picture)
    {
        foreach (var (id, seen) in _pictures)
            if (seen.Id == picture.Id)
                return id;
        var shortId = "p" + (_pictures.Count + 1);
        _pictures[shortId] = picture;
        return shortId;
    }

    public void AddProposal(Guid proposalId) => _proposals.Add(proposalId);

    public void AddSource(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
            _sources.Add(url.Trim());
    }

    public void LookUp() => LookedUp = true;

    public Picture? PictureFor(string shortId) => _pictures.GetValueOrDefault(shortId);

    public bool Offered(Guid proposalId) => _proposals.Contains(proposalId);

    public bool Cited(string url) => _sources.Contains(url);
}

/// <summary>Notes' rules (notes-writer.md), embedded: the same bytes every call, so Claude caches them.</summary>
public static class AssistantPrompt
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.Assistant.Writer.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.Assistant.Writer.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string Writer => Text.Value;
}
