using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Commands;

/// <summary>
/// Submits a song behind a streaming link (YouTube, Spotify, Apple Music) for transcription of its lead
/// vocal. The worker fetches the audio, isolates the voice and transcribes it; this handler decides how
/// much of the song the caller is entitled to and in which lane it runs.
/// </summary>
/// <remarks>
/// Pro: up to <see cref="SongCredits.ProMaxSeconds"/> of the song, in the high-priority lane, up to
/// <see cref="SongCredits.ProMonthlyAllowance"/> songs a month. Free with a bought transcription left: the same
/// length, in the normal lane, spending that transcription (<see cref="TranscriptionJob.PaidByCredit"/>). Free
/// otherwise: one <see cref="SongCredits.FreePreviewSeconds"/> preview, ever, in the normal lane. Either takes the first of the song unless the user chose a section
/// (<see cref="SongSections"/>). Nothing is charged here — a song is charged when it finishes
/// (<see cref="Queries.GetTranscriptionJobQueryHandler"/>, <see cref="NotifyTranscriptionReadyCommandHandler"/>),
/// so a link the platform refuses costs nothing.
/// </remarks>
public sealed record SubmitLinkTranscriptionCommand(
    string Url,
    TranscriptionMode Mode,
    string? Key,
    int? Tempo,
    string? TimeSignature = null,
    /// <summary>False to skip the synthesised preview WAV. See <see cref="TranscribeOptions.AudioPreview"/>.</summary>
    bool AudioPreview = true,
    /// <summary>The player's keyboard transpose setting. See <see cref="TranscribeOptions.KeyboardTranspose"/>.</summary>
    int KeyboardTranspose = 0,
    /// <summary>Where in the song to start, in seconds; null is the start. See <see cref="TranscribeOptions.StartSeconds"/>.</summary>
    double? StartSeconds = null,
    /// <summary>Where in the song to stop, in seconds; null runs to the allowance. See <see cref="TranscribeOptions.EndSeconds"/>.</summary>
    double? EndSeconds = null,
    /// <summary>Read the instruments, not the singer. See <see cref="TranscribeOptions.Instruments"/>.</summary>
    bool Instruments = false) : IRequest<Result<string>>;

public sealed class SubmitLinkTranscriptionCommandHandler : IRequestHandler<SubmitLinkTranscriptionCommand, Result<string>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IDeviceFingerprint _device;
    private readonly Activity.ActivityRecorder _activity;
    private readonly IQuotaGate _gate;

    private readonly IClientIpAddress? _ip;

    /// <summary>Pay per song's switch (<c>Pricing__PayPerSong</c>).</summary>
    private readonly PricingSettings _pricing;

    public SubmitLinkTranscriptionCommandHandler(
        ITranscriptionApi api,
        IApplicationDbContext db,
        ICurrentUser currentUser,
        IDateTimeProvider clock,
        IDeviceFingerprint device,
        Activity.ActivityRecorder activity,
        IQuotaGate gate,
        IClientIpAddress? ip = null,
        PricingSettings? pricing = null)
    {
        _ip = ip;
        _pricing = pricing ?? new PricingSettings();
        _api = api;
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _device = device;
        _activity = activity;
        _gate = gate;
    }

    public async Task<Result<string>> Handle(SubmitLinkTranscriptionCommand request, CancellationToken ct)
    {
        var submitted = await SubmitAsync(request, ct);

        var log = _activity.Describe(
            TranscriptionLog.AccountOrigin, "link", request.Mode,
            linkUrl: SongLinks.TryExtract(request.Url, out var url) ? url : request.Url,
            key: request.Key, tempo: request.Tempo, timeSignature: request.TimeSignature,
            startSeconds: request.StartSeconds, endSeconds: request.EndSeconds);
        if (submitted.IsSuccess)
            await _activity.AcceptedAsync(submitted.Value, log, ct);
        else
            await _activity.RefusedAsync(log, submitted.Error, ct);

        return submitted;
    }

    private async Task<Result<string>> SubmitAsync(SubmitLinkTranscriptionCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return BillingErrors.NotAuthenticated;

        // Only the link goes on, not the words a share sheet wrapped around it.
        if (!SongLinks.TryExtract(request.Url, out var url))
            return TranscriptionErrors.InvalidLink;
        if (Math.Abs(request.KeyboardTranspose) > TranscribeOptions.MaxKeyboardTranspose)
            return TranscriptionErrors.InvalidKeyboardTranspose;
        if (!Meters.TryRead(request.TimeSignature, out var meter))
            return TranscriptionErrors.InvalidTimeSignature;
        if (request.Tempo is < TranscribeOptions.MinTempo or > TranscribeOptions.MaxTempo)
            return TranscriptionErrors.InvalidTempo;

        var key = SubmitTranscriptionCommandHandler.SanitiseKey(request.Key);
        if (key is not null && KeyParser.Parse(key).IsFailure)
            return TranscriptionErrors.InvalidKey;

        var fingerprint = _device.Current;
        var access = await ProStatus.ReadAsync(_db, _clock, userId, ct);
        var isPro = access.IsPro;

        // Held from the count to the recorded job, so parallel links from one account — or from one choir,
        // whose song pool its singers share — are counted one after another rather than all against the
        // same rows (see IQuotaGate).
        // A free account also holds its handset and its inbox, whose one preview every account on them shares.
        var mailbox = isPro ? null : await TrialUsage.MailboxOfAsync(_db, userId, ct);
        await using var lease = await _gate.AcquireAllAsync(
            access.GateKeys(userId).Concat(isPro
                ? []
                : [QuotaGateExtensions.DeviceKey(fingerprint), QuotaGateExtensions.MailboxKey(mailbox)]), ct);

        var paidByCredit = false;
        // A trial's linked song (FreeTrial): the whole song, as Pro has it, counted only when it comes out over the link
        // floor (a refused or failed link, or the store's preview standing in, costs nothing).
        var trial = false;
        var trialAddress = FreeTrial.HashAddress(_ip?.Current);
        Guid? choirPool = null;
        // Pay per song (PayPerSong): read once, so the gate and the row agree. Off, nothing below changes.
        var payPerSong = _pricing.PayPerSong;
        SongAccess? songAccess = null;
        if (isPro)
        {
            var pool = await SongGate.CheckAsync(_db, access, userId, _clock.UtcNow, ct);
            if (pool.IsFailure)
                return Result.Failure<string>(pool.Error);
            choirPool = pool.Value.ChoirId;
            if (payPerSong)
                songAccess = SongAccess.Whole;
        }
        else if (payPerSong)
        {
            // Pay per song: the whole song is read, as any take is; the month's first is its free part, the rest locked
            // (SubmitTranscriptionCommand reads the same allowance under the same lease). No preview, no bought one spent.
            if (fingerprint is null)
                return TranscriptionErrors.DeviceRequired;
            var take = await TrialUsage.ReadFreeTakeAsync(_db, userId, fingerprint, _clock.UtcNow, ct);
            if (take.Available)
                songAccess = SongAccess.FreePart;
            else if (take.LockedToday >= PayPerSong.LockedPerDay)
            {
                var zone = await _db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).FirstOrDefaultAsync(ct);
                return BillingErrors.LockedTakesLimit(take.NextLockedAtUtc ?? _clock.UtcNow + TrialUsage.LockedDay, zone);
            }
            else
                songAccess = SongAccess.Locked;
        }
        else
        {
            // The trial first, then a bought transcription, which pays for the whole song — the reason most people buy
            // one — and is used ahead of the free preview, which stays for later. Without either, the preview as before.
            var allowance = await AllowanceAsync(userId, fingerprint, trialAddress, ct);
            trial = allowance.TrialRemaining > 0;
            paidByCredit = !trial && allowance.BoughtRemaining > 0;
            if (!trial && !paidByCredit)
            {
                // The one preview is shared by every account on the handset; with none named, only the inbox could
                // be counted and each new account would get another (as for the free three, SubmitTranscriptionCommand).
                if (fingerprint is null)
                    return TranscriptionErrors.DeviceRequired;
                var used = await SongCredits.CountPreviewsUsedAsync(_db, userId, fingerprint, _clock.UtcNow, ct);
                if (used >= SongCredits.FreePreviews)
                    return BillingErrors.SongPreviewUsed;
            }
        }

        var partOnly = songAccess is SongAccess.FreePart or SongAccess.Locked;
        var maxSeconds = isPro || trial || paidByCredit || partOnly ? SongCredits.ProMaxSeconds : SongCredits.FreePreviewSeconds;
        var section = await SongSections.ChooseAsync(_api, url, request.StartSeconds, request.EndSeconds, maxSeconds, ct);
        if (section.IsFailure)
            return Result.Failure<string>(section.Error);

        // A fast-lane ad watched in the last minutes (FastLaneAds), as for an upload: read under the lease, spent with the job.
        var fastLane = isPro || trial ? null : await Ads.FastLaneAds.WaitingAsync(_db, userId, _clock.UtcNow, ct);

        var options = new TranscribeOptions
        {
            Mode = request.Mode,
            Key = key,
            Tempo = request.Tempo,
            TimeSignature = meter,
            Priority = isPro || trial || fastLane is not null ? TranscribePriority.High
                : songAccess == SongAccess.Locked ? TranscribePriority.Locked
                : TranscribePriority.Normal,
            MaxSeconds = maxSeconds,
            FreePartSeconds = partOnly ? PayPerSong.FreeSeconds : null,
            StartSeconds = section.Value.StartSeconds,
            EndSeconds = section.Value.EndSeconds,
            AudioPreview = request.AudioPreview,
            KeyboardTranspose = request.KeyboardTranspose,
            Instruments = request.Instruments
        };

        var submitted = await _api.SubmitLinkAsync(url, options, ct);
        if (submitted.IsFailure)
            return submitted;

        // Attributed before the id leaves the server, so the first poll can check ownership, and
        // stamped with whether it was a Pro job: the free preview count must not include songs a
        // subscriber ran before their plan lapsed, and a lapsed subscriber's past songs must not be
        // re-read as previews.
        var row = TranscriptionJob.RecordLink(submitted.Value, userId, _clock.UtcNow, fingerprint, isPro, paidByCredit, choirPool);
        if (trial)
            row.StartTrial(trialAddress);
        if (songAccess is { } stamp)
            row.StampAccess(stamp);
        _db.TranscriptionJobs.Add(row);
        fastLane?.MarkUsed(_clock.UtcNow);
        await _db.SaveChangesAsync(ct);

        return submitted;
    }

    private async Task<TrialAllowance> AllowanceAsync(Guid userId, string? fingerprint, string? trialAddress, CancellationToken ct)
    {
        var country = await _db.Users.Where(u => u.Id == userId).Select(u => u.Country).FirstOrDefaultAsync(ct);
        return await TrialUsage.ReadAsync(_db, userId, fingerprint, country, _clock.UtcNow, ct, trialAddress);
    }
}
