using System.Security.Cryptography;
using System.Text;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Sends to one contact and logs each message that went as an outgoing row (its kind and Meta's id, never its words).
/// The rows are added, not saved: the caller saves them with what it changed.
/// </summary>
public sealed class WhatsAppReplier
{
    private readonly IApplicationDbContext _db;
    private readonly IWhatsAppClient _client;
    private readonly IDateTimeProvider _clock;

    public WhatsAppReplier(IApplicationDbContext db, IWhatsAppClient client, IDateTimeProvider clock)
    {
        _db = db;
        _client = client;
        _clock = clock;
    }

    public static WhatsAppRecipient To(WhatsAppContact contact) => new(contact.WaId, contact.UserKey);

    public async Task<Result> TextAsync(WhatsAppContact contact, string body, string kind, CancellationToken ct)
        => Log(contact, kind, await _client.SendTextAsync(To(contact), body, ct));

    public async Task<Result> ButtonsAsync(
        WhatsAppContact contact, string body, IReadOnlyList<WhatsAppButton> buttons, string kind, CancellationToken ct)
        => Log(contact, kind, await _client.SendButtonsAsync(To(contact), body, buttons, ct));

    public async Task<Result> DocumentAsync(
        WhatsAppContact contact, WhatsAppDocument document, string fileName, string? caption, string kind, CancellationToken ct)
        => Log(contact, kind, await _client.SendDocumentAsync(To(contact), document, fileName, caption, ct));

    private Result Log(WhatsAppContact contact, string kind, Result<string> sent)
    {
        if (sent.IsFailure)
            return Result.Failure(sent.Error);
        _db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, kind, sent.Value, _clock.UtcNow));
        return Result.Success();
    }

    /// <summary>The stored form of a link token: its SHA-256 in hex.</summary>
    public static string HashToken(string token)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>A fresh link for <paramref name="contact"/> (its hash kept, any earlier one void): the address to open.</summary>
    public static string IssueLink(WhatsAppContact contact, ISecureTokenGenerator tokens, WhatsAppSettings settings, DateTime utcNow)
    {
        var token = tokens.GenerateToken();
        contact.IssueLinkToken(HashToken(token), utcNow);
        return $"{settings.Site}/app?wa={Uri.EscapeDataString(token)}";
    }
}
