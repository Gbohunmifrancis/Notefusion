using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>
/// Has the engine read a written song into a sheet: its made audio sent as a Pro song (the voice lifted out, four parts, the
/// fast lane, the words known exactly), the job stamped as the song's (<see cref="TranscriptionJob.MusicSongId"/>), whole and
/// named by the song's title, and the song moved to <see cref="MusicStatus.Reading"/> in the same save. The job id.
/// </summary>
public sealed record SubmitWrittenSongCommand(Guid MusicSongId) : IRequest<Result<string>>;

public sealed class SubmitWrittenSongCommandHandler(
    IApplicationDbContext db, ITranscriptionApi api, IBackingStorage backing, IDateTimeProvider clock, IJobEvents? events = null)
    : IRequestHandler<SubmitWrittenSongCommand, Result<string>>
{
    public async Task<Result<string>> Handle(SubmitWrittenSongCommand request, CancellationToken ct)
    {
        var song = await db.MusicSongs.FirstOrDefaultAsync(s => s.Id == request.MusicSongId, ct);
        if (song is null)
            return MusicRefusals.NotFound;
        var submitted = await WrittenSongs.SubmitAsync(db, api, backing, clock, song, ct);
        if (submitted.IsSuccess)
            MusicEvents.Tell(events, song);
        return submitted;
    }
}

/// <summary>The written song's live stages, on the <see cref="IJobEvents"/> key <c>music:{id}</c>.</summary>
public static class MusicEvents
{
    /// <summary>The event: <c>{stage}</c>, one of writing, composing, reading, ready or failed (<see cref="MusicSongDto.StageOf"/>).</summary>
    public const string Stage = "stage";

    public static string Key(Guid songId) => $"music:{songId}";

    /// <summary>Tells whoever watches the song its stage now, and that it has ended once it is ready or failed. Never throws.</summary>
    public static void Tell(IJobEvents? events, MusicSong song) => Tell(events, song.Id, song.Status);

    public static void Tell(IJobEvents? events, Guid songId, MusicStatus status)
    {
        if (events is null)
            return;
        try
        {
            var key = Key(songId);
            events.Publish(key, new JobEvent(Stage, Data: new { stage = MusicSongDto.StageOf(status) }));
            if (status is MusicStatus.Done or MusicStatus.Failed)
                events.Publish(key, new JobEvent(JobEvent.Ended));
        }
        catch (Exception)
        {
            // A broken stream never stops a step: the client reads the song again on its next look.
        }
    }
}

/// <summary>The written song's reading: sent to the engine, and followed until its job is settled and filed.</summary>
public static class WrittenSongs
{
    /// <summary>The submit's <c>Idempotency-Key</c>: one job per song, however often it is sent.</summary>
    public static string IdempotencyKey(Guid songId) => "music:" + songId;

    /// <summary>
    /// Sends a <see cref="MusicStatus.Composed"/> song's audio to be read, and saves its job and the song's move to
    /// <see cref="MusicStatus.Reading"/> (claim released) together. A song whose job was saved before (an earlier send whose answer
    /// was lost after the save) is handed that job and moved, never sent again. Costs the owner nothing: the job is never charged
    /// (<see cref="TranscriptionJob.MusicSongId"/>), and is whole, so its sheet plays for a free account too.
    /// </summary>
    internal static async Task<Result<string>> SubmitAsync(
        IApplicationDbContext db, ITranscriptionApi api, IBackingStorage backing, IDateTimeProvider clock, MusicSong song,
        CancellationToken ct)
    {
        var key = IdempotencyKey(song.Id);
        var found = await db.TranscriptionJobs
            .Where(j => j.UserId == song.UserId && j.IdempotencyKey == key)
            .Select(j => new { j.JobId, j.MusicSongId })
            .FirstOrDefaultAsync(ct);
        if (found is not null)
        {
            // Only this song's own job is its reading: any other under the key would be followed for ever and never filed.
            if (found.MusicSongId != song.Id)
                return MusicErrors.JobMismatch;
            var started = found.JobId;
            if (song.Status == MusicStatus.Composed)
            {
                song.Read(started);
                song.Release();
                await db.SaveChangesAsync(ct);
            }
            return started;
        }

        if (song.Status != MusicStatus.Composed || string.IsNullOrWhiteSpace(song.AudioKey))
            return MusicErrors.NotReady;
        var audio = await backing.ReadAsync(song.AudioKey, ct);
        if (audio.IsFailure)
            return audio.Error;

        var meter = MusicRequests.Read(song.RequestJson)?.Meter;
        var options = new TranscribeOptions
        {
            Mode = TranscriptionMode.Melody,
            TimeSignature = meter is "4/4" or "3/4" ? meter : null,
            Separate = true,
            Harmony = true,
            Priority = TranscribePriority.High,
            KnownWords = song.WordsJson,
            AudioPreview = false,
            MaxSeconds = SongCredits.ProMaxSeconds,
        };
        Result<string> submitted;
        using (var stream = new MemoryStream(audio.Value, writable: false))
            submitted = await api.SubmitAsync(stream, "song.mp3", options, ct);
        if (submitted.IsFailure)
            return submitted.Error;

        var isPro = await ProStatus.IsProAsync(db, clock, song.UserId, ct);
        var job = TranscriptionJob.RecordSong(submitted.Value, song.UserId, clock.UtcNow, song.DeviceFingerprint, wasPro: isPro);
        job.StampAccess(SongAccess.Whole);
        job.MarkMusicSong(song.Id);
        job.KeyBy(key);
        job.NameFromPage(song.Title);
        db.TranscriptionJobs.Add(job);
        song.Read(submitted.Value);
        song.Release();
        await db.SaveChangesAsync(ct);
        return submitted.Value;
    }

    /// <summary>
    /// Moves a written song on once its job is settled: <see cref="MusicStatus.Done"/> with the sheet it was filed as, or
    /// <see cref="MusicStatus.Failed"/> with the job's own code (<see cref="MusicErrors.NoSheet"/> when it was filed as nothing).
    /// A job not settled or not yet filed leaves it. Written straight to the row on the status it was read with, so it never
    /// overwrites a move made meanwhile and leaves nothing pending in <paramref name="db"/> for the caller's next save. Then
    /// tells <paramref name="events"/>. Returns whether it moved the song.
    /// </summary>
    public static async Task<bool> FollowAsync(
        IApplicationDbContext db, TranscriptionJob job, IJobEvents? events, DateTime utcNow, CancellationToken ct)
    {
        if (job.MusicSongId is not { } songId || job.SettledAtUtc is null)
            return false;

        MusicStatus to;
        int moved;
        if (job.ResultJson is null)
        {
            var code = string.IsNullOrWhiteSpace(job.FailureCode) ? MusicErrors.ReadFailed.Code : job.FailureCode.Trim();
            code = code.Length <= MusicSong.CodeMaxLength ? code : code[..MusicSong.CodeMaxLength];
            to = MusicStatus.Failed;
            moved = await Reading(db, songId, job.JobId).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.Status, MusicStatus.Failed)
                .SetProperty(s => s.FailureCode, code)
                .SetProperty(s => s.ClaimedAtUtc, (DateTime?)null)
                .SetProperty(s => s.CompletedAtUtc, utcNow), ct);
        }
        else
        {
            if (job.AutoSavedAtUtc is null)
                return false;
            var sheetId = await db.Transcriptions
                .Where(t => t.UserId == job.UserId && t.SourceJobId == job.JobId)
                .Select(t => (Guid?)t.Id)
                .FirstOrDefaultAsync(ct);
            if (sheetId is { } saved)
            {
                to = MusicStatus.Done;
                moved = await Reading(db, songId, job.JobId).ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.Status, MusicStatus.Done)
                    .SetProperty(s => s.SavedId, saved)
                    .SetProperty(s => s.ClaimedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.CompletedAtUtc, utcNow), ct);
            }
            else
            {
                to = MusicStatus.Failed;
                moved = await Reading(db, songId, job.JobId).ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.Status, MusicStatus.Failed)
                    .SetProperty(s => s.FailureCode, MusicErrors.NoSheet.Code)
                    .SetProperty(s => s.ClaimedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.CompletedAtUtc, utcNow), ct);
            }
        }
        if (moved != 1)
            return false;
        MusicEvents.Tell(events, songId, to);
        return true;
    }

    /// <inheritdoc cref="FollowAsync(IApplicationDbContext, TranscriptionJob, IJobEvents?, DateTime, CancellationToken)"/>
    /// <remarks>The job looked up by its worker id: a song whose job row is gone is left to the worker's sweep.</remarks>
    public static async Task<bool> FollowAsync(
        IApplicationDbContext db, Guid songId, IJobEvents? events, DateTime utcNow, CancellationToken ct)
    {
        var jobId = await db.MusicSongs.AsNoTracking()
            .Where(s => s.Id == songId && s.Status == MusicStatus.Reading)
            .Select(s => s.JobId)
            .FirstOrDefaultAsync(ct);
        if (jobId is null)
            return false;
        var job = await db.TranscriptionJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.JobId == jobId && j.MusicSongId == songId, ct);
        return job is not null && await FollowAsync(db, job, events, utcNow, ct);
    }

    private static IQueryable<MusicSong> Reading(IApplicationDbContext db, Guid songId, string jobId)
        => db.MusicSongs.Where(s => s.Id == songId && s.Status == MusicStatus.Reading && s.JobId == jobId);
}
