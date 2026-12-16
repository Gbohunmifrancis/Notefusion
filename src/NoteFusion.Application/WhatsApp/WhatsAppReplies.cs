using System.Globalization;
using System.Text;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Solfa;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// What NoteFusion says in the chat. Pure, so the words and the sheet's layout are tested: WhatsApp's own marks only
/// (<c>*bold*</c>, <c>_italic_</c>, <c>```monospace```</c>), short lines, never more than one message's 4096 characters.
/// </summary>
public static class WhatsAppReplies
{
    /// <summary>The sheet's text stays under this, so the link after the solfa always fits.</summary>
    public const int SheetTextLimit = 3800;

    public const string RestInPdf = "…the rest is in the PDF";

    public static string Help() =>
        """
        Hi! I'm *NoteFusion*. I write music out in Tonic Solfa.

        Send me:
        • a voice note of a tune (hum or sing it)
        • a photo or PDF of sheet music (add the word *solfa* to read a page of tonic solfa)
        • a YouTube, Spotify or Apple Music link
        • a hymn's name, like _Amazing Grace_
        • your part and a carol, like _alto silent night_, for a rehearsal track

        After a sheet, send *play* to hear it, *slow* to hear it slower, or *on violin* for another instrument.
        Send *link* to connect your NoteFusion account, *remind me* for practice reminders, or *stop* to stop.
        """;

    // ------------------------------------------------------------------ what the bot can do

    /// <summary>The list's button, and the body it carries after a greeting the model wrote.</summary>
    public const string CapabilitiesButton = "What I can do";
    public const string CapabilitiesBody = "Here's everything I can do. Tap one to see how. 🎵";

    /// <summary>
    /// Every use of the chat, as an interactive list (ten rows, Meta's most): each row's id is <c>cap:&lt;key&gt;</c>
    /// (<see cref="WhatsAppRouter.CapabilityPrefix"/>), answered by <see cref="CapabilityHowTo"/>; "Link my account" is
    /// the link itself. <paramref name="body"/>: the message above the button (<see cref="Help"/> when no greeting came first).
    /// </summary>
    public static WhatsAppList Capabilities(string body) => new(body, CapabilitiesButton,
    [
        new("Make a sheet",
        [
            new(WhatsAppRouter.CapabilityPrefix + "tune", "Hum or sing a tune", "A voice note, written out in solfa"),
            new(WhatsAppRouter.CapabilityPrefix + "page", "Sheet music photo/PDF", "Staff or a page of tonic solfa"),
            new(WhatsAppRouter.CapabilityPrefix + "song", "Song link", "YouTube, Spotify or Apple Music"),
            new(WhatsAppRouter.CapabilityPrefix + "hymn", "Find a hymn", "By its name, or ask for a topic"),
            new(WhatsAppRouter.CapabilityPrefix + "modes", "Chords or choir parts", "One word with your voice note"),
        ]),
        new("Listen and practise",
        [
            new(WhatsAppRouter.CapabilityPrefix + "play", "Play it back", "Play, slower, or one part loud"),
            new(WhatsAppRouter.CapabilityPrefix + "instruments", "Other instruments", "Sax, trumpet, violin, cello, guitar"),
            new(WhatsAppRouter.CapabilityPrefix + "carol", "Carol part tracks", "Your part loud, like alto silent night"),
            new(WhatsAppRouter.CapabilityPrefix + "remind", "Practice reminders", "A nudge on days you haven't sung"),
            new(WhatsAppRouter.LinkButton, "Link my account", "Keep every sheet in your library"),
        ]),
    ]);

    /// <summary>The keys <see cref="Capabilities"/> offers (the link apart), each with its how-to.</summary>
    public static readonly IReadOnlyList<string> CapabilityKeys =
        ["tune", "page", "song", "hymn", "modes", "play", "instruments", "carol", "remind"];

    /// <summary>A row of <see cref="Capabilities"/> tapped: how to do it, in a few friendly lines; null for a key we do not have.</summary>
    public static string? CapabilityHowTo(string key, string site) => key switch
    {
        "tune" =>
            "🎤 *Hum or sing a tune*\nRecord a voice note of the tune, close to the phone in a quiet room, for at least ten seconds, and send it here. I'll write it out in Tonic Solfa with a PDF, then play it back to you.",
        "page" =>
            "📄 *Sheet music*\nSend a clear photo or a PDF of the page and I'll write the tune out in solfa. For a page printed in tonic solfa, add the word *solfa* as the caption. Reading a page needs a free NoteFusion account: send *link* to connect one.",
        "song" =>
            "🔗 *A song link*\nPaste a YouTube, Spotify or Apple Music link here and I'll write out the singer's tune in solfa.",
        "hymn" =>
            "📖 *Find a hymn*\nType its name, like *Abide with me*, and I'll send its solfa and a PDF. Or ask for a topic, like _a hymn about peace_ or _something for Easter_, and I'll suggest a few.",
        "modes" =>
            "🎹 *Chords or choir parts*\nSend your voice note or audio with the caption *chords* to get the chords, or *choir* when a choir is singing in parts and you'd like every voice written out.",
        "play" =>
            "▶ *Play it back*\nAfter a sheet, send *play* to hear it again, *slow* to hear it at 75% speed, or *soprano*, *alto*, *tenor* or *bass* to hear that part loud. Tap *Hear it on…* under any voice note for more.",
        "instruments" =>
            $"🎻 *Other instruments*\nThe piano plays for everyone. With Pro you can hear any sheet on the saxophone, trumpet, violin, cello, guitar or a small orchestra: send *violin*, *play on sax* or *cello alto*, or tap *Hear it on…* under a voice note. Pro: {site}/app?upgrade=1",
        "carol" =>
            "🎄 *Carol part tracks*\nSend your part and the carol, like *alto silent night* or *all parts o holy night*, and I'll send a rehearsal track with your part loud. Add an instrument with Pro, like *tenor silent night on cello*. Silent Night is free for everyone.",
        "remind" =>
            "⏰ *Practice reminders*\nSend *remind me* and I'll send a friendly nudge on days you haven't practised yet. Send *reminders off* any time to stop them. Reminders need a linked NoteFusion account.",
        _ => null,
    };

    public static string LinkAccount(string url) =>
        $"Open this to connect WhatsApp to your NoteFusion account:\n{url}\n\nSign in, or create a free account there, then send the code it shows you here. The link works for a day; keep it to yourself.";

    /// <summary>An unlinked contact whose free try is spent, or who sent what the free try cannot read.</summary>
    public static string LinkToContinue(string reason, string url) =>
        $"{reason}\n\nConnect a free NoteFusion account to keep going, and your sheets are kept in your library:\n{url}\n\nThen send the code it shows you here. The link works for a day.";

    public const string FreeTryUsed = "You've had your free try here.";
    public const string PagesNeedAccount = "Reading sheet music needs a free NoteFusion account.";

    /// <summary>Pay per song: an unlinked number's recording or song link. Sheets are written for an account only.</summary>
    public const string TakesNeedAccount = "Writing out a tune or a song needs a free NoteFusion account.";

    /// <summary>An unlinked number's free try, while WhatsApp's free tries for the day are all taken.</summary>
    public const string PreviewsBusy = "The free tries here are all taken for now.";

    /// <summary>A second recording, page or link while the last one is still being written out.</summary>
    public const string StillWriting = "I'm still writing out your last one. Send this again once it's back.";

    public const string Stopped = "Done: you won't get any more messages from NoteFusion here. Send *start* any time to begin again.";
    public const string Started = "Welcome back! Send a voice note of a tune, a photo of sheet music, a song link or a hymn's name.";
    public const string Thanks = "You're welcome! Send another tune any time. 🎵";
    public const string SlowDown = "That's a lot of messages at once. Give me a little while, then send the rest again.";
    public const string Unsupported = "I can't read that one. Send a voice note of a tune, a photo or PDF of sheet music, or a song link.";
    public const string Writing = "Got it! Writing it out now. This usually takes under a minute.";
    public const string PictureTooLarge = "That picture is too large for me. Please send an ordinary photo of the page.";
    public const string DownloadFailed = "Sorry, I couldn't get that file from WhatsApp. Please send it again.";
    public const string TookTooLong = "This one is taking much longer than it should, so I've stopped waiting for it. Please send it again.";

    public static string TooLarge(long maxBytes) =>
        $"That file is too large for me. Please send one under {maxBytes / (1024 * 1024)} MB.";

    public const string JobFailed =
        "I couldn't write that one out. A clear take works best: one voice or instrument, close to the phone, in a quiet room, for at least ten seconds. Please try again.";

    /// <summary>Told to the number when its link was opened: the code is on the website; nothing links without it.</summary>
    public const string SendLinkCode =
        "Your NoteFusion link was just opened. If that was you, send the 6-digit code the website shows you, here in this chat, to finish linking. If it wasn't you, ignore this: nothing is linked without the code.";

    public const string LinkCodeWrong = "That code doesn't match, so nothing was linked. Send *link* for a new link and try again.";
    public const string LinkCodeExpired = "That code has run out, so nothing was linked. Send *link* for a new link.";

    public const string Unlinked = "Done: this number is no longer linked to a NoteFusion account. Send *link* any time to link it again.";
    public const string NotLinkedHere = "This number isn't linked to a NoteFusion account. Send *link* to link one.";

    public static string Linked() => "Linked to your NoteFusion account. Send a voice note any time, and the sheet is kept in your library.";

    /// <summary>The one line a day past the chat's cap: what still works.</summary>
    public const string ChatDayUsed =
        "I've loved chatting today, but that's all the chatting I can do until tomorrow. 😊 I can still write out your voice notes and send hymns by name, so send one any time.";

    /// <summary>A hymn found by name: its title, first line, page and, after it, the others that matched.</summary>
    public static string Hymn(string title, string firstLine, string url, IReadOnlyList<string> others)
    {
        var text = new StringBuilder();
        text.Append('*').Append(title).Append('*');
        if (!string.IsNullOrWhiteSpace(firstLine) && !string.Equals(firstLine.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase))
            text.Append('\n').Append(firstLine.Trim());
        text.Append("\nSolfa, words, staff and a piano: ").Append(url);
        if (others.Count > 0)
            text.Append("\n\nAlso: ").Append(string.Join(", ", others.Select(o => "*" + o + "*")))
                .Append(". Send its name to get it.");
        return text.ToString();
    }

    /// <summary>The hymn book version, after a sheet the engine recognised.</summary>
    public static string HymnMatch(string title, string url) =>
        $"This sounds like *{title}*. Here is the hymn book version:\n{url}";

    /// <summary>"Doh is G · 3/4 · 92 BPM": the sheet's key as the solfa engine names its doh, the meter and the pace.</summary>
    public static string Subtitle(TranscriptionResultDto result)
    {
        var parts = new List<string>();
        if (KeyParser.Parse(result.Key) is { IsSuccess: true } key)
            parts.Add(key.Value.DohHeader());
        if (!string.IsNullOrWhiteSpace(result.TimeSignature))
            parts.Add(result.TimeSignature.Trim());
        if (result.Tempo > 0)
            parts.Add(result.Tempo.ToString(CultureInfo.InvariantCulture) + " BPM");
        return string.Join(" · ", parts);
    }

    /// <summary>The solfa grid's lines, its header line left out.</summary>
    public static IReadOnlyList<string> SolfaLines(TranscriptionResultDto result)
        => result.SolfaLines.Skip(1).Select(l => l.TrimEnd()).ToList();

    /// <summary>
    /// The sheet as one message: the title, its doh, meter and pace, the solfa in monospace (whole lines only, cut short
    /// with <see cref="RestInPdf"/> to stay under <see cref="SheetTextLimit"/>), then the link and what it is for.
    /// </summary>
    public static string Sheet(string title, string subtitle, IReadOnlyList<string> lines, string linkLine)
    {
        var head = new StringBuilder();
        head.Append("🎵 *").Append(title).Append('*');
        if (subtitle.Length > 0)
            head.Append('\n').Append(subtitle);
        head.Append("\n\n");
        var foot = "\n\n" + linkLine;

        var room = SheetTextLimit - head.Length - foot.Length - "``````".Length - 2;
        var body = new StringBuilder();
        var shown = 0;
        foreach (var line in lines)
        {
            var add = (body.Length > 0 ? 1 : 0) + line.Length;
            // Room is kept for the "rest is in the PDF" line whenever a line might not be the last.
            var reserve = shown < lines.Count - 1 ? RestInPdf.Length + 1 : 0;
            if (body.Length + add + reserve > room)
                break;
            if (body.Length > 0)
                body.Append('\n');
            body.Append(line);
            shown++;
        }

        var text = new StringBuilder(head.ToString());
        if (body.Length > 0)
            text.Append("```").Append(body).Append("```");
        if (shown < lines.Count)
            text.Append('\n').Append(RestInPdf);
        text.Append(foot);
        return text.ToString();
    }

    public static string AccountLinkLine(string site, string jobId) =>
        $"Hear it played, see the staff, fix notes and save it:\n{site}/app?job={Uri.EscapeDataString(jobId)}";

    /// <summary>A locked song (pay per song): ready, and where to unlock it; nothing of its notes.</summary>
    public static string LockedSong(string site, string jobId) =>
        $"This song is ready. Unlock it in the app: {site}/app?job={Uri.EscapeDataString(jobId)}";

    public static string PreviewLinkLine(string site) =>
        $"Create a free account at {site}/app, then send *link* here, and your next ones are kept in your library.";

    /// <summary>A PDF's file name: the title in lowercase words and hyphens, "-tonic-solfa.pdf" after it.</summary>
    public static string PdfFileName(string title)
    {
        var slug = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
                slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
            if (slug.Length >= 60)
                break;
        }
        var name = slug.ToString().Trim('-');
        return (name.Length == 0 ? "notefusion" : name) + "-tonic-solfa.pdf";
    }

    // ------------------------------------------------------------------ part tracks

    /// <summary>
    /// After the track: "*Alto loud · Silent Night* · Doh is Bb." and what it holds, the instrument when not the piano;
    /// <paramref name="proSite"/> when another instrument was asked for without Pro, so it is on the piano.
    /// </summary>
    public static string PartTrackNote(
        string voiceLabel, bool all, string title, string doh, string instrument = WhatsAppInstruments.Piano, string? proSite = null)
    {
        var head = all ? $"*{voiceLabel} · {title}*" : $"*{voiceLabel} loud · {title}*";
        if (instrument != WhatsAppInstruments.Piano)
            head += " on " + WhatsAppInstruments.Named(instrument);
        if (doh.Length > 0)
            head += " · " + doh;
        var text = head + (all
            ? ". Every part even, after a bar of clicks."
            : ". Your part is loud with the others soft beside it, after a bar of clicks.");
        if (proSite is not null)
            text += $"\nThe other instruments come with Pro, so this one is on the piano. 🎹 Pro: {proSite}/app?upgrade=1";
        return text;
    }

    public static string CarolNotFound(string query, IReadOnlyList<string> titles, string site) =>
        $"I couldn't find a carol called \"{query}\". I have part tracks for "
        + string.Join(", ", titles.Select(t => "*" + t + "*"))
        + $" and many more: {site}/app?view=carols\n\nSend your part and the carol, like *alto silent night*.";

    /// <summary>A carol outside the free one, asked for by someone without the pack or Pro.</summary>
    public static string CarolNeedsPack(string title, string site, string? linkUrl)
    {
        var text = $"*{title}*'s part tracks come with the Christmas carol pack or Pro: {site}/app?view=carols\n\n"
                   + "*Silent Night* is free to everyone: send *alto silent night*.";
        if (linkUrl is not null)
            text += $"\n\nAlready have the pack or Pro? Connect your NoteFusion account here:\n{linkUrl}\n\nThe link works for a day.";
        return text;
    }

    public const string PartTracksDayUsed =
        "That's all the part tracks I can make today, sorry! 🎶 Ask me again tomorrow and I'll gladly make more.";
    public const string PartTrackFailed = "Sorry, I couldn't make that track just now. Please try again in a few minutes.";

    // ------------------------------------------------------------------ the sheet played back

    /// <summary>A locked sheet (the week's free one): playback is Pro's.</summary>
    public static string PlaybackLocked(string site) => $"Hear it played with Pro: {site}/app?upgrade=1";

    public const string PlaybackNoSheet =
        "I don't have a sheet of yours from the last 7 days to play. Send me a voice note of a tune, and once it's written out send *play* to hear it.";

    public const string PlaybackNoParts = "This sheet has its tune but no parts. Send *play* to hear the tune.";
    public const string PlaybacksDayUsed =
        "That's all the playbacks I can send today, sorry! 🎹 They're back tomorrow, and you can still send me tunes to write out.";
    public const string PlaybackFailed = "Sorry, I couldn't play it just now. Send *play* to try again in a few minutes.";

    public static string PlaybackTooLong(string link) =>
        $"This sheet is too long to send as a voice note. Hear it played in the app:\n{link}";

    /// <summary>
    /// The line after the voice note: "▶ *Amazing Grace* · Doh is G · 3/4 · 92 BPM" (the instrument, the slower speed or a
    /// part's name after the title). <paramref name="proSite"/>: another instrument was asked for by someone who is not
    /// Pro, so it played on the piano, and the line says so kindly with where Pro is.
    /// </summary>
    public static string PlaybackNote(
        string title, string subtitle, string? voiceLabel, bool slow, string instrument = WhatsAppInstruments.Piano,
        string? proSite = null)
    {
        var head = new StringBuilder("▶ *").Append(title).Append('*');
        if (instrument != WhatsAppInstruments.Piano)
            head.Append(" on ").Append(WhatsAppInstruments.Named(instrument));
        if (slow)
            head.Append(" at 75% speed");
        if (voiceLabel is not null)
            head.Append(" · ").Append(voiceLabel).Append(" loud");
        if (subtitle.Length > 0)
            head.Append(" · ").Append(subtitle);
        if (proSite is not null)
            head.Append("\nThe other instruments come with Pro, so here it is on the piano. 🎹 Pro: ")
                .Append(proSite).Append("/app?upgrade=1");
        return head.ToString();
    }

    // ------------------------------------------------------------------ the "Hear it on…" list

    public const string PlaybackMenuButton = "Hear it on…";
    public const string PlaybackMenuBody = "Would you like to hear it another way? Pick an instrument, a speed or a part.";
    public const string PartsMenuButton = "Choose a part";
    public const string PartsMenuBody = "Which part would you like loud? The others play softly beside it.";

    /// <summary>"With Pro" under an instrument a free number hears on the piano.</summary>
    public const string WithPro = "With Pro";

    /// <summary>
    /// After a voice note: every other instrument (the orchestra when the sheet has parts), the other speed, "Choose a
    /// part" when it has parts and "The tune alone" after a part; each row's id says what it plays
    /// (<see cref="WhatsAppRouter.PlaybackId"/>), the speed and part kept as they were. Ten rows at most.
    /// </summary>
    public static WhatsAppList PlaybackMenu(WhatsAppPlaybackAsk ask, bool hasParts, bool pro)
    {
        var voice = ask.Voice is null or WhatsAppPlaybackRules.TuneVoice ? null : ask.Voice;
        var rows = new List<WhatsAppListRow>();
        var instruments = WhatsAppInstruments.All.Concat(hasParts ? [WhatsAppInstruments.Orchestra] : []);
        foreach (var instrument in instruments.Where(i => i != ask.Instrument))
        {
            var about = instrument == WhatsAppInstruments.Orchestra ? "Violin, trumpet, sax and cello" : null;
            if (WhatsAppInstruments.IsPro(instrument) && !pro)
                about = about is null ? WithPro : about + " · " + WithPro;
            rows.Add(new(WhatsAppRouter.PlaybackId(instrument, voice, ask.Slow), WhatsAppInstruments.Label(instrument), about));
        }
        rows.Add(ask.Slow
            ? new(WhatsAppRouter.PlaybackId(ask.Instrument, voice, false), "Full speed", null)
            : new(WhatsAppRouter.PlaybackId(ask.Instrument, voice, true), "Slower", "At 75% speed"));
        if (hasParts)
            rows.Add(new(WhatsAppRouter.PartsId(ask.Instrument, ask.Slow), PartsMenuButton, "Soprano, alto, tenor or bass loud"));
        if (voice is not null)
            rows.Add(new(WhatsAppRouter.PlaybackId(ask.Instrument, null, ask.Slow), "The tune alone", null));
        return new WhatsAppList(PlaybackMenuBody, PlaybackMenuButton, [new(null, rows.Take(WhatsAppList.MaxRows).ToList())]);
    }

    /// <summary>"Choose a part": the tune alone and each part loud, on the instrument and at the speed it was.</summary>
    public static WhatsAppList PartsMenu(WhatsAppPlaybackAsk ask)
    {
        var rows = new List<WhatsAppListRow> { new(WhatsAppRouter.PlaybackId(ask.Instrument, null, ask.Slow), "The tune alone", null) };
        foreach (var voice in WhatsAppPlaybackRules.PartVoices)
            rows.Add(new(WhatsAppRouter.PlaybackId(ask.Instrument, voice, ask.Slow),
                WhatsAppPlaybackRules.VoiceLabel(new WhatsAppPlaybackAsk(voice)) ?? voice, "Loud, the others soft"));
        return new WhatsAppList(PartsMenuBody, PartsMenuButton, [new(null, rows)]);
    }

    // ------------------------------------------------------------------ practice reminders

    public static string RemindersOn(int hour) =>
        $"Practice reminders are on. I'll remind you at {hour:00}:00 on a day you haven't practised yet. Send *reminders off* to stop them.";

    public const string RemindersOff = "Practice reminders are off. Send *remind me* to turn them back on.";

    public const string RemindersNeedAccount = "Practice reminders follow your NoteFusion account's practice.";

    /// <summary>A reminder inside the window: Doh's words, then where to practise.</summary>
    public static string Reminder(string title, string body, string site) =>
        $"*{title}*\n{body}\n\nPractise here: {site}/app?view=practice\n\nSend *reminders off* to stop these.";

    /// <summary>A hymn's printable solfa on the website.</summary>
    public static string HymnPdfUrl(string site, string slug)
    {
        var s = Uri.EscapeDataString(slug);
        return $"{site}/hymns/{s}/{s}-tonic-solfa.pdf";
    }
}
