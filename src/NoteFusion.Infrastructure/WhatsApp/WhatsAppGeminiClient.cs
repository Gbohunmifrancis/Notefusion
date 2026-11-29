using Microsoft.Extensions.Logging;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Infrastructure.Blog;

namespace NoteFusion.Infrastructure.WhatsApp;

/// <summary>
/// The blog's Gemini client for the WhatsApp chat, on an HttpClient of its own (<c>OutboundResilience.WhatsAppChat</c>):
/// the same request and reading, with timeouts fit for someone waiting on a reply and a breaker apart from the blog's.
/// </summary>
internal sealed class WhatsAppGeminiClient : IWhatsAppGemini
{
    private readonly GeminiClient _inner;

    public WhatsAppGeminiClient(HttpClient http, GeminiSettings settings, ILogger<GeminiClient> logger)
        => _inner = new GeminiClient(http, settings, logger);

    public bool IsConfigured => _inner.IsConfigured;

    public Task<GeminiResponse> GenerateAsync(GeminiRequest request, CancellationToken ct) => _inner.GenerateAsync(request, ct);
}
