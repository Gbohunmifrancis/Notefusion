using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>One decision for the week: what to do, the measured difference behind it, and what would show it worked.</summary>
/// <param name="Confidence">"high", "medium" or "low": how much the numbers can carry.</param>
public sealed record AdvisorDecisionDto(string Title, string Evidence, string Do, string Measure, string Confidence);

/// <summary>Claude's reading of the drivers (advisor-writer.md, "The week's decisions"): at most a handful, the surest first.</summary>
public sealed record AdvisorDecisionsDto(string Headline, IReadOnlyList<AdvisorDecisionDto> Decisions, IReadOnlyList<string> Cautions);

/// <summary><c>GET /api/admin/advisor/drivers</c>: the measured drivers and the latest decisions written on them.</summary>
public sealed record GetAdvisorDriversQuery : IRequest<Result<AdvisorDriversDto>>;

/// <summary>
/// <c>POST /api/admin/advisor/drivers/decisions</c>: Claude turns the drivers into the week's decisions, kept as an
/// <see cref="AdvisorNoteKind.Decisions"/> note. The latest comes back while it is younger than
/// <see cref="AdvisorDecisionsHandlers.Keep"/>; <paramref name="Automatic"/> is the watch's, which writes one a week
/// (Monday to Sunday, Lagos) and tells the admins' consoles.
/// </summary>
public sealed record WriteAdvisorDecisionsCommand(bool Automatic = false) : IRequest<Result<AdvisorDecisionsDto>>;

public sealed class AdvisorDecisionsHandlers :
    IRequestHandler<GetAdvisorDriversQuery, Result<AdvisorDriversDto>>,
    IRequestHandler<WriteAdvisorDecisionsCommand, Result<AdvisorDecisionsDto>>
{
    /// <summary>Asked again within this long, the decisions already written come back: the cohort moves by the day.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromHours(20);

    /// <summary>Fewer people than this in the window and nothing is asked of Claude: there is nothing to decide on.</summary>
    public const int MinPeople = 40;

    public static readonly Error Thin = Error.Validation(
        "ADVISOR_DRIVERS_THIN", "Too few people joined in the window to say what drives paying yet.");

    public static readonly Error WrittenThisWeek = Error.Validation(
        "ADVISOR_DECISIONS_SKIPPED", "This week's decisions are already written.");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly ICurrentUser _currentUser;
    private readonly AdvisorSettings _settings;
    private readonly AdvisorDriversCache _drivers;
    private readonly IWebPushSender _push;

    public AdvisorDecisionsHandlers(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, ICurrentUser currentUser,
        AdvisorSettings settings, AdvisorDriversCache drivers, IWebPushSender push)
    {
        _db = db;
        _clock = clock;
        _claude = claude;
        _currentUser = currentUser;
        _settings = settings;
        _drivers = drivers;
        _push = push;
    }

    public async Task<Result<AdvisorDriversDto>> Handle(GetAdvisorDriversQuery request, CancellationToken ct)
    {
        var drivers = await _drivers.ReadAsync(_db, _clock.UtcNow, ct);
        var latest = await LatestAsync(1, ct);
        return latest.Count == 0 ? drivers : drivers with { Decisions = latest[0].Decisions, DecisionsAtUtc = latest[0].AtUtc };
    }

    public async Task<Result<AdvisorDecisionsDto>> Handle(WriteAdvisorDecisionsCommand request, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var now = _clock.UtcNow;
        var latest = await LatestAsync(1, ct);
        if (latest.Count > 0)
        {
            if (request.Automatic && latest[0].AtUtc >= WeekStart(now))
                return WrittenThisWeek;
            if (!request.Automatic && now - latest[0].AtUtc < Keep)
                return latest[0].Decisions;
        }
        var drivers = await _drivers.ReadAsync(_db, now, ct);
        if (drivers.People < MinPeople || drivers.Outcomes.All(o => o.Drivers.All(d => d.Strength == "few")))
            return Thin;
        if (await AdvisorAsks.TodayAsync(_db, now, ct) >= _settings.AsksPerDay)
            return AdvisorAiErrors.AsksSpent;

        var answer = await _claude.AskAsync(
            new ClaudeAsk(AdvisorWriterPrompt.System, Question(drivers, latest.FirstOrDefault(), now), Schema(), Effort: "medium", MaxTokens: 4000), ct);
        if (answer.IsFailure)
            return answer.Error;
        AdvisorDecisionsDto? decisions;
        try
        {
            decisions = JsonSerializer.Deserialize<AdvisorDecisionsDto>(answer.Value, Json);
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the decisions couldn't be read.");
        }
        if (decisions is not { Headline.Length: > 0, Decisions: not null })
            return AiErrors.Failed("no decisions came back.");
        decisions = decisions with { Decisions = decisions.Decisions.Take(5).ToList(), Cautions = (decisions.Cautions ?? []).Take(4).ToList() };

        _db.AdvisorNotes.Add(AdvisorNote.Create(AdvisorNoteKind.Decisions, null, request.Automatic ? null : _currentUser.UserId,
            JsonSerializer.Serialize(decisions, Json), now));
        await _db.SaveChangesAsync(ct);
        if (request.Automatic)
            await AdminConsolePush.SendToAdminsAsync(_db, _push, AdvisorDecisionsCopy.Push(decisions), ct);
        return decisions;
    }

    /// <summary>Monday 00:00 in Lagos of the week <paramref name="now"/> falls in, as UTC.</summary>
    public static DateTime WeekStart(DateTime now)
    {
        var day = GetAdvisorQueryHandler.ReportingDayStart(now);
        var local = (day + FreeTier.WestAfricaOffset).Date;
        return day.AddDays(-(((int)local.DayOfWeek + 6) % 7));
    }

    private async Task<IReadOnlyList<(AdvisorDecisionsDto Decisions, DateTime AtUtc)>> LatestAsync(int take, CancellationToken ct)
    {
        var notes = await _db.AdvisorNotes.AsNoTracking().Where(n => n.Kind == AdvisorNoteKind.Decisions)
            .OrderByDescending(n => n.CreatedAtUtc).Take(take).Select(n => new { n.Json, n.CreatedAtUtc }).ToListAsync(ct);
        var read = new List<(AdvisorDecisionsDto, DateTime)>();
        foreach (var n in notes)
        {
            try
            {
                if (JsonSerializer.Deserialize<AdvisorDecisionsDto>(n.Json, Json) is { } d)
                    read.Add((d, n.CreatedAtUtc));
            }
            catch (JsonException)
            {
                // A note that no longer reads is as good as not written.
            }
        }
        return read;
    }

    /// <summary>The question: the measured table and, when there are some, the decisions made last time, so the answer can say what moved.</summary>
    public static string Question(AdvisorDriversDto drivers, (AdvisorDecisionsDto Decisions, DateTime AtUtc)? last, DateTime now)
    {
        var b = new StringBuilder();
        b.Append($"Now: {now:yyyy-MM-dd HH:mm} UTC.\n\n<first_week_drivers>\n")
            .Append(JsonSerializer.Serialize(ForClaude(drivers), Json))
            .Append("\n</first_week_drivers>\n\n");
        if (last is { } l)
            b.Append($"<decisions_written_{l.AtUtc:yyyy_MM_dd}>\n").Append(JsonSerializer.Serialize(l.Decisions, Json))
                .Append($"\n</decisions_written_{l.AtUtc:yyyy_MM_dd}>\n\n");
        b.Append("Write the week's decisions.");
        return b.ToString();
    }

    /// <summary>The drivers as Claude is shown them: the window, each outcome's base rate, and each behaviour's counts and test.</summary>
    public static object ForClaude(AdvisorDriversDto drivers) => new
    {
        JoinedFrom = drivers.FromUtc.ToString("yyyy-MM-dd"),
        JoinedBefore = drivers.ToUtc.ToString("yyyy-MM-dd"),
        drivers.People,
        Outcomes = drivers.Outcomes.Select(o => new
        {
            Outcome = o.Label,
            o.Got,
            BaseRate = Round(o.BaseRate),
            Behaviours = o.Drivers.Where(d => d.Strength != "few").Select(d => new
            {
                d.Label,
                d.Did,
                d.DidGot,
                d.DidNot,
                d.DidNotGot,
                Reach = Round(d.Reach),
                RateWith = Round(d.RateWith),
                RateWithout = Round(d.RateWithout),
                Lift = d.Lift is { } lift ? Math.Round(lift, 1) : (double?)null,
                P = Math.Round(d.PValue, 3),
                d.Strength,
                d.Direction,
                d.Extra,
            }),
            TooFewToSay = o.Drivers.Where(d => d.Strength == "few").Select(d => d.Label),
        }),
    };

    private static double? Round(double? rate) => rate is { } r ? Math.Round(r, 3) : null;

    private static JsonObject Str() => new() { ["type"] = "string" };

    private static JsonObject Obj(params (string Name, JsonObject Schema)[] props) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(props.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Schema))),
        ["required"] = new JsonArray(props.Select(p => (JsonNode)p.Name).ToArray()),
        ["additionalProperties"] = false,
    };

    private static JsonObject Arr(JsonObject items) => new() { ["type"] = "array", ["items"] = items };

    public static JsonObject Schema() => Obj(
        ("headline", Str()),
        ("decisions", Arr(Obj(
            ("title", Str()), ("evidence", Str()), ("do", Str()), ("measure", Str()),
            ("confidence", new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("high", "medium", "low") })))),
        ("cautions", Arr(Str())));
}

/// <summary>The week's decisions as a console notification: the headline and the first thing to do.</summary>
public static class AdvisorDecisionsCopy
{
    /// <summary>The Advisor page, opened on the drivers.</summary>
    public const string Url = "/advisor?view=drivers";

    public static WebPushNotification Push(AdvisorDecisionsDto decisions)
    {
        var first = decisions.Decisions.Count > 0 ? decisions.Decisions[0].Title : "";
        var more = decisions.Decisions.Count > 1 ? $" · {decisions.Decisions.Count - 1} more" : "";
        return new WebPushNotification(
            Clip("This week: " + decisions.Headline, AdvisorPushCopy.TitleMax),
            Clip(first + more, AdvisorPushCopy.BodyMax),
            "nf-advisor-decisions",
            Url,
            "advisor");
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
