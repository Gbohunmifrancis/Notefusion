using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Activity.Queries;
using NoteFusion.Application.Common.Errors;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The dashboard's activity pages: every transcription asked for (saved or not), one person's or
/// browser's journey through the site, and the checkout funnel. Admin only.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/activity")]
public sealed class ActivityController : ApiControllerBase
{
    private readonly ISender _sender;

    public ActivityController(ISender sender) => _sender = sender;

    [HttpGet("transcriptions")]
    public async Task<IActionResult> Transcriptions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? search = null,
        [FromQuery] string? origin = null,
        [FromQuery] string? kind = null,
        [FromQuery] string? status = null,
        [FromQuery] string? client = null,
        [FromQuery] bool? saved = null,
        [FromQuery] Guid? userId = null,
        [FromQuery] string? device = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(
            new GetTranscriptionLogQuery(page, pageSize, search, origin, kind, status, client, saved, userId, device, from, to), ct));

    [HttpGet("journey")]
    public async Task<IActionResult> Journey(
        [FromQuery] Guid? userId = null,
        [FromQuery] string? device = null,
        [FromQuery] string? visitor = null,
        [FromQuery] int days = 30,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetJourneyQuery(userId, device, visitor, days), ct));

    /// <summary>The full user activity feed behind the overview's "Recent activity" panel.</summary>
    /// <param name="search">Only accounts whose name or email holds it.</param>
    /// <param name="from">First day (West Africa Time), inclusive.</param>
    /// <param name="to">Last day (West Africa Time), inclusive.</param>
    /// <param name="client">"phone" or "web": only what was done there.</param>
    [HttpGet("feed")]
    public async Task<IActionResult> Feed(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 30, [FromQuery] string? kind = null,
        [FromQuery] string? search = null, [FromQuery] Guid? userId = null, [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null, [FromQuery] string? client = null, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetActivityFeedQuery(
            page, pageSize, kind, search, userId,
            from is { } f ? AnalyticsRange.StartOfLocalDayUtc(f) : null,
            to is { } t ? AnalyticsRange.EndOfLocalDayUtc(t) : null,
            client), ct));

    /// <summary>The Insights tab: what accounts did in the window, by action, hour, day, screen and person.</summary>
    [HttpGet("insights")]
    public async Task<IActionResult> Insights(
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? client, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetActivityInsightsQuery(from, to, client), ct));

    [HttpGet("checkout")]
    public async Task<IActionResult> Checkout([FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetCheckoutFunnelQuery(from, to), ct));
}
