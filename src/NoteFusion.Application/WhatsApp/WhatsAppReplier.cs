using System.Security.Cryptography;
using System.Text;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Sends to one contact and logs each message that went as an outgoing row (its kind and Meta's id; the words only of a
/// chat reply the bot wrote, <see cref="ChatAsync"/>).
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

    public async Task<Result> TextAsync(WhatsAppContact contact, string body, string kind, CancellationToken ct, string? jobId = null)
        => Log(contact, kind, await _client.SendTextAsync(To(contact), body, ct), jobId);

    /// <summary>A chat reply the bot wrote: sent as text and kept with its words, so the next reply reads both sides.</summary>
    public async Task<Result> ChatAsync(WhatsAppContact contact, string body, string kind, CancellationToken ct)
        => Log(contact, kind, await _client.SendTextAsync(To(contact), body, ct), text: body);

    /// <summary>An interactive list (<see cref="WhatsAppList"/>); <paramref name="jobId"/> the sheet its rows are about.</summary>
    public async Task<Result> ListAsync(
        WhatsAppContact contact, WhatsAppList list, string kind, CancellationToken ct, string? jobId = null)
        => Log(contact, kind, await _client.SendListAsync(To(contact), list, ct), jobId);

    public async Task<Result> DocumentAsync(
        WhatsAppContact contact, WhatsAppDocument document, string fileName, string? caption, string kind, CancellationToken ct,
        string? jobId = null)
        => Log(contact, kind, await _client.SendDocumentAsync(To(contact), document, fileName, caption, ct), jobId);

    public async Task<Result> AudioAsync(
        WhatsAppContact contact, byte[] bytes, string mimeType, bool voice, string kind, CancellationToken ct)
        => Log(contact, kind, await _client.SendAudioAsync(To(contact), bytes, mimeType, voice, ct));

    /// <summary>A template (outside the window); its values are made one line each, as Meta requires.</summary>
    public async Task<Result> TemplateAsync(
        WhatsAppContact contact, string name, string language, IReadOnlyList<string> bodyParams, string? urlSuffix, string kind,
        CancellationToken ct)
        => Log(contact, kind, await _client.SendTemplateAsync(To(contact), name, language,
            bodyParams.Select(TemplateValue).ToList(), urlSuffix, ct));

    /// <summary>
    /// A template's value: Meta refuses one with a new line, a tab or more than four spaces in a row, so they are made
    /// single spaces; at most 60 characters.
    /// </summary>
    public static string TemplateValue(string value)
    {
        var one = string.Join(' ', (value ?? string.Empty).Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries));
        if (one.Length == 0)
            return "-";
        return one.Length <= 60 ? one : one[..59] + "…";
    }

    private Result Log(WhatsAppContact contact, string kind, Result<string> sent, string? jobId = null, string? text = null)
    {
        if (sent.IsFailure)
            return Result.Failure(sent.Error);
        _db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, kind, sent.Value, _clock.UtcNow, jobId, text));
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
