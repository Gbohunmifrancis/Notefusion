using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Practice.Coach;

/// <summary>One note of a marked take, as the coach reads it: its syllable (with its octave mark), its mark and its cents off.</summary>
public sealed record CoachNote(string Solfa, string Status, double? Cents);

/// <summary>A marked take kept for its tip: whose, on which track, the exercise, its doh and every note's mark.</summary>
public sealed record CoachTake(
    Guid UserId, bool Playful, string Exercise, string Doh, int Score, double TuningCents, int OctaveShift, IReadOnlyList<CoachNote> Notes)
{
    /// <summary>The take as the coach is told it: the grader's marks against the exercise's own labelled notes.</summary>
    public static CoachTake From(
        Guid userId, PracticeTrack? track, string exercise, string doh, GradeResultDto grade, IReadOnlyList<NoteEventDto> target)
        => new(userId, track == PracticeTrack.Playful, exercise, doh, grade.Score, grade.TuningCents, grade.OctaveShift,
            grade.Notes.Where(m => m.Index >= 0 && m.Index < target.Count)
                .Select(m => new CoachNote(target[m.Index].Solfa + target[m.Index].OctaveMark, m.Status, m.Cents))
                .ToList());
}

/// <summary>
/// Marked takes waiting for their tip, for a little while after the mark (in memory: a tip is asked for straight away,
/// and one lost to a restart is simply not shown). <see cref="Keep"/> hands back the id the grade carries.
/// </summary>
public interface IPracticeCoachTakes
{
    string Keep(CoachTake take);

    CoachTake? Find(string id);

    void Forget(string id);
}

/// <summary>
/// Keeps a marked take for its tip while Claude is set up, and hands back the id the marks carry (null when it is not, so
/// the apps ask for no tip). The singer's track sets the tip's voice.
/// </summary>
public sealed class PracticeCoaching
{
    private readonly IPracticeCoachTakes _takes;
    private readonly IClaude _claude;
    private readonly IApplicationDbContext _db;

    public PracticeCoaching(IPracticeCoachTakes takes, IClaude claude, IApplicationDbContext db)
    {
        _takes = takes;
        _claude = claude;
        _db = db;
    }

    public async Task<string?> KeepAsync(
        Guid userId, string exercise, string doh, GradeResultDto grade, IReadOnlyList<NoteEventDto> target, CancellationToken ct)
    {
        if (!_claude.Ready || grade.Notes.Count == 0)
            return null;
        var track = await Queries.GetNextDrillQueryHandler.PracticeTrackOf(_db, userId, ct);
        return _takes.Keep(CoachTake.From(userId, track, exercise, doh, grade, target));
    }
}

/// <summary>Doh's tip after a marked take.</summary>
public sealed record PracticeTipDto(string Tip);

/// <summary>
/// <c>POST /api/practice/coach/{coachId}</c>: Doh's one tip for the take just marked, written by Claude from its marks
/// alone (each note's syllable, mark and cents, the take's lean), in the singer's track's voice. Only the singer who sang
/// it may ask, once: the take is forgotten when its tip is written. Every marked take is one of the day's drills, so the
/// tips a day are bounded by <see cref="PracticeRules.MarkedTakesPerDay"/>.
/// </summary>
public sealed record GetPracticeTipCommand(string? CoachId) : IRequest<Result<PracticeTipDto>>;

public sealed class GetPracticeTipCommandHandler : IRequestHandler<GetPracticeTipCommand, Result<PracticeTipDto>>
{
    /// <summary>The longest tip shown; a longer one is cut at its last sentence that fits.</summary>
    public const int TipMaxLength = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IPracticeCoachTakes _takes;
    private readonly ICurrentUser _caller;
    private readonly IClaude _claude;

    public GetPracticeTipCommandHandler(IPracticeCoachTakes takes, ICurrentUser caller, IClaude claude)
    {
        _takes = takes;
        _caller = caller;
        _claude = claude;
    }

    public async Task<Result<PracticeTipDto>> Handle(GetPracticeTipCommand request, CancellationToken ct)
    {
        if (_caller.UserId is not { } userId)
            return UserErrors.NotFound;
        if (!_claude.Ready)
            return AiErrors.Off;
        if (string.IsNullOrWhiteSpace(request.CoachId) || _takes.Find(request.CoachId) is not { } take || take.UserId != userId)
            return PracticeCoachErrors.TakeGone;

        var answer = await _claude.AskAsync(new ClaudeAsk(CoachPrompt.System, Question(take), Schema(), Effort: "low", MaxTokens: 2000), ct);
        if (answer.IsFailure)
            return answer.Error;
        string? tip;
        try
        {
            tip = JsonSerializer.Deserialize<PracticeTipDto>(answer.Value, Json)?.Tip?.Trim();
        }
        catch (JsonException)
        {
            tip = null;
        }
        if (string.IsNullOrEmpty(tip))
            return AiErrors.Failed("no tip came back.");
        _takes.Forget(request.CoachId);
        return new PracticeTipDto(Fit(tip));
    }

    /// <summary>The take as numbers inside its tags: the coach is told nothing else.</summary>
    public static string Question(CoachTake take)
    {
        var b = new StringBuilder("<take>\n");
        b.Append($"Track: {(take.Playful ? "Playful" : "Focused")}\n");
        b.Append($"Exercise: {take.Exercise}\nDoh: {take.Doh}\nScore: {take.Score}\n");
        b.Append(string.Create(CultureInfo.InvariantCulture, $"Overall lean: {take.TuningCents:+0;-0;0} cents\n"));
        if (take.OctaveShift != 0)
            b.Append($"Sung {(take.OctaveShift > 0 ? "an octave up" : "an octave down")} (that is fine)\n");
        b.Append("Notes in order:\n");
        for (var i = 0; i < take.Notes.Count; i++)
        {
            var n = take.Notes[i];
            var cents = n.Cents is { } c ? string.Create(CultureInfo.InvariantCulture, $" {c:+0;-0;0} cents") : "";
            b.Append($"{i + 1}. {n.Solfa}: {n.Status}{cents}\n");
        }
        return b.Append("</take>\n\nWrite the one tip.").ToString();
    }

    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["tip"] = new JsonObject { ["type"] = "string" } },
        ["required"] = new JsonArray("tip"),
        ["additionalProperties"] = false,
    };

    /// <summary>A tip within <see cref="TipMaxLength"/>: whole sentences that fit, else the words that fit and an ellipsis.</summary>
    public static string Fit(string tip)
    {
        if (tip.Length <= TipMaxLength)
            return tip;
        var cut = tip[..TipMaxLength];
        var end = cut.LastIndexOfAny(['.', '!', '?']);
        if (end >= 40)
            return cut[..(end + 1)];
        var space = cut.LastIndexOf(' ');
        return (space > 0 ? cut[..space] : cut).TrimEnd(',', ';', ':') + "…";
    }
}

public static class PracticeCoachErrors
{
    public static readonly Error TakeGone = Error.NotFound(
        "PRACTICE_TIP_GONE", "That take's tip is no longer here. Sing it again for a new one.");
}

/// <summary>Doh's rules (coach-writer.md), embedded: the same bytes every call, so Claude caches them.</summary>
public static class CoachPrompt
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.CoachWriter.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.CoachWriter.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string System => Text.Value;
}
