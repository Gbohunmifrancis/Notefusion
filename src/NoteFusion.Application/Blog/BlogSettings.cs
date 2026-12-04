namespace NoteFusion.Application.Blog;

/// <summary>
/// The blog's settings (<c>Blog__*</c> and <c>Gemini__Model</c>/<c>Gemini__MaxOutputTokens</c>), read by hand in
/// Infrastructure's <c>BlogDependencyInjection.ResolveSettings</c> so an empty variable takes the default.
/// </summary>
public sealed class BlogSettings
{
    public const string DefaultModel = "gemini-3.8-flash";

    /// <summary>The public site: where the catalogue is read and where posts are linked to.</summary>
    public string SiteUrl { get; init; } = "https://notefusion.studio";

    public string GeminiModel { get; init; } = DefaultModel;

    /// <summary>Thinking tokens count against it, which is why it is 16,384 rather than 8,192.</summary>
    public int GeminiMaxOutputTokens { get; init; } = 16384;

    public double GeminiTemperature { get; init; } = 0.7;

    /// <summary>
    /// Tried in order when <see cref="GeminiModel"/> stays overloaded, rate-limited or gone (Google's own
    /// "latest" aliases, so they do not go stale). <c>Gemini__FallbackModels</c>, comma-separated; "none" for none.
    /// </summary>
    public IReadOnlyList<string> GeminiFallbackModels { get; init; } = ["gemini-flash-latest", "gemini-flash-lite-latest"];

    /// <summary>Tries of the chosen model for a rate limit, a server error or a dropped connection.</summary>
    public int GeminiAttempts { get; init; } = 5;

    /// <summary>Tries of each fallback model: a bad day costs minutes, not the whole batch.</summary>
    public int GeminiFallbackAttempts { get; init; } = 2;

    /// <summary>The pause before the second, third, fourth and fifth try; a <c>Retry-After</c> the API sends wins.</summary>
    public IReadOnlyList<TimeSpan> GeminiRetryDelays { get; init; } =
        [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60)];

    /// <summary>The longest pause, whatever <c>Retry-After</c> says.</summary>
    public TimeSpan GeminiMaxRetryWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A Gemini draft that passes every check (what would break the build and the quality advice, after its one
    /// revision) goes live as soon as it is written, and the site is rebuilt. A draft with problems left stays a
    /// draft for the founder. <c>Blog__AutoPublishDrafts</c>; false keeps every draft for review.
    /// </summary>
    public bool AutoPublishDrafts { get; init; } = true;

    /// <summary>How hard Claude thinks over a post (<c>Blog__ClaudeEffort</c>): low, medium, high, xhigh or max.</summary>
    public string ClaudeEffort { get; init; } = "medium";

    /// <summary>The longest answer, thinking included: a 2,000-word post as JSON is about 4,000 tokens.</summary>
    public int ClaudeMaxTokens { get; init; } = 24000;

    /// <summary>
    /// While Claude is set up and fewer topics than this wait in the queue, it plans <see cref="TopicsPerPlan"/> more
    /// before the next batch (<see cref="BlogTopicPlanner"/>): about three days at five posts a day. 0 never plans.
    /// </summary>
    public int TopicsLowWater { get; init; } = 15;

    public int TopicsPerPlan { get; init; } = 15;

    /// <summary>
    /// While Exa is set up (<c>Exa__ApiKey</c>), each draft is written from up to six sources found on the web (research notes it
    /// may cite as outside links) and the topic planner reads what people ask on forums beside Search Console
    /// (<c>Drafting/BlogResearch</c>). <c>Blog__WebResearch</c>; false drafts and plans without it.
    /// </summary>
    public bool WebResearch { get; init; } = true;

    /// <summary>Every draft (and every live post without one) gets a cover drawn in the brand's colours.</summary>
    public bool CoversEnabled { get; init; } = true;

    /// <summary>Drafts one batch on each of <see cref="AutoDraftDays"/> at each of <see cref="AutoDraftTimesUtc"/>.</summary>
    public bool AutoDraftEnabled { get; init; } = true;

    public IReadOnlyList<DayOfWeek> AutoDraftDays { get; init; } = Enum.GetValues<DayOfWeek>();

    /// <summary>
    /// Five a day, four hours apart: 05:30, 09:30, 13:30, 17:30 and 21:30 in Lagos (early morning to late evening for
    /// readers in Europe and Africa, the afternoon and evening in the Americas).
    /// </summary>
    public IReadOnlyList<TimeOnly> AutoDraftTimesUtc { get; init; } = [new(4, 30), new(8, 30), new(12, 30), new(16, 30), new(20, 30)];

    public int AutoDraftCount { get; init; } = 1;

    /// <summary>A slot missed by more than this (the API was down) is skipped rather than drafted late.</summary>
    public TimeSpan AutoDraftGrace { get; init; } = TimeSpan.FromHours(12);

    /// <summary>At most one site rebuild per this long, however many changes land.</summary>
    public TimeSpan RebuildMinInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>A rebuild waits until changes have been quiet this long (a publish and a quick fix go out as one)…</summary>
    public TimeSpan RebuildQuietPeriod { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>…but never longer than this after the first change.</summary>
    public TimeSpan RebuildMaxWait { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>After a failed dispatch, the next try waits this long.</summary>
    public TimeSpan RebuildRetryDelay { get; init; } = TimeSpan.FromMinutes(2);
}
