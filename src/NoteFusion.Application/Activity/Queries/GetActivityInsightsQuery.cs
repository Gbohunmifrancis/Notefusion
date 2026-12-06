using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Activity.Queries;

/// <summary>
/// The Activity page's Insights: what accounts did in a window, read off the same three sources as the feed (the server's
/// <see cref="UserActivity"/> rows, the phone's <see cref="AppEvent"/>s and the website's signed-in actions), customers
/// only. How many actions and people against the window before, phone against web, a day at a time, the hours of the day
/// (West Africa Time), the actions people take most (each with how many people took it), the phone screens opened most,
/// and the most active people with what they did most.
/// </summary>
/// <remarks>
/// Each source is read for its window up to <see cref="RowCap"/> rows (newest first) and folded in memory; past it the
/// answer says <c>Truncated</c>. The phone's background noise (the app brought up or put away) is left out, and a phone
/// event the server records itself is counted once (<see cref="ActivityNames.ServerTwinAppEvents"/>).
/// </remarks>
public sealed record GetActivityInsightsQuery(DateTime? From = null, DateTime? To = null, string? Client = null)
    : IRequest<Result<ActivityInsightsDto>>
{
    public const int RowCap = 150_000;
    public const int MaxDays = 92;
    public const int TopActions = 15;
    public const int TopPeople = 10;
    public const int TopScreens = 10;
}

/// <param name="Daily">One entry per West Africa day of the window.</param>
/// <param name="ByHour">24 counts, hour 0 to 23 West Africa Time.</param>
public sealed record ActivityInsightsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    int Actions,
    int People,
    int PhoneActions,
    int WebActions,
    int PreviousActions,
    int PreviousPeople,
    IReadOnlyList<ActivityDayDto> Daily,
    IReadOnlyList<int> ByHour,
    IReadOnlyList<ActivityActionDto> TopActions,
    IReadOnlyList<CategoryCountDto> Screens,
    IReadOnlyList<ActivityPersonDto> TopPeople,
    bool Truncated);

/// <param name="Date">"yyyy-MM-dd", West Africa Time.</param>
public sealed record ActivityDayDto(string Date, int Actions, int People);

/// <param name="Where">"phone", "web" or "both".</param>
public sealed record ActivityActionDto(string Name, string Title, int Count, int People, string Where);

public sealed record ActivityPersonDto(
    Guid UserId, string? Name, string? Email, string? Country, int Actions, int ActiveDays, DateTime LastAtUtc, string? TopAction);

public sealed class GetActivityInsightsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<GetActivityInsightsQuery, Result<ActivityInsightsDto>>
{
    private sealed record Row(Guid UserId, string Name, string Client, DateTime At);

    private static readonly string[] Background = ["app_foreground", "app_background", "app_open", "screen_view"];

    public async Task<Result<ActivityInsightsDto>> Handle(GetActivityInsightsQuery request, CancellationToken ct)
    {
        var range = AnalyticsRange.Create(request.From, request.To, 7, clock.UtcNow);
        if (range.IsFailure)
            return range.Error;
        var window = range.Value;
        if (window.DayCount > GetActivityInsightsQuery.MaxDays)
            return Error.Validation("ANALYTICS_RANGE_TOO_WIDE", $"Pick at most {GetActivityInsightsQuery.MaxDays} days.");
        var client = request.Client?.Trim().ToLowerInvariant() switch { "phone" => "phone", "web" => "web", _ => null };

        var (rows, truncated) = await ReadAsync(window.FromUtc, window.ToUtc, client, ct);
        var previous = window.PreviousPeriod();
        var (before, _) = await ReadAsync(previous.FromUtc, previous.ToUtc, client, ct);

        var byDay = rows.GroupBy(r => AnalyticsRange.LocalDateOf(r.At))
            .ToDictionary(g => g.Key, g => (Actions: g.Count(), People: g.Select(r => r.UserId).Distinct().Count()));
        var daily = window.LocalDates().Select(day =>
        {
            var (actions, people) = byDay.GetValueOrDefault(day);
            return new ActivityDayDto(day.ToString("yyyy-MM-dd"), actions, people);
        }).ToList();

        var byHour = new int[24];
        foreach (var row in rows)
            byHour[(row.At + AnalyticsRange.ReportingOffset).Hour]++;

        var topActions = rows
            .GroupBy(r => r.Name)
            .Select(g =>
            {
                var phone = g.Any(r => r.Client == "phone");
                var web = g.Any(r => r.Client == "web");
                return new ActivityActionDto(
                    g.Key, ActivityNames.TitleOrName(g.Key), g.Count(), g.Select(r => r.UserId).Distinct().Count(),
                    phone && web ? "both" : phone ? "phone" : "web");
            })
            .OrderByDescending(a => a.Count)
            .ThenBy(a => a.Title)
            .Take(GetActivityInsightsQuery.TopActions)
            .ToList();

        var people = rows
            .GroupBy(r => r.UserId)
            .Select(g => new
            {
                UserId = g.Key,
                Actions = g.Count(),
                Days = g.Select(r => AnalyticsRange.LocalDateOf(r.At)).Distinct().Count(),
                Last = g.Max(r => r.At),
                Top = g.GroupBy(r => r.Name).OrderByDescending(n => n.Count()).First().Key,
            })
            .OrderByDescending(p => p.Actions)
            .ThenByDescending(p => p.Last)
            .Take(GetActivityInsightsQuery.TopPeople)
            .ToList();
        var ids = people.Select(p => p.UserId).ToList();
        var names = await db.RealUsers().AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email, u.Country })
            .ToDictionaryAsync(u => u.Id, ct);
        var topPeople = people.Select(p =>
        {
            var u = names.GetValueOrDefault(p.UserId);
            return new ActivityPersonDto(p.UserId, u?.FullName, u?.Email, u?.Country, p.Actions, p.Days, p.Last,
                ActivityNames.TitleOrName(p.Top));
        }).ToList();

        var screens = client == "web"
            ? []
            : (await db.RealAppEvents().AsNoTracking()
                    .Where(e => e.Name == "screen_view" && e.OccurredAtUtc >= window.FromUtc && e.OccurredAtUtc < window.ToUtc)
                    .OrderByDescending(e => e.OccurredAtUtc)
                    .Take(GetActivityInsightsQuery.RowCap)
                    .Select(e => e.Detail)
                    .ToListAsync(ct))
                .Select(detail => AppEvent.ParseDetail(detail).GetValueOrDefault("screen"))
                .Where(screen => !string.IsNullOrWhiteSpace(screen))
                .GroupBy(screen => screen!)
                .Select(g => new CategoryCountDto(g.Key, g.Count()))
                .OrderByDescending(s => s.Count)
                .Take(GetActivityInsightsQuery.TopScreens)
                .ToList();

        return new ActivityInsightsDto(
            window.FromUtc, window.ToUtc,
            rows.Count, rows.Select(r => r.UserId).Distinct().Count(),
            rows.Count(r => r.Client == "phone"), rows.Count(r => r.Client == "web"),
            before.Count, before.Select(r => r.UserId).Distinct().Count(),
            daily, byHour, topActions, screens, topPeople, truncated);
    }

    private async Task<(List<Row> Rows, bool Truncated)> ReadAsync(DateTime from, DateTime to, string? client, CancellationToken ct)
    {
        var cap = GetActivityInsightsQuery.RowCap;
        var rows = new List<Row>();
        var truncated = false;

        var server = db.RealActivities().AsNoTracking()
            .Where(a => a.OccurredAtUtc >= from && a.OccurredAtUtc < to && a.Name != UserActivity.SignUp);
        if (client is not null) server = server.Where(a => a.Client == client);
        var serverRows = await server.OrderByDescending(a => a.OccurredAtUtc).Take(cap)
            .Select(a => new Row(a.UserId, a.Name, a.Client ?? "web", a.OccurredAtUtc)).ToListAsync(ct);
        truncated |= serverRows.Count == cap;
        rows.AddRange(serverRows);

        if (client != "web")
        {
            var twins = ActivityNames.ServerTwinAppEvents;
            var background = Background;
            var appRows = await db.RealAppEvents().AsNoTracking()
                .Where(e => e.OccurredAtUtc >= from && e.OccurredAtUtc < to && !twins.Contains(e.Name) && !background.Contains(e.Name))
                .OrderByDescending(e => e.OccurredAtUtc).Take(cap)
                .Select(e => new Row(e.UserId, e.Name, "phone", e.OccurredAtUtc)).ToListAsync(ct);
            truncated |= appRows.Count == cap;
            rows.AddRange(appRows);
        }

        if (client != "phone")
        {
            var webRows = await db.RealWebEvents().AsNoTracking()
                .Where(e => e.Kind == WebEvent.Action && e.UserId != null && e.OccurredAtUtc >= from && e.OccurredAtUtc < to)
                .OrderByDescending(e => e.OccurredAtUtc).Take(cap)
                .Select(e => new Row(e.UserId!.Value, e.Name ?? "Action", "web", e.OccurredAtUtc)).ToListAsync(ct);
            truncated |= webRows.Count == cap;
            rows.AddRange(webRows);
        }

        return (rows, truncated);
    }
}
