using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.WhatsApp;

public enum WhatsAppIntentKind
{
    /// <summary>A greeting or the menu: greeted back, then the list of what NoteFusion does here.</summary>
    Help,

    /// <summary>A row of that list tapped (<c>cap:&lt;key&gt;</c>): how to do it, <see cref="WhatsAppIntent.Query"/> the key.</summary>
    Capability,

    /// <summary>A link to connect their NoteFusion account.</summary>
    Link,

    /// <summary>"unlink": this number no longer linked to its account (the account's page does the same from the other side).</summary>
    Unlink,

    Stop,
    Start,

    /// <summary>"thanks", "ok": a short word back rather than a hymn search.</summary>
    Thanks,

    /// <summary>
    /// Text that is (close to) a hymn's title or the start of its first line (<see cref="WhatsAppHymnTitles.Confident"/>):
    /// its page and PDF.
    /// </summary>
    HymnLookup,

    /// <summary>Any other text: a short conversational reply (<see cref="WhatsAppChatWriter"/>), within the day's cap.</summary>
    Chat,

    /// <summary>A song link in the text.</summary>
    LinkJob,

    /// <summary>A voice note or an audio file.</summary>
    AudioJob,

    /// <summary>A photo or a PDF of printed music.</summary>
    ScoreJob,

    /// <summary>A choir part's rehearsal track of a carol: <see cref="WhatsAppIntent.Voice"/> and the carol's name.</summary>
    PartTrack,

    /// <summary>
    /// "play", "slow", a voice's name ("soprano", "alto", "tenor", "bass", "tune"), an instrument ("violin", "play on sax",
    /// "cello alto"), or a row of the "Hear it on…" list: the number's last sheet played back as a voice note
    /// (<see cref="WhatsAppPlayback"/>); <see cref="WhatsAppIntent.Voice"/> the part, <see cref="WhatsAppIntent.Slow"/> 75%,
    /// <see cref="WhatsAppIntent.Instrument"/> what it is played on (null the piano).
    /// </summary>
    Playback,

    /// <summary>"Choose a part" in the "Hear it on…" list: the list of the sheet's parts, on that instrument and speed.</summary>
    PlaybackParts,

    /// <summary>"remind me": practice reminders on (a linked contact).</summary>
    RemindersOn,

    /// <summary>"reminders off": practice reminders off; everything else stays.</summary>
    RemindersOff,

    /// <summary>Something we cannot read (a sticker, a video, a location…).</summary>
    Unsupported,

    /// <summary>Nothing to do: an opted-out contact's message other than START.</summary>
    Ignore,
}

/// <summary>What a message asks for, as <see cref="WhatsAppRouter.Route"/> reads it.</summary>
public sealed record WhatsAppIntent(
    WhatsAppIntentKind Kind,
    string? Query = null,
    string? Url = null,
    TranscriptionMode Mode = TranscriptionMode.Melody,
    bool SolfaPage = false,
    string? Voice = null,
    bool Slow = false,
    string? Instrument = null);

/// <summary>
/// Reads what an incoming WhatsApp message asks for. Pure, so every rule is a test: a few command words, a song link
/// anywhere in the text, a carol's part track, a hymn's name only when it clearly is one (<see cref="WhatsAppHymnTitles"/>),
/// and any other text the conversation (<see cref="WhatsAppIntentKind.Chat"/>); a voice note or audio file is a tune, a photo or PDF a page
/// of music (its caption saying "solfa" for a page of tonic solfa, "chords" or "choir" for those modes). An opted-out
/// contact is heard only for START.
/// </summary>
public static class WhatsAppRouter
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 80;

    /// <summary>The most of a chat message the model is shown (WhatsApp allows 4096; the row keeps 2000).</summary>
    public const int MaxChatLength = 1000;

    /// <summary>
    /// The ids of the two reply buttons the menu once carried ("Link my account", "How it works"), still answered when an
    /// old message's button is tapped; "link" is also the "What I can do" list's row.
    /// </summary>
    public const string LinkButton = "link";
    public const string HelpButton = "help";

    /// <summary>The ids of the list rows: a capability's how-to, a playback, and the parts chooser.</summary>
    public const string CapabilityPrefix = "cap:";
    public const string PlaybackPrefix = "pb:";
    public const string PartsPrefix = "pb:parts:";

    /// <summary>"pb:violin:alto:1": the instrument, the part ("-" the tune) and slow (1) or not (0).</summary>
    public static string PlaybackId(string instrument, string? voice, bool slow)
        => $"{PlaybackPrefix}{instrument}:{voice ?? "-"}:{(slow ? 1 : 0)}";

    /// <summary>"pb:parts:violin:0": the parts chooser for that instrument and speed.</summary>
    public static string PartsId(string instrument, bool slow) => $"{PartsPrefix}{instrument}:{(slow ? 1 : 0)}";

    private static readonly HashSet<string> StopWords = ["stop", "unsubscribe"];
    private static readonly HashSet<string> StartWords = ["start", "unstop"];
    private static readonly HashSet<string> HelpWords = ["help", "hi", "hello", "hey", "menu", "?", "hallo", "good morning", "good evening", "good afternoon"];
    private static readonly HashSet<string> LinkWords = ["link", "connect", "login", "log in", "sign in", "link my account"];
    private static readonly HashSet<string> UnlinkWords =
        ["unlink", "disconnect", "unlink my account", "disconnect my account", "unlink account", "log out", "logout", "sign out"];
    private static readonly HashSet<string> RemindOnWords =
        ["remind me", "reminders on", "reminder on", "turn on reminders", "remind me to practise", "remind me to practice", "practice reminders", "practise reminders"];
    private static readonly HashSet<string> RemindOffWords =
        ["reminders off", "reminder off", "stop reminders", "stop reminding me", "no reminders", "turn off reminders"];

    /// <summary>The voices a part track is asked for by, and "all" for every part even.</summary>
    public const string AllVoices = "all";

    private static readonly Dictionary<string, string> VoiceWords = new(StringComparer.Ordinal)
    {
        ["soprano"] = "soprano", ["sopranos"] = "soprano", ["alto"] = "alto", ["altos"] = "alto",
        ["tenor"] = "tenor", ["tenors"] = "tenor", ["bass"] = "bass", ["basses"] = "bass",
    };

    /// <summary>Words around a part track's request that are not the carol's name ("part for", "track", "please").</summary>
    private static readonly HashSet<string> PartFiller = ["part", "parts", "track", "tracks", "line", "voice", "for", "of", "please", "loud", "in", "-", ":"];

    /// <summary>
    /// The words a playback request may be made of besides its voice, instrument and speed ("play it on the violin
    /// please"); a message with any other word is not one, so "can you play guitar?" is still the chat.
    /// </summary>
    private static readonly HashSet<string> PlaybackFiller =
        ["play", "it", "on", "the", "a", "an", "with", "please", "hear", "me", "again", "in", "using", "my", "part", "voice", "version", "sound"];

    private static readonly HashSet<string> SlowWords = ["slow", "slower", "slowly"];

    private static readonly HashSet<string> ThanksWords = ["thanks", "thank you", "thank you so much", "thanks a lot", "ok", "okay", "ok thanks", "great", "nice", "cool"];

    private static readonly HashSet<string> PageImageTypes = ["image/jpeg", "image/jpg", "image/png", "image/webp"];

    public static WhatsAppIntent Route(WhatsAppMessage message, bool optedOut)
    {
        var words = Command(message.Text);
        if (optedOut)
            return message.Type == "text" && StartWords.Contains(words) ? new(WhatsAppIntentKind.Start) : new(WhatsAppIntentKind.Ignore);

        switch (message.Type)
        {
            case "text":
                return RouteText(message.Text);

            case "interactive" or "button":
                return Tapped(words);

            case "audio":
                return new(WhatsAppIntentKind.AudioJob, Mode: ModeFrom(message.Text));

            case "image":
                return PageImageTypes.Contains(Mime(message.MimeType))
                    ? Page(message.Text)
                    : new(WhatsAppIntentKind.Unsupported);

            case "document":
                var mime = Mime(message.MimeType);
                if (mime == "application/pdf" || PageImageTypes.Contains(mime))
                    return Page(message.Text);
                if (mime.StartsWith("audio/", StringComparison.Ordinal))
                    return new(WhatsAppIntentKind.AudioJob, Mode: ModeFrom(message.Text));
                return new(WhatsAppIntentKind.Unsupported);

            default:
                return new(WhatsAppIntentKind.Unsupported);
        }
    }

    private static WhatsAppIntent RouteText(string? text)
    {
        var words = Command(text);
        if (StopWords.Contains(words)) return new(WhatsAppIntentKind.Stop);
        if (StartWords.Contains(words)) return new(WhatsAppIntentKind.Start);
        if (HelpWords.Contains(words)) return new(WhatsAppIntentKind.Help);
        if (LinkWords.Contains(words)) return new(WhatsAppIntentKind.Link);
        if (UnlinkWords.Contains(words)) return new(WhatsAppIntentKind.Unlink);
        if (ThanksWords.Contains(words)) return new(WhatsAppIntentKind.Thanks);
        if (RemindOnWords.Contains(words)) return new(WhatsAppIntentKind.RemindersOn);
        if (RemindOffWords.Contains(words)) return new(WhatsAppIntentKind.RemindersOff);
        if (TypedPlayback(text) is { } playback)
            return playback;
        if (SongLinks.TryExtract(text, out var url)) return new(WhatsAppIntentKind.LinkJob, Url: url);

        if (PartTrack(text) is { } part) return part;

        var query = (text ?? string.Empty).Trim();
        if (query.Length < MinQueryLength)
            return new(WhatsAppIntentKind.Help);
        if (query.Length is >= MinQueryLength and <= MaxQueryLength && WhatsAppHymnTitles.Confident(query) is not null)
            return new(WhatsAppIntentKind.HymnLookup, Query: query);
        return new(WhatsAppIntentKind.Chat, Query: query.Length <= MaxChatLength ? query : query[..MaxChatLength]);
    }

    /// <summary>
    /// A tapped button or list row: "link", a capability (<c>cap:tune</c>), a playback (<c>pb:violin:alto:1</c>) or the
    /// parts chooser (<c>pb:parts:violin:0</c>); anything else (the "How it works" button, an id we no longer send) the menu.
    /// </summary>
    public static WhatsAppIntent Tapped(string id)
    {
        if (id == LinkButton)
            return new(WhatsAppIntentKind.Link);
        if (id.StartsWith(CapabilityPrefix, StringComparison.Ordinal))
        {
            var key = id[CapabilityPrefix.Length..];
            return WhatsAppReplies.CapabilityKeys.Contains(key) ? new(WhatsAppIntentKind.Capability, Query: key) : new(WhatsAppIntentKind.Help);
        }
        if (id.StartsWith(PartsPrefix, StringComparison.Ordinal))
        {
            var bits = id[PartsPrefix.Length..].Split(':');
            return bits.Length == 2 && WhatsAppInstruments.Known(bits[0]) && bits[1] is "0" or "1"
                ? new(WhatsAppIntentKind.PlaybackParts, Slow: bits[1] == "1", Instrument: bits[0])
                : new(WhatsAppIntentKind.Help);
        }
        if (id.StartsWith(PlaybackPrefix, StringComparison.Ordinal))
        {
            var bits = id[PlaybackPrefix.Length..].Split(':');
            if (bits.Length == 3 && WhatsAppInstruments.Known(bits[0]) && bits[2] is "0" or "1"
                && (bits[1] == "-" || WhatsAppPlaybackRules.PartVoices.Contains(bits[1])))
                return new(WhatsAppIntentKind.Playback, Voice: bits[1] == "-" ? null : bits[1], Slow: bits[2] == "1", Instrument: bits[0]);
            return new(WhatsAppIntentKind.Help);
        }
        return new(WhatsAppIntentKind.Help);
    }

    /// <summary>
    /// A request for the last sheet played back, in words: "play", "slow", a voice's name or "tune", an instrument, or
    /// those together with a few words around them ("play it on the violin", "sax slow", "cello alto", "hear the tenor
    /// part on guitar"). At most one voice and one instrument; any other word and it is not one (null). "bass" is the
    /// voice: no "double bass" is offered.
    /// </summary>
    public static WhatsAppIntent? TypedPlayback(string? text)
    {
        var words = Split(text);
        if (words.Count is 0 or > 10)
            return null;
        string? voice = null, instrument = null;
        bool slow = false, asked = false;
        foreach (var word in words)
        {
            var v = word is "tune" or "melody" ? WhatsAppPlaybackRules.TuneVoice : VoiceWords.GetValueOrDefault(word);
            if (v is not null)
            {
                if (voice is not null && voice != v)
                    return null;
                voice = v;
                asked = true;
            }
            else if (WhatsAppInstruments.FromWord(word) is { } i)
            {
                if (instrument is not null && instrument != i)
                    return null;
                instrument = i;
                asked = true;
            }
            else if (SlowWords.Contains(word))
                slow = asked = true;
            else if (word == "play")
                asked = true;
            else if (!PlaybackFiller.Contains(word))
                return null;
        }
        return asked ? new(WhatsAppIntentKind.Playback, Voice: voice, Slow: slow, Instrument: instrument) : null;
    }

    /// <summary>
    /// "alto silent night", "soprano part for o holy night", "bass, joy to the world", "all parts silent night", "silent
    /// night tenor": a voice (or "all parts", "all four") first or last, the carol's name the rest. Null when the text
    /// names no voice or nothing beside it, so a hymn's name ("All hail the power") is still a hymn. An instrument
    /// anywhere ("alto silent night on violin") is <see cref="WhatsAppIntent.Instrument"/>, taken out with the "on" or
    /// "with" before it.
    /// </summary>
    public static WhatsAppIntent? PartTrack(string? text)
    {
        var words = Split(text);
        if (words.Count < 2 || words.Count > 16)
            return null;

        string? instrument = null;
        for (var i = words.Count - 1; i >= 0; i--)
        {
            if (WhatsAppInstruments.FromWord(words[i]) is not { } named)
                continue;
            instrument ??= named;
            words.RemoveAt(i);
            while (i > 0 && words[i - 1] is "the" or "a")
                words.RemoveAt(--i);
            if (i > 0 && words[i - 1] is "on" or "with" or "using")
                words.RemoveAt(--i);
        }
        if (words.Count < 2 || words.Count > 14)
            return null;

        string? voice = null;
        if (VoiceWords.TryGetValue(words[0], out var first))
        {
            voice = first;
            words.RemoveAt(0);
        }
        else if (words[0] == "all" && words[1] is "parts" or "four" or "voices" or "satb")
        {
            voice = AllVoices;
            words.RemoveRange(0, 2);
        }
        else if (VoiceWords.TryGetValue(words[^1], out var last))
        {
            voice = last;
            words.RemoveAt(words.Count - 1);
        }
        else if (words.Count >= 3 && words[^2] == "all" && words[^1] is "parts" or "four" or "voices" or "satb")
        {
            voice = AllVoices;
            words.RemoveRange(words.Count - 2, 2);
        }
        if (voice is null)
            return null;

        while (words.Count > 0 && (PartFiller.Contains(words[0]) || words[0] is "parts" or "four" or "voices"))
            words.RemoveAt(0);
        while (words.Count > 0 && PartFiller.Contains(words[^1]))
            words.RemoveAt(words.Count - 1);
        var query = string.Join(' ', words);
        return query.Length >= MinQueryLength ? new(WhatsAppIntentKind.PartTrack, Query: query, Voice: voice, Instrument: instrument) : null;
    }

    private static List<string> Split(string? text)
        => System.Text.RegularExpressions.Regex.Split((text ?? string.Empty).ToLowerInvariant(), @"[^\p{L}\p{N}'’]+")
            .Where(w => w.Length > 0)
            .ToList();

    private static WhatsAppIntent Page(string? caption)
        => new(WhatsAppIntentKind.ScoreJob, Mode: TranscriptionMode.Melody, SolfaPage: CaptionWords(caption).Contains("solfa"));

    private static TranscriptionMode ModeFrom(string? caption)
    {
        var words = CaptionWords(caption);
        return words.Contains("chords") || words.Contains("chord") ? TranscriptionMode.Chords
            : words.Contains("choir") ? TranscriptionMode.Choir
            : TranscriptionMode.Melody;
    }

    /// <summary>The text as a command word: lowercased, spaces squeezed, closing punctuation dropped ("Help!" is help).</summary>
    private static string Command(string? text)
    {
        var t = string.Join(' ', (text ?? string.Empty).Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return t == "?" ? t : t.TrimEnd('.', '!', '?', ',', ' ');
    }

    private static HashSet<string> CaptionWords(string? caption)
        => System.Text.RegularExpressions.Regex.Split((caption ?? string.Empty).ToLowerInvariant(), @"[^\p{L}]+")
            .Where(w => w.Length > 0)
            .ToHashSet();

    private static string Mime(string? mime) => (mime ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
}
