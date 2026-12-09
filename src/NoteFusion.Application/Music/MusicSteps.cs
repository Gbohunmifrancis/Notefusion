using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>What one step did, for the worker's pace.</summary>
public enum MusicStepOutcome
{
    /// <summary>Not at a step this could take (claimed by another, moved on, gone).</summary>
    None,

    /// <summary>The row moved to its next step.</summary>
    Moved,

    /// <summary>Nothing landed (the maker or Claude busy or off): the row is left as it was for a later run.</summary>
    Waiting,

    /// <summary>The row is done or failed.</summary>
    Ended,
}

/// <summary>
/// Carries a written song or a practice groove through its paid steps, one step a call. Every ElevenLabs compose costs money, so
/// a send that may have landed is never sent again:
/// <list type="bullet">
/// <item>A step first claims its row (<see cref="MusicSong.ClaimedAtUtc"/>), saved to the database before anything is sent. A
/// claimed <see cref="MusicStatus.Planned"/> song, or a claimed groove, therefore means "a compose may be on its way", and is
/// never released to be sent again: a claim left behind (a crash, a stop) is failed with <see cref="MusicErrors.Stalled"/>.</item>
/// <item>The plan step saves the plan and the release together, so a Planned song is claimed only by a compose.</item>
/// <item>The compose step saves the made song (<see cref="MusicStatus.Composed"/>) and the release together; nothing ever composes a
/// Composed song.</item>
/// <item>Busy or off (nothing landed) releases the row as it was; failed after sending (a timeout, an unknown answer) fails it;
/// refused gets one more compose with ElevenLabs' suggested styles (the words kept as written), then <c>MUSIC_REFUSED</c>.</item>
/// <item>A groove composes, fits and stores in one claimed step; a first loop off the sheet's tempo gets exactly one more compose.</item>
/// </list>
/// Logs ids, statuses and codes only: never a person's words, idea, Claude's draft or ElevenLabs' suggestion.
/// </summary>
public sealed class MusicSteps(
    IApplicationDbContext db, IMusicGenerator generator, MusicWriter writer, ITranscriptionApi api, IBackingStorage backing,
    IDateTimeProvider clock, ILogger<MusicSteps> logger, IJobEvents? events = null)
{
    /// <summary>A claim this old was left behind by a step that never finished (every step is stopped at <see cref="StepDeadline"/>).</summary>
    public static readonly TimeSpan StalledAfter = TimeSpan.FromMinutes(15);

    /// <summary>The longest one step runs, under <see cref="StalledAfter"/>.</summary>
    public static readonly TimeSpan StepDeadline = TimeSpan.FromMinutes(12);

    /// <summary>A song or groove not composed this long after it was asked for (the maker or Claude busy or off) is failed, uncounted.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(3);

    /// <summary>A composed song the engine has not taken this long after it was asked for is failed.</summary>
    public static readonly TimeSpan ReadGiveUpAfter = TimeSpan.FromHours(24);

    /// <summary>The fitter's tempo range.</summary>
    public const int MinGrooveBpm = 40, MaxGrooveBpm = 220;

    /// <summary>A song whose step stops on an error this many times is failed, uncounted, rather than tried (and Claude paid) again.</summary>
    public const int MaxStepErrors = 3;

    /// <summary>The wait before a song whose step stopped on an error is tried again, after the first error and the second.</summary>
    public static readonly IReadOnlyList<TimeSpan> StepErrorWaits = [TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(15)];

    /// <summary>Tries to keep a made song's audio (it was paid for).</summary>
    public const int StoreTries = 3;

    private const int SweepBatch = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The waits between tries of a fitter that does not answer (a test waits none).</summary>
    public IReadOnlyList<TimeSpan> FitRetryDelays { get; init; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    // ── Songs ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The song's next step: plan it (Queued), compose it (Planned, only while the maker is set up), have it read (Composed), or
    /// follow its reading (Reading). Claims the row first; a row claimed already, or at no step, is left.
    /// </summary>
    public async Task<MusicStepOutcome> RunSongStepAsync(Guid songId, CancellationToken ct)
    {
        var row = await db.MusicSongs.AsNoTracking()
            .Where(s => s.Id == songId)
            .Select(s => new { s.Status, s.ClaimedAtUtc })
            .FirstOrDefaultAsync(ct);
        // A row claimed already is left by the claim below (ClaimSongAsync), the one gate two workers cannot both pass.
        if (row is null)
            return MusicStepOutcome.None;
        if (row.Status == MusicStatus.Reading)
            return await WrittenSongs.FollowAsync(db, songId, events, clock.UtcNow, ct) ? MusicStepOutcome.Ended : MusicStepOutcome.None;
        if (row.Status is not (MusicStatus.Queued or MusicStatus.Planned or MusicStatus.Composed))
            return MusicStepOutcome.None;
        if (row.Status == MusicStatus.Planned && !generator.Ready)
            return MusicStepOutcome.None;
        if (!await ClaimSongAsync(songId, row.Status, ct))
            return MusicStepOutcome.None;

        var song = await db.MusicSongs.FirstAsync(s => s.Id == songId, ct);
        return song.Status switch
        {
            MusicStatus.Queued => await PlanAsync(song, ct),
            MusicStatus.Planned => await ComposeAsync(song, ct),
            _ => await SubmitAsync(song, ct),
        };
    }

    /// <summary>Claims an unclaimed song at <paramref name="status"/>, written to the database at once: true when this call took it.</summary>
    private async Task<bool> ClaimSongAsync(Guid songId, MusicStatus status, CancellationToken ct)
        => await db.MusicSongs
            .Where(s => s.Id == songId && s.Status == status && s.ClaimedAtUtc == null
                        && (s.RetryAtUtc == null || s.RetryAtUtc <= clock.UtcNow))
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.ClaimedAtUtc, (DateTime?)clock.UtcNow)
                .SetProperty(s => s.Attempts, s => s.Attempts + 1), ct) == 1;

    private async Task<MusicStepOutcome> PlanAsync(MusicSong song, CancellationToken ct)
    {
        var request = MusicRequests.Read(song.RequestJson);
        if (request is null)
            return await FailAsync(song, MusicErrors.Failed, ct);
        var draft = await writer.DraftSongAsync(request, ct);
        if (draft.IsFailure)
        {
            // Claude off or busy: nothing was sent to the maker, so the song waits for a later run.
            if (ClaudeWillCome(draft.Error))
                return await ReleaseAsync(song, ct);
            return await FailAsync(song, draft.Error, ct);
        }
        var plan = MusicPlanner.Song(draft.Value, request);
        song.Plan(JsonSerializer.Serialize(plan, Json), draft.Value.Title);
        song.Release();
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Music song {SongId} planned: {Chunks} sections", song.Id, plan.Chunks.Count);
        MusicEvents.Tell(events, song);
        return MusicStepOutcome.Moved;
    }

    private async Task<MusicStepOutcome> ComposeAsync(MusicSong song, CancellationToken ct)
    {
        var plan = ReadPlan(song.PlanJson);
        if (plan is null)
            return await FailAsync(song, MusicErrors.Failed, ct);

        // The claim is saved: from here a stop or crash fails this song, never sends it again.
        var made = await ComposeOnceAsync(song.Id, plan, grooveRow: false, ct);
        if (made.IsFailure)
        {
            if (NothingLanded(made.Error))
                return await ReleaseAsync(song, ct);
            return await FailAsync(song, made.Error, ct);
        }

        var key = await StoreAsync(song.UserId, made.Value.Mp3, song.Id, ct);
        if (key is null)
            return await FailAsync(song, MusicErrors.NotStored, ct);
        var providerId = made.Value.SongId is { Length: > 0 and <= MusicSong.CodeMaxLength } id ? id : null;
        song.Compose(key, WordsJson(made.Value.Words), providerId);
        song.Release();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Failed by the sweep while it was made: the file has no row to keep it.
            await backing.DeleteAsync([key], CancellationToken.None);
            throw;
        }
        logger.LogInformation("Music song {SongId} composed: {Words} words", song.Id, made.Value.Words.Count);
        MusicEvents.Tell(events, song);
        return MusicStepOutcome.Moved;
    }

    private async Task<MusicStepOutcome> SubmitAsync(MusicSong song, CancellationToken ct)
    {
        var submitted = await WrittenSongs.SubmitAsync(db, api, backing, clock, song, ct);
        if (submitted.IsFailure)
        {
            // The engine busy or down: the made song waits (the submit is idempotent, so sending it again is safe).
            logger.LogWarning("Music song {SongId} not sent to be read: {Code}", song.Id, submitted.Error.Code);
            if (submitted.Error.Type == ErrorType.Network)
                return await ReleaseAsync(song, ct);
            return await FailAsync(song, submitted.Error, ct);
        }
        logger.LogInformation("Music song {SongId} sent to be read as job {JobId}", song.Id, submitted.Value);
        MusicEvents.Tell(events, song);
        return MusicStepOutcome.Moved;
    }

    private async Task<MusicStepOutcome> ReleaseAsync(MusicSong song, CancellationToken ct)
    {
        song.Release();
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Music song {SongId} waits at {Status}", song.Id, song.Status);
        return MusicStepOutcome.Waiting;
    }

    private async Task<MusicStepOutcome> FailAsync(MusicSong song, Error error, CancellationToken ct)
    {
        song.Fail(Code(error), clock.UtcNow);
        await db.SaveChangesAsync(ct);
        logger.LogWarning("Music song {SongId} failed: {Code}", song.Id, song.FailureCode);
        MusicEvents.Tell(events, song);
        return MusicStepOutcome.Ended;
    }

    // ── Grooves ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A queued groove, in one claimed step: its styles (the preset's, or Claude's from the words given), composed, fitted to the
    /// sheet's tempo in whole bars (one more compose for a first loop off tempo), stored and kept on the sheet, whose old groove's
    /// file is deleted. Only while the maker is set up.
    /// </summary>
    public async Task<MusicStepOutcome> RunGrooveStepAsync(Guid grooveId, CancellationToken ct)
    {
        if (!generator.Ready)
            return MusicStepOutcome.None;
        var claimed = await db.MusicGrooves
            .Where(g => g.Id == grooveId && g.Status == MusicStatus.Queued && g.ClaimedAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(g => g.ClaimedAtUtc, (DateTime?)clock.UtcNow)
                .SetProperty(g => g.Attempts, g => g.Attempts + 1), ct);
        if (claimed != 1)
            return MusicStepOutcome.None;
        var groove = await db.MusicGrooves.FirstAsync(g => g.Id == grooveId, ct);

        if (!await db.Transcriptions.AnyAsync(t => t.Id == groove.TranscriptionId && t.UserId == groove.UserId, ct))
            return await FailAsync(groove, MusicErrors.SheetGone, ct);
        if (groove.Bpm is < MinGrooveBpm or > MaxGrooveBpm)
            return await FailAsync(groove, MusicErrors.GrooveTempo, ct);

        IReadOnlyList<string> styles;
        if (MusicPresets.Groove(groove.Feel) is { } preset)
            styles = preset.Styles;
        else if (groove.Feel == MusicPresets.Custom && !string.IsNullOrWhiteSpace(groove.FeelText))
        {
            var described = await writer.GrooveStylesAsync(groove.FeelText, ct);
            if (described.IsFailure)
            {
                if (ClaudeWillCome(described.Error))
                    return await ReleaseAsync(groove, ct);
                return await FailAsync(groove, described.Error, ct);
            }
            styles = described.Value;
        }
        else
            return await FailAsync(groove, MusicErrors.Failed, ct);

        // The claim is saved: from here a stop or crash fails this groove, never composes it again.
        var plan = MusicPlanner.Groove(styles, groove.Bpm, groove.Meter);
        FittedGroove? fitted = null;
        for (var loop = 0; loop < 2 && fitted is null; loop++)
        {
            var made = await ComposeOnceAsync(groove.Id, plan, grooveRow: true, ct);
            if (made.IsFailure)
            {
                // Released only while nothing has landed in this step; a second loop's busy answer ends it.
                if (loop == 0 && NothingLanded(made.Error))
                    return await ReleaseAsync(groove, ct);
                return await FailAsync(groove, made.Error, ct);
            }
            var fit = await FitAsync(made.Value.Mp3, groove, ct);
            if (fit.IsSuccess)
                fitted = fit.Value;
            else if (fit.Error.Code != MusicErrors.GrooveOffTempo.Code || loop == 1)
                return await FailAsync(groove, fit.Error.Type == ErrorType.Validation ? fit.Error : MusicErrors.GrooveNotFitted, ct);
            else
                logger.LogInformation("Music groove {GrooveId} came back off tempo; composing it once more", groove.Id);
        }

        var key = await StoreAsync(groove.UserId, fitted!.Mp3, groove.Id, ct);
        if (key is null)
            return await FailAsync(groove, MusicErrors.NotStored, ct);
        // Read the sheet's id afresh: a Save that replaced the filed copy while the loop was made handed this row to the kept sheet.
        var sheetId = await db.MusicGrooves.AsNoTracking().Where(g => g.Id == groove.Id).Select(g => g.TranscriptionId).FirstAsync(ct);
        var sheet = await db.Transcriptions.FirstOrDefaultAsync(t => t.Id == sheetId && t.UserId == groove.UserId, ct);
        if (sheet is null)
        {
            await backing.DeleteAsync([key], CancellationToken.None);
            return await FailAsync(groove, MusicErrors.SheetGone, ct);
        }
        var replaced = sheet.KeepGroove(key, groove.Feel, fitted.Bars, groove.Bpm);
        groove.Finish(key, fitted.Bars, clock.UtcNow);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            await backing.DeleteAsync([key], CancellationToken.None);
            throw;
        }
        // The replaced groove's file goes once the new one is kept (the sheet's clean-up deletes files only with the sheet).
        if (replaced is not null && replaced != key)
            await backing.DeleteAsync([replaced], CancellationToken.None);
        logger.LogInformation("Music groove {GrooveId} kept: {Bars} bars", groove.Id, fitted.Bars);
        return MusicStepOutcome.Ended;
    }

    /// <summary>The fitter, tried again while it does not answer; its refusals (off tempo, unreadable) are final.</summary>
    private async Task<Result<FittedGroove>> FitAsync(byte[] mp3, MusicGroove groove, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var fit = await api.FitGrooveAsync(mp3, groove.Bpm, groove.Meter, ct);
            if (fit.IsSuccess || fit.Error.Type != ErrorType.Network || attempt >= FitRetryDelays.Count)
                return fit;
            logger.LogWarning("Music groove {GrooveId}: the fitter did not answer (try {Try})", groove.Id, attempt + 1);
            await Task.Delay(FitRetryDelays[attempt], ct);
        }
    }

    private async Task<MusicStepOutcome> ReleaseAsync(MusicGroove groove, CancellationToken ct)
    {
        groove.Release();
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Music groove {GrooveId} waits", groove.Id);
        return MusicStepOutcome.Waiting;
    }

    private async Task<MusicStepOutcome> FailAsync(MusicGroove groove, Error error, CancellationToken ct)
    {
        groove.Fail(Code(error), clock.UtcNow);
        await db.SaveChangesAsync(ct);
        logger.LogWarning("Music groove {GrooveId} failed: {Code}", groove.Id, groove.FailureCode);
        return MusicStepOutcome.Ended;
    }

    // ── The sweep ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Deals with rows a step left behind or that waited too long, and follows songs being read:
    /// <list type="bullet">
    /// <item>A claim older than <see cref="StalledAfter"/>: as <see cref="AbandonSongAsync"/> and <see cref="AbandonGrooveAsync"/> say.</item>
    /// <item>A song or groove not composed <see cref="GiveUpAfter"/> after it was asked for, or a composed song not taken by the
    /// engine in <see cref="ReadGiveUpAfter"/>: failed <see cref="MusicErrors.TimedOut"/>.</item>
    /// <item>A song being read: moved on if its job has settled (a backstop for the completion path).</item>
    /// </list>
    /// Returns the rows it changed.
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var stalled = now - StalledAfter;
        var changed = 0;

        var stuckSongs = await db.MusicSongs.AsNoTracking()
            .Where(s => s.ClaimedAtUtc != null && s.ClaimedAtUtc < stalled
                        && s.Status != MusicStatus.Done && s.Status != MusicStatus.Failed)
            .Select(s => s.Id).Take(SweepBatch).ToListAsync(ct);
        foreach (var id in stuckSongs)
            changed += await AbandonSongAsync(id, ct) ? 1 : 0;

        var stuckGrooves = await db.MusicGrooves.AsNoTracking()
            .Where(g => g.ClaimedAtUtc != null && g.ClaimedAtUtc < stalled && g.Status == MusicStatus.Queued)
            .Select(g => g.Id).Take(SweepBatch).ToListAsync(ct);
        foreach (var id in stuckGrooves)
            changed += await AbandonGrooveAsync(id, ct) ? 1 : 0;

        var gaveUp = now - GiveUpAfter;
        var readGaveUp = now - ReadGiveUpAfter;
        var oldSongs = await db.MusicSongs.AsNoTracking()
            .Where(s => s.ClaimedAtUtc == null
                        && (((s.Status == MusicStatus.Queued || s.Status == MusicStatus.Planned) && s.CreatedAtUtc < gaveUp)
                            || (s.Status == MusicStatus.Composed && s.CreatedAtUtc < readGaveUp)))
            .Select(s => new { s.Id, s.Status }).Take(SweepBatch).ToListAsync(ct);
        foreach (var old in oldSongs)
        {
            var failed = await db.MusicSongs
                .Where(s => s.Id == old.Id && s.Status == old.Status && s.ClaimedAtUtc == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.Status, MusicStatus.Failed)
                    .SetProperty(s => s.FailureCode, MusicErrors.TimedOut.Code)
                    .SetProperty(s => s.CompletedAtUtc, now), ct);
            if (failed != 1)
                continue;
            changed++;
            logger.LogWarning("Music song {SongId} failed: {Code}", old.Id, MusicErrors.TimedOut.Code);
            MusicEvents.Tell(events, old.Id, MusicStatus.Failed);
        }
        changed += await db.MusicGrooves
            .Where(g => g.ClaimedAtUtc == null && g.Status == MusicStatus.Queued && g.CreatedAtUtc < gaveUp)
            .ExecuteUpdateAsync(u => u
                .SetProperty(g => g.Status, MusicStatus.Failed)
                .SetProperty(g => g.FailureCode, MusicErrors.TimedOut.Code)
                .SetProperty(g => g.CompletedAtUtc, now), ct);

        var reading = await db.MusicSongs.AsNoTracking()
            .Where(s => s.Status == MusicStatus.Reading)
            .OrderBy(s => s.CreatedAtUtc)
            .Select(s => s.Id).Take(SweepBatch).ToListAsync(ct);
        foreach (var id in reading)
            changed += await WrittenSongs.FollowAsync(db, id, events, now, ct) ? 1 : 0;
        return changed;
    }

    /// <summary>
    /// A claimed song whose step did not finish (it threw, was stopped, or its claim went stale). Planned may have sent its compose,
    /// so it is failed <see cref="MusicErrors.Stalled"/> and never sent again. Queued (only Claude was asked) and Composed (the
    /// submit is idempotent) are released, but each such stop is counted (<see cref="MusicSong.StepErrors"/>): the song is not tried
    /// again before its wait (<see cref="StepErrorWaits"/>), and the <see cref="MaxStepErrors"/>th fails it
    /// <see cref="MusicErrors.Failed"/>, uncounted, so a step that keeps stopping after its paid Claude call is not paid for again
    /// and again. True when it changed the row.
    /// </summary>
    public async Task<bool> AbandonSongAsync(Guid songId, CancellationToken ct)
    {
        var row = await db.MusicSongs.AsNoTracking()
            .Where(s => s.Id == songId && s.ClaimedAtUtc != null)
            .Select(s => new { s.Status, s.StepErrors })
            .FirstOrDefaultAsync(ct);
        if (row is null)
            return false;
        var mine = db.MusicSongs.Where(s => s.Id == songId && s.Status == row.Status && s.ClaimedAtUtc != null);
        int changed;
        switch (row.Status)
        {
            case MusicStatus.Planned:
                changed = await mine.ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.Status, MusicStatus.Failed)
                    .SetProperty(s => s.FailureCode, MusicErrors.Stalled.Code)
                    .SetProperty(s => s.ClaimedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.CompletedAtUtc, clock.UtcNow), ct);
                if (changed == 1)
                {
                    logger.LogWarning("Music song {SongId} failed: {Code}", songId, MusicErrors.Stalled.Code);
                    MusicEvents.Tell(events, songId, MusicStatus.Failed);
                }
                break;
            case MusicStatus.Queued or MusicStatus.Composed or MusicStatus.Reading:
                var errors = row.StepErrors + 1;
                mine = mine.Where(s => s.StepErrors == row.StepErrors);
                if (errors >= MaxStepErrors)
                {
                    changed = await mine.ExecuteUpdateAsync(u => u
                        .SetProperty(s => s.Status, MusicStatus.Failed)
                        .SetProperty(s => s.FailureCode, MusicErrors.Failed.Code)
                        .SetProperty(s => s.StepErrors, errors)
                        .SetProperty(s => s.ClaimedAtUtc, (DateTime?)null)
                        .SetProperty(s => s.CompletedAtUtc, clock.UtcNow), ct);
                    if (changed == 1)
                    {
                        logger.LogWarning("Music song {SongId} failed: {Code} after {Errors} steps stopped on an error",
                            songId, MusicErrors.Failed.Code, errors);
                        MusicEvents.Tell(events, songId, MusicStatus.Failed);
                    }
                    break;
                }
                var retryAt = clock.UtcNow + StepErrorWaits[Math.Min(errors, StepErrorWaits.Count) - 1];
                changed = await mine.ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.ClaimedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.StepErrors, errors)
                    .SetProperty(s => s.RetryAtUtc, retryAt), ct);
                if (changed == 1)
                    logger.LogInformation("Music song {SongId} released at {Status}; tried again from {RetryAt}", songId, row.Status, retryAt);
                break;
            default:
                return false;
        }
        return changed == 1;
    }

    /// <summary>A claimed groove whose step did not finish: failed <see cref="MusicErrors.Stalled"/>, as its compose may have landed.</summary>
    public async Task<bool> AbandonGrooveAsync(Guid grooveId, CancellationToken ct)
    {
        var changed = await db.MusicGrooves
            .Where(g => g.Id == grooveId && g.Status == MusicStatus.Queued && g.ClaimedAtUtc != null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(g => g.Status, MusicStatus.Failed)
                .SetProperty(g => g.FailureCode, MusicErrors.Stalled.Code)
                .SetProperty(g => g.ClaimedAtUtc, (DateTime?)null)
                .SetProperty(g => g.CompletedAtUtc, clock.UtcNow), ct);
        if (changed == 1)
            logger.LogWarning("Music groove {GrooveId} failed: {Code}", grooveId, MusicErrors.Stalled.Code);
        return changed == 1;
    }

    // ── Shared ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One compose, and when ElevenLabs refuses it with a suggestion, exactly one more with that suggestion's styles (our words and
    /// lengths kept). A refusal with no usable suggestion, or a second refusal, is <c>MUSIC_REFUSED</c>.
    /// </summary>
    private async Task<Result<ComposedMusic>> ComposeOnceAsync(Guid rowId, MusicPlan plan, bool grooveRow, CancellationToken ct)
    {
        var made = await SendAsync(rowId, plan, grooveRow, ct);
        if (made.IsSuccess || made.Error.Code != "MUSIC_REFUSED")
            return made;
        var suggested = Suggested(plan, made.Error.Cause);
        if (suggested is null)
        {
            logger.LogWarning("Music {RowId}: refused with no usable suggestion", rowId);
            return MusicErrors.Refused(null);
        }
        logger.LogInformation("Music {RowId}: refused; composing once more with the suggested styles", rowId);
        var again = await SendAsync(rowId, suggested, grooveRow, ct);
        return again.IsFailure && again.Error.Code == "MUSIC_REFUSED" ? MusicErrors.Refused(null) : again;
    }

    /// <summary>
    /// One send to ElevenLabs, counted first: the row's <c>Generations</c> goes up and is saved before the call, so a crash after
    /// the save still shows the send. A send that provably never left (busy or off) is taken back.
    /// </summary>
    private async Task<Result<ComposedMusic>> SendAsync(Guid rowId, MusicPlan plan, bool grooveRow, CancellationToken ct)
    {
        await CountSendAsync(rowId, grooveRow, 1, ct);
        var made = await generator.ComposeAsync(plan, ct);
        if (made.IsFailure && NothingLanded(made.Error))
            await CountSendAsync(rowId, grooveRow, -1, CancellationToken.None);
        return made;
    }

    private Task<int> CountSendAsync(Guid rowId, bool grooveRow, int by, CancellationToken ct)
        => grooveRow
            ? db.MusicGrooves.Where(g => g.Id == rowId).ExecuteUpdateAsync(u => u.SetProperty(g => g.Generations, g => g.Generations + by), ct)
            : db.MusicSongs.Where(s => s.Id == rowId).ExecuteUpdateAsync(u => u.SetProperty(s => s.Generations, s => s.Generations + by), ct);

    /// <summary>
    /// The plan as ElevenLabs suggested it (a <c>composition_plan_suggestion</c> with <c>chunks</c>): each of our sections keeps its
    /// words and length and takes the suggested chunk's styles at its place (the last one past the end), cleaned as ours are, with
    /// the plan's fixed styles (<see cref="MusicPlan.FixedStyles"/>) and our negatives after them, each once whatever its case. A
    /// suggested style our negatives turn away ("bass" for a groove) is dropped, as is a suggested negative one of the fixed styles
    /// asks for. Null when the suggestion is no such object or carries no usable styles.
    /// </summary>
    internal static MusicPlan? Suggested(MusicPlan plan, string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(suggestion);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("chunks", out var chunks)
                || chunks.ValueKind != JsonValueKind.Array || chunks.GetArrayLength() == 0)
                return null;
            var suggestedChunks = chunks.EnumerateArray().ToList();
            var fixedStyles = plan.FixedStyles ?? [];
            var any = false;
            var rewritten = plan.Chunks.Select((ours, i) =>
            {
                var theirs = suggestedChunks[Math.Min(i, suggestedChunks.Count - 1)];
                var positive = MusicPlanner.Clean(Strings(theirs, "positive_styles", "positiveStyles"))
                    .Where(p => !ours.Negative.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                var negative = MusicPlanner.Clean(Strings(theirs, "negative_styles", "negativeStyles"))
                    .Where(n => !fixedStyles.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
                any |= positive.Count > 0;
                return ours with
                {
                    Positive = positive.Count > 0 ? Joined(positive, fixedStyles) : ours.Positive,
                    Negative = positive.Count > 0 ? Joined(negative, ours.Negative) : ours.Negative,
                };
            }).ToList();
            return any ? plan with { Chunks = rewritten } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary><paramref name="first"/>, then each of <paramref name="then"/> not already there (whatever its case).</summary>
    private static List<string> Joined(IEnumerable<string> first, IEnumerable<string> then)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return first.Concat(then).Where(seen.Add).ToList();
    }

    private static IEnumerable<string> Strings(JsonElement chunk, params string[] names)
    {
        if (chunk.ValueKind != JsonValueKind.Object)
            yield break;
        foreach (var name in names)
        {
            if (!chunk.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                    yield return s;
            yield break;
        }
    }

    /// <summary>The made audio kept under its owner's folder, tried <see cref="StoreTries"/> times; null when it could not be.</summary>
    private async Task<string?> StoreAsync(Guid userId, byte[] mp3, Guid rowId, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= StoreTries; attempt++)
        {
            var saved = await backing.SaveAsync(userId, mp3, ct);
            if (saved.IsSuccess)
                return saved.Value;
            logger.LogWarning("Music {RowId}: the audio was not stored (try {Try}): {Code}", rowId, attempt, saved.Error.Code);
        }
        logger.LogError("Music {RowId}: a paid compose could not be stored", rowId);
        return null;
    }

    /// <summary>Busy or off: nothing was made and nothing charged.</summary>
    private static bool NothingLanded(Error error) => error.Code is "MUSIC_BUSY" or "MUSIC_OFF";

    /// <summary>Claude off or busy: worth asking again later.</summary>
    private static bool ClaudeWillCome(Error error) => error.Code == AiErrors.Off.Code || error.Type == ErrorType.Network;

    private static string Code(Error error)
    {
        var code = string.IsNullOrWhiteSpace(error.Code) ? MusicErrors.Failed.Code : error.Code.Trim();
        return code.Length <= MusicSong.CodeMaxLength ? code : code[..MusicSong.CodeMaxLength];
    }

    private static MusicPlan? ReadPlan(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var plan = JsonSerializer.Deserialize<MusicPlan>(json, Json);
            return plan is { Chunks.Count: > 0 } ? plan : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The most sung words the worker takes (<c>routes._known_words</c> refuses more).</summary>
    internal const int MaxSungWords = 2000;

    /// <summary>
    /// The sung words as the worker reads them (<c>known_words</c>): <c>[{word, start_ms, end_ms}]</c>, made safe for its check,
    /// which refuses the whole job otherwise: a negative time read as 0, an empty word or one ending before it starts left out,
    /// and at most <see cref="MaxSungWords"/>, in the order they came.
    /// </summary>
    internal static string WordsJson(IReadOnlyList<SungWord> words)
        => JsonSerializer.Serialize(words
            .Where(w => !string.IsNullOrWhiteSpace(w.Word))
            .Select(w => (w.Word, Start: Math.Max(0, w.StartMs), End: Math.Max(0, w.EndMs)))
            .Where(w => w.End >= w.Start)
            .Take(MaxSungWords)
            .Select(w => new Dictionary<string, object>
            {
                ["word"] = w.Word,
                ["start_ms"] = w.Start,
                ["end_ms"] = w.End,
            }));
}
