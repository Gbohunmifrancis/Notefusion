using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.WhatsApp;

public enum WhatsAppIntentKind
{
    /// <summary>What NoteFusion does here, with the two buttons.</summary>
    Help,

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
    /// "play", "slow", or a voice's name alone ("soprano", "alto", "tenor", "bass", "tune"): the number's last sheet played
    /// back as a voice note (<see cref="WhatsAppPlayback"/>); <see cref="WhatsAppIntent.Voice"/> the part, <see cref="WhatsAppIntent.Slow"/> 75%.
    /// </summary>
    Playback,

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
    bool Slow = false);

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

    /// <summary>The reply buttons' ids (<see cref="WhatsAppReplies.HelpButtons"/>).</summary>
    public const string LinkButton = "link";
    public const string HelpButton = "help";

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

    /// <summary>The whole message, and nothing else, that asks for the last sheet played back: its voice (null the tune alone) and speed.</summary>
    private static readonly Dictionary<string, (string? Voice, bool Slow)> PlaybackWords = new(StringComparer.Ordinal)
    {
        ["play"] = (null, false),
        ["slow"] = (null, true),
        ["tune"] = (WhatsAppPlaybackRules.TuneVoice, false),
        ["soprano"] = ("soprano", false),
        ["alto"] = ("alto", false),
        ["tenor"] = ("tenor", false),
        ["bass"] = ("bass", false),
    };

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
                return words == LinkButton ? new(WhatsAppIntentKind.Link) : new(WhatsAppIntentKind.Help);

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
        if (PlaybackWords.TryGetValue(words, out var playback))
            return new(WhatsAppIntentKind.Playback, Voice: playback.Voice, Slow: playback.Slow);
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
    /// "alto silent night", "soprano part for o holy night", "bass, joy to the world", "all parts silent night", "silent
    /// night tenor": a voice (or "all parts", "all four") first or last, the carol's name the rest. Null when the text
    /// names no voice or nothing beside it, so a hymn's name ("All hail the power") is still a hymn.
    /// </summary>
    public static WhatsAppIntent? PartTrack(string? text)
    {
        var words = System.Text.RegularExpressions.Regex.Split((text ?? string.Empty).ToLowerInvariant(), @"[^\p{L}\p{N}'’]+")
            .Where(w => w.Length > 0)
            .ToList();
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
        return query.Length >= MinQueryLength ? new(WhatsAppIntentKind.PartTrack, Query: query, Voice: voice) : null;
    }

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
