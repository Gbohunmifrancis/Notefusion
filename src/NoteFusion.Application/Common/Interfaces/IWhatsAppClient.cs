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

    /// <summary>
    /// Uploads our own audio and sends it: with <paramref name="voice"/> as a voice note (Ogg Opus, mono, as WhatsApp
    /// wants one), else as an audio file (MP3, M4A, AAC or AMR, at most 16 MB).
    /// </summary>
    Task<Result<string>> SendAudioAsync(
        WhatsAppRecipient to, byte[] bytes, string mimeType, bool voice, CancellationToken ct = default);

    /// <summary>
    /// A template message, the only kind Meta lets through outside the 24-hour window (charged per delivery): the
    /// template's <paramref name="name"/> as approved in WhatsApp Manager, its language, the body's <c>{{n}}</c> values in
    /// order and, for a template with a URL button, the suffix its address ends with.
    /// </summary>
    Task<Result<string>> SendTemplateAsync(
        WhatsAppRecipient to, string name, string language, IReadOnlyList<string> bodyParams, string? urlButtonSuffix,
        CancellationToken ct = default);

    /// <summary>
    /// A one-time code in an approved Authentication template (a Copy code button): Meta wants the code twice, as the
    /// body's <c>{{1}}</c> and as the button's value (the button is sent as <c>sub_type</c> "url", index 0, as Meta turns
    /// a copy-code button into one). Never logged.
    /// </summary>
    Task<Result<string>> SendAuthCodeAsync(
        WhatsAppRecipient to, string templateName, string language, string code, CancellationToken ct = default)
        => SendTemplateAsync(to, templateName, language, [code], code, ct);

    /// <summary>Marks a message read (the blue ticks) and, with <paramref name="typing"/>, shows "typing…" for up to 25 s.</summary>
    Task<Result> MarkReadAsync(string waMessageId, bool typing, CancellationToken ct = default);

    /// <summary>
    /// Downloads a media id from a webhook (good for 7 days); refused <c>WHATSAPP_MEDIA_TOO_LARGE</c> past
    /// <paramref name="maxBytes"/>, before the bytes are fetched when Meta says the size.
    /// </summary>
    Task<Result<WhatsAppMedia>> DownloadMediaAsync(string mediaId, long maxBytes, CancellationToken ct = default);
}
