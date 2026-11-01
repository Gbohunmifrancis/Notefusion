using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Drafting;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Social;
using NoteFusion.Shared.Results;
using SkiaSharp;
using Xunit;

namespace NoteFusion.Tests.Social;

/// <summary>Draft with Claude (the request it sends, how its answers are read, a busy Claude) and the cards it draws.</summary>
public sealed class SocialDraftTests
{
    private static readonly ClaudeSettings Claude = new() { ApiKey = "test-key" };

    private const string DraftJson = """
        {"hooks":["Choir directors, stop writing parts by hand"],"caption":"Hum it, get the solfa.\n\n#tonicsolfa #choir",
         "hashtags":["#tonicsolfa","#choir"],"onScreenText":["Hum it","Get the solfa"],
         "script":[{"at":"0–2s","line":"I hummed our anthem…","shot":"Phone in hand"}],"shotList":["Close on the phone"],
         "slides":[],"altText":"A phone showing a solfa sheet","notes":"Speaks to directors. [PROOF] none."}
        """;

    private static string Answer(string stop = "end_turn", string? text = null) => JsonSerializer.Serialize(new
    {
        stop_reason = stop,
        content = new object[]
        {
            new { type = "thinking", thinking = "" },
            new { type = "text", text = text ?? DraftJson },
        },
    });

    // ── The prompt and the request ─────────────────────────────────────────────

    [Fact]
    public void The_system_prompt_is_the_writers_rules_and_the_brand_brief()
    {
        var system = SocialWriterPrompt.System;
        Assert.Contains("Never invent numbers", system);      // social-writer.md
        Assert.Contains("Claims we must NOT make", system);   // docs/marketing/brand-brief.md
        Assert.Contains("₦7,500", system);
        Assert.Same(system, SocialWriterPrompt.System);       // the same bytes every call, for the cache
    }

    [Fact]
    public void The_request_caches_the_system_prompt_and_holds_the_answer_to_the_drafts_schema()
    {
        var writer = new ClaudeSocialWriter(new HttpClient(), Claude, NullLogger<ClaudeSocialWriter>.Instance);
        var body = writer.Body(new SocialDraftRequest("Hum to solfa in ten seconds", "video", ["TikTok"]));

        Assert.Equal("claude-opus-5-5", (string?)body["model"]);
        Assert.Equal("ephemeral", (string?)body["system"]![0]!["cache_control"]!["type"]);
        Assert.Equal("default", (string?)body["fallbacks"]);
        Assert.Equal("medium", (string?)body["output_config"]!["effort"]);
        var schema = body["output_config"]!["format"]!["schema"]!.AsObject();
        Assert.Equal("json_schema", (string?)body["output_config"]!["format"]!["type"]);
        Assert.False((bool)schema["additionalProperties"]!);
        Assert.Equal(9, schema["required"]!.AsArray().Count);
        Assert.Contains("<idea>\nHum to solfa in ten seconds\n</idea>", (string?)body["messages"]![0]!["content"]);
        Assert.Null(body["thinking"]); // Opus 5.5 thinks adaptively by itself
    }

    // ── Reading the answer ─────────────────────────────────────────────────────

    [Fact]
    public void The_text_block_after_the_thinking_is_read_as_the_draft()
    {
        var draft = ClaudeSocialWriter.Read(Answer()).Value;
        Assert.Equal("Choir directors, stop writing parts by hand", draft.Hooks.Single());
        Assert.Equal(("0–2s", "Phone in hand"), (draft.Script.Single().At, draft.Script.Single().Shot));
        Assert.Empty(draft.Slides);
    }

    [Fact]
    public void A_refusal_a_cut_off_answer_and_an_unreadable_one_say_so()
    {
        Assert.Contains("declined", ClaudeSocialWriter.Read(Answer("refusal")).Error.Message);
        Assert.Contains("too long", ClaudeSocialWriter.Read(Answer("max_tokens")).Error.Message);
        Assert.Equal("SOCIAL_WRITER_FAILED", ClaudeSocialWriter.Read(Answer(text: "not json")).Error.Code);
    }

    // ── Talking to Claude ──────────────────────────────────────────────────────

    [Fact]
    public async Task A_busy_claude_is_asked_once_more_then_the_admin_is_told_to_try_again()
    {
        var handler = new Scripted((HttpStatusCode)529, HttpStatusCode.OK);
        var ok = await Writer(handler).DraftAsync(new SocialDraftRequest("idea", "video", ["TikTok"]), default);
        Assert.True(ok.IsSuccess);
        Assert.Equal(2, handler.Calls);
        var sent = handler.Requests[0];
        Assert.Equal("test-key", sent.Headers.GetValues("x-api-key").Single());
        Assert.Equal(ClaudeSocialWriter.ApiVersion, sent.Headers.GetValues("anthropic-version").Single());
        Assert.Equal(ClaudeSocialWriter.FallbackBeta, sent.Headers.GetValues("anthropic-beta").Single());

        var busy = await Writer(new Scripted(HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests))
            .DraftAsync(new SocialDraftRequest("idea", "video", ["TikTok"]), default);
        Assert.Equal(SocialErrors.WriterBusy, busy.Error);

        var refused = await Writer(new Scripted(HttpStatusCode.BadRequest))
            .DraftAsync(new SocialDraftRequest("idea", "video", ["TikTok"]), default);
        Assert.Equal("Claude couldn't draft it: max_tokens is too large", refused.Error.Message);
    }

    [Fact]
    public async Task Drafting_is_refused_without_a_key_an_idea_or_a_known_format()
    {
        var writer = Writer(new Scripted(HttpStatusCode.OK));
        Task<Result<SocialDraftDto>> Draft(ClaudeSettings s, string? idea, string? format) =>
            new DraftSocialPostCommandHandler(writer, s).Handle(new DraftSocialPostCommand(idea, format, null), default);

        Assert.Equal(SocialErrors.WriterOff, (await Draft(new ClaudeSettings(), "idea", "video")).Error);
        Assert.Equal(SocialErrors.IdeaMissing, (await Draft(Claude, "  ", "video")).Error);
        Assert.Equal(SocialErrors.IdeaTooLong, (await Draft(Claude, new string('a', 1001), "video")).Error);
        Assert.Equal(SocialErrors.FormatUnknown, (await Draft(Claude, "idea", "podcast")).Error);
        Assert.True((await Draft(Claude, "idea", "Flyer")).IsSuccess);
    }

    // ── The cards ──────────────────────────────────────────────────────────────

    [Fact]
    public void Cards_are_portrait_jpegs_one_a_slide_in_every_theme()
    {
        var slides = new List<SocialSlide>
        {
            new("Hum it. Get the solfa.", ""),
            new("Doh from the key", "NoteFusion writes the tune the hymn-book way: doh from the key, la-based minor, and every chromatic named for where it goes."),
            new("Try it free", "Three transcriptions every week at notefusion.studio"),
        };
        foreach (var theme in new[] { "blue", "night", "paper" })
        {
            var images = new SkiaSlideRenderer().Render(slides, theme);
            Assert.Equal(3, images.Count);
            foreach (var image in images)
            {
                using var bitmap = SKBitmap.Decode(image.ToArray());
                Assert.Equal((SkiaSlideRenderer.Width, SkiaSlideRenderer.Height), (bitmap.Width, bitmap.Height));
                Assert.Equal(0xFF, image.ToArray()[0]); // a JPEG
            }
        }
    }

    [Fact]
    public void A_long_line_wraps_inside_the_card()
    {
        // The renderer's own embedded font (a host may have no system fonts at all).
        using var stream = typeof(SkiaSlideRenderer).Assembly.GetManifestResourceStream("NoteFusion.Fonts.InstrumentSans.ttf")!;
        using var typeface = SKTypeface.FromStream(stream);
        using var font = new SKFont(typeface, 52);
        var lines = SkiaSlideRenderer.Wrap(string.Join(' ', Enumerable.Repeat("solfa", 40)), font, 888);
        Assert.True(lines.Count > 3);
        Assert.All(lines, l => Assert.True(font.MeasureText(l) <= 888));
    }

    [Fact]
    public async Task One_card_is_a_flyer_and_more_than_ten_are_refused()
    {
        var store = new ListStore();
        var handler = new RenderSocialSlidesCommandHandler(new SkiaSlideRenderer(), store);

        var flyer = await handler.Handle(new RenderSocialSlidesCommand([new("Choir plan", "Up to 25 singers")], "night"), default);
        Assert.Single(flyer.Value);
        Assert.Equal("image/jpeg", store.Saved.Single());

        var many = Enumerable.Range(0, 11).Select(i => new SocialSlide($"Slide {i}", "")).ToList();
        Assert.Equal(SocialErrors.SlideCount, (await handler.Handle(new RenderSocialSlidesCommand(many, "blue"), default)).Error);
        Assert.Equal(SocialErrors.SlideTooLong,
            (await handler.Handle(new RenderSocialSlidesCommand([new(new string('a', 81), "")], "blue"), default)).Error);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static ClaudeSocialWriter Writer(HttpMessageHandler handler) =>
        new(new HttpClient(handler), Claude, NullLogger<ClaudeSocialWriter>.Instance);

    /// <summary>Answers with each status in turn: a draft for 200, Claude's error otherwise (no wait between).</summary>
    private sealed class Scripted(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var status = statuses[Math.Min(Calls++, statuses.Length - 1)];
            var body = status == HttpStatusCode.OK
                ? Answer()
                : """{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens is too large"}}""";
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(10));
            return Task.FromResult(response);
        }
    }

    private sealed class ListStore : ISocialMediaStore
    {
        public List<string> Saved { get; } = [];

        public Task<Result<SocialMediaItem>> SaveAsync(Stream content, string contentType, long bytes, CancellationToken ct)
        {
            Saved.Add(contentType);
            var key = $"social/{Guid.NewGuid():N}.jpg";
            return Task.FromResult<Result<SocialMediaItem>>(new SocialMediaItem(key, $"https://media.example/{key}", "image", contentType, bytes));
        }

        public Task<SocialMediaItem?> FindAsync(string key, CancellationToken ct) => Task.FromResult<SocialMediaItem?>(null);
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream?>(null);
        public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct) => Task.CompletedTask;
    }
}
