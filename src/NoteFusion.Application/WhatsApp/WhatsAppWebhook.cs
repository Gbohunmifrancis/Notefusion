using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Meta's webhook signature: <c>X-Hub-Signature-256: sha256=&lt;hex&gt;</c>, HMAC-SHA256 of the exact body under the
/// app secret. Checked on the bytes as received, in fixed time, before anything is read from them.
/// </summary>
public static class WhatsAppSignature
{
    public const string Header = "X-Hub-Signature-256";
    private const string Prefix = "sha256=";

    public static bool IsValid(byte[] body, string? header, string appSecret)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrEmpty(appSecret))
            return false;
        var value = header.Trim();
        if (!value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var expected = Sign(body, appSecret);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(value[Prefix.Length..].ToLowerInvariant()));
    }

    /// <summary>The header's value for <paramref name="body"/>: what Meta sends, and what the tests sign with.</summary>
    public static string Sign(byte[] body, string appSecret)
        => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body));
}

/// <summary>One person's message in a webhook delivery, with who sent it.</summary>
public sealed record WhatsAppInbound(
    string UserKey,
    string? WaId,
    string? Name,
    string WaMessageId,
    DateTime SentAtUtc,
    string Type,
    string? Text,
    string? MediaId,
    string? MimeType,
    string? FileName,
    bool IsVoice,
    string? PhoneNumberId,
    string? RepliedToWaMessageId);

/// <summary>A delivery report Meta sent about one of our messages.</summary>
public sealed record WhatsAppStatusReport(string MessageId, string Status, string? ErrorCode, string? ErrorTitle);

/// <summary>
/// Reads a webhook delivery (<c>object</c> "whatsapp_business_account", <c>entry[].changes[]</c> with
/// <c>field</c> "messages"): its messages and its status reports. Tolerant: anything missing or of another shape is left
/// out rather than refused, so a payload Meta extends tomorrow still delivers what we understand of it.
/// </summary>
public static class WhatsAppWebhookReader
{
    public sealed record Delivery(IReadOnlyList<WhatsAppInbound> Messages, IReadOnlyList<WhatsAppStatusReport> Statuses);

    public static Delivery Read(string body, DateTime utcNow)
    {
        var messages = new List<WhatsAppInbound>();
        var statuses = new List<WhatsAppStatusReport>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return new Delivery(messages, statuses);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "object") != "whatsapp_business_account")
                return new Delivery(messages, statuses);

            foreach (var entry in Array(root, "entry"))
            foreach (var change in Array(entry, "changes"))
            {
                if (Str(change, "field") != "messages" || !change.TryGetProperty("value", out var value)
                    || value.ValueKind != JsonValueKind.Object)
                    continue;

                var phoneNumberId = value.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                    ? Str(meta, "phone_number_id")
                    : null;

                var contacts = Array(value, "contacts").Select(c => (
                    UserKey: Str(c, "user_id"),
                    WaId: Str(c, "wa_id"),
                    Name: c.TryGetProperty("profile", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "name") : null)).ToList();

                foreach (var m in Array(value, "messages"))
                {
                    var id = Str(m, "id");
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    var from = Str(m, "from");
                    var fromUser = Str(m, "from_user_id");
                    var contact = contacts.FirstOrDefault(c => fromUser is not null && c.UserKey == fromUser);
                    if (contact == default)
                        contact = contacts.FirstOrDefault(c => from is not null && c.WaId == from);
                    if (contact == default && contacts.Count == 1)
                        contact = contacts[0];
                    // Meta always sends the user id; the number is the fallback for a payload from before it did.
                    var userKey = fromUser ?? contact.UserKey ?? from ?? contact.WaId;
                    if (string.IsNullOrWhiteSpace(userKey))
                        continue;

                    var type = Str(m, "type") ?? "unknown";
                    // A reply quotes the message it answers (context.id): a singer's "alto" to a sheet message.
                    var repliedTo = m.TryGetProperty("context", out var context) && context.ValueKind == JsonValueKind.Object
                        ? Str(context, "id")
                        : null;
                    string? text = null, mediaId = null, mime = null, fileName = null;
                    var voice = false;
                    switch (type)
                    {
                        case "text":
                            text = m.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "body") : null;
                            break;
                        case "audio" or "image" or "document" or "video" or "sticker":
                            if (m.TryGetProperty(type, out var media) && media.ValueKind == JsonValueKind.Object)
                            {
                                mediaId = Str(media, "id");
                                mime = Str(media, "mime_type");
                                text = Str(media, "caption");
                                fileName = Str(media, "filename");
                                voice = media.TryGetProperty("voice", out var v) && v.ValueKind == JsonValueKind.True;
                            }
                            break;
                        case "interactive":
                            if (m.TryGetProperty("interactive", out var i) && i.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var kind in new[] { "button_reply", "list_reply" })
                                    if (i.TryGetProperty(kind, out var reply) && reply.ValueKind == JsonValueKind.Object)
                                        text = Str(reply, "id");
                            }
                            break;
                        case "button": // a template's quick reply
                            text = m.TryGetProperty("button", out var b) && b.ValueKind == JsonValueKind.Object
                                ? Str(b, "payload") ?? Str(b, "text")
                                : null;
                            break;
                    }

                    messages.Add(new WhatsAppInbound(
                        userKey.Trim(), contact.WaId ?? from, contact.Name, id.Trim(), SentAt(Str(m, "timestamp"), utcNow), type,
                        text, mediaId, mime, fileName, voice, phoneNumberId, repliedTo));
                }

                foreach (var s in Array(value, "statuses"))
                {
                    var id = Str(s, "id");
                    var status = Str(s, "status");
                    if (id is null || status is null)
                        continue;
                    var error = Array(s, "errors").FirstOrDefault();
                    statuses.Add(new WhatsAppStatusReport(id, status,
                        error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var code) ? code.ToString() : null,
                        error.ValueKind == JsonValueKind.Object ? Str(error, "title") : null));
                }
            }
        }
        return new Delivery(messages, statuses);
    }

    // Unix seconds, as a string; a missing or odd one is "now", and none is believed to be in the future.
    private static DateTime SentAt(string? timestamp, DateTime utcNow)
        => long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? Min(DateTimeOffset.FromUnixTimeSeconds(Math.Min(seconds, 253402300799)).UtcDateTime, utcNow)
            : utcNow;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().ToList()
            : [];
}
