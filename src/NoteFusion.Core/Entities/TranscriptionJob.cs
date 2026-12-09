using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// Binds one ML job to the account that submitted it, and records whether it spent a free-trial
/// generation. Two things the API cannot otherwise know: who owns a job id (the id is minted by the
/// Python service, which has no concept of accounts), and whether a free account's allowance has
/// actually been used — as opposed to merely requested.
/// </summary>
/// <remarks>
/// A row is written for Pro submissions too. It costs nothing, keeps the ownership check uniform, and
/// means a subscription lapsing does not retroactively turn past Pro work into spent trial uses.
/// </remarks>
public class TranscriptionJob : BaseEntity
{
    private TranscriptionJob() { } // EF Core

    /// <summary>The ML service's job id — the value the client polls with.</summary>
    public string JobId { get; private set; } = string.Empty;

    public Guid UserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>
    /// The handset this job was submitted from — an opaque hash, null for a client that sent none and for
    /// every row written before the free tier became per-device.
    /// </summary>
    /// <remarks>
    /// Stamped at submit rather than when the trial is charged, because charging happens on the poll and
    /// the completion sweep charges with no request in flight at all — there would be no header to read.
    /// This is the column <c>TrialUsage.CountUsedAsync</c> counts, which is what stops a second Google
    /// account on the same phone being five more free generations.
    /// </remarks>
    public string? DeviceFingerprint { get; private set; }

    /// <summary>
    /// When this job took one of the account's free generations. Null while it is still running, if
    /// it failed, or if the submitter was on Pro — none of those cost the user anything.
    /// </summary>
    public DateTime? TrialConsumedAtUtc { get; private set; }

    /// <summary>
    /// The finished transcription, serialised the moment we first observe the ML service report it
    /// done. Null until then, and stays null for a job that failed or was abandoned.
    /// </summary>
    /// <remarks>
    /// Held here because the ML service's job store is in-process memory with a TTL, on a dyno that
    /// cycles daily: by the time someone taps a "ready" notification the source may be gone. Copying
    /// the result onto our own row is what makes that tap reliable.
    /// </remarks>
    public string? ResultJson { get; private set; }

    /// <summary>
    /// When this job reached a terminal state as far as the API is concerned — finished, failed, or
    /// aged out — and therefore owes the user nothing further.
    /// </summary>
    /// <remarks>
    /// Not named for the push, though sending one is its main consequence: a client that polls a job
    /// to completion settles it too, precisely so the sweep does not then push about a result the
    /// user is already looking at. Null means "still open", which is the whole of the sweep predicate.
    /// </remarks>
    public DateTime? SettledAtUtc { get; private set; }

    /// <summary>
    /// When the library sweep dealt with this finished job: kept it as a sheet for someone who never
    /// pressed Save, or found it already saved. Null until then. Set once, so a sheet the user deletes
    /// afterwards is not put back.
    /// </summary>
    /// <remarks>
    /// Nine in ten finished transcriptions were never saved, and an unsaved one is gone the moment the
    /// screen closes — nothing in the library to come back to. The sweep waits a while before keeping
    /// it, so the result screen's own choices (which doh, the title, Save itself) still come first.
    /// </remarks>
    public DateTime? AutoSavedAtUtc { get; private set; }

    /// <summary>Upload (a recording), Link (a song fetched from a streaming platform) or Song (an uploaded song the voice is isolated from).</summary>
    public TranscriptionJobKind Kind { get; private set; } = TranscriptionJobKind.Upload;

    /// <summary>
    /// A link or a song upload: the kinds that take a song credit rather than a trial generation. A link a
    /// free account ran on a transcription it bought (<see cref="PaidByCredit"/>) is not one: it is charged
    /// on the trial ledger like any other free-tier transcription, against the bought one.
    /// </summary>
    public bool IsSong => (Kind is TranscriptionJobKind.Link or TranscriptionJobKind.Song) && !PaidByCredit && !IsTrial
        && Access is not (SongAccess.FreePart or SongAccess.Locked);

    /// <summary>
    /// How much of this job's sheet its owner may see (pay per song). Stamped at submit; <see cref="SongAccess.Legacy"/>
    /// for every job made before it or with the switch off, which is decided by the old rules alone.
    /// </summary>
    public SongAccess Access { get; private set; } = SongAccess.Legacy;

    /// <summary>Stamps <see cref="Access"/> at submit.</summary>
    public void StampAccess(SongAccess access) => Access = access;

    /// <summary>
    /// The sheet cut to its free part, as the worker returned it beside the whole result (<c>FreePartDto</c> as JSON);
    /// null when none came back. A <see cref="SongAccess.FreePart"/> or <see cref="SongAccess.Locked"/> job with none
    /// has an empty free part: it never means "show the whole".
    /// </summary>
    public string? FreePartJson { get; private set; }

    /// <summary>When a song credit opened this job's whole sheet; null until then.</summary>
    public DateTime? CreditUnlockedAtUtc { get; private set; }

    /// <summary>Opens the whole sheet of a free-part or locked job with a song credit. The first time stands.</summary>
    public void UnlockWithCredit(DateTime utcNow)
    {
        if (Access is not (SongAccess.FreePart or SongAccess.Locked))
            throw new InvalidOperationException($"A {Access} job is not opened with a song credit.");
        CreditUnlockedAtUtc ??= utcNow;
    }

    /// <summary>
    /// Opens the whole sheet with a song credit, as <see cref="UnlockWithCredit"/>, of a take whose whole read is under the
    /// accuracy floor: it reads rough too, so the credit comes back by itself (a rough unlock is never counted spent). The
    /// month's take it used, if it was the month's free part, stays used.
    /// </summary>
    public void UnlockRough(DateTime utcNow)
    {
        UnlockWithCredit(utcNow);
        LowAccuracyWaivedAtUtc ??= utcNow;
    }

    /// <summary>
    /// The job a free account trimmed this one from (pay per song: Trim, once, for a song it unlocked with a credit); null
    /// for every other job. Such a job is read whole and costs nothing (<c>JobCharge</c>).
    /// </summary>
    public string? TrimOfJobId { get; private set; }

    /// <summary>
    /// The written song (<see cref="MusicSong"/>) this job reads; null for every other job. Such a job is read whole and never
    /// charged: the song already cost the account its allowance.
    /// </summary>
    public Guid? MusicSongId { get; private set; }

    /// <summary>Marks this job as the reading of a written song.</summary>
    public void MarkMusicSong(Guid songId) => MusicSongId = Guard.AgainstEmpty(songId);

    /// <summary>When this unlocked song's one Trim was sent (<see cref="TrimOfJobId"/> on the trimmed job); null until then.</summary>
    public DateTime? TrimUsedAtUtc { get; private set; }

    /// <summary>
    /// Marks this job as the one Trim of <paramref name="source"/>, a song its owner unlocked with a credit, and spends that
    /// song's Trim. Throws when the source was not unlocked with a credit or its Trim was used.
    /// </summary>
    public void TrimOf(TranscriptionJob source, DateTime utcNow)
    {
        if (source.CreditUnlockedAtUtc is null || source.TrimUsedAtUtc is not null)
            throw new InvalidOperationException("Only a song unlocked with a credit is trimmed, and only once.");
        TrimOfJobId = source.JobId;
        source.TrimUsedAtUtc = utcNow;
        Access = SongAccess.Whole;
    }

    /// <summary>The take was too unsure of itself to cost anything (see <see cref="LowAccuracyWaivedAtUtc"/>).</summary>
    public bool Rough => LowAccuracyWaivedAtUtc is not null;

    /// <summary>
    /// A free account's trial: one of its first transcriptions, run with everything Pro has (a linked song, the voice
    /// isolated, six minutes, the fast lane, playback, Learn my part, parts). Stamped at submit, like
    /// <see cref="PaidByCredit"/>, because it decides the pool the job holds while it runs: the trial's, counted per
    /// account, inbox, device and network address, ever. Charged on the trial ledger (<see cref="TrialConsumedAtUtc"/>),
    /// never as a song credit or the free link preview.
    /// </summary>
    public bool IsTrial { get; private set; }

    public const int TrialAddressMaxLength = 64;

    /// <summary>
    /// The network address a trial was started from, hashed (never the address itself): a few accounts on one address
    /// may each have a trial, a farm of them may not. Null for every job that is not a trial.
    /// </summary>
    public string? TrialAddress { get; private set; }

    /// <summary>
    /// When this job finished too unsure of itself to cost anything (its accuracy under the trial's floor), so it was
    /// handed over free, as a failed job is. Null otherwise. Counted, ever, per account, inbox and device: only a few
    /// are forgiven, so a noisy recording cannot be leaned on for free sheets.
    /// </summary>
    public DateTime? LowAccuracyWaivedAtUtc { get; private set; }

    /// <summary>
    /// The sheet this job made has Pro's features on a free account: a trial's, one paid for with a bought
    /// transcription, or one its owner watched a rewarded ad for (<see cref="RewardUnlockedAtUtc"/>). A free week's one
    /// is the sheet alone.
    /// </summary>
    public bool Unlocked => UnlockedOf(Access, CreditUnlockedAtUtc, IsTrial, PaidByCredit, RewardUnlockedAtUtc);

    /// <summary><see cref="Unlocked"/> read off the columns alone, for a query that projects them rather than the row.</summary>
    public static bool UnlockedOf(
        SongAccess access, DateTime? creditUnlockedAtUtc, bool isTrial, bool paidByCredit, DateTime? rewardUnlockedAtUtc)
        => access switch
        {
            SongAccess.Whole => true,
            SongAccess.FreePart or SongAccess.Locked => creditUnlockedAtUtc is not null,
            _ => isTrial || paidByCredit || rewardUnlockedAtUtc is not null
        };

    /// <summary>
    /// Playback is open: the whole sheet is (<see cref="Unlocked"/>), or a rewarded ad was watched for a free part, or
    /// for a locked take that came out rough. The ad plays the part, never opens the rest.
    /// </summary>
    public bool PlaybackOpen
        => PlaybackOpenOf(Access, LowAccuracyWaivedAtUtc, CreditUnlockedAtUtc, IsTrial, PaidByCredit, RewardUnlockedAtUtc);

    /// <summary><see cref="PlaybackOpen"/> read off the columns alone, for a query that projects them rather than the row.</summary>
    public static bool PlaybackOpenOf(
        SongAccess access, DateTime? lowAccuracyWaivedAtUtc, DateTime? creditUnlockedAtUtc, bool isTrial, bool paidByCredit,
        DateTime? rewardUnlockedAtUtc)
        => UnlockedOf(access, creditUnlockedAtUtc, isTrial, paidByCredit, rewardUnlockedAtUtc)
           || (access is SongAccess.FreePart or SongAccess.Locked
               && (lowAccuracyWaivedAtUtc is not null || access == SongAccess.FreePart)
               && rewardUnlockedAtUtc is not null);

    /// <summary>
    /// When its owner watched a rewarded ad to its end for this job's sheet (AdMob's signed callback,
    /// <c>Ads/RewardedAds</c>), unlocking it for good; null otherwise. Never a charge: what it ran on is unchanged.
    /// </summary>
    public DateTime? RewardUnlockedAtUtc { get; private set; }

    /// <summary>Unlocks this job's sheet for a rewarded ad watched to its end. The first time stands.</summary>
    public void UnlockByReward(DateTime utcNow) => RewardUnlockedAtUtc ??= utcNow;

    /// <summary>
    /// True when a free account ran this job on a transcription it bought (a one-song purchase) rather than
    /// on one of its free ones — a recording once the free ones are gone, or a whole linked song rather than
    /// the free preview. Stamped at submit, like <see cref="WasPro"/>, because it decides which pool the job
    /// holds while it runs and spends when it finishes (<see cref="TrialConsumedAtUtc"/>, either way): the
    /// bought pool is the account's own, while the free one is shared with every account on the device.
    /// </summary>
    public bool PaidByCredit { get; private set; }

    /// <summary>
    /// Whether the submitter was on Pro when a link job was submitted. Stamped up front, unlike the trial
    /// verdict, because the two song allowances are counted separately: a Pro song must never be re-read
    /// as a free preview once the subscription lapses, nor a preview as a Pro song once it starts.
    /// </summary>
    public bool WasPro { get; private set; }

    /// <summary>
    /// When this link or song job took one of the account's song credits (a Pro monthly song, or the free
    /// preview). Null while it is running, if it failed, and always for a plain upload.
    /// </summary>
    public DateTime? SongCreditConsumedAtUtc { get; private set; }

    /// <summary>
    /// The choir whose shared monthly song pool this song draws on, or null when it is the submitter's own
    /// (their Pro allowance, a preview, a bought transcription). Stamped at submit, like <see cref="WasPro"/>,
    /// so the pool a song held while running is the pool it is charged to — and stays counted there after the
    /// singer leaves the choir.
    /// </summary>
    public Guid? ChoirId { get; private set; }

    /// <param name="paidByCredit">A free account spending a bought transcription on it (see <see cref="PaidByCredit"/>).</param>
    public static TranscriptionJob Record(
        string jobId, Guid userId, DateTime utcNow, string? deviceFingerprint = null, bool paidByCredit = false)
        => new()
        {
            Id = Guid.NewGuid(),
            JobId = Guard.NotNullOrWhiteSpace(jobId),
            UserId = Guard.AgainstEmpty(userId),
            CreatedAtUtc = utcNow,
            DeviceFingerprint = deviceFingerprint,
            PaidByCredit = paidByCredit
        };

    /// <param name="paidByCredit">
    /// A free account spending a bought transcription on the whole song (see <see cref="PaidByCredit"/>).
    /// Never with <paramref name="wasPro"/>: Pro songs have their own monthly allowance.
    /// </param>
    /// <param name="choirId">The choir pool a Pro song draws on (see <see cref="ChoirId"/>); only with <paramref name="wasPro"/>.</param>
    public static TranscriptionJob RecordLink(
        string jobId, Guid userId, DateTime utcNow, string? deviceFingerprint, bool wasPro, bool paidByCredit = false,
        Guid? choirId = null)
        => new()
        {
            Id = Guid.NewGuid(),
            JobId = Guard.NotNullOrWhiteSpace(jobId),
            UserId = Guard.AgainstEmpty(userId),
            CreatedAtUtc = utcNow,
            DeviceFingerprint = deviceFingerprint,
            Kind = TranscriptionJobKind.Link,
            WasPro = wasPro,
            PaidByCredit = !wasPro && paidByCredit,
            ChoirId = wasPro ? choirId : null
        };

    /// <summary>
    /// A Pro account's upload of a whole song with instruments: the voice is isolated before transcription,
    /// which is the work a song credit pays for, so it is metered with the links. A free account's song
    /// upload is a plain upload paid for with a bought transcription (<see cref="PaidByCredit"/>): the free
    /// weekly ones cover hums and recordings only.
    /// </summary>
    /// <param name="wasPro">False for a free account's trial song (marked with <see cref="StartTrial"/> next).</param>
    public static TranscriptionJob RecordSong(
        string jobId, Guid userId, DateTime utcNow, string? deviceFingerprint, Guid? choirId = null, bool wasPro = true)
        => new()
        {
            Id = Guid.NewGuid(),
            JobId = Guard.NotNullOrWhiteSpace(jobId),
            UserId = Guard.AgainstEmpty(userId),
            CreatedAtUtc = utcNow,
            DeviceFingerprint = deviceFingerprint,
            Kind = TranscriptionJobKind.Song,
            WasPro = wasPro,
            ChoirId = wasPro ? choirId : null
        };

    /// <summary>
    /// Pay per song: a website visitor's finished take, now <paramref name="userId"/>'s. Settled at once with the result and
    /// free part the preview kept, on the preview's browser, a <see cref="TranscriptionJobKind.Link"/> for a linked song and an
    /// upload otherwise, shown as <paramref name="access"/> says. Charged after by <c>JobCharge</c>, like any finished job.
    /// </summary>
    public static TranscriptionJob FromPreview(Guid userId, PreviewJob preview, SongAccess access, DateTime utcNow)
    {
        Guard.NotNull(preview);
        var job = new TranscriptionJob
        {
            Id = Guid.NewGuid(),
            JobId = Guard.NotNullOrWhiteSpace(preview.JobId),
            UserId = Guard.AgainstEmpty(userId),
            CreatedAtUtc = utcNow,
            DeviceFingerprint = preview.DeviceFingerprint,
            Kind = preview.Kind == "link" ? TranscriptionJobKind.Link : TranscriptionJobKind.Upload,
            Access = access
        };
        job.Settle(Guard.NotNullOrWhiteSpace(preview.ResultJson), utcNow, freePartJson: preview.FreePartJson);
        return job;
    }

    /// <summary>
    /// Why a job that settled without a result failed, as a stable code for clients: <see cref="LostCode"/> when
    /// the transcription service lost it or never answered (a restart, the deadline), null when the worker gave
    /// a reason of its own (the recording). Kept on the row because a client asking after the worker has
    /// forgotten the job is answered from this row, and must still be told it was lost, not the recording's fault.
    /// </summary>
    public string? FailureCode { get; private set; }

    public const int TitleHintMaxLength = 120;

    /// <summary>
    /// What the job's own upload says it is, for naming the filed sheet when no hymn names it: the title printed on a
    /// page that was read (or its first words), or an uploaded song's file name tidied (<c>SongNames.FromFileName</c>).
    /// Null for a recording, a link (its song names it), a page with nothing printed or a file name that names nothing.
    /// </summary>
    public string? TitleHint { get; private set; }

    /// <summary>Names the job by its page's title, or an uploaded song by its file name (null leaves it unnamed).</summary>
    public void NameFromPage(string? title)
    {
        var t = title?.Trim();
        TitleHint = string.IsNullOrEmpty(t) ? null : t.Length <= TitleHintMaxLength ? t : t[..TitleHintMaxLength];
    }

    /// <summary>The <see cref="FailureCode"/> of a job the service lost or never answered: sending it again is free.</summary>
    public const string LostCode = "JOB_LOST";

    /// <summary>
    /// The client's <c>Idempotency-Key</c> for the submit that started this job (the phone sends its take's own id),
    /// unique per account: a send that reached the server but lost its answer is handed this same job when it is
    /// sent again, never a second job or a second charge. Null for a submit that sent none (the web app).
    /// </summary>
    public string? IdempotencyKey { get; private set; }

    public const int IdempotencyKeyMaxLength = 200;

    /// <summary>Stamps the submit's <c>Idempotency-Key</c> (see <see cref="IdempotencyKey"/>).</summary>
    public void KeyBy(string? idempotencyKey)
        => IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();

    /// <summary>
    /// Marks this job as one of its account's trial transcriptions (see <see cref="IsTrial"/>), started from the network
    /// address whose hash is <paramref name="addressHash"/>. A Pro song or a bought one is never a trial.
    /// </summary>
    public void StartTrial(string? addressHash)
    {
        if (WasPro || PaidByCredit)
            throw new InvalidOperationException("A Pro song or a bought transcription is not a trial.");
        IsTrial = true;
        var hash = addressHash?.Trim();
        TrialAddress = string.IsNullOrEmpty(hash) ? null : hash.Length <= TrialAddressMaxLength ? hash : hash[..TrialAddressMaxLength];
    }

    /// <summary>
    /// Hands this finished job over free because it was too unsure of itself to cost anything (see
    /// <see cref="LowAccuracyWaivedAtUtc"/>). Returns false when it was already charged or already waived.
    /// </summary>
    public bool WaiveLowAccuracy(DateTime utcNow)
    {
        if (TrialConsumedAtUtc is not null || SongCreditConsumedAtUtc is not null || LowAccuracyWaivedAtUtc is not null)
            return false;
        LowAccuracyWaivedAtUtc = utcNow;
        return true;
    }

    /// <summary>Records that the library sweep has dealt with this job. Idempotent.</summary>
    public void MarkAutoSaved(DateTime utcNow) => AutoSavedAtUtc ??= utcNow;

    /// <summary>
    /// Charges one song credit to this link or song job. Returns false for a plain upload, and when it
    /// was already charged — a finished job is polled more than once and must cost exactly one song.
    /// </summary>
    public bool ConsumeSongCredit(DateTime utcNow)
    {
        if (!IsSong || SongCreditConsumedAtUtc is not null)
        {
            return false;
        }

        SongCreditConsumedAtUtc = utcNow;
        return true;
    }

    /// <summary>
    /// Charges one free generation to this job. Returns false when it was already charged, so a
    /// client polling a finished job — which our own client does, several times — cannot spend the
    /// allowance more than once.
    /// </summary>
    public bool ConsumeTrial(DateTime utcNow)
    {
        if (TrialConsumedAtUtc is not null)
        {
            return false;
        }

        TrialConsumedAtUtc = utcNow;
        return true;
    }

    /// <summary>
    /// Hands back what the job was charged: a link job charged for the store's 30-second preview that stood in when
    /// YouTube refused its song, from before such a job became free. Returns false when nothing was charged.
    /// </summary>
    public bool Uncharge()
    {
        if (SongCreditConsumedAtUtc is null && TrialConsumedAtUtc is null)
        {
            return false;
        }

        SongCreditConsumedAtUtc = null;
        TrialConsumedAtUtc = null;
        return true;
    }

    /// <summary>
    /// Resets the trial consumption on this job (support action to restore a user's free quota).
    /// </summary>
    public void ResetTrial()
    {
        TrialConsumedAtUtc = null;
    }

    /// <summary>
    /// Closes the job, caching <paramref name="resultJson"/> when there is one. Returns false when it
    /// was already closed, which is the caller's signal that someone else got there first and no push
    /// is owed.
    /// </summary>
    /// <param name="resultJson">
    /// The serialised result for a finished job; null for one that failed or aged out.
    /// </param>
    /// <param name="failureCode">For a job closed without a result, why (see <see cref="FailureCode"/>).</param>
    /// <param name="freePartJson">The free part the worker returned beside the result; null when none came.</param>
    public bool Settle(string? resultJson, DateTime utcNow, string? failureCode = null, string? freePartJson = null)
    {
        if (SettledAtUtc is not null)
        {
            return false;
        }

        ResultJson = resultJson;
        FreePartJson = freePartJson;
        SettledAtUtc = utcNow;
        FailureCode = resultJson is null ? failureCode : null;
        return true;
    }
}
