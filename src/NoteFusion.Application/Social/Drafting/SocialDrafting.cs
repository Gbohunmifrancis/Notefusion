using System.Reflection;
using MediatR;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social.Commands;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Drafting;

/// <summary>
/// Claude for the Social page (<c>Anthropic__*</c>): the API key (a secret, env only), the model and the effort. With no
/// key, Draft with Claude says it is off.
/// </summary>
public sealed class ClaudeSettings
{
    public string ApiKey { get; init; } = string.Empty;
    public string Model { get; init; } = "claude-opus-5-5";

    /// <summary>low, medium, high, xhigh or max. Medium (the model's own default) answers well inside a console request.</summary>
    public string Effort { get; init; } = "medium";

    public bool Ready => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>One line of a creator's script: when, what is said, what is on screen.</summary>
public sealed record SocialScriptLine(string At, string Line, string Shot);

/// <summary>One carousel slide: a short title and its few words.</summary>
public sealed record SocialSlide(string Title, string Body);

/// <summary>What Claude drafts for a post (<c>social-writer.md</c>): every field filled, empty lists where the format has none.</summary>
public sealed record SocialDraftDto(
    IReadOnlyList<string> Hooks, string Caption, IReadOnlyList<string> Hashtags, IReadOnlyList<string> OnScreenText,
    IReadOnlyList<SocialScriptLine> Script, IReadOnlyList<string> ShotList, IReadOnlyList<SocialSlide> Slides,
    string AltText, string Notes);

/// <summary>What the writer is asked: the team's idea, the format, where it goes.</summary>
public sealed record SocialDraftRequest(string Idea, string Format, IReadOnlyList<string> Platforms);

/// <summary>Claude, drafting a post from the writer's rules and the brand brief.</summary>
public interface ISocialWriter
{
    Task<Result<SocialDraftDto>> DraftAsync(SocialDraftRequest request, CancellationToken ct);
}

/// <summary>Draws carousel slides as branded images (JPEG, 1080×1350), in order.</summary>
public interface ISlideRenderer
{
    IReadOnlyList<MemoryStream> Render(IReadOnlyList<SocialSlide> slides, string theme);
}

/// <summary>The writer's instructions: its rules (<c>social-writer.md</c>) and the brand brief (<c>docs/marketing</c>), embedded.</summary>
public static class SocialWriterPrompt
{
    private static readonly Lazy<string> Text = new(() =>
        $"{Read("NoteFusion.SocialWriter.md")}\n\n---\n\n{Read("NoteFusion.BrandBrief.md")}");

    /// <summary>The system prompt: the same bytes every call, so Claude's prompt cache holds it.</summary>
    public static string System => Text.Value;

    private static string Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"The embedded {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public static class SocialDraftFormats
{
    public static readonly IReadOnlySet<string> All = new HashSet<string> { "video", "carousel", "flyer", "photo" };
    public static readonly IReadOnlySet<string> Themes = new HashSet<string> { "blue", "night", "paper" };
}

/// <summary>
/// <c>POST /api/admin/social/drafts</c>: Claude drafts a post from the team's idea (hooks, caption and hashtags, on-screen
/// text, a creator's script, a shot list, carousel slides, alt text). Nothing is saved or posted: the admin picks what to
/// use. The idea is at most 1,000 characters.
/// </summary>
public sealed record DraftSocialPostCommand(string? Idea, string? Format, IReadOnlyList<string>? Platforms)
    : IRequest<Result<SocialDraftDto>>;

public sealed class DraftSocialPostCommandHandler : IRequestHandler<DraftSocialPostCommand, Result<SocialDraftDto>>
{
    public const int IdeaMaxLength = 1000;

    private readonly ISocialWriter _writer;
    private readonly ClaudeSettings _settings;

    public DraftSocialPostCommandHandler(ISocialWriter writer, ClaudeSettings settings)
    {
        _writer = writer;
        _settings = settings;
    }

    public async Task<Result<SocialDraftDto>> Handle(DraftSocialPostCommand request, CancellationToken ct)
    {
        if (!_settings.Ready)
            return SocialErrors.WriterOff;
        var idea = (request.Idea ?? string.Empty).Trim();
        if (idea.Length == 0)
            return SocialErrors.IdeaMissing;
        if (idea.Length > IdeaMaxLength)
            return SocialErrors.IdeaTooLong;
        var format = (request.Format ?? "video").Trim().ToLowerInvariant();
        if (!SocialDraftFormats.All.Contains(format))
            return SocialErrors.FormatUnknown;
        var platforms = (request.Platforms ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().ToList();
        if (platforms.Count == 0)
            platforms = ["Instagram", "TikTok"];
        return await _writer.DraftAsync(new SocialDraftRequest(idea, format, platforms), ct);
    }
}

/// <summary>
/// <c>POST /api/admin/social/slides</c>: draws cards as branded images (1080×1350 JPEG, the theme's colours, NoteFusion's
/// mark) and stores each as a post's file, in order, for the composer to carry: one card is a flyer, 2–10 a carousel. A
/// title of at most 80 characters and words of at most 300.
/// </summary>
public sealed record RenderSocialSlidesCommand(IReadOnlyList<SocialSlide>? Slides, string? Theme)
    : IRequest<Result<IReadOnlyList<SocialMediaDto>>>;

public sealed class RenderSocialSlidesCommandHandler
    : IRequestHandler<RenderSocialSlidesCommand, Result<IReadOnlyList<SocialMediaDto>>>
{
    public const int TitleMaxLength = 80;
    public const int BodyMaxLength = 300;

    private readonly ISlideRenderer _renderer;
    private readonly ISocialMediaStore _store;

    public RenderSocialSlidesCommandHandler(ISlideRenderer renderer, ISocialMediaStore store)
    {
        _renderer = renderer;
        _store = store;
    }

    public async Task<Result<IReadOnlyList<SocialMediaDto>>> Handle(RenderSocialSlidesCommand request, CancellationToken ct)
    {
        var slides = (request.Slides ?? [])
            .Select(s => new SocialSlide((s.Title ?? string.Empty).Trim(), (s.Body ?? string.Empty).Trim()))
            .Where(s => s.Title.Length > 0 || s.Body.Length > 0)
            .ToList();
        if (slides.Count is < 1 or > ScheduleSocialPostCommandHandler.MaxMedia)
            return SocialErrors.SlideCount;
        if (slides.Any(s => s.Title.Length > TitleMaxLength || s.Body.Length > BodyMaxLength))
            return SocialErrors.SlideTooLong;
        var theme = (request.Theme ?? "blue").Trim().ToLowerInvariant();
        if (!SocialDraftFormats.Themes.Contains(theme))
            theme = "blue";

        var media = new List<SocialMediaDto>();
        foreach (var image in _renderer.Render(slides, theme))
        {
            using (image)
            {
                var saved = await _store.SaveAsync(image, "image/jpeg", image.Length, ct);
                if (saved.IsFailure)
                    return saved.Error;
                media.Add(SocialMediaDto.From(saved.Value));
            }
        }
        return media;
    }
}
