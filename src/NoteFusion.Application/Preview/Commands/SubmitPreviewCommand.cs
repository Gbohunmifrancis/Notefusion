using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Preview.Commands;

/// <summary>
/// An anonymous thirty-second preview of a recording or file, from the website, with no account.
/// Throttled per browser and per address; the worker transcribes only the head of the clip.
/// </summary>
/// <param name="Separate">A whole song with instruments behind the voice: isolate the vocal first (see <see cref="TranscribeOptions.Separate"/>).</param>
/// <param name="Mode">What was recorded: a tune, a choir, a keyboard playing chords (see <see cref="TranscriptionMode"/>).</param>
/// <param name="KeyboardTranspose">The player's keyboard transpose setting. See <see cref="TranscribeOptions.KeyboardTranspose"/>.</param>
public sealed record SubmitPreviewCommand(
    Stream Audio,
    string FileName,
    bool Separate = false,
    bool AudioPreview = true,
    TranscriptionMode Mode = TranscriptionMode.Melody,
    int KeyboardTranspose = 0,
    /// <summary>The upload's media type as the browser declared it; for the activity log only.</summary>
    string? ContentType = null,
    /// <summary>The upload's size in bytes; for the activity log only.</summary>
    long? SizeBytes = null,
    /// <summary>The meter the visitor named, one of <see cref="Meters.Supported"/>; null leaves it to the worker.</summary>
    string? TimeSignature = null) : IRequest<Result<string>>;

/// <summary>The same preview for a song behind a YouTube, Spotify or Apple Music link.</summary>
/// <param name="KeyboardTranspose">The player's keyboard transpose setting. See <see cref="TranscribeOptions.KeyboardTranspose"/>.</param>
/// <param name="StartSeconds">Where in the song to start, in seconds; null is the start. See <see cref="TranscribeOptions.StartSeconds"/>.</param>
/// <param name="EndSeconds">Where in the song to stop, in seconds; null runs to the thirty seconds. See <see cref="TranscribeOptions.EndSeconds"/>.</param>
/// <param name="TimeSignature">The meter the visitor named, one of <see cref="Meters.Supported"/>; null leaves it to the worker.</param>
public sealed record SubmitPreviewLinkCommand(
    string Url, bool AudioPreview = true, int KeyboardTranspose = 0, double? StartSeconds = null, double? EndSeconds = null,
    string? TimeSignature = null) : IRequest<Result<string>>;

internal static class PreviewThrottle
{
    /// <summary>
    /// Refuses a preview the visitor has no claim to: a browser that sent no id (the website always sends
    /// one, so this is a script), one that has had its preview (one that failed — a link YouTube refused, a
    /// recording with no notes — was not had, so it can be tried again; one still running holds it), one an
    /// account has already transcribed on (signing out is not a way back to free use), or an address past its
    /// day's ceiling, which every attempt counts towards. A visitor with a claim is still asked to wait
    /// (<see cref="TranscriptionErrors.PreviewBusy"/>) while <see cref="PreviewLimits.MaxInFlight"/> previews, or
    /// <see cref="PreviewLimits.MaxInFlightPerAddress"/> from their address, are waiting or running.
    /// </summary>
    public static async Task<Error?> CheckAsync(
        IApplicationDbContext db, string? device, string? ip, DateTime utcNow, CancellationToken ct)
    {
        if (device is null)
            return TranscriptionErrors.PreviewLimitReached;
        if (await db.PreviewJobs.CountAsync(
                p => p.DeviceFingerprint == device && (p.CompletedAtUtc == null || p.Succeeded), ct) >= PreviewLimits.PerDevice)
            return TranscriptionErrors.PreviewLimitReached;
        if (await db.TranscriptionJobs.AnyAsync(j => j.DeviceFingerprint == device, ct))
            return TranscriptionErrors.PreviewLimitReached;
        if (ip is not null)
        {
            var since = utcNow.AddDays(-1);
            var used = await db.PreviewJobs.CountAsync(p => p.Ip == ip && p.CreatedAtUtc >= since, ct);
            if (used >= PreviewLimits.PerAddressPerDay) return TranscriptionErrors.PreviewLimitReached;
        }

        // Entitled to one, but visitors' previews are capped together and per address so they never crowd the
        // accounts' jobs out. (Counted outside any lock shared between visitors: two arriving at the same instant
        // can both pass at the last place, which the cap can bear and a queue of visitors behind one lock could not.)
        var inFlightSince = utcNow - PreviewLimits.InFlightFor;
        var inFlight = db.PreviewJobs.Where(p => p.CompletedAtUtc == null && p.CreatedAtUtc >= inFlightSince);
        if (ip is not null && await inFlight.CountAsync(p => p.Ip == ip, ct) >= PreviewLimits.MaxInFlightPerAddress)
            return TranscriptionErrors.PreviewBusy;
        if (await inFlight.CountAsync(ct) >= PreviewLimits.MaxInFlight)
            return TranscriptionErrors.PreviewBusy;
        return null;
    }

    /// <summary>
    /// What the worker is asked for: the head of the clip, in the visitors' lane. Pay per song (<paramref name="hidden"/>):
    /// read whole, as an account's take is, with its free part cut beside it, as the sheet waits for the account that
    /// claims it (<see cref="PreviewJob.HiddenUntilClaimed"/>).
    /// </summary>
    public static TranscribeOptions Options(bool hidden) => hidden
        ? new()
        {
            MaxSeconds = SongCredits.ProMaxSeconds,
            FreePartSeconds = PayPerSong.FreeSeconds,
            Priority = TranscribePriority.Preview
        }
        : new() { MaxSeconds = PreviewLimits.Seconds, Priority = TranscribePriority.Preview };

    /// <summary>
    /// Locks the browser and the address for the length of one preview submit, from the check to the
    /// recorded <see cref="PreviewJob"/> row, so parallel requests cannot all pass the count before any
    /// of them is recorded (see <see cref="IQuotaGate"/>). Both keys, in a fixed order: one browser
    /// cycling addresses and one address cycling browsers are each serialised.
    /// </summary>
    public static Task<IAsyncDisposable> LockAsync(IQuotaGate gate, string? device, string? ip, CancellationToken ct)
        => gate.AcquireAllAsync(
            [device is null ? null : "device:" + device, ip is null ? null : "ip:" + ip], ct);
}

public sealed class SubmitPreviewCommandHandler : IRequestHandler<SubmitPreviewCommand, Result<string>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IDeviceFingerprint _device;
    private readonly IClientIpAddress _ip;
    private readonly Activity.ActivityRecorder _activity;
    private readonly IQuotaGate _gate;
    private readonly bool _hidden;

    public SubmitPreviewCommandHandler(
        ITranscriptionApi api, IApplicationDbContext db, IDateTimeProvider clock, IDeviceFingerprint device, IClientIpAddress ip,
        Activity.ActivityRecorder activity, IQuotaGate gate, PricingSettings? pricing = null)
    {
        _hidden = (pricing ?? new PricingSettings()).PayPerSong;
        _api = api;
        _db = db;
        _clock = clock;
        _device = device;
        _ip = ip;
        _activity = activity;
        _gate = gate;
    }

    public async Task<Result<string>> Handle(SubmitPreviewCommand request, CancellationToken cancellationToken)
    {
        var submitted = await SubmitAsync(request, cancellationToken);

        var log = _activity.Describe(
            TranscriptionLog.PreviewOrigin, request.Separate ? "song" : "upload", request.Mode,
            request.FileName, request.ContentType, request.SizeBytes, timeSignature: request.TimeSignature);
        if (submitted.IsSuccess)
            await _activity.AcceptedAsync(submitted.Value, log, cancellationToken);
        else
            await _activity.RefusedAsync(log, submitted.Error, cancellationToken);

        return submitted;
    }

    private async Task<Result<string>> SubmitAsync(SubmitPreviewCommand request, CancellationToken cancellationToken)
    {
        if (Math.Abs(request.KeyboardTranspose) > TranscribeOptions.MaxKeyboardTranspose)
            return TranscriptionErrors.InvalidKeyboardTranspose;
        if (!Meters.TryRead(request.TimeSignature, out var meter))
            return TranscriptionErrors.InvalidTimeSignature;

        var device = _device.Current;
        var ip = NetworkAddress.Subscriber(_ip.Current); // an IPv6 /64 is one visitor, not 2^64
        await using var lease = await PreviewThrottle.LockAsync(_gate, device, ip, cancellationToken);
        if (await PreviewThrottle.CheckAsync(_db, device, ip, _clock.UtcNow, cancellationToken) is { } refused)
            return refused;

        var options = PreviewThrottle.Options(_hidden) with
        {
            Mode = request.Mode,
            Separate = request.Separate,
            AudioPreview = request.AudioPreview,
            KeyboardTranspose = request.KeyboardTranspose,
            TimeSignature = meter
        };
        var submitted = await _api.SubmitAsync(request.Audio, request.FileName, options, cancellationToken);
        if (submitted.IsFailure)
            return submitted;

        _db.PreviewJobs.Add(PreviewJob.Record(submitted.Value, "upload", device, ip, _clock.UtcNow, _hidden));
        await _db.SaveChangesAsync(cancellationToken);
        return submitted;
    }
}

public sealed class SubmitPreviewLinkCommandHandler : IRequestHandler<SubmitPreviewLinkCommand, Result<string>>
{
    private readonly ITranscriptionApi _api;
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IDeviceFingerprint _device;
    private readonly IClientIpAddress _ip;
    private readonly Activity.ActivityRecorder _activity;
    private readonly IQuotaGate _gate;
    private readonly bool _hidden;

    public SubmitPreviewLinkCommandHandler(
        ITranscriptionApi api, IApplicationDbContext db, IDateTimeProvider clock, IDeviceFingerprint device, IClientIpAddress ip,
        Activity.ActivityRecorder activity, IQuotaGate gate, PricingSettings? pricing = null)
    {
        _hidden = (pricing ?? new PricingSettings()).PayPerSong;
        _api = api;
        _db = db;
        _clock = clock;
        _device = device;
        _ip = ip;
        _activity = activity;
        _gate = gate;
    }

    public async Task<Result<string>> Handle(SubmitPreviewLinkCommand request, CancellationToken cancellationToken)
    {
        var submitted = await SubmitAsync(request, cancellationToken);

        var log = _activity.Describe(
            TranscriptionLog.PreviewOrigin, "link", TranscriptionMode.Melody,
            linkUrl: SongLinks.TryExtract(request.Url, out var url) ? url : request.Url,
            timeSignature: request.TimeSignature, startSeconds: request.StartSeconds, endSeconds: request.EndSeconds);
        if (submitted.IsSuccess)
            await _activity.AcceptedAsync(submitted.Value, log, cancellationToken);
        else
            await _activity.RefusedAsync(log, submitted.Error, cancellationToken);

        return submitted;
    }

    private async Task<Result<string>> SubmitAsync(SubmitPreviewLinkCommand request, CancellationToken cancellationToken)
    {
        // Only the link goes on, not the words a share sheet wrapped around it.
        if (!SongLinks.TryExtract(request.Url, out var url))
            return TranscriptionErrors.InvalidLink;
        if (Math.Abs(request.KeyboardTranspose) > TranscribeOptions.MaxKeyboardTranspose)
            return TranscriptionErrors.InvalidKeyboardTranspose;
        if (!Meters.TryRead(request.TimeSignature, out var meter))
            return TranscriptionErrors.InvalidTimeSignature;

        var device = _device.Current;
        var ip = NetworkAddress.Subscriber(_ip.Current); // an IPv6 /64 is one visitor, not 2^64
        await using var lease = await PreviewThrottle.LockAsync(_gate, device, ip, cancellationToken);
        if (await PreviewThrottle.CheckAsync(_db, device, ip, _clock.UtcNow, cancellationToken) is { } refused)
            return refused;

        var section = await SongSections.ChooseAsync(
            _api, url, request.StartSeconds, request.EndSeconds, _hidden ? SongCredits.ProMaxSeconds : PreviewLimits.Seconds, cancellationToken);
        if (section.IsFailure)
            return Result.Failure<string>(section.Error);

        var options = PreviewThrottle.Options(_hidden) with
        {
            AudioPreview = request.AudioPreview,
            KeyboardTranspose = request.KeyboardTranspose,
            TimeSignature = meter,
            StartSeconds = section.Value.StartSeconds,
            EndSeconds = section.Value.EndSeconds
        };
        var submitted = await _api.SubmitLinkAsync(url, options, cancellationToken);
        if (submitted.IsFailure)
            return submitted;

        _db.PreviewJobs.Add(PreviewJob.Record(submitted.Value, "link", device, ip, _clock.UtcNow, _hidden));
        await _db.SaveChangesAsync(cancellationToken);
        return submitted;
    }
}
