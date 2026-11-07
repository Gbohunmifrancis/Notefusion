using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Studio;

/// <summary>A row in the studio's list.</summary>
public sealed record StudioProjectSummaryDto(
    Guid Id, string Title, string Artist, string Format, string Status, string? StatusDetail, bool HasSheet,
    bool? PassesRules, DateTime UpdatedAtUtc);

/// <summary>
/// One song as the studio page shows it. <c>Checks</c> and <c>Summary</c> are the worker's own JSON. <c>ReadingPercent</c>
/// is how far the engine is through reading it (0 while it waits its turn), only while it is being read.
/// </summary>
public sealed record StudioProjectDto(
    Guid Id, string Title, string Artist, string Writers, string CopyrightNotice, string Arranger, string Format,
    string Lyrics, string? SourceUrl, string? SourceFileName, string Status, string? StatusDetail, StudioReadingDto? Reading,
    bool HasSheet, string? ArrangedFormat, DateTime? ArrangedAtUtc, JsonElement? Checks, JsonElement? Summary,
    string Description, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, int? ReadingPercent = null);

/// <summary>What the engine heard, in brief: enough to know the read is the song meant.</summary>
public sealed record StudioReadingDto(string? Key, string? TimeSignature, int? Tempo, int Notes, int Chords, double? Seconds);

public static class StudioErrors
{
    public static readonly Error NotFound = Error.NotFound("STUDIO_NOT_FOUND", "That studio song is not there any more.");

    public static readonly Error NoSource =
        Error.Validation("STUDIO_NO_SOURCE", "Give the song as a link or as an uploaded recording.");

    public static readonly Error NotRead =
        Error.Validation("STUDIO_NOT_READ", "Read the song first: the arrangement is built on the engine's reading of it.");

    public static readonly Error CreditsMissing = Error.Validation("STUDIO_CREDITS_MISSING",
        "Paste the title, the writer credit and the copyright notice from the song's ArrangeMe catalogue entry first.");

    public static readonly Error NoSheet = Error.NotFound("STUDIO_NO_SHEET", "Arrange the song first.");
}

internal static class StudioAccess
{
    public static bool IsAdmin(ICurrentUser user) => user.UserId is not null && user.Role == UserRole.Admin;

    public static StudioReadingDto? Reading(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int Count(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;
            int? tempo = root.TryGetProperty("tempo", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : null;
            double? seconds = root.TryGetProperty("duration_sec", out var d) && d.ValueKind == JsonValueKind.Number && d.GetDouble() > 0
                ? Math.Round(d.GetDouble(), 1) : null;
            return new StudioReadingDto(Str("key_name"), Str("time_signature"), tempo, Count("notes"), Count("chords"), seconds);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonElement? Json(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether every one of ArrangeMe's own rules ("must") passed on the latest sheet.</summary>
    public static bool? PassesRules(string? checksJson)
    {
        if (Json(checksJson) is not { ValueKind: JsonValueKind.Array } checks)
            return null;
        foreach (var c in checks.EnumerateArray())
        {
            var must = c.TryGetProperty("level", out var level) && level.GetString() == "must";
            var ok = c.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            if (must && !ok)
                return false;
        }
        return true;
    }

    public static StudioProjectDto Dto(StudioProject p, int? readingPercent = null) => new(
        p.Id, p.Title, p.Artist, p.Writers, p.CopyrightNotice, p.Arranger, p.Format, p.Lyrics, p.SourceUrl, p.SourceFileName,
        p.Status.ToString(), p.StatusDetail, Reading(p.ReadingJson), p.PdfBytes is { Length: > 0 }, p.ArrangedFormat,
        p.ArrangedAtUtc, Json(p.ChecksJson), Json(p.SummaryJson), StudioDescription.For(p), p.CreatedAtUtc, p.UpdatedAtUtc,
        p.Status == StudioStatus.Reading ? readingPercent : null);
}

// ── List and read ─────────────────────────────────────────────────────────────

public sealed record ListStudioProjectsQuery : IRequest<Result<IReadOnlyList<StudioProjectSummaryDto>>>;

public sealed class ListStudioProjectsQueryHandler(IApplicationDbContext db, ICurrentUser user)
    : IRequestHandler<ListStudioProjectsQuery, Result<IReadOnlyList<StudioProjectSummaryDto>>>
{
    public async Task<Result<IReadOnlyList<StudioProjectSummaryDto>>> Handle(ListStudioProjectsQuery request, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var rows = await db.StudioProjects.AsNoTracking()
            .OrderByDescending(p => p.UpdatedAtUtc)
            .Select(p => new { p.Id, p.Title, p.Artist, p.Format, p.Status, p.StatusDetail, HasSheet = p.ArrangedAtUtc != null, p.ChecksJson, p.UpdatedAtUtc })
            .Take(500)
            .ToListAsync(ct);
        IReadOnlyList<StudioProjectSummaryDto> list = rows.Select(r => new StudioProjectSummaryDto(r.Id, r.Title, r.Artist,
            r.Format, r.Status.ToString(), r.StatusDetail, r.HasSheet, StudioAccess.PassesRules(r.ChecksJson), r.UpdatedAtUtc)).ToList();
        return Result.Success(list);
    }
}

/// <summary>One song; a song still being read is asked after first, so the page sees the engine's latest word.</summary>
public sealed record GetStudioProjectQuery(Guid Id) : IRequest<Result<StudioProjectDto>>;

public sealed class GetStudioProjectQueryHandler(IApplicationDbContext db, ICurrentUser user, IStudioEngine engine, IDateTimeProvider clock)
    : IRequestHandler<GetStudioProjectQuery, Result<StudioProjectDto>>
{
    public async Task<Result<StudioProjectDto>> Handle(GetStudioProjectQuery request, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var project = await db.StudioProjects.FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (project is null)
            return StudioErrors.NotFound;
        int? percent = null;
        if (project.Status == StudioStatus.Reading)
        {
            percent = await StudioReads.FollowAsync(project, engine, clock.UtcNow, ct);
            await db.SaveChangesAsync(ct);
        }
        return StudioAccess.Dto(project, percent);
    }

    public static int Percent(StudioReadingStatus s) => StudioReads.Percent(s);

    public static string Progress(StudioReadingStatus s) => StudioReads.Progress(s);
}

/// <summary>
/// A read on the engine, followed to its end: by the page while it is open, and every 30 seconds by the
/// <c>StudioReadsWorker</c> whether or not anyone is looking, so leaving the page never loses a song (the engine
/// keeps a finished job's result for 15 minutes only).
/// </summary>
public static class StudioReads
{
    /// <summary>
    /// Asks the engine where the song's read stands and keeps the outcome on the project: the reading once done, a plain
    /// reason if it failed or the engine lost it, else the progress line. The percent while it is still going; the
    /// caller saves. An engine that cannot be reached for now changes nothing: the read is still the engine's.
    /// </summary>
    public static async Task<int?> FollowAsync(StudioProject project, IStudioEngine engine, DateTime now, CancellationToken ct)
    {
        if (project.Status != StudioStatus.Reading || project.WorkerJobId is not { } jobId)
            return null;
        var status = await engine.ReadingAsync(jobId, ct);
        if (status.IsFailure)
        {
            if (status.Error.Type == ErrorType.NotFound)
                project.ReadingFailed("The engine lost this read (it restarted). Read the song again.", now);
            return null;
        }
        if (status.Value is { Status: "done", ReadingJson: { } reading })
        {
            project.Read(reading, now);
            return null;
        }
        if (status.Value.Status is "failed" or "done")
        {
            project.ReadingFailed(status.Value.Error ?? "The engine could not read this song.", now);
            return null;
        }
        project.ReadingProgress(Progress(status.Value), now);
        return Percent(status.Value);
    }

    /// <summary>The engine's own measure of how far the read is: fetching takes it to 10%, lifting the voice out of the band
    /// to 55%, reading the tune and chords the rest. Never 100 until the reading is in hand; 0 while it waits its turn.</summary>
    public static int Percent(StudioReadingStatus s) =>
        s.Status == "pending" ? 0 : Math.Clamp((int)Math.Floor(s.Progress * 100), 0, 99);

    /// <summary>What the read is doing, by the engine's stage, or by its progress where the stage says less (an upload
    /// reports "transcribing" while its voice is lifted out); while it waits, how many transcriptions are ahead of it.</summary>
    public static string Progress(StudioReadingStatus s)
    {
        if (s.Status == "pending")
            return s.QueuePosition is > 0 and var ahead
                ? $"Waiting: {ahead} {(ahead == 1 ? "transcription" : "transcriptions")} ahead of it"
                : "Next: it starts the moment no one else is being transcribed";
        if (s.Stage == "fetching" || s.Progress < 0.10 && s.Stage != "transcribing")
            return "Fetching the song";
        return s.Progress < 0.55 ? "Lifting the voice out of the band" : "Reading the tune and the chords";
    }
}

/// <summary>
/// Follows every song still being read (the <c>StudioReadsWorker</c>, every 30 seconds), so a read finishes and is kept
/// whether or not the page is open. The number of reads that ended this run.
/// </summary>
public sealed record FollowStudioReadsCommand : IRequest<Result<int>>;

public sealed class FollowStudioReadsCommandHandler(IApplicationDbContext db, IStudioEngine engine, IDateTimeProvider clock)
    : IRequestHandler<FollowStudioReadsCommand, Result<int>>
{
    public async Task<Result<int>> Handle(FollowStudioReadsCommand request, CancellationToken ct)
    {
        var reading = await db.StudioProjects.Where(p => p.Status == StudioStatus.Reading)
            .OrderBy(p => p.UpdatedAtUtc).Take(20).ToListAsync(ct);
        var ended = 0;
        foreach (var project in reading)
        {
            await StudioReads.FollowAsync(project, engine, clock.UtcNow, ct);
            if (project.Status != StudioStatus.Reading)
                ended++;
        }
        if (reading.Count > 0)
            await db.SaveChangesAsync(ct);
        return ended;
    }
}

// ── Save and delete ───────────────────────────────────────────────────────────

/// <summary>Creates a song (no <c>Id</c>) or updates one: the catalogue's words, the format and the lyrics.</summary>
public sealed record SaveStudioProjectCommand(
    Guid? Id, string Title, string Artist, string Writers, string CopyrightNotice, string Arranger, string Format,
    string Lyrics) : IRequest<Result<StudioProjectDto>>;

public sealed class SaveStudioProjectCommandValidator : AbstractValidator<SaveStudioProjectCommand>
{
    public SaveStudioProjectCommandValidator()
    {
        RuleFor(x => x.Title).NotNull().MaximumLength(StudioProject.TitleMaxLength);
        RuleFor(x => x.Artist).NotNull().MaximumLength(StudioProject.ArtistMaxLength);
        RuleFor(x => x.Writers).NotNull().MaximumLength(StudioProject.WritersMaxLength);
        RuleFor(x => x.CopyrightNotice).NotNull().MaximumLength(StudioProject.CopyrightMaxLength);
        RuleFor(x => x.Arranger).NotNull().MaximumLength(StudioProject.ArrangerMaxLength);
        RuleFor(x => x.Lyrics).NotNull().MaximumLength(StudioProject.LyricsMaxLength);
        RuleFor(x => x.Format).Must(f => StudioProject.Formats.Contains(f)).WithMessage("The format is SATB choir or easy piano.");
    }
}

public sealed class SaveStudioProjectCommandHandler(IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock)
    : IRequestHandler<SaveStudioProjectCommand, Result<StudioProjectDto>>
{
    public async Task<Result<StudioProjectDto>> Handle(SaveStudioProjectCommand r, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var now = clock.UtcNow;
        StudioProject? project;
        if (r.Id is { } id)
        {
            project = await db.StudioProjects.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (project is null)
                return StudioErrors.NotFound;
        }
        else
        {
            project = StudioProject.Create(user.UserId!.Value, now);
            db.StudioProjects.Add(project);
        }
        project.Describe(r.Title ?? "", r.Artist ?? "", r.Writers ?? "", r.CopyrightNotice ?? "", r.Arranger ?? "", r.Format,
            r.Lyrics ?? "", now);
        await db.SaveChangesAsync(ct);
        return StudioAccess.Dto(project);
    }
}

public sealed record DeleteStudioProjectCommand(Guid Id) : IRequest<Result>;

public sealed class DeleteStudioProjectCommandHandler(IApplicationDbContext db, ICurrentUser user)
    : IRequestHandler<DeleteStudioProjectCommand, Result>
{
    public async Task<Result> Handle(DeleteStudioProjectCommand request, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var project = await db.StudioProjects.FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (project is null)
            return StudioErrors.NotFound;
        db.StudioProjects.Remove(project);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ── Read and arrange ──────────────────────────────────────────────────────────

/// <summary>Sends the song to the engine's studio lane: a link, or an uploaded recording (its voice isolated first).</summary>
public sealed record ReadStudioSongCommand(Guid Id, string? Url, Stream? Audio, string? FileName) : IRequest<Result<StudioProjectDto>>;

public sealed class ReadStudioSongCommandHandler(IApplicationDbContext db, ICurrentUser user, IStudioEngine engine, IDateTimeProvider clock)
    : IRequestHandler<ReadStudioSongCommand, Result<StudioProjectDto>>
{
    public async Task<Result<StudioProjectDto>> Handle(ReadStudioSongCommand request, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var project = await db.StudioProjects.FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (project is null)
            return StudioErrors.NotFound;
        var url = request.Url?.Trim();
        Result<string> job;
        if (request.Audio is not null)
            job = await engine.ReadUploadAsync(request.Audio, request.FileName ?? "song.mp3", ct);
        else if (!string.IsNullOrEmpty(url) && url.Length <= StudioProject.SourceUrlMaxLength
                 && Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme is "https" or "http")
            job = await engine.ReadLinkAsync(url, ct);
        else
            return StudioErrors.NoSource;
        if (job.IsFailure)
            return job.Error;
        var name = request.Audio is null ? null : Path.GetFileName(request.FileName ?? "");
        project.StartReading(job.Value, request.Audio is null ? url : null,
            name is { Length: > StudioProject.FileNameMaxLength } ? name[..StudioProject.FileNameMaxLength] : name, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return StudioAccess.Dto(project);
    }
}

/// <summary>Arranges the song in its format from the stored reading and keeps the PDF, MusicXML and checks.</summary>
public sealed record ArrangeStudioSongCommand(Guid Id) : IRequest<Result<StudioProjectDto>>;

public sealed class ArrangeStudioSongCommandHandler(IApplicationDbContext db, ICurrentUser user, IStudioEngine engine, IDateTimeProvider clock)
    : IRequestHandler<ArrangeStudioSongCommand, Result<StudioProjectDto>>
{
    public async Task<Result<StudioProjectDto>> Handle(ArrangeStudioSongCommand request, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var project = await db.StudioProjects.FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (project is null)
            return StudioErrors.NotFound;
        if (project.ReadingJson is null)
            return StudioErrors.NotRead;
        if (string.IsNullOrWhiteSpace(project.Title) || string.IsNullOrWhiteSpace(project.Writers)
            || string.IsNullOrWhiteSpace(project.CopyrightNotice))
            return StudioErrors.CreditsMissing;
        var sheet = await engine.ArrangeAsync(new StudioArrangeRequest(project.ReadingJson, project.Format, project.Title,
            project.Writers, project.CopyrightNotice, project.Arranger, project.Artist, project.Lyrics), ct);
        if (sheet.IsFailure)
            return sheet.Error;
        project.Arranged(sheet.Value.Pdf, sheet.Value.MusicXml, sheet.Value.ChecksJson, sheet.Value.SummaryJson, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return StudioAccess.Dto(project);
    }
}

/// <summary>The latest sheet as a file: <c>pdf</c> to upload to ArrangeMe, <c>musicxml</c> to polish in MuseScore.</summary>
public sealed record GetStudioFileQuery(Guid Id, string Kind) : IRequest<Result<StudioFileDto>>;

public sealed record StudioFileDto(byte[] Content, string ContentType, string FileName);

public sealed class GetStudioFileQueryHandler(IApplicationDbContext db, ICurrentUser user)
    : IRequestHandler<GetStudioFileQuery, Result<StudioFileDto>>
{
    public async Task<Result<StudioFileDto>> Handle(GetStudioFileQuery request, CancellationToken ct)
    {
        if (!StudioAccess.IsAdmin(user))
            return AdminErrors.NotAuthenticated;
        var p = await db.StudioProjects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.Id, ct);
        if (p is null)
            return StudioErrors.NotFound;
        var stem = StudioDescription.FileStem(p);
        if (request.Kind == "pdf" && p.PdfBytes is { Length: > 0 } pdf)
            return new StudioFileDto(pdf, "application/pdf", stem + ".pdf");
        if (request.Kind == "musicxml" && !string.IsNullOrEmpty(p.MusicXml))
            return new StudioFileDto(System.Text.Encoding.UTF8.GetBytes(p.MusicXml), "application/vnd.recordare.musicxml+xml", stem + ".musicxml");
        return StudioErrors.NoSheet;
    }
}
