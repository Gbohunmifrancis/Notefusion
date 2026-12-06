using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.WhatsApp;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's WhatsApp page: whether the number is set up (never a secret), its contacts, messages a day, what became of
/// the transcriptions, templates, part tracks, hymn lookups and reminders sent, failure codes and the latest conversations
/// with masked numbers (<see cref="GetWhatsAppAnalyticsQuery"/>); and the admin's hand on it (<see cref="WhatsAppAdmin"/>):
/// every contact, a conversation's messages, writing to someone, blocking a number and the bot's switches. Reading a
/// conversation and every change want a fresh unlock and are in the audit log.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/whatsapp")]
public sealed class AdminWhatsAppController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminWhatsAppController(ISender sender) => _sender = sender;

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetWhatsAppAnalyticsQuery(), ct));

    /// <summary>Every contact, newest message first. <paramref name="filter"/>: all, window, linked, blocked, stopped.</summary>
    [HttpGet("contacts")]
    public async Task<IActionResult> Contacts(
        [FromQuery] string? search, [FromQuery] string? filter, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetWhatsAppContactsQuery(search, filter, page, pageSize), ct));

    /// <summary>A conversation's latest messages, with the person's own words. Each look is in the audit log.</summary>
    [HttpGet("contacts/{id:guid}/messages")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Thread(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetWhatsAppThreadQuery(id), ct));

    /// <summary>Writes to the person on WhatsApp, inside their 24-hour window.</summary>
    [HttpPost("contacts/{id:guid}/messages")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Send(Guid id, WhatsAppAdminMessageRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new SendWhatsAppAdminMessageCommand(id, body.Text), ct));

    [HttpPut("contacts/{id:guid}/block")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Block(Guid id, WhatsAppBlockRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new SetWhatsAppBlockCommand(id, true, body.Reason), ct));

    [HttpDelete("contacts/{id:guid}/block")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Unblock(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new SetWhatsAppBlockCommand(id, false), ct));

    /// <summary>The bot's switches: answer messages, AI chat replies, reminders. A field left out stays as it is.</summary>
    [HttpPut("controls")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Controls(WhatsAppControlsRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new SetWhatsAppControlsCommand(body.AnswerMessages, body.ChatReplies, body.Reminders), ct));
}

public sealed record WhatsAppAdminMessageRequest(string? Text);

public sealed record WhatsAppBlockRequest(string? Reason);

public sealed record WhatsAppControlsRequest(bool? AnswerMessages, bool? ChatReplies, bool? Reminders);
