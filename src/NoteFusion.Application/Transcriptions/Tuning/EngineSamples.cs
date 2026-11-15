using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.Tuning;

/// <summary>How long an opted-in account's recordings are kept (<see cref="EngineSample"/>).</summary>
public static class EngineSampleRules
{
    /// <summary>Every recording is held this long after it is sent, for its owner to say how it came out.</summary>
    public static readonly TimeSpan Pending = TimeSpan.FromHours(48);

    /// <summary>One its owner called off or close is kept this long for the test set.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

    /// <summary>The audio types a recording is kept as, by its file's extension; the rest as plain bytes.</summary>
    public static string ContentType(string fileName) => Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
    {
        ".m4a" or ".mp4" => "audio/mp4",
        ".aac" => "audio/aac",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".webm" => "audio/webm",
        ".ogg" or ".oga" or ".opus" => "audio/ogg",
        ".flac" => "audio/flac",
        _ => "application/octet-stream",
    };
}

public static class EngineSamples
{
    /// <summary>Whether this account keeps its recordings for the engine (the switch is on).</summary>
    public static Task<bool> WantedAsync(IApplicationDbContext db, Guid userId, CancellationToken ct)
        => db.Users.AnyAsync(u => u.Id == userId && u.HelpImprove, ct);

    /// <summary>
    /// Stores a recording as it is sent (beside the worker's submit, so it adds no wait). Best effort: a store that is off,
    /// refuses or throws gives a failure, and the job goes on exactly as it would have.
    /// </summary>
    public static async Task<Result<string>> StoreAsync(IBackingStorage storage, ILogger logger, Guid userId, byte[] audio,
        CancellationToken ct)
    {
        try
        {
            return await storage.SaveAsync(userId, audio, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "A recording for the engine's test set was not stored.");
            return ProviderErrors.Unavailable;
        }
    }

    /// <summary>Holds a stored recording for <see cref="EngineSampleRules.Pending"/> under its job. Best effort, like the store.</summary>
    public static async Task HoldAsync(IApplicationDbContext db, IDateTimeProvider clock, ILogger logger,
        Guid userId, string jobId, string storageKey, string fileName, long bytes, CancellationToken ct)
    {
        try
        {
            db.EngineSamples.Add(EngineSample.Hold(userId, jobId, storageKey, EngineSampleRules.ContentType(fileName), bytes,
                clock.UtcNow, EngineSampleRules.Pending));
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "A recording for the engine's test set was not kept.");
        }
    }

    /// <summary>
    /// The owner's verdict on a job: off or close keeps its recording <see cref="EngineSampleRules.Kept"/>; spot on lets it go.
    /// The caller saves.
    /// </summary>
    public static async Task OnVerdictAsync(IApplicationDbContext db, Guid userId, string jobId, int verdict, string? issue, DateTime now,
        CancellationToken ct)
    {
        var sample = await db.EngineSamples.FirstOrDefaultAsync(s => s.JobId == jobId && s.UserId == userId, ct);
        if (sample is null)
            return;
        if (verdict <= 3)
            sample.Keep(verdict, issue, now + EngineSampleRules.Kept);
        else
            sample.Release(now);
    }
}

public sealed record HelpImproveDto(bool HelpImprove, int Kept);

/// <summary><c>GET /api/me/help-improve</c>: the switch, and how many of the account's recordings are kept now.</summary>
public sealed record GetHelpImproveQuery : IRequest<Result<HelpImproveDto>>;

public sealed class GetHelpImproveQueryHandler : IRequestHandler<GetHelpImproveQuery, Result<HelpImproveDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _user;

    public GetHelpImproveQueryHandler(IApplicationDbContext db, ICurrentUser user)
    {
        _db = db;
        _user = user;
    }

    public async Task<Result<HelpImproveDto>> Handle(GetHelpImproveQuery request, CancellationToken ct)
    {
        if (_user.UserId is not { } userId)
            return UserErrors.NotFound;
        var on = await _db.Users.Where(u => u.Id == userId).Select(u => (bool?)u.HelpImprove).FirstOrDefaultAsync(ct);
        if (on is null)
            return UserErrors.NotFound;
        return new HelpImproveDto(on.Value, await _db.EngineSamples.CountAsync(s => s.UserId == userId, ct));
    }
}

/// <summary>
/// <c>PUT /api/me/help-improve</c>: turns "Help improve NoteFusion" on or off. Off deletes every recording kept for the
/// account at once, its files first.
/// </summary>
public sealed record SetHelpImproveCommand(bool HelpImprove) : IRequest<Result<HelpImproveDto>>;

public sealed class SetHelpImproveCommandHandler : IRequestHandler<SetHelpImproveCommand, Result<HelpImproveDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _user;
    private readonly IDateTimeProvider _clock;
    private readonly IBackingStorage _storage;

    public SetHelpImproveCommandHandler(IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IBackingStorage storage)
    {
        _db = db;
        _user = user;
        _clock = clock;
        _storage = storage;
    }

    public async Task<Result<HelpImproveDto>> Handle(SetHelpImproveCommand request, CancellationToken ct)
    {
        if (_user.UserId is not { } userId || await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) is not { } user)
            return UserErrors.NotFound;
        user.SetHelpImprove(request.HelpImprove, _clock.UtcNow);
        if (!request.HelpImprove)
        {
            var kept = await _db.EngineSamples.Where(s => s.UserId == userId).ToListAsync(ct);
            if (kept.Count > 0)
            {
                await _storage.DeleteAsync(kept.Select(s => s.StorageKey).ToList(), ct);
                _db.EngineSamples.RemoveRange(kept);
            }
        }
        await _db.SaveChangesAsync(ct);
        return new HelpImproveDto(user.HelpImprove, await _db.EngineSamples.CountAsync(s => s.UserId == userId, ct));
    }
}

/// <summary>The hourly sweep: recordings whose time is up are deleted, files first. Returns how many.</summary>
public sealed record PurgeEngineSamplesCommand : IRequest<int>;

public sealed class PurgeEngineSamplesCommandHandler : IRequestHandler<PurgeEngineSamplesCommand, int>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IBackingStorage _storage;

    public PurgeEngineSamplesCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, IBackingStorage storage)
    {
        _db = db;
        _clock = clock;
        _storage = storage;
    }

    public async Task<int> Handle(PurgeEngineSamplesCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var due = await _db.EngineSamples.Where(s => s.KeepUntilUtc <= now).OrderBy(s => s.KeepUntilUtc).Take(200).ToListAsync(ct);
        if (due.Count == 0)
            return 0;
        await _storage.DeleteAsync(due.Select(s => s.StorageKey).ToList(), ct);
        _db.EngineSamples.RemoveRange(due);
        await _db.SaveChangesAsync(ct);
        return due.Count;
    }
}

public sealed record EngineSampleNoteDto(int Pitch, double StartBeat, double Beats);

public sealed record EngineSampleSheetDto(string Key, string TimeSignature, int Tempo, IReadOnlyList<EngineSampleNoteDto> Notes);

/// <summary>
/// A kept recording as the test set reads it: what its owner said, what the engine wrote, and the sheet as its owner left it
/// (null when they never saved one). No account, name, title or words.
/// </summary>
public sealed record EngineSampleDto(Guid Id, DateTime CreatedAtUtc, int? Verdict, string? Issue, string ContentType, long Bytes,
    EngineSampleSheetDto? Heard, EngineSampleSheetDto? Kept);

/// <summary>
/// The test set: every recording kept on an off or close verdict, newest first (the console's list and the bench's
/// <c>GET /api/engine/samples</c>).
/// </summary>
public sealed record ListEngineSamplesQuery(int Limit = 200) : IRequest<Result<IReadOnlyList<EngineSampleDto>>>;

public sealed class ListEngineSamplesQueryHandler : IRequestHandler<ListEngineSamplesQuery, Result<IReadOnlyList<EngineSampleDto>>>
{
    private readonly IApplicationDbContext _db;

    public ListEngineSamplesQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<EngineSampleDto>>> Handle(ListEngineSamplesQuery request, CancellationToken ct)
    {
        var samples = await _db.EngineSamples.AsNoTracking()
            .Where(s => s.Verdict != null)
            .OrderByDescending(s => s.CreatedAtUtc)
            .Take(Math.Clamp(request.Limit, 1, 1000))
            .ToListAsync(ct);
        var jobIds = samples.Select(s => s.JobId).ToList();
        var jobs = await _db.TranscriptionJobs.AsNoTracking().Where(j => jobIds.Contains(j.JobId) && j.ResultJson != null)
            .Select(j => new { j.JobId, j.UserId, j.ResultJson }).ToListAsync(ct);
        var sheets = await _db.Transcriptions.AsNoTracking().Where(t => t.SourceJobId != null && jobIds.Contains(t.SourceJobId))
            .ToListAsync(ct);

        return samples.Select(s =>
        {
            var job = jobs.FirstOrDefault(j => j.JobId == s.JobId && j.UserId == s.UserId);
            var heard = job is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson!);
            var sheet = sheets.FirstOrDefault(t => t.SourceJobId == s.JobId && t.UserId == s.UserId);
            return new EngineSampleDto(s.Id, s.CreatedAtUtc, s.Verdict, s.Issue, s.ContentType, s.Bytes,
                heard is null ? null : new EngineSampleSheetDto(heard.Key, heard.TimeSignature, heard.Tempo,
                    heard.Notes.Select(n => new EngineSampleNoteDto(n.PitchMidi, n.StartBeat, n.DurBeats)).ToList()),
                sheet is null ? null : new EngineSampleSheetDto(sheet.Key.ToString(), sheet.TimeSignature, sheet.TempoBpm,
                    // The sheet's notes are rows of their own, read here in no order: a line is in the order it sounds.
                    sheet.Notes.OrderBy(n => n.StartBeat)
                        .Select(n => new EngineSampleNoteDto(n.PitchMidi, n.StartBeat, n.DurationBeats)).ToList()));
        }).ToList();
    }
}

public sealed record EngineSampleAudio(byte[] Bytes, string ContentType);

/// <summary>A kept recording's audio, for the bench and the console (never to its owner's devices: it is theirs already).</summary>
public sealed record GetEngineSampleAudioQuery(Guid Id) : IRequest<Result<EngineSampleAudio>>;

public sealed class GetEngineSampleAudioQueryHandler : IRequestHandler<GetEngineSampleAudioQuery, Result<EngineSampleAudio>>
{
    public static readonly Error NotFound = Error.NotFound("ENGINE_SAMPLE_NOT_FOUND", "That recording is not kept any more.");

    private readonly IApplicationDbContext _db;
    private readonly IBackingStorage _storage;

    public GetEngineSampleAudioQueryHandler(IApplicationDbContext db, IBackingStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public async Task<Result<EngineSampleAudio>> Handle(GetEngineSampleAudioQuery request, CancellationToken ct)
    {
        var sample = await _db.EngineSamples.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.Id && s.Verdict != null, ct);
        if (sample is null)
            return NotFound;
        var bytes = await _storage.ReadAsync(sample.StorageKey, ct);
        return bytes.IsFailure ? bytes.Error : new EngineSampleAudio(bytes.Value, sample.ContentType);
    }
}
