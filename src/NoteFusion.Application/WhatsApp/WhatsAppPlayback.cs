using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library;
using NoteFusion.Application.Preview.Queries;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// A sheet sent back on WhatsApp: its title, its result as its owner may see it, whether they may hear it played, the
/// account job behind it (null for a preview) and what of it they may see (<see cref="SongView"/>'s state).
/// </summary>
/// <see cref="Plays"/> is what playback may play when that is less than what is shown (a rough song's free seconds);
/// <see cref="JobId"/> the job it came from, an account's or a preview's (a reply to a message about it finds it again).
public sealed record WhatsAppSheet(
    string Title, TranscriptionResultDto Result, bool Unlocked, string? AccountJobId, string State = SongView.Legacy,
    TranscriptionResultDto? Plays = null, string? JobId = null);

/// <summary>What a settled WhatsApp job came to, read off our own rows (an account's) or the worker (a preview's).</summary>
public abstract record WhatsAppSheetRead
{
    public sealed record Pending : WhatsAppSheetRead;

    public sealed record Failed(string Code) : WhatsAppSheetRead;

    public sealed record Done(WhatsAppSheet Sheet) : WhatsAppSheetRead;
}

/// <summary>
/// Reads the sheet a WhatsApp job became, as its owner may see it (<see cref="SongView"/>), and whether they may hear it
/// played: the app's own rule for playback (<see cref="SongAccessDto.PlaybackOpen"/>; a rough song's ad plays its free seconds
/// only, <see cref="WhatsAppSheet.Plays"/>): Pro or a choir seat now
/// (<see cref="ProStatus"/>), or the job unlocked for good (the trial's, a bought one, a rewarded ad's,
/// <see cref="TranscriptionJob.Unlocked"/>), or the sheet it was filed as unlocked (<see cref="Transcription.Unlocked"/>).
/// The week's free sheet is locked. A preview (an unlinked number's one try) is the website visitor's preview, which is
/// never locked, so it is always unlocked.
/// </summary>
public static class WhatsAppSheetReader
{
    public static async Task<WhatsAppSheetRead> AccountAsync(
        IApplicationDbContext db, IDateTimeProvider clock, string jobId, CancellationToken ct)
    {
        var job = await db.TranscriptionJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == jobId, ct);
        if (job is null)
            return new WhatsAppSheetRead.Failed("JOB_NOT_FOUND");
        if (job.SettledAtUtc is null)
            return new WhatsAppSheetRead.Pending();
        if (job.ResultJson is null || TranscriptionResultCache.Deserialize(job.ResultJson) is not { } result)
            return new WhatsAppSheetRead.Failed(job.FailureCode ?? "FAILED");

        // The name the library filed it under, unless that is only when it was sent.
        var sheet = await LibraryFiling.FindAsync(db, job.UserId, job.JobId, ct);
        var filed = sheet?.Title is { } t && !t.StartsWith("Recording · ", StringComparison.Ordinal) ? t : null;
        // As its owner may see it (pay per song): a free part, nothing of a locked one, or the whole.
        var isPro = await ProStatus.IsProAsync(db, clock, job.UserId, ct);
        var access = SongView.Of(job, isPro, result);
        var shown = SongView.Result(result, job, isPro);
        var unlocked = sheet?.Unlocked == true || access.PlaybackOpen;
        // A rough song shows every note, but an ad watched for it plays only its free seconds.
        var plays = SongView.Playable(shown, access);
        return new WhatsAppSheetRead.Done(new WhatsAppSheet(Named(shown) ?? filed ?? "Your tune", shown, unlocked, job.JobId, access.State,
            ReferenceEquals(plays, shown) ? null : plays, job.JobId));
    }

    public static async Task<WhatsAppSheetRead> PreviewAsync(IApplicationDbContext db, ISender sender, string jobId, CancellationToken ct)
    {
        var preview = await db.PreviewJobs.AsNoTracking().FirstOrDefaultAsync(p => p.JobId == jobId, ct);
        if (preview is null)
            return new WhatsAppSheetRead.Failed("JOB_NOT_FOUND");
        if (preview.CompletedAtUtc is null)
            return new WhatsAppSheetRead.Pending();
        if (!preview.Succeeded)
            return new WhatsAppSheetRead.Failed("PREVIEW_FAILED");

        // A preview's result lives on the worker; read as the website reads it (a free account's view).
        var job = await sender.Send(new GetPreviewJobQuery(jobId), ct);
        if (job.IsFailure || job.Value.Result is not { } result)
            return new WhatsAppSheetRead.Failed(job.IsFailure ? job.Error.Code : "NO_RESULT");
        // A visitor's preview is never locked (the website plays it), so neither is the number's one try.
        return new WhatsAppSheetRead.Done(new WhatsAppSheet(Named(result) ?? preview.SourceTitle ?? "Your tune", result, true, null,
            JobId: jobId));
    }

    /// <summary>The hymn it was recognised as, else a linked song's title and artist.</summary>
    public static string? Named(TranscriptionResultDto result)
    {
        if (result.HymnMatch is { } hymn && !string.IsNullOrWhiteSpace(hymn.ShownTitle()))
            return hymn.ShownTitle().Trim();
        if (result.Source is { } source && !string.IsNullOrWhiteSpace(source.Title))
            return source.Title.Trim() + (string.IsNullOrWhiteSpace(source.Artist) ? "" : " — " + source.Artist.Trim());
        return null;
    }
}

/// <summary>
/// What a playback plays: the tune at full speed, at <see cref="WhatsAppPlaybackRules.SlowSpeed"/>, or a part loud, on
/// the piano or another of <see cref="WhatsAppInstruments"/>.
/// </summary>
/// <param name="Voice">Null or "tune" for the tune; "soprano", "alto", "tenor" or "bass" for that part loud.</param>
public sealed record WhatsAppPlaybackAsk(string? Voice = null, bool Slow = false, string Instrument = WhatsAppInstruments.Piano)
{
    public double Speed => Slow ? WhatsAppPlaybackRules.SlowSpeed : 1;
}

/// <summary>
/// The sheet's tune as a voice note, as pure rules: what the worker's track renderer (<c>POST /v1/render/part</c>,
/// <c>app/pipeline/part_audio.py</c>) is asked to play, and whether it would be too long for it. The tune alone at full
/// level, or (a sheet with parts) one part loud and the others at <see cref="WhatsAppCarols.OtherGain"/> as the carol
/// tracks are; always after a bar of count-in clicks.
/// </summary>
public static class WhatsAppPlaybackRules
{
    public const double SlowSpeed = 0.75;

    /// <summary>The word for the tune; on a sheet with parts it is the soprano, the tune as the parts write it.</summary>
    public const string TuneVoice = "tune";

    /// <summary>The renderer's name for the tune alone.</summary>
    public const string MelodyPart = "melody";

    /// <summary>The renderer's own caps (<c>part_audio.MAX_SECONDS</c>, <c>MAX_NOTES</c>, <c>RING_OUT_SEC</c>): keep them in step.</summary>
    public const double MaxSeconds = 900;
    public const int MaxNotes = 4000;
    public const double RingOutSeconds = 1.6;

    public static readonly IReadOnlyList<string> PartVoices = Carols.CarolCatalogue.Voices;

    /// <summary>Whether the sheet holds the four parts' notes (written on request, or heard from a choir).</summary>
    public static bool HasParts(TranscriptionResultDto result)
        => result.Parts is { } parts && PartVoices.Any(v => parts.TryGetValue(v, out var p) && p.Notes.Count > 0);

    /// <summary>A part was asked for on a sheet that has none ("tune" never needs them).</summary>
    public static bool WantsMissingPart(TranscriptionResultDto result, WhatsAppPlaybackAsk ask)
        => ask.Voice is { } v && v != TuneVoice && !(result.Parts is { } parts && parts.TryGetValue(v, out var p) && p.Notes.Count > 0);

    /// <summary>What the worker renders for <paramref name="ask"/>; null when there is nothing to play.</summary>
    public static PartRenderRequest? Request(TranscriptionResultDto result, WhatsAppPlaybackAsk ask)
    {
        // "play" and "slow" are the tune alone; "tune" on a sheet with parts is the soprano loud, the tune as they write it.
        var focus = ask.Voice switch
        {
            null => null,
            TuneVoice => result.Parts is { } p && p.TryGetValue("soprano", out var s) && s.Notes.Count > 0 ? "soprano" : null,
            var voice => voice,
        };
        Dictionary<string, double[][]> parts;
        Dictionary<string, double> gains;
        if (focus is null)
        {
            parts = new() { [MelodyPart] = Rows(result.Notes) };
            gains = new() { [MelodyPart] = WhatsAppCarols.FocusGain };
        }
        else
        {
            parts = PartVoices
                .Where(v => result.Parts is { } p && p.TryGetValue(v, out var part) && part.Notes.Count > 0)
                .ToDictionary(v => v, v => Rows(result.Parts![v].Notes));
            gains = parts.Keys.ToDictionary(v => v, v => v == focus ? WhatsAppCarols.FocusGain : WhatsAppCarols.OtherGain);
        }
        if (parts.Values.All(rows => rows.Length == 0))
            return null;
        var tempo = Math.Clamp(result.Tempo > 0 ? result.Tempo : 100, TranscribeOptions.MinTempo, TranscribeOptions.MaxTempo);
        var meter = string.IsNullOrWhiteSpace(result.TimeSignature) ? "4/4" : result.TimeSignature.Trim();
        var (instrument, byVoice) = WhatsAppInstruments.ForWorker(ask.Instrument, parts.Keys);
        return new PartRenderRequest(tempo, meter, 0, parts, gains, CountIn: true, Speed: ask.Speed, instrument, byVoice);
    }

    /// <summary>Notes the renderer takes: a real pitch, a length, and not too far before the sheet's start.</summary>
    private static double[][] Rows(IReadOnlyList<NoteEventDto> notes)
        => notes
            .Where(n => n.PitchMidi is > 0 and < 128 && n.DurBeats > 0 && double.IsFinite(n.DurBeats)
                        && double.IsFinite(n.StartBeat) && n.StartBeat >= -64)
            .Select(n => new[] { n.PitchMidi, n.StartBeat, n.DurBeats })
            .ToArray();

    /// <summary>The track's length in seconds, as the renderer works it out: the count-in, the notes and the ring-out.</summary>
    public static double Seconds(PartRenderRequest request)
    {
        var rows = request.Parts.Where(p => request.Gains.TryGetValue(p.Key, out var g) && g > 0).SelectMany(p => p.Value).ToList();
        if (rows.Count == 0)
            return 0;
        var first = rows.Min(r => r[1]);
        var end = rows.Max(r => r[1] + r[2]);
        var start = request.CountIn ? Math.Ceiling(first - 1e-9) - Math.Max(1, Math.Round(BeatsPerBar(request.TimeSignature), MidpointRounding.ToEven)) : first;
        var secPerBeat = 60.0 / Math.Max(20.0, request.Tempo) / Math.Max(0.25, request.Speed);
        return (end - start) * secPerBeat + RingOutSeconds;
    }

    /// <summary>Longer than the renderer makes (fifteen minutes), or more notes than it plays.</summary>
    public static bool TooLong(PartRenderRequest request)
        => Seconds(request) > MaxSeconds
           || request.Parts.Where(p => request.Gains.TryGetValue(p.Key, out var g) && g > 0).Sum(p => p.Value.Length) > MaxNotes;

    private static double BeatsPerBar(string? meter)
    {
        var bits = (meter ?? "4/4").Split('/');
        return bits.Length == 2 && int.TryParse(bits[0], out var top) && int.TryParse(bits[1], out var bottom) && top > 0 && bottom > 0
            ? top * 4.0 / bottom
            : 4.0;
    }

    /// <summary>"Alto", for the voice-note line; null for the tune.</summary>
    public static string? VoiceLabel(WhatsAppPlaybackAsk ask)
        => ask.Voice is null or TuneVoice ? null : char.ToUpperInvariant(ask.Voice[0]) + ask.Voice[1..];
}

/// <summary>What became of a playback.</summary>
public enum WhatsAppPlaybackOutcome
{
    /// <summary>The voice note went (and its line after it).</summary>
    Sent,

    /// <summary>The sheet is locked for its owner (the week's free sheet): the Pro line went instead.</summary>
    Locked,

    /// <summary>A part was asked for on a sheet with none: said so.</summary>
    NoParts,

    /// <summary>The number's or the account's day of playbacks is used (said so only when asked for).</summary>
    DayUsed,

    /// <summary>Too long for a voice note: the app's link went instead.</summary>
    TooLong,

    /// <summary>The worker could not render it: said so.</summary>
    Failed,

    /// <summary>WhatsApp refused our message: nothing went.</summary>
    NotSent,
}

/// <summary>
/// Sends a sheet's tune as a voice note (<see cref="WhatsAppPlaybackRules"/>), after the sheet when a job is ready
/// (<see cref="FollowWhatsAppJobsCommand"/>) and to "play", "slow" or a part's name about the last sheet
/// (<see cref="ProcessWhatsAppInboxCommand"/>). Locked sheets get one line with Pro's link; at most
/// <see cref="WhatsAppSettings.PlaybacksPerDay"/> voice notes a rolling day to a number and to all of an account's numbers
/// together (counted off the <see cref="Kind"/> rows); a render that fails is said in a line and logged without any of
/// the sheet. Renders run one at a time: the WhatsApp worker handles one message after another.
/// </summary>
public sealed class WhatsAppPlayback
{
    /// <summary>The outgoing rows' kinds: the voice note (what the caps count), its line, and each refusal.</summary>
    public const string Kind = "playback";
    public const string NoteKind = "playback_note";
    public const string LockedKind = "playback_locked";
    public const string LongKind = "playback_long";
    public const string FailedKind = "playback_failed";
    public const string NoPartsKind = "playback_no_parts";
    public const string NoSheetKind = "playback_none";
    public const string DayUsedKind = "playback_day_used";

    /// <summary>The "Hear it on…" list after a voice note, and the list of parts it opens (each names its sheet's job).</summary>
    public const string MenuKind = "playback_menu";
    public const string PartsMenuKind = "playback_parts";

    /// <summary>The outgoing rows a sheet went as: its text and its PDF (a reply to either names its sheet).</summary>
    public const string SheetKind = "sheet";
    public const string SheetPdfKind = "sheet_pdf";

    /// <summary>How far back "play" looks for the number's last sheet.</summary>
    public static readonly TimeSpan LastSheetWithin = TimeSpan.FromDays(7);

    private readonly IApplicationDbContext _db;
    private readonly ITranscriptionApi _worker;
    private readonly IWhatsAppClient _client;
    private readonly WhatsAppReplier _reply;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger _logger;

    public WhatsAppPlayback(
        IApplicationDbContext db, ITranscriptionApi worker, IWhatsAppClient client, WhatsAppReplier reply, IDateTimeProvider clock,
        WhatsAppSettings settings, ILogger logger)
    {
        _db = db;
        _worker = worker;
        _client = client;
        _reply = reply;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>The sheet of the message this one replies to (a singer's "alto" to a sheet message): the quoted
    /// message's job, read again. Null when it quotes nothing, or nothing we sent about a sheet.</summary>
    public async Task<WhatsAppSheet?> SheetForReplyAsync(WhatsAppContact contact, string? repliedToWaMessageId, ISender sender, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(repliedToWaMessageId))
            return null;
        var quoted = await _db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out && m.WaMessageId == repliedToWaMessageId
                        && m.JobId != null
                        && (m.Type == SheetKind || m.Type == SheetPdfKind || m.Type == MenuKind || m.Type == PartsMenuKind))
            .Select(m => m.JobId!)
            .FirstOrDefaultAsync(ct);
        if (quoted is null)
            return null;
        var job = await _db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.In && m.JobId == quoted)
            .Select(m => new { m.JobId, m.IsPreview })
            .FirstOrDefaultAsync(ct);
        if (job is null)
            return null;
        var read = job.IsPreview
            ? await WhatsAppSheetReader.PreviewAsync(_db, sender, job.JobId!, ct)
            : await WhatsAppSheetReader.AccountAsync(_db, _clock, job.JobId!, ct);
        return read is WhatsAppSheetRead.Done done ? done.Sheet : null;
    }

    /// <summary>The number's most recent sheet sent back within <see cref="LastSheetWithin"/>, read again; null for none (or one gone).</summary>
    public async Task<WhatsAppSheet?> LastSheetAsync(WhatsAppContact contact, ISender sender, CancellationToken ct)
    {
        var since = _clock.UtcNow - LastSheetWithin;
        var last = await _db.WhatsAppMessages.AsNoTracking()
            .Where(m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.In && m.JobId != null
                        && m.Status == WhatsAppMessageStatus.Replied && m.CreatedAtUtc >= since)
            .OrderByDescending(m => m.CreatedAtUtc)
            .Select(m => new { m.JobId, m.IsPreview })
            .FirstOrDefaultAsync(ct);
        if (last is null)
            return null;
        var read = last.IsPreview
            ? await WhatsAppSheetReader.PreviewAsync(_db, sender, last.JobId!, ct)
            : await WhatsAppSheetReader.AccountAsync(_db, _clock, last.JobId!, ct);
        return read is WhatsAppSheetRead.Done done ? done.Sheet : null;
    }

    /// <summary>
    /// Plays <paramref name="sheet"/> as <paramref name="ask"/> says. <paramref name="afterSheet"/>: sent unasked after a
    /// ready sheet, when a day already used says nothing (the person has the sheet). <paramref name="typingFor"/>: the
    /// message to show "typing…" on while the worker renders. An instrument other than the piano plays only for Pro (a
    /// choir seat included, <see cref="ProStatus"/>), as on the web; anyone else hears the piano and one line saying so.
    /// After the voice note and its line comes the "Hear it on…" list (<see cref="WhatsAppReplies.PlaybackMenu"/>).
    /// </summary>
    public async Task<(WhatsAppPlaybackOutcome Outcome, Shared.Results.Result Sent, string? Code)> SendAsync(
        WhatsAppContact contact, WhatsAppSheet sheet, WhatsAppPlaybackAsk ask, bool afterSheet, string? typingFor, CancellationToken ct)
    {
        if (!sheet.Unlocked)
            return (WhatsAppPlaybackOutcome.Locked,
                await _reply.TextAsync(contact, WhatsAppReplies.PlaybackLocked(_settings.Site), LockedKind, ct), null);

        var plays = sheet.Plays ?? sheet.Result;
        if (WhatsAppPlaybackRules.WantsMissingPart(plays, ask))
            return (WhatsAppPlaybackOutcome.NoParts, await _reply.TextAsync(contact, WhatsAppReplies.PlaybackNoParts, NoPartsKind, ct), null);

        if (await DayCodeAsync(contact, ct) is { } dayCode)
        {
            var told = afterSheet
                ? Shared.Results.Result.Success()
                : await _reply.TextAsync(contact, WhatsAppReplies.PlaybacksDayUsed, DayUsedKind, ct);
            return (WhatsAppPlaybackOutcome.DayUsed, told, dayCode);
        }

        if (WhatsAppPlaybackRules.Request(plays, ask) is not { } request)
            return (WhatsAppPlaybackOutcome.Failed, await _reply.TextAsync(contact, WhatsAppReplies.PlaybackFailed, FailedKind, ct), "NO_NOTES");
        if (WhatsAppPlaybackRules.TooLong(request))
        {
            var link = sheet.AccountJobId is { } jobId ? $"{_settings.Site}/app?job={Uri.EscapeDataString(jobId)}" : $"{_settings.Site}/app";
            return (WhatsAppPlaybackOutcome.TooLong, await _reply.TextAsync(contact, WhatsAppReplies.PlaybackTooLong(link), LongKind, ct), null);
        }

        var pro = contact.UserId is { } owner && await ProStatus.IsProAsync(_db, _clock, owner, ct);
        var instrumentLocked = WhatsAppInstruments.IsPro(ask.Instrument) && !pro;
        if (instrumentLocked)
        {
            ask = ask with { Instrument = WhatsAppInstruments.Piano };
            request = WhatsAppPlaybackRules.Request(plays, ask)!;
        }

        if (typingFor is not null)
            await _client.MarkReadAsync(typingFor, typing: true, ct);
        var rendered = await _worker.RenderPartAsync(request, ct);
        if (rendered.IsFailure)
        {
            // Never a note or a title: the code alone.
            _logger.LogWarning("WhatsApp playback could not be rendered: {Code}.", rendered.Error.Code);
            return (WhatsAppPlaybackOutcome.Failed,
                await _reply.TextAsync(contact, WhatsAppReplies.PlaybackFailed, FailedKind, ct), rendered.Error.Code);
        }

        var audio = rendered.Value;
        var sent = await _reply.AudioAsync(contact, audio.Bytes, audio.ContentType, audio.IsVoiceNote, Kind, ct);
        if (sent.IsFailure)
            return (WhatsAppPlaybackOutcome.NotSent, sent, sent.Error.Code);
        var hasParts = WhatsAppPlaybackRules.HasParts(plays);
        var note = WhatsAppReplies.PlaybackNote(sheet.Title, WhatsAppReplies.Subtitle(sheet.Result),
            WhatsAppPlaybackRules.VoiceLabel(ask), ask.Slow, ask.Instrument, instrumentLocked ? _settings.Site : null);
        var line = await _reply.TextAsync(contact, note, NoteKind, ct);
        if (line.IsFailure)
            _logger.LogWarning("WhatsApp's playback line did not go: {Code}.", line.Error.Code);
        var menu = await _reply.ListAsync(contact, WhatsAppReplies.PlaybackMenu(ask, hasParts, pro), MenuKind, ct, sheet.JobId);
        if (menu.IsFailure)
            _logger.LogWarning("WhatsApp's playback list did not go: {Code}.", menu.Error.Code);
        return (WhatsAppPlaybackOutcome.Sent, sent, null);
    }

    /// <summary>"Choose a part" from the list: the parts of the sheet, each to tap, on the instrument and speed it was at.</summary>
    public async Task<Shared.Results.Result> SendPartsMenuAsync(
        WhatsAppContact contact, WhatsAppSheet sheet, WhatsAppPlaybackAsk ask, CancellationToken ct)
    {
        if (!WhatsAppPlaybackRules.HasParts(sheet.Plays ?? sheet.Result))
            return await _reply.TextAsync(contact, WhatsAppReplies.PlaybackNoParts, NoPartsKind, ct);
        return await _reply.ListAsync(contact, WhatsAppReplies.PartsMenu(ask), PartsMenuKind, ct, sheet.JobId);
    }

    /// <summary>The code of the day that is used up, the number's or its account's, or null while there is room.</summary>
    private async Task<string?> DayCodeAsync(WhatsAppContact contact, CancellationToken ct)
    {
        var perDay = Math.Max(1, _settings.PlaybacksPerDay);
        var dayAgo = _clock.UtcNow.AddDays(-1);
        var mine = await _db.WhatsAppMessages.CountAsync(
            m => m.ContactId == contact.Id && m.Direction == WhatsAppDirection.Out && m.Type == Kind && m.CreatedAtUtc >= dayAgo, ct);
        if (mine >= perDay)
            return WhatsAppLimits.PlaybacksContactCode;
        if (contact.UserId is { } owner)
        {
            var numbers = WhatsAppLimits.ContactsOf(_db, owner);
            var account = await _db.WhatsAppMessages.CountAsync(
                m => numbers.Contains(m.ContactId) && m.Direction == WhatsAppDirection.Out && m.Type == Kind && m.CreatedAtUtc >= dayAgo, ct);
            if (account >= perDay)
                return WhatsAppLimits.PlaybacksAccountCode;
        }
        return null;
    }
}
