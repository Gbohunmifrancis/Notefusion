using System.Security.Cryptography;
using System.Text;
using System.Web;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Ads;

/// <summary>
/// Google's public keys that sign AdMob's rewarded-ad callbacks (<c>verifier-keys.json</c> on gstatic.com), by key id.
/// Null when the key is unknown or Google could not be reached: the callback is refused, and AdMob tries it again.
/// </summary>
public interface IAdMobVerifierKeys
{
    Task<string?> PemAsync(long keyId, CancellationToken ct);
}

/// <summary>One rewarded-ad callback, read once its signature checks out.</summary>
public sealed record AdMobReward(string AdUnit, string TransactionId, string? UserId, string? CustomData);

/// <summary>
/// AdMob's server-side verification callback (a GET to our URL when someone watched a rewarded ad to its end): its query
/// is signed by Google with ECDSA over SHA-256, the signed message being the query as sent, up to <c>&amp;signature=</c>,
/// and the signature and key id the last two parameters. Nothing in it is believed until the signature is checked.
/// </summary>
public static class AdMobRewardCallback
{
    private const string SignatureMark = "&signature=";
    private const string KeyIdMark = "&key_id=";

    /// <summary>The signed message, the signature (web-safe base64) and the key id; null when the query is not one.</summary>
    public static (string Message, string Signature, long KeyId)? Split(string? rawQuery)
    {
        var q = (rawQuery ?? string.Empty).TrimStart('?');
        var at = q.IndexOf(SignatureMark, StringComparison.Ordinal);
        if (at <= 0)
            return null;
        var rest = q[(at + SignatureMark.Length)..];
        var keyAt = rest.IndexOf(KeyIdMark, StringComparison.Ordinal);
        if (keyAt <= 0 || !long.TryParse(rest[(keyAt + KeyIdMark.Length)..], out var keyId))
            return null;
        return (q[..at], rest[..keyAt], keyId);
    }

    /// <summary>Whether <paramref name="signature"/> is Google's signature of <paramref name="message"/> under the key.</summary>
    public static bool Verify(string message, string signature, string pem)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            return key.VerifyData(
                Encoding.UTF8.GetBytes(message), FromWebSafeBase64(signature), HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The callback's fields, decoded; null without an ad unit or a transaction id.</summary>
    public static AdMobReward? Parse(string message)
    {
        var fields = HttpUtility.ParseQueryString(message);
        var unit = fields["ad_unit"];
        var transaction = fields["transaction_id"];
        if (string.IsNullOrWhiteSpace(unit) || string.IsNullOrWhiteSpace(transaction))
            return null;
        return new AdMobReward(unit.Trim(), transaction.Trim(), NullIfBlank(fields["user_id"]), NullIfBlank(fields["custom_data"]));
    }

    /// <summary>
    /// The number AdMob names an ad unit by in its callback: the part after the slash of <c>ca-app-pub-…/1234567890</c>.
    /// </summary>
    public static string? UnitNumber(string? unitId)
    {
        var id = unitId?.Trim();
        if (string.IsNullOrEmpty(id))
            return null;
        var slash = id.LastIndexOf('/');
        return slash >= 0 ? id[(slash + 1)..] : id;
    }

    private static byte[] FromWebSafeBase64(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(b.PadRight(b.Length + (4 - b.Length % 4) % 4, '='));
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// What a rewarded ad unlocks: the one sheet it was watched for (<c>job:{jobId}</c> or <c>sheet:{id}</c>, the phone's
/// <c>customData</c>), for good, as a trial's or a bought one's is (playback and Learn my part; on the job, its parts and
/// MIDI as well). At most <see cref="PerDay"/> an account in any 24 hours.
/// </summary>
public static class RewardedAds
{
    public const int PerDay = 5;

    public static (string Kind, string Id)? Target(string? customData)
    {
        var c = customData?.Trim();
        if (string.IsNullOrEmpty(c))
            return null;
        var colon = c.IndexOf(':');
        if (colon <= 0 || colon == c.Length - 1)
            return null;
        var kind = c[..colon];
        return kind is "job" or "sheet" ? (kind, c[(colon + 1)..]) : null;
    }
}

/// <summary>What became of a callback: granted, already seen (AdMob sending it again), or kept without an unlock.</summary>
public enum RewardOutcome
{
    Granted,
    AlreadyRecorded,
    NotGranted,
}

/// <summary>AdMob's rewarded-ad callback, its raw query as sent (the signature covers the bytes as they came).</summary>
public sealed record GrantRewardedAdCommand(string? RawQuery) : IRequest<Result<RewardOutcome>>;

public sealed class GrantRewardedAdCommandHandler : IRequestHandler<GrantRewardedAdCommand, Result<RewardOutcome>>
{
    private static readonly Error BadSignature = Error.Forbidden("ADS_REWARD_UNVERIFIED", "The reward could not be verified.");

    private readonly IApplicationDbContext _db;
    private readonly IAdMobVerifierKeys _keys;
    private readonly AdsSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<GrantRewardedAdCommandHandler> _logger;

    public GrantRewardedAdCommandHandler(
        IApplicationDbContext db, IAdMobVerifierKeys keys, AdsSettings settings, IDateTimeProvider clock,
        ILogger<GrantRewardedAdCommandHandler> logger)
    {
        _db = db;
        _keys = keys;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    public async Task<Result<RewardOutcome>> Handle(GrantRewardedAdCommand request, CancellationToken ct)
    {
        if (AdMobRewardCallback.Split(request.RawQuery) is not { } signed)
            return BadSignature;
        var pem = await _keys.PemAsync(signed.KeyId, ct);
        if (pem is null || !AdMobRewardCallback.Verify(signed.Message, signed.Signature, pem))
            return BadSignature;
        if (AdMobRewardCallback.Parse(signed.Message) is not { } reward)
            return Result.Success(RewardOutcome.NotGranted);

        // AdMob's own test from its console carries no user: answered 200, nothing kept.
        if (!Guid.TryParse(reward.UserId, out var userId))
            return Result.Success(RewardOutcome.NotGranted);
        // Only our rewarded unit's rewards count.
        if (AdMobRewardCallback.UnitNumber(_settings.AndroidRewardedUnitId) is not { } unit || unit != reward.AdUnit)
        {
            _logger.LogWarning("A rewarded-ad callback for ad unit {Unit}, not ours, was refused.", reward.AdUnit);
            return Result.Success(RewardOutcome.NotGranted);
        }

        if (await _db.RewardedAdGrants.AnyAsync(g => g.TransactionId == reward.TransactionId, ct))
            return Result.Success(RewardOutcome.AlreadyRecorded);
        if (!await _db.Users.AnyAsync(u => u.Id == userId, ct))
            return Result.Success(RewardOutcome.NotGranted);

        var now = _clock.UtcNow;
        var since = now.AddHours(-24);
        var granted = await _db.RewardedAdGrants.CountAsync(g => g.UserId == userId && g.Granted && g.CreatedAtUtc >= since, ct)
                      < RewardedAds.PerDay
                      && await UnlockAsync(userId, RewardedAds.Target(reward.CustomData), now, ct);

        _db.RewardedAdGrants.Add(RewardedAdGrant.Record(userId, reward.TransactionId, reward.CustomData ?? string.Empty, granted, now));
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same callback, sent twice at once: the first one's row stands.
            return Result.Success(RewardOutcome.AlreadyRecorded);
        }
        return Result.Success(granted ? RewardOutcome.Granted : RewardOutcome.NotGranted);
    }

    /// <summary>Unlocks the account's own sheet and the job it came from (either one named); false when neither is theirs.</summary>
    private async Task<bool> UnlockAsync(Guid userId, (string Kind, string Id)? target, DateTime now, CancellationToken ct)
    {
        if (target is not { } t)
            return false;
        TranscriptionJob? job = null;
        Transcription? sheet = null;
        if (t.Kind == "job")
        {
            job = await _db.TranscriptionJobs.FirstOrDefaultAsync(j => j.UserId == userId && j.JobId == t.Id, ct);
            if (job is not null)
                sheet = await _db.Transcriptions.FirstOrDefaultAsync(s => s.UserId == userId && s.SourceJobId == job.JobId, ct);
        }
        else if (Guid.TryParse(t.Id, out var sheetId))
        {
            sheet = await _db.Transcriptions.FirstOrDefaultAsync(s => s.UserId == userId && s.Id == sheetId, ct);
            if (sheet?.SourceJobId is { } jobId)
                job = await _db.TranscriptionJobs.FirstOrDefaultAsync(j => j.UserId == userId && j.JobId == jobId, ct);
        }
        if (job is null && sheet is null)
            return false;
        job?.UnlockByReward(now);
        sheet?.Unlock();
        return true;
    }
}
