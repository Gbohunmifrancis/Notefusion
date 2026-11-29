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
/// with masked numbers. Numbers and kinds only, never what anyone wrote (see <see cref="GetWhatsAppAnalyticsQuery"/>).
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
}
