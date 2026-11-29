using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Who a WhatsApp reply goes to: the number when Meta gave one (sent as <c>to</c>), else the business-scoped user id
/// (sent as <c>recipient</c>), which every contact has.
/// </summary>
public sealed record WhatsAppRecipient(string? WaId, string Bsuid);

/// <summary>A reply button: its id comes back in the person's tap; its title is at most 20 characters.</summary>
public sealed record WhatsAppButton(string Id, string Title);

/// <summary>A document to send: our own bytes (uploaded to Meta first) or a public https address Meta fetches.</summary>
public sealed record WhatsAppDocument(byte[]? Bytes, string? MimeType, string? Link)
{
    public static WhatsAppDocument FromBytes(byte[] bytes, string mimeType) => new(bytes, mimeType, null);
    public static WhatsAppDocument FromLink(string url) => new(null, null, url);
}

/// <summary>A file a person sent, downloaded from Meta.</summary>
public sealed record WhatsAppMedia(byte[] Bytes, string MimeType);

/// <summary>
/// NoteFusion's WhatsApp number on Meta's Cloud API (Infrastructure's <c>GraphWhatsAppClient</c>). Every call answers a
/// result rather than throwing, so a send that did not go is recorded and tried again; the sends answer Meta's message id.
/// </summary>
public interface IWhatsAppClient
{
    Task<Result<string>> SendTextAsync(WhatsAppRecipient to, string body, CancellationToken ct = default);

    Task<Result<string>> SendButtonsAsync(
        WhatsAppRecipient to, string body, IReadOnlyList<WhatsAppButton> buttons, CancellationToken ct = default);

    Task<Result<string>> SendDocumentAsync(
        WhatsAppRecipient to, WhatsAppDocument document, string fileName, string? caption, CancellationToken ct = default);

    /// <summary>Marks a message read (the blue ticks) and, with <paramref name="typing"/>, shows "typing…" for up to 25 s.</summary>
    Task<Result> MarkReadAsync(string waMessageId, bool typing, CancellationToken ct = default);

    /// <summary>
    /// Downloads a media id from a webhook (good for 7 days); refused <c>WHATSAPP_MEDIA_TOO_LARGE</c> past
    /// <paramref name="maxBytes"/>, before the bytes are fetched when Meta says the size.
    /// </summary>
    Task<Result<WhatsAppMedia>> DownloadMediaAsync(string mediaId, long maxBytes, CancellationToken ct = default);
}
