using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;

using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions.HymnFinder;

/// <summary>The hymn a typed line names, among those the job's tune was offered; null when none clearly is.</summary>
public sealed record FoundHymnDto(string? Slug);

/// <summary>
/// <c>POST /api/transcriptions/jobs/{jobId}/hymn</c>: "Which hymn is it?" answered in the owner's own words. A title
/// remembered wrong, a line they know, a title in another language: Claude (low effort, hymn-finder.md) chooses among
/// the hymns sung to the tune that the job's own result offered (<c>hymnMatch.settings</c>), so it can name only one
/// the worker already matched the notes to. Nothing is changed or saved: the client picks the hymn as if it were tapped.
/// </summary>
public sealed record FindHymnCommand(string JobId, string Text) : IRequest<Result<FoundHymnDto>>;

public sealed class FindHymnCommandValidator : AbstractValidator<FindHymnCommand>
{
    public const int TextMax = 300;

    public FindHymnCommandValidator()
    {
        RuleFor(x => x.JobId).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Text).NotEmpty().MaximumLength(TextMax).Must(t => t.Trim().Length >= 2)
            .WithMessage("Type a little of the hymn: its title or a line you remember.");
    }
}

public static class HymnFinderErrors
{
    public static readonly Error NothingToChoose = Error.NotFound(
        "HYMN_FIND_NOTHING_TO_CHOOSE", "This transcription wasn't matched to a hymn tune, so there's nothing to choose from.");
}

public sealed class FindHymnCommandHandler : IRequestHandler<FindHymnCommand, Result<FoundHymnDto>>
{
    /// <summary>The words of each hymn's first verse Claude is shown: enough to know a line by.</summary>
    public const int VerseWords = 30;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClaude _claude;
    private readonly IDateTimeProvider? _clock;

    public FindHymnCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IClaude claude, IDateTimeProvider? clock = null)
    {
        _clock = clock;
        _db = db;
        _currentUser = currentUser;
        _claude = claude;
    }

    public async Task<Result<FoundHymnDto>> Handle(FindHymnCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        if (!_claude.Ready)
            return AiErrors.Off;
        var job = await _db.TranscriptionJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.JobId == request.JobId && j.UserId == userId && j.ResultJson != null, ct);
        var whole = job is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson!);
        // As its owner may see it (pay per song): a song shown only in part names no hymn.
        var isPro = _clock is not null && await ProStatus.IsProAsync(_db, _clock, userId, ct);
        var settings = whole is null ? null : SongView.Result(whole, job!, isPro).HymnMatch?.Settings;
        if (settings is not { Count: > 0 })
            return HymnFinderErrors.NothingToChoose;

        var answer = await _claude.AskAsync(new ClaudeAsk(HymnFinderPrompt.System, Question(request.Text.Trim(), settings),
            Schema(), Effort: "low", MaxTokens: 400), ct);
        if (answer.IsFailure)
            return answer.Error;
        string? slug;
        try
        {
            slug = JsonNode.Parse(answer.Value)?["slug"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return AiErrors.Failed("the answer couldn't be read.");
        }
        // Only a hymn the job was offered: anything else is no answer.
        return new FoundHymnDto(settings.Any(s => s.Slug == slug) ? slug : null);
    }

    public static string Question(string typed, IReadOnlyList<Dtos.HymnSettingDto> settings)
    {
        var b = new StringBuilder("<hymns>\n");
        foreach (var s in settings)
        {
            var verse = string.Join(' ', (s.Lyrics ?? "").Replace(" - ", "").Replace("-", "")
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(VerseWords));
            b.Append(s.Slug).Append(" | ").Append(s.Title).Append(" | ").Append(verse).Append('\n');
        }
        b.Append("</hymns>\n\n<typed>\n").Append(typed).Append("\n</typed>\n\nWhich hymn on the list does what they typed name?");
        return b.ToString();
    }

    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["slug"] = new JsonObject { ["type"] = "string" } },
        ["required"] = new JsonArray("slug"),
        ["additionalProperties"] = false,
    };
}

/// <summary>The finder's rules (hymn-finder.md), embedded: the same bytes every call, so Claude caches them.</summary>
public static class HymnFinderPrompt
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.HymnFinder.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.HymnFinder.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string System => Text.Value;
}
