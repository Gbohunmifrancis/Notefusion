using MediatR;
using Microsoft.EntityFrameworkCore;

using NoteFusion.Application.Activity;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Commands;

/// <summary>
/// Submits captured audio to the Python ML service and returns the job id to poll. The C# backend is
/// the only gateway — the client never talks to the ML service directly (architecture decision).
/// </summary>
public sealed record SubmitTranscriptionCommand(
    Stream Audio,
    string FileName,
    TranscriptionMode Mode,
    string? Key,
    int? Tempo,
    string? TimeSignature = null,
    /// <summary>A whole song with instruments: isolate the voice first. See <see cref="TranscribeOptions.Separate"/>.</summary>
    bool Separate = false,
    /// <summary>False to skip the synthesised preview WAV. See <see cref="TranscribeOptions.AudioPreview"/>.</summary>
    bool AudioPreview = true,
    /// <summary>The player's keyboard transpose setting. See <see cref="TranscribeOptions.KeyboardTranspose"/>.</summary>
    int KeyboardTranspose = 0,
    /// <summary>The upload's media type as the client declared it; for the activity log only.</summary>
    string? ContentType = null,
    /// <summary>The upload's size in bytes; for the activity log only.</summary>
    long? SizeBytes = null,
    /// <summary>
    /// The client's <c>Idempotency-Key</c> (the phone sends its take's own id): a repeat from the same account is
    /// handed the job the first one started, never a second job or a second charge. See <see cref="TranscriptionJob.IdempotencyKey"/>.
    /// </summary>
    string? IdempotencyKey = null,
    /// <summary>Melody only: no voice in the take means read it as chords. See <see cref="TranscribeOptions.NoVoiceAsChords"/>.</summary>
    bool NoVoiceAsChords = false,
    /// <summary>
    /// Read the instruments, not the singer (<see cref="TranscribeOptions.Instruments"/>). Sent with <see cref="Separate"/>
    /// true, so every allowance and charge treats it as the song it is.
    /// </summary>
    bool Instruments = false,
    /// <summary>
    /// A photo or PDF of a page of tonic solfa (the Sheet music tab's "Tonic solfa"): Claude reads its tune
    /// (<see cref="ISolfaPageReader"/>) and the worker is sent that as a score; a page that turns out to be staff
    /// notation goes to the worker's own page reader as any photo does.
    /// </summary>
    bool SolfaPage = false,
    /// <summary>
    /// Pro's Trim (<see cref="TrimWindow"/>): the recording sent again with only its clean part read, from here (seconds)...
    /// </summary>
    double? StartSeconds = null,
    /// <summary>...to here. Both null reads the recording from its start, as always.</summary>
    double? EndSeconds = null,
    /// <summary>
    /// Pay per song: the take a free account trims (its own, unlocked with a song credit), which gets one Trim: the trimmed
    /// job is read whole and costs nothing. Ignored for Pro.
    /// </summary>
    string? TrimOfJobId = null) : IRequest<Result<string>>;

public sealed class SubmitTranscriptionCommandHandler : IRequestHandler<SubmitTranscriptionCommand, Result<string>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IDeviceFingerprint _device;
    private readonly ITrialDeviceRecorder _devices;
    private readonly ActivityRecorder _activity;
    private readonly IQuotaGate _gate;
    private readonly ISolfaPageReader? _solfaPages;
    private readonly IBackingStorage? _samples;
    private readonly Microsoft.Extensions.Logging.ILogger _logger;

    private readonly IClientIpAddress? _ip;

    /// <summary>Pay per song's switch (<c>Pricing__PayPerSong</c>).</summary>
    private readonly PricingSettings _pricing;

    public SubmitTranscriptionCommandHandler(
        ITranscriptionApi api,
        IApplicationDbContext db,
        ICurrentUser currentUser,
        IDateTimeProvider clock,
        IDeviceFingerprint device,
        ITrialDeviceRecorder devices,
        ActivityRecorder activity,
        IQuotaGate gate,
        ISolfaPageReader? solfaPages = null,
        IBackingStorage? samples = null,
        Microsoft.Extensions.Logging.ILogger<SubmitTranscriptionCommandHandler>? logger = null,
        IClientIpAddress? ip = null,
        PricingSettings? pricing = null)
    {
        _ip = ip;
        _pricing = pricing ?? new PricingSettings();
        _solfaPages = solfaPages;
        _samples = samples;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<SubmitTranscriptionCommandHandler>.Instance;
        _api = api;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _device = device;
        _devices = devices;
        _activity = activity;
        _gate = gate;
    }

    public async Task<Result<string>> Handle(SubmitTranscriptionCommand request, CancellationToken cancellationToken)
    {
        var (submitted, repeat) = await SubmitAsync(request, cancellationToken);

        // A repeat of a submit that already started its job (the answer was lost on the way back): the job and its
        // activity row exist from the first time, so there is nothing new to record.
        if (repeat)
            return submitted;

        var ext = Path.GetExtension(request.FileName).ToLowerInvariant();
        var kind = IsScoreFile(ext) ? "score"
            : request.Separate ? "song" : "upload";
        var log = _activity.Describe(
            TranscriptionLog.AccountOrigin, kind, request.Mode, request.FileName, request.ContentType, request.SizeBytes,
            key: request.Key, tempo: request.Tempo, timeSignature: request.TimeSignature);
        if (submitted.IsSuccess)
            await _activity.AcceptedAsync(submitted.Value, log, cancellationToken);
        else
            await _activity.RefusedAsync(log, submitted.Error, cancellationToken);

        return submitted;
    }

    /// <summary>
    /// A score the worker reads without listening: a notation file, or a photo or PDF of printed music, whose tune the
    /// worker reads off the page first (server/app/pipeline/sheet_reader.py).
    /// </summary>
    /// <summary>
    /// The page read: its tune as an ABC score with the page's doh as the key (unless one was chosen) and its words for
    /// the hymn it is, or, for a page of staff notation, the picture itself for the worker's own reader with the title
    /// and verse Claude read off it (the worker's own reading of a photo's words is poorer). Either way, the name the
    /// filed sheet takes when no hymn names it (<see cref="Library.LibraryFiling.PageTitle"/>).
    /// </summary>
    private async Task<Result<(Stream Score, string Name, TranscribeOptions Options, string? Title)>> ReadSolfaPageAsync(
        SubmitTranscriptionCommand request, MemoryStream buffer, TranscribeOptions options, CancellationToken ct)
    {
        if (_solfaPages is null)
            return Common.Ai.AiErrors.Off;
        await request.Audio.CopyToAsync(buffer, ct);
        var page = buffer.ToArray(); // one copy, read by the reader and, for a staff page, sent on to the worker
        var read = await _solfaPages.ReadAsync(page, request.FileName, ct);
        if (read.IsFailure)
            return read.Error;
        var title = Library.LibraryFiling.PageTitle(read.Value.Title, read.Value.Words);
        if (read.Value.IsStaff)
        {
            var printed = $"{read.Value.Title}\n{read.Value.Words}".Trim();
            return (new MemoryStream(page, writable: false), request.FileName, printed.Length == 0
                ? options
                : options with { FromPage = true, PageWords = printed.Length > PageWordsMax ? printed[..PageWordsMax] : printed }, title);
        }
        var file = SolfaScore.Write(read.Value);
        if (file.IsFailure)
            return file.Error;
        var abc = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(file.Value.Abc));
        var words = $"{read.Value.Title}\n{file.Value.Words}".Trim();
        return (abc, "page.abc", options with
        {
            Key = options.Key ?? file.Value.Doh,
            TimeSignature = options.TimeSignature ?? file.Value.TimeSignature,
            FromPage = true,
            PageWords = words.Length > PageWordsMax ? words[..PageWordsMax] : words,
            PageConfidence = read.Value.ReaderConfidence,
        }, title);
    }

    /// <summary>The most of a page's words the worker is sent: a title and a verse are a few hundred characters.</summary>
    private const int PageWordsMax = 2000;

    /// <summary>The largest recording kept for the engine that is read into a buffer sized up front: the upload cap.</summary>
    private const long PresizeAtMostBytes = 25 * 1024 * 1024;

    private static bool IsPageFile(string ext) => ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".pdf";

    private static bool IsScoreFile(string ext)
        => ext is ".musicxml" or ".xml" or ".mxl" or ".mid" or ".midi" or ".abc" or ".jpg" or ".jpeg" or ".png" or ".webp" or ".pdf";

    /// <returns>The job id, and whether it is the job an earlier submit with the same key started.</returns>
    private async Task<(Result<string> Submitted, bool Repeat)> SubmitAsync(
        SubmitTranscriptionCommand request, CancellationToken cancellationToken)
    {
        if (Math.Abs(request.KeyboardTranspose) > TranscribeOptions.MaxKeyboardTranspose)
            return (TranscriptionErrors.InvalidKeyboardTranspose, false);
        if (!Meters.TryRead(request.TimeSignature, out var meter))
            return (TranscriptionErrors.InvalidTimeSignature, false);
        if (request.Tempo is < TranscribeOptions.MinTempo or > TranscribeOptions.MaxTempo)
            return (TranscriptionErrors.InvalidTempo, false);
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > TranscriptionJob.IdempotencyKeyMaxLength })
            return (TranscriptionErrors.InvalidIdempotencyKey, false);
        // Trim: only the clean part of a recording, read again. Checked before anything is counted.
        var trimmed = TrimWindow.Asked(request.StartSeconds, request.EndSeconds);
        if (trimmed && IsScoreFile(Path.GetExtension(request.FileName).ToLowerInvariant()))
            return (TranscriptionErrors.TrimNotARecording, false);
        if (TrimWindow.Problem(request.StartSeconds, request.EndSeconds) is { } badTrim)
            return (badTrim, false);

        // Read once: the header cannot change mid-request, and the gate below and the stamp further down
        // must agree about which handset this is or the two would count different things.
        var fingerprint = _device.Current;
        var metered = false;
        var ext = Path.GetExtension(request.FileName).ToLowerInvariant();
        var isScore = IsScoreFile(ext);
        var isPro = false;
        var paidByCredit = false;
        // One of the account's first transcriptions (FreeTrial): run with everything Pro has, and counted only if it
        // came out well. Its address is kept hashed, so a farm of accounts on one address gets no more trials.
        var trial = false;
        var trialAddress = FreeTrial.HashAddress(_ip?.Current);
        Guid? choirPool = null;
        // Pay per song (PayPerSong): read once, so the gate and the row agree. Off, nothing below changes.
        var payPerSong = _pricing.PayPerSong;
        // What the job's owner may see of its sheet, stamped on the row; null (Legacy) with the switch off.
        SongAccess? songAccess = null;

        // Where this account's Pro comes from, read before the lease because it names the choir whose song
        // pool the lease must also cover.
        var access = _currentUser.UserId is { } member
            ? await ProStatus.ReadAsync(_db, _clock, member, cancellationToken)
            : null;

        // One submit per account at a time, from the count to the recorded job: the job row is what the
        // next count sees, and it is written only after the worker answers, so parallel submits would all
        // count the same rows and all pass. With a choir, one song submit per choir at a time as well.
        // A free account also holds its handset and its inbox, whose free ones every account on them shares.
        var mailbox = _currentUser.UserId is { } holder && access is { IsPro: false }
            ? await TrialUsage.MailboxOfAsync(_db, holder, cancellationToken)
            : null;
        await using var lease = _currentUser.UserId is { } signedIn
            ? await _gate.AcquireAllAsync(
                access!.GateKeys(signedIn).Concat(access.IsPro
                    ? []
                    : [QuotaGateExtensions.DeviceKey(fingerprint), QuotaGateExtensions.MailboxKey(mailbox)]),
                cancellationToken)
            : null;

        // Under the account's lease, before any count: a repeat of a submit that started its job is that job (it
        // holds or has spent its own place already), whatever the allowance says now. Two repeats at once queue on
        // the lease, so the second sees the first one's row.
        if (idempotencyKey is not null && _currentUser.UserId is { } keyOwner)
        {
            var started = await _db.TranscriptionJobs
                .Where(j => j.UserId == keyOwner && j.IdempotencyKey == idempotencyKey)
                .Select(j => j.JobId)
                .FirstOrDefaultAsync(cancellationToken);
            if (started is not null)
                return (started, true);
        }

        // Trim is Pro's (a choir seat included, as ProStatus reads it); a free account is shown the lock before it gets here.
        // Pay per song gives one more: a free account trims a song it unlocked with a credit, once (TrimUsedAtUtc), read
        // under this lease so two at once cannot both be it, and spent in the save that records the trimmed job.
        TranscriptionJob? trimOf = null;
        if (trimmed && access is not { IsPro: true })
        {
            if (_currentUser.UserId is { } trimmer && !string.IsNullOrWhiteSpace(request.TrimOfJobId))
            {
                var source = request.TrimOfJobId.Trim();
                trimOf = await _db.TranscriptionJobs.FirstOrDefaultAsync(
                    j => j.UserId == trimmer && j.JobId == source && j.CreditUnlockedAtUtc != null && j.TrimUsedAtUtc == null,
                    cancellationToken);
            }
            if (trimOf is null)
                return (TranscriptionErrors.TrimProRequired, false);
        }

        if (_currentUser.UserId is { } userId)
        {
            isPro = access!.IsPro;
            // A song's one Trim is paid for by its unlock: no allowance is counted or spent (JobCharge charges it nothing).
            metered = !isPro && trimOf is null;

            if (metered && payPerSong)
            {
                // Pay per song: every take is read whole, a song or not. The month's first is its free part, the rest
                // locked until a song credit opens them, at most PayPerSong.LockedPerDay of those a day. Counted per
                // account, inbox and handset under this lease, so two at once cannot both be the month's take; with no
                // handset named every new account on a phone would be a fresh month, so none is taken.
                if (fingerprint is null)
                    return (TranscriptionErrors.DeviceRequired, false);
                var take = await TrialUsage.ReadFreeTakeAsync(_db, userId, fingerprint, _clock.UtcNow, cancellationToken);
                if (take.Available)
                    songAccess = SongAccess.FreePart;
                else if (take.LockedToday >= PayPerSong.LockedPerDay)
                {
                    var zone = await _db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).FirstOrDefaultAsync(cancellationToken);
                    return (BillingErrors.LockedTakesLimit(take.NextLockedAtUtc ?? _clock.UtcNow + TrialUsage.LockedDay, zone), false);
                }
                else
                    songAccess = SongAccess.Locked;
            }
            else if (metered)
            {
                // Successful generations, not saved rows. Counting Transcriptions meant deleting one
                // handed the free slot back, so the limit was avoidable by anyone who noticed. And counted
                // per device as well as per account, because adding a second Google account to an Android
                // phone is four taps and used to be worth a fresh trial. Running jobs count too: they are
                // charged when they finish, so without them any number could be started at once.
                // This week's free ones cover hums and recordings; a free one while any is left, then a bought
                // one. A song with the voice isolated is not a free one: only a bought one pays for it (as for
                // a whole linked song). Each bought one is the account's own, so it is marked on the job and
                // never spent by another account on the same phone.
                // The country sets the allowance; the zone is where a refusal says the free ones come back.
                var account = await _db.Users
                    .Where(u => u.Id == userId)
                    .Select(u => new { u.Country, u.TimeZone })
                    .FirstOrDefaultAsync(cancellationToken);

                var allowance = await TrialUsage.ReadAsync(_db, userId, fingerprint, account?.Country, _clock.UtcNow,
                    cancellationToken, trialAddress);
                var song = request.Separate && !isScore;

                if (allowance.TrialRemaining > 0)
                {
                    // The trial first, before the week's free one or a bought one: everything Pro has, songs included.
                    // Never without a device named (TrialUsage.ReadAsync gives none then), so it is counted per phone.
                    trial = true;
                }
                else if (song)
                {
                    if (allowance.BoughtRemaining <= 0)
                        return (BillingErrors.SongNotFree, false);
                    paidByCredit = true;
                }
                else
                {
                    if (fingerprint is null)
                    {
                        // A free one is counted per handset as well as per account and inbox. With no handset named
                        // only the inbox could be counted, and every new account on the phone would get a fresh three,
                        // so a submit that names none is never a free one: a bought one pays (it is the account's own,
                        // counted per account), or it is refused.
                        if (allowance.BoughtRemaining <= 0)
                            return (TranscriptionErrors.DeviceRequired, false);
                        paidByCredit = true;
                    }
                    else
                    {
                        if (allowance.Remaining <= 0)
                        {
                            // Told the numbers that actually applied to them, not a global one: a refusal that names
                            // a different count than the trial pill did is indistinguishable from a billing bug.
                            return (BillingErrors.FreeTierLimitReached(
                                allowance.Free, allowance.Bought, allowance.FreeResetsAtUtc, account?.TimeZone), false);
                        }

                        paidByCredit = allowance.FreeRemaining == 0;
                    }
                }
            }
            else if (request.Separate && !isScore && trimOf is null)
            {
                // A whole song with the voice isolated is the work a song credit pays for, whether the song
                // arrived as a link or as a file. Same gate as the link submit, so "N of 20 songs" counts
                // every song and the twenty-first is refused the same way. A score file has no voice to
                // isolate, so it is neither gated nor charged as a song whatever the form said. A free account's
                // Trim of a song it unlocked (pay per song) is paid for by the unlock: no song credit, pool or
                // running-songs place (it is recorded as an upload, which none of them count).
                var pool = await SongGate.CheckAsync(_db, access, userId, _clock.UtcNow, cancellationToken);
                if (pool.IsFailure)
                    return (Result.Failure<string>(pool.Error), false);
                choirPool = pool.Value.ChoirId;
            }

            // Pro (a choir seat and a gift included) sees every sheet whole, under today's rules otherwise.
            if (isPro && payPerSong)
                songAccess = SongAccess.Whole;
        }
        var partOnly = songAccess is SongAccess.FreePart or SongAccess.Locked;
        // Normalise the optional key override:
        //   • null / whitespace        → treat as "no override"
        //   • "Auto" / "auto" / "none" → treat as "no override" (mobile UI default)
        //   • anything else            → validate with KeyParser before forwarding
        //
        // This guard must live here (not only in the HTTP client) so that direct callers
        // (tests, future gRPC, CLI) are protected just as much as the HTTP surface.
        var key = SanitiseKey(request.Key);

        if (key is not null && KeyParser.Parse(key).IsFailure)
            return (TranscriptionErrors.InvalidKey, false);

        // A free send not already fast takes a fast-lane ad watched in the last minutes (FastLaneAds): read here, under the
        // account's lease, and spent only in the save that records the job, so two sends never share one and a send the
        // worker refused keeps it.
        var fastLane = !isPro && !trial && _currentUser.UserId is { } watcher
            ? await Ads.FastLaneAds.WaitingAsync(_db, watcher, _clock.UtcNow, cancellationToken)
            : null;

        var options = new TranscribeOptions
        {
            Mode = request.Mode,
            Key = key,
            Tempo = request.Tempo,
            TimeSignature = meter,
            Separate = request.Separate,
            AudioPreview = request.AudioPreview,
            KeyboardTranspose = request.KeyboardTranspose,
            NoVoiceAsChords = request.NoVoiceAsChords && request.Mode == TranscriptionMode.Melody,
            Instruments = request.Instruments && request.Separate && !isScore,
            // Pro reads the whole file up to fifteen minutes, as it does a linked song, and so do a trial transcription and one
            // paid for with a bought transcription; the week's free one reads its first minute.
            // Pay per song reads every take whole too: what is shown of it is decided after.
            MaxSeconds = isPro || trial || paidByCredit || partOnly || trimOf is not null ? SongCredits.ProMaxSeconds : FreeTier.UploadSeconds,
            // Pro work goes to the front of the worker's queue and takes its fast lane, and so does a trial's, and a free
            // one a fast-lane ad was watched for. A locked take waits behind every other account's.
            Priority = isPro || trial || fastLane is not null ? TranscribePriority.High
                : songAccess == SongAccess.Locked ? TranscribePriority.Locked
                : TranscribePriority.Normal,
            // The sheet cut to its free part comes back beside the whole, for a take not shown whole.
            FreePartSeconds = partOnly ? PayPerSong.FreeSeconds : null,
            StartSeconds = trimmed ? request.StartSeconds ?? 0 : null,
            EndSeconds = trimmed ? request.EndSeconds : null,
        };

        // A page of tonic solfa: read by Claude now, past every check, so only a submit that may go costs a reading.
        Stream score = request.Audio;
        var scoreName = request.FileName;
        string? pageTitle = null;
        using var read = isScore && request.SolfaPage && IsPageFile(ext) ? new MemoryStream() : null;
        if (read is not null)
        {
            var page = await ReadSolfaPageAsync(request, read, options, cancellationToken);
            if (page.IsFailure)
                return (Result.Failure<string>(page.Error), false);
            (score, scoreName, options, pageTitle) = page.Value;
        }

        // "Help improve NoteFusion" on (the default): the recording is read once, sent to the worker and stored for the engine's
        // test set at the same time (EngineSamples), so keeping it adds no wait; the row is written once the job is known.
        Stream audio = request.Audio;
        Task<Result<string>>? stored = null;
        long storedBytes = 0;
        if (!isScore && _samples is not null && _currentUser.UserId is { } giver
            && await Tuning.EngineSamples.WantedAsync(_db, giver, cancellationToken))
        {
            // Read once into a buffer of the upload's own size (up to 25 MB), which the store and the worker then share:
            // no doubling growth and no second copy. A size not known, or wrong, falls back to growing and copying.
            var size = request.Audio.CanSeek ? request.Audio.Length - request.Audio.Position : request.SizeBytes;
            using var copy = size is > 0 and <= PresizeAtMostBytes ? new MemoryStream((int)size) : new MemoryStream();
            await request.Audio.CopyToAsync(copy, cancellationToken);
            var bytes = copy.Length == copy.Capacity ? copy.GetBuffer() : copy.ToArray();
            storedBytes = bytes.Length;
            audio = new MemoryStream(bytes, writable: false);
            stored = bytes.Length == 0 ? null : Tuning.EngineSamples.StoreAsync(_samples, _logger, giver, bytes, cancellationToken);
        }

        var submitted = isScore
            ? await _api.SubmitScoreAsync(score, scoreName, options, cancellationToken)
            : await _api.SubmitAsync(audio, request.FileName, options, cancellationToken);
        if (!ReferenceEquals(audio, request.Audio))
            await audio.DisposeAsync();
        // A job that never started keeps nothing: its stored copy goes at once.
        if (stored is not null && submitted.IsFailure && await stored is { IsSuccess: true } orphan)
            await _samples!.DeleteAsync([orphan.Value], cancellationToken);
        if (!ReferenceEquals(score, request.Audio))
            await score.DisposeAsync();

        // Attribute the job before the id leaves the server, so the very first poll can check
        // ownership. Nothing is charged here — the audio has not been transcribed yet, and a job that
        // fails must not cost the user one of their five. The device is stamped now rather than at
        // consume time because the poll that charges the trial may be the completion sweep, which runs
        // on a timer with no request behind it and so no header to read.
        if (submitted.IsSuccess && _currentUser.UserId is { } owner)
        {
            // Only for accounts the allowance applies to: a Pro subscriber's handset is not part of the
            // trial ledger, and registering it would spend a geo lookup to learn nothing. Before the job is
            // staged, because a first sighting is saved on its own (see ITrialDeviceRecorder).
            if (metered && fingerprint is not null)
            {
                await _devices.RecordAsync(fingerprint, owner, cancellationToken);
            }

            var row = (isPro || trial || partOnly) && request.Separate && !isScore
                ? TranscriptionJob.RecordSong(submitted.Value, owner, _clock.UtcNow, fingerprint, choirPool, wasPro: isPro)
                : TranscriptionJob.Record(submitted.Value, owner, _clock.UtcNow, fingerprint, paidByCredit);
            if (trial)
                row.StartTrial(trialAddress);
            if (songAccess is { } stamp)
                row.StampAccess(stamp);
            // The unlocked song's one Trim, spent in this same save: the trimmed job is whole and names its source.
            if (trimOf is not null)
                row.TrimOf(trimOf, _clock.UtcNow);
            row.KeyBy(idempotencyKey);
            // A page by its printed title; an uploaded song by its file's name until its tags (read by the worker) say better.
            row.NameFromPage(isScore ? pageTitle : Library.SongNames.FromFileName(request.FileName));
            _db.TranscriptionJobs.Add(row);
            fastLane?.MarkUsed(_clock.UtcNow);

            await _db.SaveChangesAsync(cancellationToken);

            if (stored is not null && await stored is { IsSuccess: true } kept)
                await Tuning.EngineSamples.HoldAsync(_db, _clock, _logger, owner, submitted.Value, kept.Value, request.FileName,
                    storedBytes, cancellationToken);
        }

        return (submitted, false);
    }

    /// <summary>
    /// Returns null when the caller's key string means "no override", or the trimmed
    /// key string when it is a genuine key name that should be validated and forwarded.
    /// </summary>
    internal static string? SanitiseKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();

        // Values the mobile UI sends when the user has not chosen a key.
        // Comparison is case-insensitive so "AUTO", "Auto", and "auto" are all handled.
        if (trimmed.Equals("Auto", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Null", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
            return null;

        return trimmed;
    }
}
