using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Who a WhatsApp reply goes to: the number when Meta gave one (sent as <c>to</c>), else the business-scoped user id
/// (sent as <c>recipient</c>), which every contact has.
/// </summary>
public sealed record WhatsAppRecipient(string? WaId, string Bsuid);

/// <summary>A reply button: its id comes back in the person's tap; its title is at most 20 characters.</summary>
public sealed record WhatsAppButton(string Id, string Title);

/// <summary>
/// An interactive list: a body, the button that opens it, and its rows in sections (Meta's limits, which
/// <see cref="Fits"/> checks: at most <see cref="MaxRows"/> rows in all, a row's title <see cref="MaxRowTitle"/>
/// characters and its description <see cref="MaxRowDescription"/>). A tapped row comes back as its id.
/// </summary>
public sealed record WhatsAppList(
    string Body, string Button, IReadOnlyList<WhatsAppListSection> Sections, string? Header = null, string? Footer = null)
{
    public const int MaxBody = 1024;
    public const int MaxButton = 20;
    public const int MaxHeader = 60;
    public const int MaxFooter = 60;
    public const int MaxSections = 10;
    public const int MaxSectionTitle = 24;
    public const int MaxRows = 10;
    public const int MaxRowId = 200;
    public const int MaxRowTitle = 24;
    public const int MaxRowDescription = 72;

    /// <summary>Whether Meta would take the list as it is (nothing clipped, ids unique).</summary>
    public bool Fits()
    {
        var rows = Sections.SelectMany(s => s.Rows).ToList();
        return Body.Length is > 0 and <= MaxBody && Button.Length is > 0 and <= MaxButton
               && (Header?.Length ?? 0) <= MaxHeader && (Footer?.Length ?? 0) <= MaxFooter
               && Sections.Count is > 0 and <= MaxSections && rows.Count is > 0 and <= MaxRows
               && Sections.All(s => s.Rows.Count > 0 && (Sections.Count == 1 ? (s.Title?.Length ?? 0) <= MaxSectionTitle : s.Title?.Length is > 0 and <= MaxSectionTitle))
               && rows.All(r => r.Id.Length is > 0 and <= MaxRowId && r.Title.Length is > 0 and <= MaxRowTitle
                                && (r.Description?.Length ?? 0) <= MaxRowDescription)
               && rows.Select(r => r.Id).Distinct().Count() == rows.Count;
    }
}

/// <summary>One section of a <see cref="WhatsAppList"/>; its title is needed when the list has more than one.</summary>
public sealed record WhatsAppListSection(string? Title, IReadOnlyList<WhatsAppListRow> Rows);

/// <summary>A list's row: the id its tap answers, its title and an optional line under it.</summary>
public sealed record WhatsAppListRow(string Id, string Title, string? Description = null);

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

    /// <summary>An interactive list message (<see cref="WhatsAppList"/>): a button that opens its rows.</summary>
    Task<Result<string>> SendListAsync(WhatsAppRecipient to, WhatsAppList list, CancellationToken ct = default);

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
