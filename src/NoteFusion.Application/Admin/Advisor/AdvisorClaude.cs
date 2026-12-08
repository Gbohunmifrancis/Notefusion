using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Billing;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Advisor;

public sealed record AdvisorInsightDto(string Title, string Detail, string Tone);

public sealed record AdvisorActionDto(string Title, string Why, string Impact, string Area);

public sealed record AdvisorSourceAdviceDto(string Source, string Advice);

public sealed record AdvisorPredictionDto(string Title, string Detail, string Confidence);

/// <summary>
/// Claude's brief on the business (advisor-writer.md, "A brief"), and the follow-up list as it stood when it was written
/// (<paramref name="FollowUpCount"/>, the first <see cref="AdvisorClaudeHandlers.NamesInDigest"/> first names), which the
/// console's entry card and badge show without reading every account again.
/// </summary>
public sealed record AdvisorBriefDto(
    string Headline,
    string Summary,
    IReadOnlyList<AdvisorInsightDto> Insights,
    IReadOnlyList<AdvisorActionDto> Actions,
    IReadOnlyList<AdvisorSourceAdviceDto> Sources,
    IReadOnlyList<AdvisorPredictionDto> Predictions,
    int? FollowUpCount = null,
    IReadOnlyList<string>? FollowUpNames = null);

/// <summary>The follow-up Claude drafted: subject, paragraphs (no greeting or sign-off) and the button ("upgrade", "app" or "none").</summary>
public sealed record AdvisorEmailDto(bool Send, string Subject, IReadOnlyList<string> Paragraphs, string Cta);

/// <summary>Claude's reading of one account (advisor-writer.md, "A reading of one person").</summary>
public sealed record AdvisorReadingDto(
    string Summary,
    IReadOnlyList<string> PainPoints,
    string ChurnRead,
    string PayRead,
    string NextStep,
    string When,
    AdvisorEmailDto Email,
    string Notes);

/// <summary>
/// <c>POST /api/admin/advisor/brief</c>: Claude reads the business's numbers (the Advisor's, the Growth and Traffic pages')
/// and writes the brief, kept as an <see cref="AdvisorNoteKind.Brief"/> note. Refused while one is younger than
/// <see cref="AdvisorSettings.BriefMinMinutes"/> (the latest comes back instead) or the day's asks are spent.
/// <paramref name="Automatic"/> is the morning worker's, which writes nothing when a brief was written today.
/// </summary>
public sealed record WriteAdvisorBriefCommand(bool Automatic = false) : IRequest<Result<AdvisorBriefDto>>;

/// <summary>
/// <c>POST /api/admin/advisor/people/{id}/reading</c>: Claude reads one account and drafts its follow-up, kept as an
/// <see cref="AdvisorNoteKind.Person"/> note. The day's reading comes back unless <paramref name="Fresh"/>.
/// </summary>
public sealed record DraftAdvisorReadingCommand(Guid UserId, bool Fresh = false) : IRequest<Result<AdvisorReadingDto>>;

public static class AdvisorAiErrors
{
    public static readonly Error AsksSpent = Error.Validation(
        "ADVISOR_ASKS_SPENT", "Today's Claude asks are used up. They come back at midnight, Lagos time.");

    public static readonly Error NoBriefYet = Error.Validation(
        "ADVISOR_BRIEF_SKIPPED", "Today's brief is already written.");
}

public sealed class AdvisorClaudeHandlers :
    IRequestHandler<WriteAdvisorBriefCommand, Result<AdvisorBriefDto>>,
    IRequestHandler<DraftAdvisorReadingCommand, Result<AdvisorReadingDto>>
{
    public const int FollowUpsShown = 8;
    public const int FeedbackShown = 12;
    public const int SupportShown = 10;
    public const int TextClip = 240;

    /// <summary>The first names the entry card and the push name from the follow-up list.</summary>
    public const int NamesInDigest = 3;

    /// <summary>A reading is kept this long before the page offers a fresh one by itself.</summary>
    public static readonly TimeSpan ReadingKeep = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly ICurrentUser _currentUser;
    private readonly AdvisorSettings _settings;
    private readonly AdvisorBacktestCache _backtest;
    private readonly ISender _sender;
    private readonly IJobEvents _events;
    private readonly IWebPushSender _push;
    private readonly AdvisorDriversCache _drivers;
    private readonly AdvisorPageCache? _page;
    private readonly bool _payPerSong;

    public AdvisorClaudeHandlers(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, ICurrentUser currentUser,
        AdvisorSettings settings, AdvisorBacktestCache backtest, ISender sender, IJobEvents events, IWebPushSender push,
        AdvisorDriversCache drivers, AdvisorPageCache? page = null, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _page = page;
        _events = events;
        _push = push;
        _drivers = drivers;
        _db = db;
        _clock = clock;
        _claude = claude;
        _currentUser = currentUser;
        _settings = settings;
        _backtest = backtest;
        _sender = sender;
    }

    public async Task<Result<AdvisorBriefDto>> Handle(WriteAdvisorBriefCommand request, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var now = _clock.UtcNow;
        var latest = await _db.AdvisorNotes.AsNoTracking().Where(n => n.Kind == AdvisorNoteKind.Brief)
            .OrderByDescending(n => n.CreatedAtUtc).Select(n => new { n.Json, n.CreatedAtUtc }).FirstOrDefaultAsync(ct);
        if (request.Automatic && latest is not null && latest.CreatedAtUtc >= GetAdvisorQueryHandler.ReportingDayStart(now))
            return AdvisorAiErrors.NoBriefYet;
        if (latest is not null && now - latest.CreatedAtUtc < TimeSpan.FromMinutes(_settings.BriefMinMinutes)
            && JsonSerializer.Deserialize<AdvisorBriefDto>(latest.Json, Json) is { } recent)
            return recent;
        if (await AdvisorAsks.TodayAsync(_db, now, ct) >= _settings.AsksPerDay)
            return AdvisorAiErrors.AsksSpent;

        var advisor = await _sender.Send(new GetAdvisorQuery(), ct);
        if (advisor.IsFailure)
            return advisor.Error;
        var growth = await _sender.Send(new GetGrowthQuery(now.AddDays(-30), now), ct);
        var traffic = await _sender.Send(new GetTrafficQuery(now.AddDays(-30), now), ct);
        var text = BriefQuestion(advisor.Value, growth.IsSuccess ? growth.Value : null, traffic.IsSuccess ? traffic.Value : null,
            await FeedbackAsync(_db, now, ct), await SupportAsync(_db, now, ct), await _drivers.ReadAsync(_db, now, ct), _payPerSong);

        var answer = await _claude.AskAsync(new ClaudeAsk(AdvisorWriterPrompt.System, text, BriefSchema(), Effort: "medium", MaxTokens: 6000), ct);
        if (answer.IsFailure)
            return answer.Error;
        AdvisorBriefDto? brief;
        try
        {
            brief = JsonSerializer.Deserialize<AdvisorBriefDto>(answer.Value, Json);
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the brief couldn't be read.");
        }
        if (brief is not { Headline.Length: > 0 })
            return AiErrors.Failed("no brief came back.");
        brief = brief with
        {
            FollowUpCount = advisor.Value.FollowUps.Count,
            FollowUpNames = advisor.Value.FollowUps.Take(NamesInDigest).Select(p => AdvisorFactsReader.FirstName(p.Name)).ToList(),
        };

        _db.AdvisorNotes.Add(AdvisorNote.Create(AdvisorNoteKind.Brief, null, request.Automatic ? null : _currentUser.UserId,
            JsonSerializer.Serialize(brief, Json), now));
        await _db.SaveChangesAsync(ct);

        // Every open console shows it at once (the entry card and the Advisor's badge); the morning one also reaches the
        // admins' consoles that are closed, as a notification.
        AdminLiveFeed.Tell(_events, AdminAttentionRules.FeedEvent);
        if (request.Automatic)
            await AdminConsolePush.SendToAdminsAsync(_db, _push, AdvisorPushCopy.Brief(brief), ct);
        return brief;
    }

    public async Task<Result<AdvisorReadingDto>> Handle(DraftAdvisorReadingCommand request, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var now = _clock.UtcNow;
        if (!request.Fresh)
        {
            var kept = await _db.AdvisorNotes.AsNoTracking()
                .Where(n => n.Kind == AdvisorNoteKind.Person && n.UserId == request.UserId && n.CreatedAtUtc > now - ReadingKeep)
                .OrderByDescending(n => n.CreatedAtUtc).Select(n => n.Json).FirstOrDefaultAsync(ct);
            if (kept is not null && JsonSerializer.Deserialize<AdvisorReadingDto>(kept, Json) is { } reading)
                return reading;
        }
        if (await AdvisorAsks.TodayAsync(_db, now, ct) >= _settings.AsksPerDay)
            return AdvisorAiErrors.AsksSpent;

        var person = await _sender.Send(new GetAdvisorPersonQuery(request.UserId), ct);
        if (person.IsFailure)
            return person.Error;
        var conversation = await _db.SupportConversations.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == request.UserId, ct);
        var thread = conversation is null ? [] : (await SupportRules.ThreadAsync(_db, conversation.Id, ct)).TakeLast(SupportShown).ToList();
        var account = await SupportAccountFacts.AccountAsync(_db, _clock, request.UserId, ct, _payPerSong);
        var pro = await ProStatus.IsProAsync(_db, _clock, request.UserId, ct);
        var text = PersonQuestion(person.Value, account, thread, await PricesAsync(person.Value.Row.Country, pro, ct), now);

        var answer = await _claude.AskAsync(new ClaudeAsk(AdvisorWriterPrompt.System, text, ReadingSchema(), Effort: "low", MaxTokens: 3000), ct);
        if (answer.IsFailure)
            return answer.Error;
        AdvisorReadingDto? result;
        try
        {
            result = JsonSerializer.Deserialize<AdvisorReadingDto>(answer.Value, Json);
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the reading couldn't be read.");
        }
        if (result is not { Summary.Length: > 0, Email: not null })
            return AiErrors.Failed("no reading came back.");
        result = result with
        {
            Email = result.Email with
            {
                Subject = Clip(result.Email.Subject.Trim(), 120),
                Cta = result.Email.Cta is "upgrade" or "app" ? result.Email.Cta : "none",
                Paragraphs = result.Email.Paragraphs.Select(p => p.Trim()).Where(p => p.Length > 0).Take(6).ToList(),
            },
        };

        _db.AdvisorNotes.Add(AdvisorNote.Create(AdvisorNoteKind.Person, request.UserId, _currentUser.UserId, JsonSerializer.Serialize(result, Json), now));
        await _db.SaveChangesAsync(ct);
        _page?.Clear(); // their row now says a note is drafted
        return result;
    }

    /// <summary>The brief's question: the business's numbers, then the ask.</summary>
    public static string BriefQuestion(
        AdvisorDto advisor, GrowthDto? growth, TrafficDto? traffic, IReadOnlyList<string> feedback, IReadOnlyList<string> support,
        AdvisorDriversDto? drivers = null, bool payPerSong = false)
        => DataBlocks(advisor, growth, traffic, feedback, support, drivers, payPerSong) + "Write today's brief.";

    /// <summary>
    /// The business's numbers as Claude is shown them: each block in its own tags, so nothing in them reads as instructions.
    /// <paramref name="payPerSong"/>: pay per song is on, said first, so the free rules it reasons from are the month's free
    /// take and song credits (advisor-writer.md), not the trial and the week's free one.
    /// </summary>
    public static string DataBlocks(
        AdvisorDto advisor, GrowthDto? growth, TrafficDto? traffic, IReadOnlyList<string> feedback, IReadOnlyList<string> support,
        AdvisorDriversDto? drivers = null, bool payPerSong = false)
    {
        var b = new StringBuilder();
        void Block(string tag, object? value)
        {
            if (value is null)
                return;
            b.Append('<').Append(tag).Append(">\n").Append(JsonSerializer.Serialize(value, Json)).Append("\n</").Append(tag).Append(">\n\n");
        }

        b.Append($"Now: {advisor.NowUtc:yyyy-MM-dd HH:mm} UTC ({advisor.NowUtc.AddHours(1):dddd HH:mm} in Lagos).\n\n");
        if (payPerSong)
            b.Append("Pay per song is on: the month's free take, song credits and Unlock this song are the free rules now.\n\n");
        Block("today", advisor.Pulse);
        Block("payment_forecast", advisor.Forecast);
        Block("score_backtest", advisor.Backtest);
        Block("sources_60_days", advisor.Sources);
        if (traffic is not null)
            Block("traffic_30_days", new
            {
                traffic.Summary,
                Sources = traffic.Sources.Take(8),
                Campaigns = traffic.UtmCampaigns.Take(6),
                EntryPages = traffic.EntryPages.Take(8),
                ExitPages = traffic.ExitPages.Take(6),
                Countries = traffic.Countries.Take(8),
                traffic.Devices,
                Goals = traffic.Goals.Take(10),
            });
        if (growth is not null)
            Block("growth_30_days", new
            {
                Renewals = growth.Renewals with { EndingSoon = [] },
                growth.FreeToPaid,
                growth.Transcriptions,
                CheckoutExits = growth.CheckoutExits with { Notes = growth.CheckoutExits.Notes.Take(8).ToList() },
            });
        Block("follow_up_list", advisor.FollowUps.Take(FollowUpsShown).Select(p => new
        {
            FirstName = AdvisorFactsReader.FirstName(p.Name),
            p.Country,
            p.Stage,
            p.Reason,
            p.Why,
            p.PayChance,
            p.RenewChance,
            p.PainPoints,
        }));
        Block("follow_ups_sent", advisor.Sent.Select(s => new { s.Reason, s.Subject, s.SentAtUtc, s.CameBack, s.PaidSince }));
        Block("feedback_recent", feedback);
        Block("support_recent", support);
        if (drivers is { People: >= AdvisorDecisionsHandlers.MinPeople })
            Block("first_week_drivers", AdvisorDecisionsHandlers.ForClaude(drivers));
        return b.ToString();
    }

    public static string PersonQuestion(
        AdvisorPersonDto person, string account, IReadOnlyList<SupportMessageDto> thread, IReadOnlyList<string> prices, DateTime now)
    {
        var r = person.Row;
        var b = new StringBuilder();
        b.Append($"Now: {now:yyyy-MM-dd HH:mm} UTC. Their time zone: {person.TimeZone ?? "unknown (Lagos assumed)"}.\n\n");
        b.Append("<account>\n").Append(account).Append('\n');
        b.Append($"Signed up from: {person.SignupSource}. Active {person.ActiveDays14} of the last 14 days. Transcriptions this month: {person.Transcriptions30} ({person.Failed30} failed). Payments ever: {person.Payments}.\n");
        if (person.Membership is { } m)
            b.Append($"Membership: {m}.\n");
        if (r.EmailOptedOut)
            b.Append("They unsubscribed from our emails: do not draft one (send = false).\n");
        b.Append("</account>\n\n");
        b.Append("<scores>\n");
        b.Append($"Stage: {r.Stage}. ");
        if (r.PayChance is { } pay)
            b.Append($"Chance they pay within 30 days: {pay:P0}. ");
        if (r.RenewChance is { } renew)
            b.Append($"Chance they buy again when the period ends: {renew:P0}. ");
        if (r.Reason is { } reason)
            b.Append($"On the follow-up list as \"{reason}\": {r.Why}.");
        b.Append("\nWhat moved the score:\n");
        foreach (var d in person.Drivers)
            b.Append($"- {d.Label} ({(d.Weight >= 0 ? "+" : "")}{d.Weight.ToString("0.0", CultureInfo.InvariantCulture)})\n");
        b.Append("What has gone wrong for them:\n");
        foreach (var p in r.PainPoints)
            b.Append($"- {p}\n");
        b.Append("</scores>\n\n");
        if (prices.Count > 0)
            b.Append("<their_prices>\n").Append(string.Join('\n', prices)).Append("\n</their_prices>\n\n");
        b.Append("<recent_activity>\n");
        foreach (var t in person.Timeline)
            b.Append($"[{t.AtUtc:yyyy-MM-dd HH:mm} UTC] {t.Line}\n");
        b.Append("</recent_activity>\n\n");
        if (person.FeedbackNotes.Count > 0)
            b.Append("<their_feedback>\n").Append(string.Join('\n', person.FeedbackNotes.Select(n => "- " + n))).Append("\n</their_feedback>\n\n");
        if (thread.Count > 0)
        {
            b.Append("<support_thread>\n");
            foreach (var m2 in thread)
                b.Append($"[{m2.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC] {(m2.FromAdmin ? "NoteFusion" : "Customer")}: {Clip(m2.Body, TextClip)}\n");
            b.Append("</support_thread>\n\n");
        }
        if (person.Sent.Count > 0)
            b.Append("<follow_ups_already_sent>\n")
                .Append(string.Join('\n', person.Sent.Select(s => $"- {s.SentAtUtc:yyyy-MM-dd}: \"{s.Subject}\" ({s.Reason}){(s.PaidSince ? ", paid since" : s.CameBack ? ", came back since" : ", nothing since")}")))
                .Append("\n</follow_ups_already_sent>\n\n");
        b.Append($"Read this person and draft the follow-up. Their first name is {AdvisorFactsReader.FirstName(r.Name)}.");
        return b.ToString();
    }

    public static async Task<IReadOnlyList<string>> FeedbackAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-30);
        var internalIds = db.InternalUserIds();
        var rows = await db.UserFeedback.AsNoTracking()
            .Where(f => f.CreatedAtUtc > since && f.Message != null && f.Message != "" && !internalIds.Contains(f.UserId))
            .OrderByDescending(f => f.CreatedAtUtc).Take(FeedbackShown)
            .Select(f => new { f.Kind, f.Rating, f.Category, f.Message, f.CreatedAtUtc })
            .ToListAsync(ct);
        return rows.Select(f => $"{f.CreatedAtUtc:yyyy-MM-dd} {f.Kind}{(f.Rating is { } r ? $" {r}" : "")}{(f.Category is { } c ? $" [{c}]" : "")}: {Clip(f.Message!, TextClip)}").ToList();
    }

    public static async Task<IReadOnlyList<string>> SupportAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-14);
        var rows = await db.SupportMessages.AsNoTracking()
            .Where(m => m.AdminId == null && !m.Automatic && m.CreatedAtUtc > since)
            .OrderByDescending(m => m.CreatedAtUtc).Take(SupportShown)
            .Select(m => new { m.Body, m.CreatedAtUtc })
            .ToListAsync(ct);
        return rows.Select(m => $"{m.CreatedAtUtc:yyyy-MM-dd}: {Clip(m.Body, TextClip)}").ToList();
    }

    /// <summary>
    /// The plans their country is offered, so a draft never names a price they would not see: the Notes pack only to someone
    /// Pro now (<paramref name="pro"/>), as only they are offered one.
    /// </summary>
    private async Task<IReadOnlyList<string>> PricesAsync(string? country, bool pro, CancellationToken ct)
    {
        var plans = await _db.Plans.AsNoTracking().Where(p => p.IsActive)
            .Select(p => new { p.Code, p.Name, p.AmountMinor, p.Currency, p.Interval, p.ChoirSeats })
            .ToListAsync(ct);
        return plans.Where(p => PlanEligibility.IsOffered(p.Code, p.Currency, country) && p.ChoirSeats == null
                                && (pro || p.Interval != BillingInterval.NotesPack)
                                && p.Interval != BillingInterval.CarolPack)
            .OrderBy(p => p.AmountMinor)
            .Select(p => $"{p.Name}: {(p.AmountMinor / 100m).ToString("0.##", CultureInfo.InvariantCulture)} {p.Currency}{(p.Interval switch { BillingInterval.Monthly => " a month", BillingInterval.Yearly => " a year", _ => "" })}")
            .ToList();
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static JsonObject Str() => new() { ["type"] = "string" };

    private static JsonObject Enum(params string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()) };

    private static JsonObject Obj(params (string Name, JsonObject Schema)[] props) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(props.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Schema))),
        ["required"] = new JsonArray(props.Select(p => (JsonNode)p.Name).ToArray()),
        ["additionalProperties"] = false,
    };

    private static JsonObject Arr(JsonObject items) => new() { ["type"] = "array", ["items"] = items };

    public static JsonObject BriefSchema() => Obj(
        ("headline", Str()),
        ("summary", Str()),
        ("insights", Arr(Obj(("title", Str()), ("detail", Str()), ("tone", Enum("good", "watch", "bad"))))),
        ("actions", Arr(Obj(("title", Str()), ("why", Str()), ("impact", Enum("high", "medium", "low")),
            ("area", Enum("conversion", "retention", "product", "marketing", "support"))))),
        ("sources", Arr(Obj(("source", Str()), ("advice", Str())))),
        ("predictions", Arr(Obj(("title", Str()), ("detail", Str()), ("confidence", Enum("low", "medium", "high"))))));

    public static JsonObject ReadingSchema() => Obj(
        ("summary", Str()),
        ("painPoints", Arr(Str())),
        ("churnRead", Str()),
        ("payRead", Str()),
        ("nextStep", Str()),
        ("when", Str()),
        ("email", Obj(("send", new JsonObject { ["type"] = "boolean" }), ("subject", Str()), ("paragraphs", Arr(Str())), ("cta", Enum("upgrade", "app", "none")))),
        ("notes", Str()));
}

/// <summary>The morning brief as a console notification: its headline, the first action and who is waiting.</summary>
public static class AdvisorPushCopy
{
    public const int TitleMax = 60;
    public const int BodyMax = 160;

    public static WebPushNotification Brief(AdvisorBriefDto brief)
    {
        var waiting = brief.FollowUpCount is > 0 and var n
            ? $"{n} to follow up" + (brief.FollowUpNames is { Count: > 0 } names ? $": {string.Join(", ", names)}{(n > names.Count ? "…" : "")}" : "")
            : null;
        var first = brief.Actions.Count > 0 ? brief.Actions[0].Title : brief.Summary;
        var body = string.Join(" · ", new[] { first, waiting }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return new WebPushNotification(
            Clip("Today's brief: " + brief.Headline, TitleMax),
            Clip(body, BodyMax),
            "nf-advisor-brief",
            "/advisor",
            "advisor");
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

/// <summary>The Advisor's rules and product facts (advisor-writer.md), embedded: the same bytes every call, so Claude caches them.</summary>
public static class AdvisorWriterPrompt
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.AdvisorWriter.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.AdvisorWriter.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string System => Text.Value;
}
