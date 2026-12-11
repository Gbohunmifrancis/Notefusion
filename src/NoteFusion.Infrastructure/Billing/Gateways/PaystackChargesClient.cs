using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Billing;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Billing.Gateways;

/// <summary>
/// Paystack's <c>POST /transaction/charge_authorization</c>: a naira renewal charged on the card a member paid with
/// (<see cref="PaystackRenewals"/>). Never retried (a POST with no idempotency key): an unanswered charge stays a
/// Processing payment under its own reference, which the webhook or the reconciliation sweep settles. Logs the
/// reference and status only, never the authorization code or the email address.
/// </summary>
internal sealed class PaystackChargesClient : IPaystackCharges
{
    private readonly HttpClient _http;
    private readonly ILogger<PaystackChargesClient> _logger;

    public PaystackChargesClient(HttpClient http, ILogger<PaystackChargesClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<Result<PaystackChargeResult>> ChargeAsync(
        string authorizationCode, string email, long amountMinor, string currency, string reference, CancellationToken ct)
    {
        var payload = new
        {
            authorization_code = authorizationCode,
            email,
            amount = amountMinor,
            currency,
            reference,
            metadata = new { renewal = true }
        };
        try
        {
            using var response = await _http.PostAsJsonAsync("/transaction/charge_authorization", payload, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            var (status, message) = Read(raw);
            _logger.LogInformation("Paystack renewal charge {Reference}: {Code} {Status}", reference, (int)response.StatusCode, status);

            if (!response.IsSuccessStatusCode)
            {
                // A 4xx with an answer is Paystack refusing the charge (an expired card, a revoked authorization);
                // anything else leaves the outcome unknown, for the sweep to settle by the reference.
                return (int)response.StatusCode is >= 400 and < 500 and not 408 and not 429
                    ? new PaystackChargeResult("failed", message)
                    : Error.Network("Paystack.Charge", $"Paystack returned {(int)response.StatusCode}.");
            }

            return new PaystackChargeResult(status ?? "pending", message);
        }
        catch (HttpRequestException ex)
        {
            return Error.Network("Paystack.Charge", $"Could not reach Paystack: {ex.Message}");
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct))
        {
            return OutboundFailure.ToError(ex, "Paystack.Charge", "Paystack");
        }
    }

    /// <summary><c>data.status</c> and the bank's words (<c>data.gateway_response</c>, else the top <c>message</c>).</summary>
    internal static (string? Status, string? Message) Read(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string? status = null, message = null;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                if (data.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String) status = s.GetString();
                if (data.TryGetProperty("gateway_response", out var g) && g.ValueKind == JsonValueKind.String) message = g.GetString();
            }
            if (message is null && root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                message = m.GetString();
            return (status, message);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}

/// <summary>Paystack not set up: nothing can be charged, so nothing renews.</summary>
internal sealed class NoPaystackCharges : IPaystackCharges
{
    public Task<Result<PaystackChargeResult>> ChargeAsync(
        string authorizationCode, string email, long amountMinor, string currency, string reference, CancellationToken ct)
        => Task.FromResult<Result<PaystackChargeResult>>(Error.Network("Paystack.Charge", "Paystack is not set up."));
}
