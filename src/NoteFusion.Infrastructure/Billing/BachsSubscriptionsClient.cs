using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Billing;

/// <summary>
/// Bachs' subscription endpoints over the same named client as its checkout adapter (the base URL, the bearer key and
/// the payment breaker). Reads are retried by the client's resilience; the cancel is sent once (a DELETE that stops at
/// the cycle's end is safe to send again, and a lost answer is read back with <see cref="GetAsync"/>). Nothing here
/// writes to our database: the caller records what Bachs answered.
/// </summary>
internal sealed class BachsSubscriptionsClient : IBachsSubscriptions
{
    private const string SubscriptionsPath = "/v1/subscriptions";

    private readonly HttpClient _http;
    private readonly BachsOptions _options;
    private readonly ILogger<BachsSubscriptionsClient> _logger;

    public BachsSubscriptionsClient(IHttpClientFactory httpFactory, BachsOptions options, ILogger<BachsSubscriptionsClient> logger)
    {
        _http = httpFactory.CreateClient("bachs");
        _options = options;
        _logger = logger;
    }

    public bool Renews(string planCode) => _options.AutoRenew && _options.ProductIdFor(planCode) is not null;

    public Task<Result<BachsSubscriptionRead>> GetAsync(string subscriptionId, CancellationToken ct)
        => SendAsync(HttpMethod.Get, subscriptionId, body: null, "Bachs.Subscription", ct);

    public Task<Result<BachsSubscriptionRead>> CancelAtPeriodEndAsync(string subscriptionId, CancellationToken ct)
        => SendAsync(
            HttpMethod.Delete, subscriptionId,
            """{"cancel_at_period_end":true,"reason":"Stopped by the member in NoteFusion"}""",
            "Bachs.SubscriptionCancel", ct);

    private async Task<Result<BachsSubscriptionRead>> SendAsync(
        HttpMethod method, string subscriptionId, string? body, string errorCode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(subscriptionId))
            return Error.Validation(errorCode, "No Bachs subscription id.");

        try
        {
            using var message = new HttpRequestMessage(method, $"{SubscriptionsPath}/{Uri.EscapeDataString(subscriptionId)}");
            if (body is not null)
                message.Content = new StringContent(body, Encoding.UTF8, "application/json");

            using var response = await _http.SendAsync(message, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Bachs subscription {SubscriptionId} {Method} failed: {Status}", subscriptionId, method.Method,
                    (int)response.StatusCode);
                // A refusal we can act on (a 400 for one already cancelled, a 404) is definite; anything else leaves
                // the answer unknown, and the caller tries again rather than concluding.
                return (int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.RequestTimeout
                    or HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized
                    ? Error.Network(errorCode, $"Bachs returned {(int)response.StatusCode} for {subscriptionId}.")
                    : Error.Validation(errorCode, $"Bachs returned {(int)response.StatusCode} for {subscriptionId}.");
            }

            var read = Read(raw);
            if (read is null || !string.Equals(read.Id, subscriptionId, StringComparison.Ordinal))
                return Error.Network(errorCode, $"Bachs answered for {subscriptionId} with no readable subscription.");
            return read;
        }
        catch (HttpRequestException ex)
        {
            return Error.Network(errorCode, $"Could not reach Bachs: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return Error.Network(errorCode, $"Bachs did not respond in time: {ex.Message}");
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct))
        {
            return OutboundFailure.ToError(ex, errorCode, "Bachs");
        }
    }

    /// <summary>
    /// The subscription object: <c>id</c>, <c>status</c>, <c>cancel_at_period_end</c>, the period dates, <c>customer</c>,
    /// <c>amount</c> and <c>currency</c> (a decimal string in major units) and <c>metadata</c>. Read at the top level, or
    /// inside a <c>data</c> envelope should one be sent. Null when it has no id or status.
    /// </summary>
    internal static BachsSubscriptionRead? Read(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (!root.TryGetProperty("id", out _) && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                root = data;

            var id = Str(root, "id") ?? Str(root, "subscription_id");
            var status = Str(root, "status");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(status))
                return null;

            var currency = Str(root, "currency")?.ToUpperInvariant();
            var amount = currency is null ? null : CurrencyUnits.TryToMinor(Str(root, "amount"), currency);
            var customerId = root.TryGetProperty("customer", out var customer) && customer.ValueKind == JsonValueKind.Object
                ? Str(customer, "customer_id") ?? Str(customer, "id")
                : null;
            var reference = root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
                ? Str(metadata, "reference")
                : null;

            return new BachsSubscriptionRead(
                id, status.Trim().ToLowerInvariant(),
                root.TryGetProperty("cancel_at_period_end", out var cape) && cape.ValueKind == JsonValueKind.True,
                Date(root, "current_period_start"), Date(root, "current_period_end"), Date(root, "next_billed_at"),
                Date(root, "canceled_at"), Date(root, "created_at"), customerId, amount, currency, reference);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement element, string property)
        => element.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

    private static DateTime? Date(JsonElement element, string property)
        => Str(element, property) is { } text
           && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)
            ? DateTime.SpecifyKind(at, DateTimeKind.Utc)
            : null;
}

/// <summary>Bachs is not set up: nothing renews by itself, and nothing can be read or stopped.</summary>
internal sealed class NoBachsSubscriptions : IBachsSubscriptions
{
    public bool Renews(string planCode) => false;

    public Task<Result<BachsSubscriptionRead>> GetAsync(string subscriptionId, CancellationToken ct)
        => Task.FromResult<Result<BachsSubscriptionRead>>(Error.Network("Bachs.Subscription", "Bachs is not configured."));

    public Task<Result<BachsSubscriptionRead>> CancelAtPeriodEndAsync(string subscriptionId, CancellationToken ct)
        => Task.FromResult<Result<BachsSubscriptionRead>>(Error.Network("Bachs.SubscriptionCancel", "Bachs is not configured."));
}
