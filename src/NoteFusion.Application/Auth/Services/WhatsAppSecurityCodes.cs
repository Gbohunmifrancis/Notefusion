using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Auth.Services;

/// <summary>
/// "Security codes on WhatsApp too": an account that linked a WhatsApp number and turned this on is sent its one-time
/// codes there as well as by email (a password reset's code, an admin's phone code). Email always goes as before; this is
/// a second copy, never a replacement, and a WhatsApp send that fails changes nothing for the email.
/// </summary>
/// <remarks>
/// <para>
/// A code goes only to the account's latest linked contact that has a number (Meta's Authentication templates are sent to
/// a number) and has not sent STOP, only while that contact has the switch on (<see cref="WhatsAppContact.SecurityCodesFromUtc"/>;
/// unlinking turns it off), only while WhatsApp and <see cref="WhatsAppSettings.CodeTemplate"/> are set up, and at most
/// <see cref="PerDay"/> in 24 hours an account, as one inbox is sent at most that many account emails
/// (<see cref="EmailBudget.PerRecipientDaily"/>). A code is never logged, nor kept: the outgoing row has its kind and
/// Meta's id only.
/// </para>
/// <para>
/// The template is Meta's Authentication category, inside the 24-hour window as well as outside it: that is the category
/// Meta requires for one-time codes, and the only one that may carry them.
/// </para>
/// </remarks>
public sealed class WhatsAppSecurityCodes
{
    /// <summary>The outgoing row's kind (<see cref="WhatsAppMessage.Type"/>): what the daily cap counts.</summary>
    public const string Kind = "security_code";

    /// <summary>Codes one account may be sent on WhatsApp in a rolling 24 hours.</summary>
    public const int PerDay = EmailBudget.PerRecipientDaily;

    private readonly IApplicationDbContext _db;
    private readonly IWhatsAppClient _client;
    private readonly WhatsAppSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<WhatsAppSecurityCodes> _logger;

    public WhatsAppSecurityCodes(
        IApplicationDbContext db, IWhatsAppClient client, WhatsAppSettings settings, IDateTimeProvider clock,
        ILogger<WhatsAppSecurityCodes>? logger = null)
    {
        _db = db;
        _client = client;
        _settings = settings;
        _clock = clock;
        _logger = logger ?? NullLogger<WhatsAppSecurityCodes>.Instance;
    }

    /// <summary>WhatsApp is on and the code template is named.</summary>
    public bool Configured => _settings.Ready && _settings.CodeTemplate.Length > 0;

    /// <summary>
    /// The contact codes would go to: the account's latest linked one with a number that has not sent STOP. Null when
    /// there is none or WhatsApp codes are not set up (the setting then reports itself unavailable).
    /// </summary>
    public async Task<WhatsAppContact?> NumberAsync(Guid userId, CancellationToken ct)
    {
        if (!Configured)
            return null;
        return await _db.WhatsAppContacts
            .Where(c => c.UserId == userId && c.WaId != null && c.OptedOutAtUtc == null && c.BlockedAtUtc == null)
            .OrderByDescending(c => c.LinkedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Where this account's next code goes on WhatsApp, or null for nowhere: not set up, no such number, the switch off,
    /// or <see cref="PerDay"/> sent in the last 24 hours. Asked before a code is issued, so no code exists for a send that
    /// will not happen.
    /// </summary>
    public async Task<WhatsAppContact?> TargetAsync(Guid userId, CancellationToken ct)
    {
        var contact = await NumberAsync(userId, ct);
        if (contact is null || !contact.WantsSecurityCodes)
            return null;

        var dayAgo = _clock.UtcNow - EmailBudget.Day;
        var sent = await _db.WhatsAppMessages
            .Where(m => m.Direction == WhatsAppDirection.Out && m.Type == Kind && m.CreatedAtUtc > dayAgo
                        && _db.WhatsAppContacts.Any(c => c.Id == m.ContactId && c.UserId == userId))
            .CountAsync(ct);
        if (sent < PerDay)
            return contact;
        _logger.LogInformation("A security code was not sent on WhatsApp: {Sent} went in 24 hours (at most {Limit}).", sent, PerDay);
        return null;
    }

    /// <summary>
    /// Sends <paramref name="code"/> to <paramref name="contact"/> in the Authentication template and saves the outgoing
    /// row. True when Meta took it. Never throws and never logs the code; a failure is logged with its error code only.
    /// </summary>
    public async Task<bool> SendAsync(WhatsAppContact contact, string code, CancellationToken ct)
    {
        try
        {
            var sent = await _client.SendAuthCodeAsync(
                WhatsAppReplier.To(contact), _settings.CodeTemplate, _settings.TemplateLanguage, code, ct);
            if (sent.IsFailure)
            {
                _logger.LogWarning("A security code did not go on WhatsApp: {Code}.", sent.Error.Code);
                return false;
            }
            _db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, Kind, sent.Value, _clock.UtcNow));
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("A security code did not go on WhatsApp: {Error}.", ex.GetType().Name);
            return false;
        }
    }
}
