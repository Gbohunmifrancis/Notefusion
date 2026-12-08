using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Advisor;

public sealed record AdvisorAnswerActionDto(string Title, string Why);

/// <summary>
/// Claude's answer to a question (advisor-writer.md, "A question"): the answer in plain words, the figures behind it,
/// what to do about it if anything, questions worth asking next, and what the numbers given do not hold.
/// </summary>
/// <param name="Confidence">"high", "medium" or "low".</param>
/// <param name="Missing">Empty when the numbers answered it; otherwise what was not there to answer with.</param>
public sealed record AdvisorAnswerDto(
    string Answer,
    IReadOnlyList<string> Points,
    IReadOnlyList<AdvisorAnswerActionDto> Actions,
    IReadOnlyList<string> Next,
    string Confidence,
    string Missing);

/// <summary>A question an admin asked and what came back.</summary>
public sealed record AdvisorAskedDto(Guid Id, string Question, AdvisorAnswerDto Answer, DateTime AtUtc);

/// <summary>
/// <c>POST /api/admin/advisor/ask</c>: Claude answers an admin's question from the business's numbers as they stand (the
/// Advisor's page, the drivers, the Growth and Traffic pages, recent feedback and support, the latest brief and
/// decisions, and anyone the question names by first name), with the admin's last few questions so a follow-up reads
/// on. Kept as an <see cref="AdvisorNoteKind.Ask"/> note and counted among the day's asks. Never handed an address.
/// </summary>
public sealed record AskAdvisorCommand(string Question) : IRequest<Result<AdvisorAskedDto>>;

/// <summary><c>GET /api/admin/advisor/asks</c>: this admin's recent questions and answers, oldest first.</summary>
public sealed record GetAdvisorAsksQuery : IRequest<Result<IReadOnlyList<AdvisorAskedDto>>>;

public sealed partial class AdvisorAskHandlers :
    IRequestHandler<AskAdvisorCommand, Result<AdvisorAskedDto>>,
    IRequestHandler<GetAdvisorAsksQuery, Result<IReadOnlyList<AdvisorAskedDto>>>
{
    public const int QuestionMax = 500;

    /// <summary>The page lists this many of the admin's questions, from the last <see cref="Listed"/>.</summary>
    public const int ListedAtMost = 10;
    public static readonly TimeSpan Listed = TimeSpan.FromDays(7);

    /// <summary>A follow-up is read with the questions of the last <see cref="Thread"/>, at most <see cref="ThreadAtMost"/>.</summary>
    public const int ThreadAtMost = 3;
    public static readonly TimeSpan Thread = TimeSpan.FromHours(2);

    /// <summary>People the question names by first name are looked up, at most this many.</summary>
    public const int PeopleAtMost = 3;
    public const int ListShown = 10;

    public static readonly Error Empty = Error.Validation("ADVISOR_QUESTION_EMPTY", "Type a question first.");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly ICurrentUser _currentUser;
    private readonly AdvisorSettings _settings;
    private readonly AdvisorDriversCache _drivers;
    private readonly ISender _sender;
    private readonly bool _payPerSong;

    public AdvisorAskHandlers(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, ICurrentUser currentUser,
        AdvisorSettings settings, AdvisorDriversCache drivers, ISender sender, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _db = db;
        _clock = clock;
        _claude = claude;
        _currentUser = currentUser;
        _settings = settings;
        _drivers = drivers;
        _sender = sender;
    }

    public async Task<Result<IReadOnlyList<AdvisorAskedDto>>> Handle(GetAdvisorAsksQuery request, CancellationToken ct)
    {
        var asked = await AskedAsync(_clock.UtcNow - Listed, ListedAtMost, ct);
        return Result.Success<IReadOnlyList<AdvisorAskedDto>>(asked);
    }

    public async Task<Result<AdvisorAskedDto>> Handle(AskAdvisorCommand request, CancellationToken ct)
    {
        var question = (request.Question ?? "").Trim();
        if (question.Length < 3)
            return Empty;
        if (question.Length > QuestionMax)
            question = question[..QuestionMax];
        if (!_claude.Ready)
            return AiErrors.Off;
        var now = _clock.UtcNow;
        if (await AdvisorAsks.TodayAsync(_db, now, ct) >= _settings.AsksPerDay)
            return AdvisorAiErrors.AsksSpent;

        var advisor = await _sender.Send(new GetAdvisorQuery(), ct);
        if (advisor.IsFailure)
            return advisor.Error;
        var growth = await _sender.Send(new GetGrowthQuery(now.AddDays(-30), now), ct);
        var traffic = await _sender.Send(new GetTrafficQuery(now.AddDays(-30), now), ct);
        var drivers = await _drivers.ReadAsync(_db, now, ct);
        var decisions = await _db.AdvisorNotes.AsNoTracking().Where(n => n.Kind == AdvisorNoteKind.Decisions)
            .OrderByDescending(n => n.CreatedAtUtc).Select(n => n.Json).FirstOrDefaultAsync(ct);

        var b = new StringBuilder(AdvisorClaudeHandlers.DataBlocks(
            advisor.Value, growth.IsSuccess ? growth.Value : null, traffic.IsSuccess ? traffic.Value : null,
            await AdvisorClaudeHandlers.FeedbackAsync(_db, now, ct), await AdvisorClaudeHandlers.SupportAsync(_db, now, ct), drivers, _payPerSong));
        Block(b, "likely_to_pay", advisor.Value.LikelyToPay.Take(ListShown).Select(Row));
        Block(b, "members_at_risk", advisor.Value.AtRisk.Take(ListShown).Select(Row));
        if (advisor.Value.Alerts is { Count: > 0 } alerts)
            Block(b, "alerts_waiting", alerts.Select(a => new { a.Kind, a.Title, a.Detail, a.CreatedAtUtc }));
        if (advisor.Value.Brief is { } brief)
            Block(b, "latest_brief", new { brief.Headline, brief.Summary, Actions = brief.Actions.Select(a => a.Title) });
        if (decisions is not null)
            b.Append("<latest_decisions>\n").Append(decisions).Append("\n</latest_decisions>\n\n");
        var people = await NamedAsync(question, ct);
        if (people.Count > 0)
            Block(b, "people_named_in_the_question", people);

        var thread = await AskedAsync(now - Thread, ThreadAtMost, ct);
        if (thread.Count > 0)
            Block(b, "earlier_in_this_conversation", thread.Select(t => new { t.Question, t.Answer.Answer }));
        b.Append("<question>\n").Append(question).Append("\n</question>\n\nAnswer the question.");

        var reply = await _claude.AskAsync(new ClaudeAsk(AdvisorWriterPrompt.System, b.ToString(), Schema(), Effort: "medium", MaxTokens: 3000), ct);
        if (reply.IsFailure)
            return reply.Error;
        AdvisorAnswerDto? answer;
        try
        {
            answer = JsonSerializer.Deserialize<AdvisorAnswerDto>(reply.Value, Json);
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the answer couldn't be read.");
        }
        if (answer is not { Answer.Length: > 0 })
            return AiErrors.Failed("no answer came back.");
        answer = answer with
        {
            Points = (answer.Points ?? []).Take(6).ToList(),
            Actions = (answer.Actions ?? []).Take(3).ToList(),
            Next = (answer.Next ?? []).Take(3).ToList(),
            Confidence = answer.Confidence is "high" or "medium" ? answer.Confidence : "low",
            Missing = answer.Missing ?? "",
        };

        var note = AdvisorNote.Create(AdvisorNoteKind.Ask, null, _currentUser.UserId, JsonSerializer.Serialize(new Kept(question, answer), Json), now);
        _db.AdvisorNotes.Add(note);
        await _db.SaveChangesAsync(ct);
        return new AdvisorAskedDto(note.Id, question, answer, now);
    }

    private sealed record Kept(string Question, AdvisorAnswerDto Answer);

    /// <summary>This admin's questions since <paramref name="since"/>, the newest <paramref name="take"/>, oldest first.</summary>
    private async Task<List<AdvisorAskedDto>> AskedAsync(DateTime since, int take, CancellationToken ct)
    {
        var admin = _currentUser.UserId;
        var notes = await _db.AdvisorNotes.AsNoTracking()
            .Where(n => n.Kind == AdvisorNoteKind.Ask && n.AdminId == admin && n.CreatedAtUtc > since)
            .OrderByDescending(n => n.CreatedAtUtc).Take(take)
            .Select(n => new { n.Id, n.Json, n.CreatedAtUtc }).ToListAsync(ct);
        var asked = new List<AdvisorAskedDto>();
        foreach (var n in notes.OrderBy(n => n.CreatedAtUtc))
        {
            try
            {
                if (JsonSerializer.Deserialize<Kept>(n.Json, Json) is { Question: not null, Answer: not null } kept)
                    asked.Add(new AdvisorAskedDto(n.Id, kept.Question, kept.Answer, n.CreatedAtUtc));
            }
            catch (JsonException)
            {
                // A note that no longer reads is left out.
            }
        }
        return asked;
    }

    /// <summary>
    /// The accounts the question names by first name (a capitalised word that is someone's first name), each as the
    /// Advisor reads them, without the address: so "what happened with Ada?" is answered from Ada's own rows.
    /// </summary>
    private async Task<IReadOnlyList<object>> NamedAsync(string question, CancellationToken ct)
    {
        var words = NameLike().Matches(question).Select(m => m.Value).Distinct().Take(8).ToList();
        var found = new List<object>();
        foreach (var word in words)
        {
            if (found.Count >= PeopleAtMost)
                break;
            var matches = await _db.RealUsers().AsNoTracking().Where(u => u.FullName.StartsWith(word))
                .OrderByDescending(u => u.CreatedAt).Select(u => new { u.Id, u.FullName }).Take(20).ToListAsync(ct);
            foreach (var m in matches.Where(m => AdvisorFactsReader.FirstName(m.FullName) == word).Take(PeopleAtMost - found.Count))
            {
                var person = await _sender.Send(new GetAdvisorPersonQuery(m.Id), ct);
                if (person.IsFailure)
                    continue;
                var p = person.Value;
                found.Add(new
                {
                    FirstName = word,
                    p.Row.Country,
                    p.Row.Stage,
                    p.Row.Why,
                    p.Row.PayChance,
                    p.Row.RenewChance,
                    p.Row.DaysToEnd,
                    p.Row.PainPoints,
                    p.SignupSource,
                    Joined = p.JoinedUtc.ToString("yyyy-MM-dd"),
                    p.ActiveDays14,
                    p.Transcriptions30,
                    p.Failed30,
                    p.Payments,
                    p.Membership,
                    WhatMovesTheirScore = p.Drivers.Select(d => d.Label),
                    p.FeedbackNotes,
                    Lately = p.Timeline.Take(12).Select(t => $"{t.AtUtc:yyyy-MM-dd HH:mm} {t.Line}"),
                    FollowUpsSent = p.Sent.Select(s => new { s.Subject, s.SentAtUtc, s.CameBack, s.PaidSince }),
                });
            }
        }
        return found;
    }

    private static object Row(AdvisorPersonRowDto p) => new
    {
        FirstName = AdvisorFactsReader.FirstName(p.Name),
        p.Country,
        p.Stage,
        p.Why,
        p.PayChance,
        p.RenewChance,
        p.DaysToEnd,
    };

    private static void Block(StringBuilder b, string tag, object value)
        => b.Append('<').Append(tag).Append(">\n").Append(JsonSerializer.Serialize(value, Json)).Append("\n</").Append(tag).Append(">\n\n");

    [GeneratedRegex(@"\b\p{Lu}\p{Ll}{2,}\b")]
    private static partial Regex NameLike();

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
        ("answer", Str()),
        ("points", Arr(Str())),
        ("actions", Arr(Obj(("title", Str()), ("why", Str())))),
        ("next", Arr(Str())),
        ("confidence", new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("high", "medium", "low") }),
        ("missing", Str()));
}
