using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Stores a signed webhook delivery's messages for the worker to answer (<see cref="ProcessWhatsAppInboxCommand"/>):
/// each sender's contact made or refreshed (name, number, the window's start), each message once however often Meta
/// delivers it (its <c>wamid</c> is unique). Status reports are only logged when a send failed. Answers how many messages
/// were new. Nothing is sent from here, so the webhook answers Meta at once.
/// </summary>
public sealed record IngestWhatsAppWebhookCommand(string RawBody) : IRequest<int>;

public sealed class IngestWhatsAppWebhookCommandHandler : IRequestHandler<IngestWhatsAppWebhookCommand, int>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<IngestWhatsAppWebhookCommandHandler> _logger;

    public IngestWhatsAppWebhookCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, WhatsAppSettings settings, ILogger<IngestWhatsAppWebhookCommandHandler> logger)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    public async Task<int> Handle(IngestWhatsAppWebhookCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var delivery = WhatsAppWebhookReader.Read(request.RawBody, now);

        foreach (var failed in delivery.Statuses.Where(s => s.Status == "failed"))
            _logger.LogWarning("A WhatsApp message was not delivered: {MessageId} ({Code} {Title}).",
                failed.MessageId, failed.ErrorCode, failed.ErrorTitle);

        // Only what was sent to our own number: another number on the same Meta app (signed with the same secret) is not
        // ours to answer, and a delivery that does not say which number it is for is not taken as ours.
        var messages = delivery.Messages
            .Where(m => _settings.PhoneNumberId.Length > 0 && m.PhoneNumberId == _settings.PhoneNumberId)
            .Where(m => m.UserKey.Length <= WhatsAppContact.UserKeyMaxLength && m.WaMessageId.Length <= WhatsAppMessage.WaMessageIdMaxLength)
            .GroupBy(m => m.WaMessageId).Select(g => g.First())
            .ToList();
        if (messages.Count == 0)
            return 0;

        var ids = messages.Select(m => m.WaMessageId).ToList();
        var known = await _db.WhatsAppMessages.Where(m => m.WaMessageId != null && ids.Contains(m.WaMessageId))
            .Select(m => m.WaMessageId!).ToListAsync(ct);
        messages = messages.Where(m => !known.Contains(m.WaMessageId)).ToList();
        if (messages.Count == 0)
            return 0;

        var contacts = await ContactsAsync(messages, ct);

        var added = 0;
        foreach (var m in messages.OrderBy(m => m.SentAtUtc))
        {
            var row = WhatsAppMessage.Inbound(
                contacts[m.UserKey].Id, m.WaMessageId, m.Type, m.Text, m.MediaId, m.MimeType, m.FileName, m.IsVoice, now,
                m.RepliedToWaMessageId);
            _db.WhatsAppMessages.Add(row);
            try
            {
                await _db.SaveChangesAsync(ct);
                added++;
            }
            catch (DbUpdateException)
            {
                // The same delivery arriving twice at once: the other request stored it.
                _db.WhatsAppMessages.Remove(row);
            }
        }
        return added;
    }

    /// <summary>The senders' contacts, made or refreshed and saved, by user key.</summary>
    private async Task<Dictionary<string, WhatsAppContact>> ContactsAsync(List<WhatsAppInbound> messages, CancellationToken ct)
    {
        var keys = messages.Select(m => m.UserKey).Distinct().ToList();
        for (var attempt = 0; ; attempt++)
        {
            var contacts = await _db.WhatsAppContacts.Where(c => keys.Contains(c.UserKey)).ToDictionaryAsync(c => c.UserKey, ct);
            var made = new List<WhatsAppContact>();
            foreach (var key in keys.Where(k => !contacts.ContainsKey(k)))
            {
                var contact = WhatsAppContact.Create(key, _clock.UtcNow);
                _db.WhatsAppContacts.Add(contact);
                contacts[key] = contact;
                made.Add(contact);
            }
            foreach (var m in messages)
                contacts[m.UserKey].SeenAt(m.SentAtUtc, m.Name, m.WaId);
            try
            {
                await _db.SaveChangesAsync(ct);
                return contacts;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // A first message from someone, delivered twice at once: the other request made the contact. Read it.
                foreach (var contact in made)
                    _db.WhatsAppContacts.Remove(contact);
            }
        }
    }
}
