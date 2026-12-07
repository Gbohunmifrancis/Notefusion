using System.Security.Cryptography;
using System.Text;
using System.Web;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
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

    /// <summary>
    /// Whether <paramref name="signature"/> is Google's signature of the callback's query: Google signs it percent-decoded
    /// (its own verifier reads <c>java.net.URI.getQuery()</c>), so <c>custom_data=sheet%3A…</c> is signed as <c>sheet:…</c>.
    /// The query as it travelled is tried too. A real reward carries an escaped <c>:</c> in its custom data, so checking
    /// the raw query alone refused every one while AdMob's own test, with nothing escaped, passed.
    /// </summary>
    public static bool VerifyQuery(string message, string signature, string pem)
    {
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(message);
        }
        catch (UriFormatException)
        {
            decoded = message;
        }
        return Verify(decoded, signature, pem) || (decoded != message && Verify(message, signature, pem));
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
/// What a rewarded ad buys, named by the phone's <c>customData</c>: the one sheet it was watched for (<c>job:{jobId}</c> or
/// <c>sheet:{id}</c>), unlocked for good as a trial's or a bought one's is (playback and Learn my part; on the job, its parts
/// and MIDI as well); a practice heart back (<c>hearts</c>, <see cref="PracticeHearts.HeartsTarget"/>); or a good take's XP
/// doubled (<c>xp:{sessionId}</c>); or the fast lane for the next transcription sent (<c>fast</c>, <see cref="FastLaneAds"/>),
/// or for the account's own job already waiting in line (<c>lane:{jobId}</c>, the rewarded interstitial's: the worker moves it),
/// never for Pro, already in it; the two fast lanes share one cap. Each kind has its own cap in any 24 hours, so one never uses up another:
/// <see cref="PerDay"/> unlocks, <see cref="PracticeRules.HeartAdsPerDay"/> hearts, <see cref="PracticeRules.DoubleXpAdsPerDay"/>
/// doubles, <see cref="FastLaneAdsPerDay"/> fast lanes.
/// </summary>
public static class RewardedAds
{
    /// <summary>Sheet unlocks an account may have in any 24 hours.</summary>
    public const int PerDay = 5;

    /// <summary>Fast-lane ads an account may have in any 24 hours.</summary>
    public const int FastLaneAdsPerDay = 3;

    public const string HeartsKind = "hearts";
    public const string DoubleXpKind = "xp";
    public const string FastLaneKind = "fast";
    public const string LaneKind = "lane";

    /// <summary>Whether a grant row's target is a fast lane of either kind (<c>fast</c>, or <c>lane:{jobId}</c>), counted as one cap.</summary>
    public static bool IsFastLane(string target) => target == FastLaneKind || target.StartsWith(LaneKind + ":");

    /// <summary>
    /// The kind and id <paramref name="customData"/> names: <c>("job", id)</c>, <c>("sheet", id)</c>, <c>("hearts", "")</c>,
    /// <c>("xp", sessionId)</c> (the session id as a lowercase guid) or <c>("fast", "")</c>; null for anything else.
    /// </summary>
    public static (string Kind, string Id)? Target(string? customData)
    {
        var c = customData?.Trim();
        if (string.IsNullOrEmpty(c))
            return null;
        if (c == PracticeHearts.HeartsTarget)
            return (HeartsKind, string.Empty);
        if (c == FastLaneKind)
            return (FastLaneKind, string.Empty);
        var colon = c.IndexOf(':');
        if (colon <= 0 || colon == c.Length - 1)
            return null;
        var kind = c[..colon];
        var id = c[(colon + 1)..];
        return kind switch
        {
            "job" or "sheet" or LaneKind => (kind, id),
            DoubleXpKind when Guid.TryParse(id, out var session) => (DoubleXpKind, session.ToString()),
            _ => null,
        };
    }

    /// <summary>The target a grant row keeps: <c>hearts</c> and <c>xp:{sessionId}</c> written one way, so the readers can match them.</summary>
    public static string Stored((string Kind, string Id) target, string customData) => target.Kind switch
    {
        HeartsKind => PracticeHearts.HeartsTarget,
        DoubleXpKind => PracticeHearts.DoubleXpTargetPrefix + target.Id,
        FastLaneKind => FastLaneKind,
        _ => customData,
    };

    /// <summary>The account's granted rewards in the 24 hours to <paramref name="now"/>, the window every kind's cap counts.</summary>
    public static IQueryable<RewardedAdGrant> GrantedSince(IApplicationDbContext db, Guid userId, DateTime now)
    {
        var since = now.AddHours(-24);
        return db.RewardedAdGrants.Where(g => g.UserId == userId && g.Granted && g.CreatedAtUtc >= since);
    }

    /// <summary>The cap a kind's grants are held to in any 24 hours.</summary>
    public static int CapFor(string kind) => kind switch
    {
        HeartsKind => PracticeRules.HeartAdsPerDay,
        DoubleXpKind => PracticeRules.DoubleXpAdsPerDay,
        FastLaneKind or LaneKind => FastLaneAdsPerDay,
        _ => PerDay,
    };
}

/// <summary>
/// The fast lane a rewarded ad buys (<c>fast</c>): the next transcription the account sends within <see cref="UsableFor"/>
/// of the grant, an upload, a mic take or a linked song, goes in Pro's lane (<see cref="Transcriptions.Dtos.TranscribePriority.High"/>), once.
/// Read under the submit's quota-gate lease and spent in the same save as the job, so two sends never share one; a send
/// already fast (Pro, a trial) leaves it be, and previews and the studio never look.
/// </summary>
public static class FastLaneAds
{
    /// <summary>How long after the ad its grant waits for a send.</summary>
    public static readonly TimeSpan UsableFor = TimeSpan.FromMinutes(10);

    /// <summary>The newest granted, unused fast-lane grant made in the last <see cref="UsableFor"/>; null when none waits.</summary>
    public static Task<RewardedAdGrant?> WaitingAsync(IApplicationDbContext db, Guid userId, DateTime now, CancellationToken ct)
    {
        var since = now - UsableFor;
        return db.RewardedAdGrants
            .Where(g => g.UserId == userId && g.Granted && g.Target == RewardedAds.FastLaneKind && g.UsedAtUtc == null
                        && g.CreatedAtUtc >= since)
            .OrderByDescending(g => g.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Fast-lane ads the account may still have in the 24 hours to <paramref name="now"/>.</summary>
    public static async Task<int> LeftAsync(IApplicationDbContext db, Guid userId, DateTime now, CancellationToken ct)
    {
        var used = await RewardedAds.GrantedSince(db, userId, now)
            .CountAsync(g => g.Target == RewardedAds.FastLaneKind || g.Target.StartsWith(RewardedAds.LaneKind + ":"), ct);
        return Math.Max(0, RewardedAds.FastLaneAdsPerDay - used);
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
    private readonly ITranscriptionApi? _worker;
    private readonly ILogger<GrantRewardedAdCommandHandler> _logger;

    public GrantRewardedAdCommandHandler(
        IApplicationDbContext db, IAdMobVerifierKeys keys, AdsSettings settings, IDateTimeProvider clock,
        ILogger<GrantRewardedAdCommandHandler> logger, ITranscriptionApi? worker = null)
    {
        _db = db;
        _keys = keys;
        _settings = settings;
        _clock = clock;
        _worker = worker;
        _logger = logger;
    }

    public async Task<Result<RewardOutcome>> Handle(GrantRewardedAdCommand request, CancellationToken ct)
    {
        // Every callback says what became of it in one log line ("AdMob reward callback: …"): a reward that never
        // reaches the sheet can then be told apart from one AdMob never sent. No user, sheet or job id is logged.
        if (AdMobRewardCallback.Split(request.RawQuery) is not { } signed)
        {
            _logger.LogWarning("AdMob reward callback: refused, no signature in the query ({Length} characters).", request.RawQuery?.Length ?? 0);
            return BadSignature;
        }
        var pem = await _keys.PemAsync(signed.KeyId, ct);
        if (pem is null)
        {
            _logger.LogWarning("AdMob reward callback: refused, Google's key {KeyId} could not be had.", signed.KeyId);
            return BadSignature;
        }
        if (!AdMobRewardCallback.VerifyQuery(signed.Message, signed.Signature, pem))
        {
            _logger.LogWarning("AdMob reward callback: refused, the signature did not verify under key {KeyId}.", signed.KeyId);
            return BadSignature;
        }
        if (AdMobRewardCallback.Parse(signed.Message) is not { } reward)
        {
            _logger.LogWarning("AdMob reward callback: verified but without an ad unit or a transaction id.");
            return Result.Success(RewardOutcome.NotGranted);
        }

        // AdMob's own test from its console carries no user: answered 200, nothing kept.
        if (!Guid.TryParse(reward.UserId, out var userId))
        {
            _logger.LogInformation("AdMob reward callback: verified, ad unit {Unit}, no user (AdMob's own test).", reward.AdUnit);
            return Result.Success(RewardOutcome.NotGranted);
        }
        // Only our rewarded units' rewards count: the sheet unlock's, Practice's, the fast lane's and the rewarded interstitial's.
        if (!OurUnit(reward.AdUnit))
        {
            _logger.LogWarning("AdMob reward callback: refused, ad unit {Unit} is not one of ours.", reward.AdUnit);
            return Result.Success(RewardOutcome.NotGranted);
        }

        if (await _db.RewardedAdGrants.AnyAsync(g => g.TransactionId == reward.TransactionId, ct))
        {
            _logger.LogInformation("AdMob reward callback: verified, ad unit {Unit}, already recorded.", reward.AdUnit);
            return Result.Success(RewardOutcome.AlreadyRecorded);
        }
        if (!await _db.Users.AnyAsync(u => u.Id == userId, ct))
        {
            _logger.LogWarning("AdMob reward callback: verified, ad unit {Unit}, but no such account.", reward.AdUnit);
            return Result.Success(RewardOutcome.NotGranted);
        }

        var now = _clock.UtcNow;
        var target = RewardedAds.Target(reward.CustomData);
        var granted = target is { } t
                      && await UnderCapAsync(userId, t.Kind, now, ct)
                      && t.Kind switch
                      {
                          RewardedAds.HeartsKind => await HeartMissingAsync(userId, now, ct),
                          RewardedAds.DoubleXpKind => await DoublesAsync(userId, t.Id, ct),
                          // Pro (a choir seat too) is in the fast lane already: the ad buys nothing.
                          RewardedAds.FastLaneKind => !await ProStatus.IsProAsync(_db, _clock, userId, ct),
                          RewardedAds.LaneKind => await PromoteAsync(userId, t.Id, ct),
                          _ => await UnlockAsync(userId, t, now, ct),
                      };

        // A row either way: the transaction is used, granted or not (a heart ad at full, a cap reached).
        var stored = target is { } named ? RewardedAds.Stored(named, reward.CustomData ?? string.Empty) : reward.CustomData ?? string.Empty;
        _db.RewardedAdGrants.Add(RewardedAdGrant.Record(userId, reward.TransactionId, stored, granted, now));
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same callback, sent twice at once: the first one's row stands.
            return Result.Success(RewardOutcome.AlreadyRecorded);
        }
        _logger.LogInformation("AdMob reward callback: verified, ad unit {Unit}, for {Kind}: {Outcome}.",
            reward.AdUnit, target?.Kind ?? "nothing named", granted ? "granted" : "not granted");
        return Result.Success(granted ? RewardOutcome.Granted : RewardOutcome.NotGranted);
    }

    private bool OurUnit(string adUnit)
        => new[]
            {
                _settings.AndroidRewardedUnitId, _settings.AndroidPracticeRewardedUnitId, _settings.AndroidFastLaneRewardedUnitId,
                _settings.AndroidRewardedInterstitialUnitId,
            }
            .Select(AdMobRewardCallback.UnitNumber)
            .Any(n => n is not null && n == adUnit);

    /// <summary>Whether the account's granted rewards of this kind in the last 24 hours are under the kind's cap.</summary>
    private async Task<bool> UnderCapAsync(Guid userId, string kind, DateTime now, CancellationToken ct)
    {
        var grants = RewardedAds.GrantedSince(_db, userId, now);
        grants = kind switch
        {
            RewardedAds.HeartsKind => grants.Where(g => g.Target == PracticeHearts.HeartsTarget),
            RewardedAds.DoubleXpKind => grants.Where(g => g.Target.StartsWith(PracticeHearts.DoubleXpTargetPrefix)),
            RewardedAds.FastLaneKind or RewardedAds.LaneKind => grants.Where(g => g.Target == RewardedAds.FastLaneKind
                                                                                  || g.Target.StartsWith(RewardedAds.LaneKind + ":")),
            _ => grants.Where(g => g.Target.StartsWith("job:") || g.Target.StartsWith("sheet:")),
        };
        return await grants.CountAsync(ct) < RewardedAds.CapFor(kind);
    }

    /// <summary>
    /// Moves the account's own job, still running and not Pro's, into the fast lane on the worker; true only when the worker
    /// moved it (a job that had started, ended or was in the lane already is not granted, so the cap is not spent on it).
    /// </summary>
    private async Task<bool> PromoteAsync(Guid userId, string jobId, CancellationToken ct)
    {
        var running = await _db.TranscriptionJobs.AsNoTracking()
            .AnyAsync(j => j.UserId == userId && j.JobId == jobId && j.SettledAtUtc == null, ct);
        if (!running || _worker is null || await ProStatus.IsProAsync(_db, _clock, userId, ct))
            return false;
        return await _worker.PromoteJobAsync(jobId, ct);
    }

    /// <summary>Whether a heart is missing now, so the ad gives one back (at five, or on Pro, it gives nothing).</summary>
    private async Task<bool> HeartMissingAsync(Guid userId, DateTime now, CancellationToken ct)
    {
        var (pro, created) = await PracticeHearts.AccountAsync(_db, _clock, userId, ct);
        var hearts = await PracticeHearts.ReadAsync(_db, userId, pro, created, now, ct);
        return !hearts.Unlimited && hearts.Hearts < hearts.Max;
    }

    /// <summary>
    /// Whether the take may be doubled: the account's own, marked <see cref="PracticeRules.PassScore"/> or more, of a kind
    /// that earns drill XP (<see cref="PracticeRules.UsesDrillAllowance"/>), and not doubled before.
    /// </summary>
    private async Task<bool> DoublesAsync(Guid userId, string sessionId, CancellationToken ct)
    {
        var id = Guid.Parse(sessionId);
        var take = await _db.PracticeSessions.AsNoTracking()
            .Where(s => s.Id == id && s.UserId == userId)
            .Select(s => new { s.Kind, s.Score })
            .FirstOrDefaultAsync(ct);
        if (take is null || take.Score < PracticeRules.PassScore || !PracticeRules.UsesDrillAllowance(take.Kind))
            return false;
        var stored = PracticeHearts.DoubleXpTargetPrefix + sessionId;
        return !await _db.RewardedAdGrants.AnyAsync(g => g.UserId == userId && g.Granted && g.Target == stored, ct);
    }

    /// <summary>
    /// Unlocks the account's own sheet and the job it came from (either one named); false when neither is theirs. On a pay-per-song
    /// job it only opens playback of the free part (<see cref="TranscriptionJob.RewardUnlockedAtUtc"/>), never the sheet.
    /// </summary>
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
        // Pay per song: the ad plays the free part, it never opens the rest (a song credit does, UnlockSongCommand).
        var access = job?.Access ?? sheet!.Access;
        if (access != SongAccess.Legacy)
        {
            // A free part, or a locked take that came out rough, may be played for an ad; a locked one, a whole one or one a
            // credit already opened gets nothing (the row is kept ungranted, so the day's five are not spent on it).
            if (job is null || job.PlaybackOpen || !(access == SongAccess.FreePart || (access == SongAccess.Locked && job.Rough)))
                return false;
            job.UnlockByReward(now);
            return true;
        }
        job?.UnlockByReward(now);
        sheet?.Unlock();
        return true;
    }
}
