using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Common.Ai;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Gemini for the WhatsApp chat (Infrastructure: the blog's <c>GeminiClient</c> over an HttpClient of its own, with
/// short timeouts and a breaker apart from the blog's, <c>OutboundResilience.WhatsAppChat</c>). Configured by the blog's
/// own <c>Gemini__ApiKey</c>.
/// </summary>
public interface IWhatsAppGemini
{
    bool IsConfigured { get; }

    Task<GeminiResponse> GenerateAsync(GeminiRequest request, CancellationToken ct);
}

/// <summary>
/// One line of the chat so far: what the person wrote or sent; for ours, the words of a chat reply we wrote (and an
/// admin's), else the kind of reply it was.
/// </summary>
public sealed record WhatsAppChatLine(bool FromThem, string Text);

/// <summary>What the message is, as the reply should meet it (<see cref="WhatsAppChatAsk.Moment"/>).</summary>
public static class WhatsAppChatMoments
{
    /// <summary>Anything said in their own words: answered.</summary>
    public const string Message = "message";

    /// <summary>"hi", "good morning", "menu": greeted back, and the list of what the bot does follows.</summary>
    public const string Greeting = "greeting";

    /// <summary>"thanks", "ok", "great": a short word back in the conversation's own terms.</summary>
    public const string Thanks = "thanks";
}

/// <summary>
/// What the chat reply is written from: the person's message, the day's chat so far, whether the chat is linked and, if
/// it is, the account's first name and plan (never an email address or a number), the hymns it may name, and what kind
/// of message it is (<see cref="WhatsAppChatMoments"/>).
/// </summary>
public sealed record WhatsAppChatAsk(
    string Message,
    IReadOnlyList<WhatsAppChatLine> History,
    bool Linked,
    string? FirstName,
    bool Pro,
    IReadOnlyList<WhatsAppHymnOption> Hymns,
    string Moment = WhatsAppChatMoments.Message);

/// <summary>The reply to send and its outgoing row's kind, which says who wrote it (<see cref="WhatsAppChatKinds"/>).</summary>
public sealed record WhatsAppChatAnswer(string Text, string Kind);

/// <summary>The outgoing rows' kinds of the chat: a reply by who wrote it, and the day's "that's all for today" line.</summary>
public static class WhatsAppChatKinds
{
    public const string Claude = "chat_claude";
    public const string Gemini = "chat_gemini";
    public const string Rules = "chat_rules";

    /// <summary>The one line a day past the cap; not a reply, so not counted towards it.</summary>
    public const string Limit = "chat_limit";

    /// <summary>The kinds the day's cap counts.</summary>
    public static readonly string[] Replies = [Claude, Gemini, Rules];
}

/// <summary>
/// Writes the chat's replies: Claude while it is set up (<c>Anthropic__ApiKey</c>), else (or when Claude fails) Gemini
/// (<c>Gemini__ApiKey</c>, the blog's model then its fallback models, one try each), else the rules in code
/// (<see cref="WhatsAppChatRules"/>), so the bot answers with no model at all and never with an error. Whatever a model
/// writes is cleaned (<see cref="WhatsAppChatText.Clean"/>: no email address or phone number, no long dash, at most
/// <see cref="WhatsAppChatText.MaxLength"/> characters), and the hymns it names are only those it was handed, listed by
/// us under its words.
/// </summary>
public sealed class WhatsAppChatWriter
{
    /// <summary>How long one provider may take before the next is asked.</summary>
    public static readonly TimeSpan ProviderBudget = TimeSpan.FromSeconds(40);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IClaude _claude;
    private readonly IWhatsAppGemini _gemini;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<WhatsAppChatWriter> _logger;

    public WhatsAppChatWriter(IClaude claude, IWhatsAppGemini gemini, WhatsAppSettings settings, ILogger<WhatsAppChatWriter> logger)
    {
        _claude = claude;
        _gemini = gemini;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>A model will be asked (so "typing…" is worth showing).</summary>
    public bool UsesModel => _claude.Ready || (_gemini.IsConfigured && _settings.ChatGeminiModels.Count > 0);

    public async Task<WhatsAppChatAnswer> WriteAsync(WhatsAppChatAsk ask, CancellationToken ct)
        => await ByModelAsync(ask, ct) ?? new WhatsAppChatAnswer(WhatsAppChatRules.Reply(ask), WhatsAppChatKinds.Rules);

    /// <summary>A model's reply (Claude, else Gemini), or null when none is set up or none answered usably.</summary>
    public async Task<WhatsAppChatAnswer?> ByModelAsync(WhatsAppChatAsk ask, CancellationToken ct)
    {
        var question = WhatsAppChatPrompt.Question(ask);

        if (_claude.Ready && await BoundedAsync(t => ClaudeAsync(question, t), "Claude", ct) is { } byClaude
            && Finish(byClaude, ask) is { } claudeText)
            return new WhatsAppChatAnswer(claudeText, WhatsAppChatKinds.Claude);

        if (_gemini.IsConfigured && await BoundedAsync(t => GeminiAsync(question, t), "Gemini", ct) is { } byGemini
            && Finish(byGemini, ask) is { } geminiText)
            return new WhatsAppChatAnswer(geminiText, WhatsAppChatKinds.Gemini);

        return null;
    }

    /// <summary>The model's answer cleaned, with the hymns it chose from those handed to it listed under it; null when nothing usable came back.</summary>
    public static string? Finish(ModelAnswer answer, WhatsAppChatAsk ask)
    {
        var text = WhatsAppChatText.Clean(answer.Reply);
        // Nothing left, or the person's own words said back (a way to put words in our mouth): the next writer answers.
        if (text.Length == 0 || WhatsAppChatText.Echoes(text, ask.Message))
            return null;
        var chosen = (answer.Hymns ?? [])
            .Select(slug => ask.Hymns.FirstOrDefault(h => h.Slug == slug?.Trim()))
            .OfType<WhatsAppHymnOption>()
            .DistinctBy(h => h.Slug)
            .Take(3)
            .ToList();
        return WhatsAppChatText.WithHymns(text, chosen);
    }

    /// <summary>A model's answer as it came: its words and the slugs of the hymns it named.</summary>
    public sealed record ModelAnswer(string? Reply, IReadOnlyList<string?>? Hymns);

    private async Task<ModelAnswer?> BoundedAsync(Func<CancellationToken, Task<ModelAnswer?>> ask, string provider, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ProviderBudget);
        try
        {
            return await ask(budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("WhatsApp chat: {Provider} took too long.", provider);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("WhatsApp chat: {Provider} failed ({Kind}).", provider, ex.GetType().Name);
            return null;
        }
    }

    private async Task<ModelAnswer?> ClaudeAsync(string question, CancellationToken ct)
    {
        var answer = await _claude.AskAsync(
            new ClaudeAsk(WhatsAppChatPrompt.System, question, WhatsAppChatPrompt.ClaudeSchema(), Effort: "medium", MaxTokens: 3000), ct);
        if (answer.IsFailure)
        {
            _logger.LogWarning("WhatsApp chat: Claude failed ({Code}).", answer.Error.Code);
            return null;
        }
        return Parse(answer.Value);
    }

    private async Task<ModelAnswer?> GeminiAsync(string question, CancellationToken ct)
    {
        foreach (var model in _settings.ChatGeminiModels)
        {
            var response = await _gemini.GenerateAsync(new GeminiRequest(
                model, WhatsAppChatPrompt.System, [GeminiTurn.User(question)], WhatsAppChatPrompt.GeminiSchemaJson,
                Temperature: 0.6, MaxOutputTokens: 4096), ct);
            if (response.Reply is { } reply)
                return Parse(reply.Json);

            var failure = response.Failure!;
            _logger.LogWarning("WhatsApp chat: Gemini {Model} failed ({Code}, {Status}).", model, failure.Error.Code, failure.Status);
            // Another model only helps when this one was busy, rate-limited, gone or silent; a refused key or a blocked
            // prompt is the same on every model, and an open breaker means stop asking for now.
            if (failure.BreakerOpen || !(failure.ModelUnavailable || failure.Retryable))
                return null;
        }
        return null;
    }

    public static ModelAnswer? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ModelAnswer>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The chat's rules and the product's facts (whatsapp-writer.md), embedded: the same bytes every call, so Claude caches them.</summary>
public static class WhatsAppChatPrompt
{
    public const string ResourceName = "NoteFusion.WhatsAppWriter.md";

    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"The embedded {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string System => Text.Value;

    /// <summary>The longest line of the chat so far the model is shown.</summary>
    public const int HistoryLineMax = 300;

    /// <summary>
    /// The question: the contact, the day's chat (both sides), the hymns it may name, what kind of message it is and the
    /// message, each in its tags.
    /// </summary>
    public static string Question(WhatsAppChatAsk ask)
    {
        var b = new StringBuilder();
        b.Append("<contact>\n");
        b.Append("Linked to a NoteFusion account: ").Append(ask.Linked ? "yes" : "no").Append('\n');
        if (ask.Linked)
        {
            b.Append("Plan: ").Append(ask.Pro ? "Pro" : "free").Append('\n');
            if (!string.IsNullOrWhiteSpace(ask.FirstName))
                b.Append("First name: ").Append(Line(ask.FirstName, 40)).Append('\n');
        }
        b.Append("</contact>\n\n<history>\n");
        foreach (var line in ask.History)
            b.Append(line.FromThem ? "Them: " : "NoteFusion: ").Append(Line(line.Text, HistoryLineMax)).Append('\n');
        b.Append("</history>\n\n<hymns>\n");
        foreach (var h in ask.Hymns)
        {
            b.Append(h.Slug).Append(" | ").Append(h.Title).Append(" | ").Append(Line(h.FirstLine, 120));
            if (h.Occasions.Length > 0)
                b.Append(" | ").Append(h.Occasions);
            b.Append('\n');
        }
        b.Append("</hymns>\n\n<moment>\n").Append(ask.Moment).Append("\n</moment>\n\n<message>\n").Append(Line(ask.Message, WhatsAppRouter.MaxChatLength)).Append("\n</message>\n\n");
        return b.Append("Write the reply.").ToString();
    }

    /// <summary>One line: new lines made spaces, at most <paramref name="max"/> characters, and no closing tag of ours.</summary>
    private static string Line(string text, int max)
    {
        var one = Regex.Replace(text, @"\s+", " ").Trim().Replace("</", "< /", StringComparison.Ordinal);
        return one.Length <= max ? one : one[..max] + "…";
    }

    public static JsonObject ClaudeSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["reply"] = new JsonObject { ["type"] = "string" },
            ["hymns"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
        },
        ["required"] = new JsonArray("reply", "hymns"),
        ["additionalProperties"] = false,
    };

    public const string GeminiSchemaJson = """
        {
          "type": "OBJECT",
          "properties": {
            "reply": { "type": "STRING", "description": "The WhatsApp message to send, at most 900 characters." },
            "hymns": { "type": "ARRAY", "items": { "type": "STRING" }, "description": "Up to three slugs from <hymns>, or none." }
          },
          "required": ["reply", "hymns"],
          "propertyOrdering": ["reply", "hymns"]
        }
        """;
}

/// <summary>
/// A model's words made fit for the chat: never an email address or a phone number (the prompt says so; this makes
/// sure), WhatsApp's own bold rather than markdown's, no headings, no long dash as punctuation, and at most
/// <see cref="MaxLength"/> characters cut at a sentence.
/// </summary>
public static class WhatsAppChatText
{
    public const int MaxLength = 900;

    private static readonly Regex Email = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);

    /// <summary>A run of seven or more digits, spaced, dashed or bracketed as a phone number is, an optional + before.</summary>
    private static readonly Regex Phone = new(@"\+?\(?\d[\d\s().\-]{5,}\d", RegexOptions.Compiled);

    /// <summary>
    /// A web address as WhatsApp would make it a link: with a scheme, from "www.", or a bare name under a common top-level
    /// domain ("evil.com/x"); only one on notefusion.studio is kept, so a message talked into pointing elsewhere cannot.
    /// </summary>
    private static readonly Regex Address = new(
        @"(?:\b(?:https?|ftp)://|\bwww\.)[^\s<>]+|\b(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+(?:com|net|org|info|biz|io|co|me|ly|ng|gh|ke|za|uk|us|ru|cn|tk|ml|ga|cf|gq|xyz|top|site|online|link|click|app|dev|live|shop|store|club|win|bid|cc|to|gg|tv|ai|studio)\b(?:/[^\s<>]*)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether an address found by <see cref="Address"/> is on notefusion.studio (or one of its own names).</summary>
    public static bool Ours(string address)
    {
        var a = address.Trim().TrimEnd('.', ',', ')', '!', '?', ';', ':');
        var withScheme = a.Contains("://", StringComparison.Ordinal) ? a : "https://" + a;
        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(uri.UserInfo))
            return false;
        var host = uri.IdnHost.ToLowerInvariant();
        return host == "notefusion.studio" || host.EndsWith(".notefusion.studio", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="reply"/> repeats a stretch of the person's own message (ten words running): an answer never
    /// says back what it was sent, so what someone types cannot be made to come out as NoteFusion's words.
    /// </summary>
    public static bool Echoes(string reply, string message)
    {
        const int Run = 10;
        static string[] Words(string s) => Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();
        var said = Words(message);
        if (said.Length < Run)
            return false;
        var runs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + Run <= said.Length; i++)
            runs.Add(string.Join(' ', said, i, Run));
        var written = Words(reply);
        for (var i = 0; i + Run <= written.Length; i++)
            if (runs.Contains(string.Join(' ', written, i, Run)))
                return true;
        return false;
    }

    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var t = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        t = Email.Replace(t, "");
        t = Address.Replace(t, m => Ours(m.Value) ? m.Value : "");
        t = Phone.Replace(t, m => m.Value.Count(char.IsDigit) >= 7 ? "" : m.Value);
        t = Regex.Replace(t, @"\*\*\s*\*\*", "");
        t = Regex.Replace(t, @"\*\*(.+?)\*\*", "*$1*");
        t = Regex.Replace(t, @"\*{2,}", "");
        t = Regex.Replace(t, @"(?m)^\s*#+\s*", "");
        t = Regex.Replace(t, @"(?<=\d)\s*[–—]\s*(?=\d)", "-");
        t = Regex.Replace(t, @"\s*[—–]\s*", ", ");
        t = Regex.Replace(t, @"\(\s*\)", "");
        t = Regex.Replace(t, @"[ \t]{2,}", " ");
        t = Regex.Replace(t, @" +,", ",");
        t = Regex.Replace(t, @"\n{3,}", "\n\n").Trim();
        return Fit(t);
    }

    /// <summary>Whole sentences within <see cref="MaxLength"/>, else the words that fit and an ellipsis.</summary>
    public static string Fit(string text)
    {
        if (text.Length <= MaxLength)
            return text;
        var cut = text[..MaxLength];
        var end = cut.LastIndexOfAny(['.', '!', '?', '\n']);
        if (end >= MaxLength / 2)
            return cut[..(end + 1)].TrimEnd();
        var space = cut.LastIndexOf(' ');
        return (space > 0 ? cut[..space] : cut).TrimEnd(',', ';', ':') + "…";
    }

    /// <summary>The hymns named under the words, each to be typed for its solfa and PDF.</summary>
    public static string WithHymns(string text, IReadOnlyList<WhatsAppHymnOption> hymns)
    {
        if (hymns.Count == 0)
            return text;
        var b = new StringBuilder(text);
        b.Append("\n\n");
        foreach (var h in hymns)
            b.Append("• *").Append(h.Title).Append("*\n");
        return b.Append("Type a name to get its solfa and PDF.").ToString();
    }
}

/// <summary>
/// The chat with no model (none set up, or every one failed): a fixed, helpful reply chosen by the words in the message,
/// the hymns for a topic named from the catalogue, and the menu when nothing fits. Pure, so every reply is a test.
/// </summary>
public static class WhatsAppChatRules
{
    public const string Greeting =
        "Hello! I'm NoteFusion. I write music out in Tonic Solfa. Send me a voice note of a tune, a song link, or a hymn's name, like *Abide with me*. Send *help* to see everything I can do.";

    public const string Thanks = "You're welcome! Send another tune any time.";

    public const string Plans =
        "Your first transcription is a free trial with everything Pro has. After it, a free account gets one recording a week, back every Friday at 6pm in Nigeria (17:00 UTC). Pro adds 20 songs a month from links, recordings up to six minutes and playback. See the prices for your country: https://notefusion.studio/app?upgrade=1";

    public const string PlansUnlinked =
        "Here you get one free try: send a voice note or a song link. For more, type *link* to connect a free NoteFusion account. Its first transcription is a free trial with everything Pro has, then one recording a week. See Pro's prices for your country: https://notefusion.studio/app?upgrade=1";

    public const string Password =
        "To set a new password, open https://notefusion.studio/app, tap *Sign in*, type your email and tap *Forgot password?*. We'll email you a link. Never share a password or a code with anyone, here included.";

    public const string Support =
        "For anything about a payment or your account, please write to our team in the chat on https://notefusion.studio (the chat button on the page). They'll look into it there.";

    public const string Parts =
        "For a rehearsal track, send your part and the carol, like *alto silent night* or *all parts o holy night*. Silent Night is free; the other carols come with Pro or the Christmas carol pack.";

    public const string Solfa =
        "Tonic Solfa names each note by its place in the key: d r m f s l t, then d' an octave up (d₁ an octave down). Doh is the key's home note, so \"Doh is G\" means d is G. In a line, | is a bar line, : separates beats, . splits a beat and - holds the note on. Send a voice note and I'll write your tune out this way.";

    public const string GoodTake =
        "For a clean result: one voice or one instrument, close to the phone, in a quiet room, for at least ten seconds. Then send it here as a voice note. For a song, paste its YouTube, Spotify or Apple Music link instead.";

    public const string HymnByName =
        "Type the hymn's name, like *Amazing Grace*, and I'll send its solfa and a PDF. Or hum the tune in a voice note and I'll write it out.";

    public const string Link = "Type *link* and I'll send you a link to connect your NoteFusion account. It works for a day.";

    public const string Fallback =
        "I'm not sure I followed. I can write a tune out from a voice note, read a photo of sheet music, find a hymn by its name, or make a carol part track. Send *help* to see how.";

    public const string HymnsFound = "Here are some hymns I have:";

    public static string Reply(WhatsAppChatAsk ask)
    {
        var words = WhatsAppHymnTitles.Words(ask.Message);
        var text = " " + string.Join(' ', words) + " ";
        bool Has(params string[] any) => any.Any(a => text.Contains(" " + a + " ", StringComparison.Ordinal));

        if (Has("password", "forgot", "forgotten", "reset", "cant log in", "cant login", "cannot log in", "cant sign in", "cannot sign in"))
            return Password;
        if (Has("refund", "charged", "debited", "money back", "paid", "payment", "cancel", "delete my account", "bug", "not working", "broken"))
            return Support;
        if (Has("price", "prices", "cost", "how much", "pro", "plan", "plans", "subscribe", "subscription", "premium", "pay", "free"))
            return ask.Linked ? Plans : PlansUnlinked;
        if (Has("alto", "soprano", "tenor", "bass", "part", "parts", "rehearsal", "track", "tracks"))
            return Parts;
        if (Has("solfa", "sol fa", "doh", "syllable", "syllables", "curwen", "notation", "read music"))
            return Solfa;
        if (Has("record", "recording", "voice note", "hum", "wrong notes", "accurate", "accuracy", "quality", "noise", "noisy"))
            return GoodTake;
        if (ask.Hymns.Count > 0)
            return WhatsAppChatText.WithHymns(HymnsFound, ask.Hymns.Take(3).ToList());
        if (Has("hymn", "hymns", "carol", "carols", "song", "songs"))
            return HymnByName;
        if (Has("link", "account", "connect", "sign up", "signup", "register"))
            return Link;
        if (Has("what can you do", "what do you do", "who are you", "what is this", "what is notefusion", "how does this work", "how does it work", "how do i use", "help"))
            return WhatsAppReplies.Help();
        if (Has("thank", "thanks", "thx", "appreciate"))
            return Thanks;
        if (Has("hi", "hello", "hey", "good morning", "good afternoon", "good evening", "how are you", "bawo", "kedu", "sannu", "howdy"))
            return Greeting;
        return Fallback;
    }
}
