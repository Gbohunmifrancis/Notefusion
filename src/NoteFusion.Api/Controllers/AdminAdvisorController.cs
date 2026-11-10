using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Api.Auth;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's Advisor (<c>/advisor</c>): live numbers, scores and forecasts worked out in code, Claude's brief and
/// per-person readings with a follow-up drafted, and the follow-up sent by an admin.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/advisor")]
public sealed class AdminAdvisorController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminAdvisorController(ISender sender) => _sender = sender;

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdvisorQuery(), ct));

    /// <summary>Claude writes a new brief (or the one written in the last few minutes comes back).</summary>
    [HttpPost("brief")]
    public async Task<IActionResult> Brief(CancellationToken ct)
        => HandleResult(await _sender.Send(new WriteAdvisorBriefCommand(), ct));

    [HttpGet("people/{id:guid}")]
    public async Task<IActionResult> Person(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdvisorPersonQuery(id), ct));

    /// <summary>Claude reads the person and drafts the follow-up; the day's reading comes back unless <paramref name="fresh"/>.</summary>
    [HttpPost("people/{id:guid}/reading")]
    public async Task<IActionResult> Reading(Guid id, [FromQuery] bool fresh = false, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new DraftAdvisorReadingCommand(id, fresh), ct));

    /// <summary>Sends the follow-up as the admin left it: optional mail, held by the quota, never to someone unsubscribed.</summary>
    [HttpPost("people/{id:guid}/send")]
    public async Task<IActionResult> Send(Guid id, AdvisorSendRequest body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(
            new SendAdvisorFollowUpCommand(id, body.Reason ?? "", body.Subject ?? "", body.Paragraphs ?? [], body.Cta ?? "none"), ct));

    /// <summary>What the people who pay, and who come back, did in their first week that the others did not, and the decisions written on it.</summary>
    [HttpGet("drivers")]
    public async Task<IActionResult> Drivers(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdvisorDriversQuery(), ct));

    /// <summary>Claude writes the week's decisions from the drivers (or the ones written in the last day come back).</summary>
    [HttpPost("drivers/decisions")]
    public async Task<IActionResult> Decisions(CancellationToken ct)
        => HandleResult(await _sender.Send(new WriteAdvisorDecisionsCommand(), ct));

    /// <summary>This admin's recent questions to the Advisor and their answers.</summary>
    [HttpGet("asks")]
    public async Task<IActionResult> Asks(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdvisorAsksQuery(), ct));

    /// <summary>Claude answers a question from the business's numbers as they stand.</summary>
    [HttpPost("ask")]
    public async Task<IActionResult> Ask(AdvisorAskRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new AskAdvisorCommand(body.Question ?? ""), ct));

    /// <summary>Puts one of the watch's alerts away: it leaves the page and the badge.</summary>
    [HttpPost("alerts/{id:guid}/dismiss")]
    public async Task<IActionResult> DismissAlert(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new DismissAdvisorAlertCommand(id), ct));
}

public sealed record AdvisorAskRequest(string? Question);

public sealed record AdvisorSendRequest(string? Reason, string? Subject, IReadOnlyList<string>? Paragraphs, string? Cta);
