using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Analytics.Queries;

/// <summary>The console's Music page for a window (default the last 30 days). See <see cref="MusicAnalyticsDto"/>.</summary>
/// <param name="From">Inclusive start date (WAT). Null means <paramref name="To"/> minus 30 days.</param>
/// <param name="To">Inclusive end date (WAT). Null means now.</param>
public sealed record GetMusicAnalyticsQuery(DateTime? From = null, DateTime? To = null) : IRequest<Result<MusicAnalyticsDto>>;

/// <remarks>
/// Aggregates off the <c>MusicSong</c> and <c>MusicGroove</c> rows asked in the window, never a person's words, idea, style text or
/// Claude's draft (the request JSON is read only for its style and language ids). Read in memory like the console's other pages.
/// <para>Credits are the rows' own <c>Generations</c>, counted and saved before each ElevenLabs send, times
/// <see cref="MusicAnalytics.CreditsPerGeneration"/>. Trial against Pro is the row's <c>Trial</c>, stamped at the request.</para>
/// </remarks>
public sealed class GetMusicAnalyticsQueryHandler : IRequestHandler<GetMusicAnalyticsQuery, Result<MusicAnalyticsDto>>
{
    private const int DefaultWindowDays = 30;

    /// <summary>What one ElevenLabs generation costs in its credits.</summary>
    public const int CreditsPerGeneration = MusicAnalytics.CreditsPerGeneration;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;

    public GetMusicAnalyticsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    private sealed record Asked(string? Style, string? Language);

    public async Task<Result<MusicAnalyticsDto>> Handle(GetMusicAnalyticsQuery request, CancellationToken ct)
    {
        var rangeResult = AnalyticsRange.Create(request.From, request.To, DefaultWindowDays, _clock.UtcNow);
        if (rangeResult.IsFailure)
            return rangeResult.Error;
        var range = rangeResult.Value;

        var songs = await _db.MusicSongs.AsNoTracking()
            .Where(s => s.CreatedAtUtc >= range.FromUtc && s.CreatedAtUtc < range.ToUtc)
            .Select(s => new
            {
                s.CreatedAtUtc, s.RequestJson, s.Status, s.FailureCode, s.SavedId, s.Generations, s.Trial,
            })
            .ToListAsync(ct);
        var grooves = await _db.MusicGrooves.AsNoTracking()
            .Where(g => g.CreatedAtUtc >= range.FromUtc && g.CreatedAtUtc < range.ToUtc)
            .Select(g => new { g.CreatedAtUtc, g.Feel, g.Status, g.FailureCode, g.Generations })
            .ToListAsync(ct);

        var generations = songs.Sum(s => s.Generations) + grooves.Sum(g => g.Generations);

        // ── The sheets' confidence ──
        var savedIds = songs.Where(s => s.Status == MusicStatus.Done && s.SavedId != null).Select(s => s.SavedId!.Value).ToList();
        var confidences = savedIds.Count == 0
            ? []
            : await _db.Transcriptions.AsNoTracking().Where(t => savedIds.Contains(t.Id)).Select(t => t.OverallConfidence).ToListAsync(ct);

        var asked = songs.Select(s => Read(s.RequestJson)).ToList();

        var failures = songs.Where(s => s.Status == MusicStatus.Failed).Select(s => s.FailureCode)
            .Concat(grooves.Where(g => g.Status == MusicStatus.Failed).Select(g => g.FailureCode))
            .Select(c => c ?? "unknown")
            .GroupBy(c => c)
            .Select(g => new MusicFailureDto(g.Key, g.Count()))
            .OrderByDescending(f => f.Count).ThenBy(f => f.Code, StringComparer.Ordinal)
            .ToList();

        var songDays = songs.GroupBy(s => AnalyticsRange.LocalDateOf(s.CreatedAtUtc)).ToDictionary(g => g.Key);
        var grooveDays = grooves.GroupBy(g => AnalyticsRange.LocalDateOf(g.CreatedAtUtc)).ToDictionary(g => g.Key);
        var days = range.LocalDates().Select(day =>
        {
            songDays.TryGetValue(day, out var sd);
            grooveDays.TryGetValue(day, out var gd);
            return new MusicDayDto(
                day.ToString("yyyy-MM-dd"), sd?.Count() ?? 0, gd?.Count() ?? 0,
                (sd?.Count(s => s.Status == MusicStatus.Failed) ?? 0) + (gd?.Count(g => g.Status == MusicStatus.Failed) ?? 0));
        }).ToList();

        return new MusicAnalyticsDto(
            range.FromUtc, range.ToUtc, days,
            Counts(asked.Select(a => a.Style)),
            Counts(asked.Select(a => a.Language)),
            Counts(grooves.Select(g => g.Feel)),
            failures,
            songs.Count, grooves.Count, generations, (long)generations * CreditsPerGeneration,
            songs.Count(s => s.Trial), songs.Count(s => !s.Trial),
            confidences.Count == 0 ? null : Math.Round(confidences.Average(), 3));
    }

    private static Asked Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            string? Text(string name) => doc.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            return new Asked(Text("style"), Text("language"));
        }
        catch (JsonException)
        {
            return new Asked(null, null);
        }
    }

    private static IReadOnlyList<MusicCountDto> Counts(IEnumerable<string?> ids)
        => ids.Select(i => string.IsNullOrWhiteSpace(i) ? "unknown" : i)
            .GroupBy(i => i)
            .Select(g => new MusicCountDto(g.Key, g.Count()))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
}

/// <summary>The constants the Music page's money reads.</summary>
public static class MusicAnalytics
{
    /// <summary>ElevenLabs credits one Music generation costs.</summary>
    public const int CreditsPerGeneration = 2_292;
}
