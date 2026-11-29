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

    Stop,
    Start,

    /// <summary>"thanks", "ok": a short word back rather than a hymn search.</summary>
    Thanks,

    /// <summary>Text that is not a command: a hymn's name or a line of it.</summary>
    HymnLookup,

    /// <summary>A song link in the text.</summary>
    LinkJob,

    /// <summary>A voice note or an audio file.</summary>
    AudioJob,

    /// <summary>A photo or a PDF of printed music.</summary>
    ScoreJob,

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
    bool SolfaPage = false);

/// <summary>
/// Reads what an incoming WhatsApp message asks for. Pure, so every rule is a test: a few command words, a song link
/// anywhere in the text, any other short text a hymn's name; a voice note or audio file is a tune, a photo or PDF a page
/// of music (its caption saying "solfa" for a page of tonic solfa, "chords" or "choir" for those modes). An opted-out
/// contact is heard only for START.
/// </summary>
public static class WhatsAppRouter
{
    public const int MinQueryLength = 2;
    public const int MaxQueryLength = 80;

    /// <summary>The reply buttons' ids (<see cref="WhatsAppReplies.HelpButtons"/>).</summary>
    public const string LinkButton = "link";
    public const string HelpButton = "help";

    private static readonly HashSet<string> StopWords = ["stop", "unsubscribe"];
    private static readonly HashSet<string> StartWords = ["start", "unstop"];
    private static readonly HashSet<string> HelpWords = ["help", "hi", "hello", "hey", "menu", "?", "hallo", "good morning", "good evening", "good afternoon"];
    private static readonly HashSet<string> LinkWords = ["link", "connect", "login", "log in", "sign in", "link my account"];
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
        if (ThanksWords.Contains(words)) return new(WhatsAppIntentKind.Thanks);
        if (SongLinks.TryExtract(text, out var url)) return new(WhatsAppIntentKind.LinkJob, Url: url);

        var query = (text ?? string.Empty).Trim();
        return query.Length is >= MinQueryLength and <= MaxQueryLength
            ? new(WhatsAppIntentKind.HymnLookup, Query: query)
            : new(WhatsAppIntentKind.Help);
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
