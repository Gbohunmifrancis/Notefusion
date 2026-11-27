using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Common;

/// <summary>
/// The trial: every account's first <see cref="Transcriptions"/> transcriptions run with everything Pro has (a linked
/// song, the voice isolated, six minutes, the fast lane, playback, Learn my part, parts), and only the ones that came out
/// well count. After them a free account has <see cref="FreeTier.TrialGenerations"/> a week, the sheet alone.
/// </summary>
/// <remarks>
/// <para>
/// Counted ever, not weekly, and per account, per inbox (<see cref="TrialUsage.MailboxAccountsAsync"/>) and per device,
/// like the free week: a second account on the same phone or the same inbox has no trial of its own. And per network
/// address, hashed: once <see cref="PerAddress"/> other accounts have started a trial from an address in
/// <see cref="AddressWindow"/>, a new one there starts on the free week instead (a household or a choir on one Wi-Fi
/// is a few accounts; a farm is more).
/// </para>
/// <para>
/// What counts: a job that finished with its accuracy at or over <see cref="MinConfidence"/> (a linked song: over
/// <see cref="MinLinkConfidence"/>, as most failed links are YouTube refusing the download, not the song). A failed one
/// costs nothing, as ever; one under the floor is handed over free too (<see cref="TranscriptionJob.WaiveLowAccuracy"/>),
/// at most <see cref="LowAccuracyPasses"/> times per account, inbox and device, ever, so a noisy recording cannot be
/// leaned on. The same floor forgives the free week's one.
/// </para>
/// </remarks>
public static class FreeTrial
{
    /// <summary>Transcriptions with everything Pro has, at the start, that came out well.</summary>
    public const int Transcriptions = 1;

    /// <summary>Under this accuracy (the sheet's overall confidence) a finished transcription costs nothing.</summary>
    public const double MinConfidence = 0.30;

    /// <summary>A linked song counts only over this accuracy.</summary>
    public const double MinLinkConfidence = 0.50;

    /// <summary>How many transcriptions under the floor are handed over free, ever, per account, inbox and device.</summary>
    public const int LowAccuracyPasses = 3;

    /// <summary>Other accounts that may start a trial from one network address within <see cref="AddressWindow"/>.</summary>
    public const int PerAddress = 3;

    public static readonly TimeSpan AddressWindow = TimeSpan.FromDays(30);

    /// <summary>
    /// The address as kept on a trial job: its SHA-256 (hex, 64), never the address itself. Null when there is none.
    /// </summary>
    public static string? HashAddress(string? address)
    {
        var a = address?.Trim();
        if (string.IsNullOrEmpty(a))
            return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("nf-trial:" + a))).ToLowerInvariant();
    }

    /// <summary>
    /// Trial transcriptions <paramref name="userId"/> (or any account on its inbox, or <paramref name="deviceFingerprint"/>
    /// under any account) has spent, ever, plus those still running within <see cref="TrialUsage.HeldFor"/>: a running
    /// one holds its place until it settles, so several started at once cannot all be trials. A website preview that
    /// came out, claimed by one of the accounts or made on the device, is one of them.
    /// </summary>
    public static async Task<int> CountUsedAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> accounts, string? deviceFingerprint, DateTime utcNow,
        CancellationToken ct = default)
    {
        var since = utcNow - TrialUsage.HeldFor;
        var held = db.TranscriptionJobs.Where(
            j => j.IsTrial
                 && (j.TrialConsumedAtUtc != null
                     || (j.SettledAtUtc == null && j.LowAccuracyWaivedAtUtc == null && j.CreatedAtUtc >= since)));
        var jobs = deviceFingerprint is null
            ? await held.CountAsync(j => accounts.Contains(j.UserId), ct)
            : await held.CountAsync(j => accounts.Contains(j.UserId) || j.DeviceFingerprint == deviceFingerprint, ct);

        // The website's free preview is the trial too: one that came out, claimed by one of these accounts at sign-up
        // or made on this device, leaves none.
        var previews = db.PreviewJobs.Where(p => p.Succeeded);
        var preview = deviceFingerprint is null
            ? await previews.AnyAsync(p => p.ClaimedByUserId != null && accounts.Contains(p.ClaimedByUserId.Value), ct)
            : await previews.AnyAsync(
                p => (p.ClaimedByUserId != null && accounts.Contains(p.ClaimedByUserId.Value)) || p.DeviceFingerprint == deviceFingerprint, ct);
        return jobs + (preview ? 1 : 0);
    }

    /// <summary>
    /// True when <see cref="PerAddress"/> or more other accounts (none on this inbox) started a trial from the address
    /// hashed as <paramref name="addressHash"/> within <see cref="AddressWindow"/>. False without an address.
    /// </summary>
    public static async Task<bool> AddressSpentAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> accounts, string? addressHash, DateTime utcNow,
        CancellationToken ct = default)
    {
        if (addressHash is null)
            return false;
        var since = utcNow - AddressWindow;
        var others = await db.TranscriptionJobs
            .Where(j => j.IsTrial && j.TrialAddress == addressHash && j.CreatedAtUtc >= since && !accounts.Contains(j.UserId))
            .Select(j => j.UserId)
            .Distinct()
            .CountAsync(ct);
        return others >= PerAddress;
    }

    /// <summary>What is left of the trial for this account on this device and address (0 when the address is spent).</summary>
    public static async Task<int> RemainingAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> accounts, string? deviceFingerprint, string? addressHash,
        DateTime utcNow, CancellationToken ct = default)
    {
        var used = await CountUsedAsync(db, accounts, deviceFingerprint, utcNow, ct);
        if (used >= Transcriptions)
            return 0;
        return await AddressSpentAsync(db, accounts, addressHash, utcNow, ct) ? 0 : Transcriptions - used;
    }

    /// <summary>
    /// Whether a finished free job (a trial's or the free week's) came out too unsure of itself to count: its accuracy
    /// under <see cref="MinConfidence"/>, or not over <see cref="MinLinkConfidence"/> for a linked song.
    /// </summary>
    public static bool TooUnsure(TranscriptionJob job, TranscriptionResultDto result)
        => job.Kind == TranscriptionJobKind.Link
            ? result.OverallConfidence <= MinLinkConfidence
            : result.OverallConfidence < MinConfidence;

    /// <summary>
    /// Low-accuracy passes already used by the job's account (or any account on its inbox, or its device), ever.
    /// </summary>
    public static async Task<int> CountPassesUsedAsync(IApplicationDbContext db, TranscriptionJob job, CancellationToken ct = default)
    {
        var accounts = await TrialUsage.MailboxAccountsAsync(db, job.UserId, ct);
        var waived = db.TranscriptionJobs.Where(j => j.LowAccuracyWaivedAtUtc != null && j.Id != job.Id);
        var fingerprint = job.DeviceFingerprint;
        return fingerprint is null
            ? await waived.CountAsync(j => accounts.Contains(j.UserId), ct)
            : await waived.CountAsync(j => accounts.Contains(j.UserId) || j.DeviceFingerprint == fingerprint, ct);
    }
}
