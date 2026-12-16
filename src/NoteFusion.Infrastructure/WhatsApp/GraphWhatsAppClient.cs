using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.WhatsApp;

/// <summary>
/// <see cref="IWhatsAppClient"/> over Meta's Cloud API (Graph): <c>POST /{version}/{phone-number-id}/messages</c> for
/// texts, buttons, documents and read receipts, <c>/media</c> to upload a PDF first, and the two-step media download (the
/// id's short-lived address, then its bytes, both with the token). Through <see cref="OutboundResilience.WhatsApp"/>; the
/// token is a Bearer header and never logged, nor is anything a message says: only ids and status codes.
/// </summary>
internal sealed class GraphWhatsAppClient : IWhatsAppClient
{
    private readonly HttpClient _http;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<GraphWhatsAppClient> _logger;

    public GraphWhatsAppClient(HttpClient http, WhatsAppSettings settings, ILogger<GraphWhatsAppClient> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    private string Base => $"{_settings.GraphBaseUrl.TrimEnd('/')}/{_settings.ApiVersion}";
    private string MessagesUrl => $"{Base}/{Uri.EscapeDataString(_settings.PhoneNumberId)}/messages";

    public Task<Result<string>> SendTextAsync(WhatsAppRecipient to, string body, CancellationToken ct = default)
        => SendAsync(to, "text", new JsonObject
        {
            ["type"] = "text",
            ["text"] = new JsonObject { ["preview_url"] = false, ["body"] = Clip(body, 4096) },
        }, ct);

    public Task<Result<string>> SendButtonsAsync(
        WhatsAppRecipient to, string body, IReadOnlyList<WhatsAppButton> buttons, CancellationToken ct = default)
    {
        var list = new JsonArray();
        foreach (var b in buttons.Take(3))
            list.Add(new JsonObject
            {
                ["type"] = "reply",
                ["reply"] = new JsonObject { ["id"] = Clip(b.Id, 256), ["title"] = Clip(b.Title, 20) },
            });
        return SendAsync(to, "buttons", new JsonObject
        {
            ["type"] = "interactive",
            ["interactive"] = new JsonObject
            {
                ["type"] = "button",
                ["body"] = new JsonObject { ["text"] = Clip(body, 1024) },
                ["action"] = new JsonObject { ["buttons"] = list },
            },
        }, ct);
    }

    public Task<Result<string>> SendListAsync(WhatsAppRecipient to, WhatsAppList list, CancellationToken ct = default)
    {
        var sections = new JsonArray();
        var left = WhatsAppList.MaxRows;
        foreach (var section in list.Sections.Take(WhatsAppList.MaxSections))
        {
            var rows = new JsonArray();
            foreach (var r in section.Rows.Take(left))
            {
                var row = new JsonObject { ["id"] = Clip(r.Id, WhatsAppList.MaxRowId), ["title"] = Clip(r.Title, WhatsAppList.MaxRowTitle) };
                if (!string.IsNullOrWhiteSpace(r.Description))
                    row["description"] = Clip(r.Description, WhatsAppList.MaxRowDescription);
                rows.Add(row);
            }
            left -= rows.Count;
            if (rows.Count == 0)
                break;
            var s = new JsonObject { ["rows"] = rows };
            if (!string.IsNullOrWhiteSpace(section.Title))
                s["title"] = Clip(section.Title, WhatsAppList.MaxSectionTitle);
            sections.Add(s);
        }
        var interactive = new JsonObject
        {
            ["type"] = "list",
            ["body"] = new JsonObject { ["text"] = Clip(list.Body, WhatsAppList.MaxBody) },
            ["action"] = new JsonObject { ["button"] = Clip(list.Button, WhatsAppList.MaxButton), ["sections"] = sections },
        };
        if (!string.IsNullOrWhiteSpace(list.Header))
            interactive["header"] = new JsonObject { ["type"] = "text", ["text"] = Clip(list.Header, WhatsAppList.MaxHeader) };
        if (!string.IsNullOrWhiteSpace(list.Footer))
            interactive["footer"] = new JsonObject { ["text"] = Clip(list.Footer, WhatsAppList.MaxFooter) };
        return SendAsync(to, "list", new JsonObject { ["type"] = "interactive", ["interactive"] = interactive }, ct);
    }

    public async Task<Result<string>> SendDocumentAsync(
        WhatsAppRecipient to, WhatsAppDocument document, string fileName, string? caption, CancellationToken ct = default)
    {
        var doc = new JsonObject { ["filename"] = fileName };
        if (document.Bytes is { } bytes)
        {
            var uploaded = await UploadAsync(bytes, document.MimeType ?? "application/pdf", fileName, ct);
            if (uploaded.IsFailure)
                return uploaded;
            doc["id"] = uploaded.Value;
        }
        else if (!string.IsNullOrWhiteSpace(document.Link))
            doc["link"] = document.Link;
        else
            return Error.Failure("WHATSAPP_NO_DOCUMENT", "A document needs its bytes or a link.");
        if (!string.IsNullOrWhiteSpace(caption))
            doc["caption"] = Clip(caption, 1024);
        return await SendAsync(to, "document", new JsonObject { ["type"] = "document", ["document"] = doc }, ct);
    }

    public async Task<Result<string>> SendAudioAsync(
        WhatsAppRecipient to, byte[] bytes, string mimeType, bool voice, CancellationToken ct = default)
    {
        var ext = mimeType.StartsWith("audio/ogg", StringComparison.OrdinalIgnoreCase) ? ".ogg" : ".mp3";
        var uploaded = await UploadAsync(bytes, mimeType, "track" + ext, ct);
        if (uploaded.IsFailure)
            return uploaded;
        var audio = new JsonObject { ["id"] = uploaded.Value };
        if (voice)
            audio["voice"] = true;
        return await SendAsync(to, voice ? "voice" : "audio", new JsonObject { ["type"] = "audio", ["audio"] = audio }, ct);
    }

    public Task<Result<string>> SendTemplateAsync(
        WhatsAppRecipient to, string name, string language, IReadOnlyList<string> bodyParams, string? urlButtonSuffix,
        CancellationToken ct = default)
    {
        var components = new JsonArray();
        if (bodyParams.Count > 0)
        {
            var parameters = new JsonArray();
            foreach (var p in bodyParams)
                parameters.Add(new JsonObject { ["type"] = "text", ["text"] = Clip(p, 1024) });
            components.Add(new JsonObject { ["type"] = "body", ["parameters"] = parameters });
        }
        if (!string.IsNullOrWhiteSpace(urlButtonSuffix))
            components.Add(new JsonObject
            {
                ["type"] = "button",
                ["sub_type"] = "url",
                ["index"] = "0",
                ["parameters"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = urlButtonSuffix }),
            });
        var template = new JsonObject
        {
            ["name"] = name,
            ["language"] = new JsonObject { ["code"] = language },
        };
        if (components.Count > 0)
            template["components"] = components;
        return SendAsync(to, "template", new JsonObject { ["type"] = "template", ["template"] = template }, ct);
    }

    public Task<Result<string>> SendAuthCodeAsync(
        WhatsAppRecipient to, string templateName, string language, string code, CancellationToken ct = default)
        => SendAsync(to, "auth_code", AuthCodeMessage(templateName, language, code), ct);

    /// <summary>
    /// An Authentication template's message (Meta, "Copy code authentication templates", Sending): the code as the body's
    /// one parameter and again as button 0's, whose sub_type is "url" whatever the template calls it. No clipping or
    /// trimming of the code: a changed code is a wrong one.
    /// </summary>
    internal static JsonObject AuthCodeMessage(string templateName, string language, string code) => new()
    {
        ["type"] = "template",
        ["template"] = new JsonObject
        {
            ["name"] = templateName,
            ["language"] = new JsonObject { ["code"] = language },
            ["components"] = new JsonArray(
                new JsonObject
                {
                    ["type"] = "body",
                    ["parameters"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = code }),
                },
                new JsonObject
                {
                    ["type"] = "button",
                    ["sub_type"] = "url",
                    ["index"] = "0",
                    ["parameters"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = code }),
                }),
        },
    };

    public async Task<Result> MarkReadAsync(string waMessageId, bool typing, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["messaging_product"] = "whatsapp",
            ["status"] = "read",
            ["message_id"] = waMessageId,
        };
        if (typing)
            body["typing_indicator"] = new JsonObject { ["type"] = "text" };
        var posted = await PostJsonAsync(MessagesUrl, body, "read", ct);
        return posted.IsSuccess ? Result.Success() : Result.Failure(posted.Error);
    }

    public async Task<Result<WhatsAppMedia>> DownloadMediaAsync(string mediaId, long maxBytes, CancellationToken ct = default)
    {
        try
        {
            // The id's address (good for five minutes), its type and, usually, its size.
            using var lookup = new HttpRequestMessage(HttpMethod.Get, $"{Base}/{Uri.EscapeDataString(mediaId)}");
            Authorize(lookup);
            using var found = await _http.SendAsync(lookup, ct);
            if (!found.IsSuccessStatusCode)
            {
                _logger.LogWarning("WhatsApp media {MediaId} could not be looked up: {Status}.", mediaId, (int)found.StatusCode);
                return WhatsAppErrors.MediaUnavailable;
            }
            using var info = JsonDocument.Parse(await found.Content.ReadAsStringAsync(ct));
            var root = info.RootElement;
            var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
            var mime = root.TryGetProperty("mime_type", out var m) ? m.GetString() : null;
            if (root.TryGetProperty("file_size", out var size) && size.TryGetInt64(out var bytes) && bytes > maxBytes)
                return WhatsAppErrors.MediaTooLarge;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
                return WhatsAppErrors.MediaUnavailable;

            using var get = new HttpRequestMessage(HttpMethod.Get, address);
            Authorize(get);
            using var file = await _http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!file.IsSuccessStatusCode)
            {
                _logger.LogWarning("WhatsApp media {MediaId} could not be downloaded: {Status}.", mediaId, (int)file.StatusCode);
                return WhatsAppErrors.MediaUnavailable;
            }
            if (file.Content.Headers.ContentLength > maxBytes)
                return WhatsAppErrors.MediaTooLarge;

            // Read no further than the limit, whatever the headers said.
            await using var stream = await file.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    return WhatsAppErrors.MediaTooLarge;
                buffer.Write(chunk, 0, read);
            }
            return new WhatsAppMedia(buffer.ToArray(),
                mime ?? file.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
        }
        catch (JsonException)
        {
            return WhatsAppErrors.MediaUnavailable;
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
        {
            _logger.LogWarning("WhatsApp media {MediaId} did not download: {Kind}.", mediaId, ex.GetType().Name);
            return WhatsAppErrors.MediaUnavailable;
        }
    }

    /// <summary>Uploads a file we made (the solfa PDF) and answers its media id.</summary>
    private async Task<Result<string>> UploadAsync(byte[] bytes, string mimeType, string fileName, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("whatsapp"), "messaging_product");
        form.Add(new StringContent(mimeType), "type");
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
        form.Add(file, "file", fileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/{Uri.EscapeDataString(_settings.PhoneNumberId)}/media")
        {
            Content = form,
        };
        var answer = await SendForJsonAsync(request, "upload", ct);
        if (answer.IsFailure)
            return Result.Failure<string>(answer.Error);
        return answer.Value.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } mediaId
            ? mediaId
            : Error.Failure("WHATSAPP_REFUSED", "Meta gave the upload no id.");
    }

    private async Task<Result<string>> SendAsync(WhatsAppRecipient to, string kind, JsonObject message, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["messaging_product"] = "whatsapp",
            ["recipient_type"] = "individual",
        };
        // The number when Meta gave us one, else the business-scoped user id, which every contact has.
        if (!string.IsNullOrWhiteSpace(to.WaId))
            body["to"] = to.WaId;
        else
            body["recipient"] = to.Bsuid;
        foreach (var (key, value) in message.ToList())
        {
            message.Remove(key);
            body[key] = value;
        }

        var answer = await PostJsonAsync(MessagesUrl, body, kind, ct);
        if (answer.IsFailure)
            return Result.Failure<string>(answer.Error);
        var id = answer.Value.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array
                 && messages.GetArrayLength() > 0 && messages[0].TryGetProperty("id", out var m)
            ? m.GetString()
            : null;
        return id ?? string.Empty;
    }

    private Task<Result<JsonElement>> PostJsonAsync(string url, JsonObject body, string kind, CancellationToken ct)
        => SendForJsonAsync(new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        }, kind, ct);

    private async Task<Result<JsonElement>> SendForJsonAsync(HttpRequestMessage request, string kind, CancellationToken ct)
    {
        using (request)
        {
            Authorize(request);
            try
            {
                using var response = await _http.SendAsync(request, ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode)
                {
                    var code = ErrorCode(text);
                    _logger.LogWarning("WhatsApp refused a {Kind}: {Status} (Meta code {Code}).", kind, (int)response.StatusCode, code);
                    return Error.Failure("WHATSAPP_REFUSED", $"WhatsApp refused it ({(int)response.StatusCode}, {code}).");
                }
                using var doc = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return Error.Failure("WHATSAPP_REFUSED", "WhatsApp answered something unreadable.");
            }
            catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
            {
                _logger.LogWarning("WhatsApp did not answer a {Kind}: {Error}.", kind, ex.GetType().Name);
                return OutboundFailure.ToError(ex, "WHATSAPP_UNANSWERED", "WhatsApp");
            }
        }
    }

    private void Authorize(HttpRequestMessage request)
        => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.AccessToken);

    /// <summary>Meta's own error number ("131047": outside the 24-hour window, and the like), never its message.</summary>
    private static string ErrorCode(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("code", out var c)
                ? c.ToString()
                : "?";
        }
        catch (JsonException)
        {
            return "?";
        }
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>While WhatsApp is not set up: nothing is sent and nothing downloaded, each said plainly.</summary>
internal sealed class DisabledWhatsAppClient : IWhatsAppClient
{
    public Task<Result<string>> SendTextAsync(WhatsAppRecipient to, string body, CancellationToken ct = default)
        => Task.FromResult<Result<string>>(WhatsAppErrors.Off);

    public Task<Result<string>> SendButtonsAsync(WhatsAppRecipient to, string body, IReadOnlyList<WhatsAppButton> buttons, CancellationToken ct = default)
        => Task.FromResult<Result<string>>(WhatsAppErrors.Off);

    public Task<Result<string>> SendListAsync(WhatsAppRecipient to, WhatsAppList list, CancellationToken ct = default)
        => Task.FromResult<Result<string>>(WhatsAppErrors.Off);

    public Task<Result<string>> SendDocumentAsync(WhatsAppRecipient to, WhatsAppDocument document, string fileName, string? caption, CancellationToken ct = default)
        => Task.FromResult<Result<string>>(WhatsAppErrors.Off);

    public Task<Result<string>> SendAudioAsync(WhatsAppRecipient to, byte[] bytes, string mimeType, bool voice, CancellationToken ct = default)
        => Task.FromResult<Result<string>>(WhatsAppErrors.Off);

    public Task<Result<string>> SendTemplateAsync(WhatsAppRecipient to, string name, string language, IReadOnlyList<string> bodyParams, string? urlButtonSuffix, CancellationToken ct = default)
        => Task.FromResult<Result<string>>(WhatsAppErrors.Off);

    public Task<Result> MarkReadAsync(string waMessageId, bool typing, CancellationToken ct = default)
        => Task.FromResult(Result.Failure(WhatsAppErrors.Off));

    public Task<Result<WhatsAppMedia>> DownloadMediaAsync(string mediaId, long maxBytes, CancellationToken ct = default)
        => Task.FromResult<Result<WhatsAppMedia>>(WhatsAppErrors.Off);
}
