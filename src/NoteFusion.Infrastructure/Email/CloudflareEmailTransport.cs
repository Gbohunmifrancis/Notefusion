using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common;
using NoteFusion.Infrastructure.Http;

namespace NoteFusion.Infrastructure.Email;

/// <summary>An address as Cloudflare's REST API takes it: <c>{ address, name }</c>.</summary>
internal sealed record CloudflareAddress(string Address, string? Name = null);

/// <summary>
/// Cloudflare Email Service's send contract (<c>POST /accounts/{account_id}/email/sending/send</c>,
/// https://developers.cloudflare.com/email-service/api/send-emails/rest-api/). Private to the transport, as Resend's is.
/// </summary>
internal sealed record CloudflareSendRequest(
    CloudflareAddress From,
    CloudflareAddress To,
    string Subject,
    string Html,
    string Text,
    [property: JsonPropertyName("reply_to")] string? ReplyTo,
    IReadOnlyDictionary<string, string>? Headers = null);

internal sealed record CloudflareError(int Code, string? Message);

internal sealed record CloudflareSendResult([property: JsonPropertyName("message_id")] string? MessageId);

internal sealed record CloudflareSendResponse(bool Success, IReadOnlyList<CloudflareError>? Errors, CloudflareSendResult? Result);

/// <summary>
/// Sends the transactional mail through Cloudflare Email Service. One POST, never repeated: Cloudflare documents no
/// idempotency key, so a retried send could arrive twice. Every refusal is an <see cref="EmailDeliveryException"/>
/// saying whether Cloudflare kept it (<see cref="EmailDeliveryException.Refused"/>), so <see cref="RoutingEmailTransport"/>
/// knows when Resend may send it instead. Marketing mail is never given to it: Cloudflare's terms allow transactional
/// mail only.
/// </summary>
public sealed class CloudflareEmailTransport : IEmailTransport
{
    private readonly EmailSettings _settings;
    private readonly ILogger<CloudflareEmailTransport> _logger;
    private readonly HttpClient _http;

    public CloudflareEmailTransport(EmailSettings settings, ILogger<CloudflareEmailTransport> logger, HttpClient http)
    {
        _settings = settings;
        _logger = logger;
        _http = http;
    }

    /// <summary>Cloudflare's API answers for the account; the path names it.</summary>
    internal static string SendUrl(string accountId)
        => $"https://api.cloudflare.com/client/v4/accounts/{Uri.EscapeDataString(accountId)}/email/sending/send";

    public async Task<string> SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (message.Promotional)
            throw new InvalidOperationException("Marketing mail is never sent through Cloudflare Email Service.");

        var payload = new CloudflareSendRequest(
            From: new CloudflareAddress(
                string.IsNullOrWhiteSpace(message.FromAddress) ? _settings.FromAddress : message.FromAddress,
                string.IsNullOrWhiteSpace(message.FromName) ? _settings.FromName : message.FromName),
            To: new CloudflareAddress(message.ToEmail, string.IsNullOrWhiteSpace(message.ToName) ? null : message.ToName),
            Subject: message.Subject,
            Html: message.HtmlBody,
            Text: message.TextBody,
            ReplyTo: message.ReplyTo ?? _settings.ReplyTo,
            Headers: message.Headers is { Count: > 0 } ? message.Headers : null);

        using var request = new HttpRequestMessage(HttpMethod.Post, SendUrl(_settings.CloudflareAccountId))
        {
            Content = JsonContent.Create(payload, CloudflareJsonContext.Default.CloudflareSendRequest),
        };
        // Per request, so a rotated token takes effect on the next send.
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.CloudflareApiToken);

        HttpResponseMessage sent;
        try
        {
            sent = await _http.SendAsync(request, ct);
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct))
        {
            // Refused by the open breaker before anything left: Resend may send it. Out of time once it had left: it may
            // have landed, so it is not sent again anywhere.
            var unavailable = OutboundFailure.NothingSent(ex, request);
            throw new EmailDeliveryException(
                unavailable
                    ? $"Cloudflare Email Service is unavailable; \"{message.Subject}\" was not sent."
                    : $"Cloudflare Email Service did not answer in time for \"{message.Subject}\".",
                ex)
            {
                ProviderUnavailable = unavailable,
            };
        }

        using var response = sent;
        CloudflareSendResponse? answer = null;
        try
        {
            answer = await response.Content.ReadFromJsonAsync(CloudflareJsonContext.Default.CloudflareSendResponse, ct);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or HttpRequestException or IOException)
        {
            // An answer we cannot read: the status decides below.
        }

        if (response.IsSuccessStatusCode && answer is { Success: true })
        {
            _logger.LogInformation(
                "Sent \"{Subject}\" to {Recipient} via Cloudflare Email Service (id {MessageId}).",
                message.Subject, message.ToEmail, answer.Result?.MessageId ?? "unknown");
            return EmailProviders.Cloudflare;
        }

        // Cloudflare answered no: nothing was sent. A 400 is about this message (its content, its recipient, a recipient
        // on the suppression list after a bounce), which Resend should not be handed either; anything else (the token, the
        // plan, the domain not set up yet, the daily limit, an outage) is Cloudflare's, and Resend may send it.
        var errors = answer?.Errors is { Count: > 0 } list
            ? string.Join(", ", list.Select(e => $"{e.Code} {e.Message}"))
            : "no error given";
        throw new EmailDeliveryException(
            $"Cloudflare Email Service returned {(int)response.StatusCode} ({errors}) for \"{message.Subject}\".")
        {
            Refused = response.StatusCode != HttpStatusCode.BadRequest,
        };
    }
}

/// <summary>Source-generated context, as Resend's: the client stays trim-safe.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CloudflareSendRequest))]
[JsonSerializable(typeof(CloudflareSendResponse))]
internal sealed partial class CloudflareJsonContext : JsonSerializerContext;
