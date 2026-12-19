using System.Security.Cryptography;
using System.Text;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Infrastructure.Billing.Webhooks;

namespace NoteFusion.Tests.Billing;

public class PaystackWebhookValidatorTests
{
    private const string Secret = "sk_test_paystack_secret";
    private const string Body = """{"event":"charge.success","data":{"reference":"NF_paystack_123"}}""";

    private static string Sign(string secret, string body)
    {
        using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(body));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static WebhookRequest Request(string body = Body, string? signature = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (signature is not null)
            headers["x-paystack-signature"] = signature;
        return new WebhookRequest(body, headers, Encoding.UTF8.GetBytes(body));
    }

    [Fact]
    public void Genuine_delivery_verifies_and_yields_routing_fields()
    {
        var validator = new PaystackWebhookValidator(new PaymentProviderOptions { SecretKey = Secret });
        var result = validator.Validate(Request(signature: Sign(Secret, Body)));

        Assert.True(result.IsSuccess);
        Assert.Equal("charge.success:NF_paystack_123", result.Value.ProviderEventId);
        Assert.Equal("charge.success", result.Value.EventType);
        Assert.Equal("NF_paystack_123", result.Value.PaymentReference);
    }

    [Fact]
    public void Missing_or_forged_signature_is_refused()
    {
        var validator = new PaystackWebhookValidator(new PaymentProviderOptions { SecretKey = Secret });

        Assert.True(validator.Validate(Request()).IsFailure);
        Assert.True(validator.Validate(Request(signature: Sign("wrong_secret", Body))).IsFailure);
    }

    [Fact]
    public void Empty_signing_secret_fails_closed_even_for_empty_key_hmac()
    {
        var validator = new PaystackWebhookValidator(new PaymentProviderOptions { SecretKey = string.Empty, WebhookSecret = string.Empty });
        var emptyKeySignature = Sign(string.Empty, Body);

        var result = validator.Validate(Request(signature: emptyKeySignature));

        Assert.True(result.IsFailure);
    }

    [Theory]
    [InlineData("refund.processed", false)]
    [InlineData("transfer.success", false)]
    [InlineData("subscription.create", false)]
    [InlineData("charge.dispute.create", false)]
    [InlineData("charge.success", true)]
    [InlineData("CHARGE.SUCCESS", true)]
    public void Only_a_successful_charge_is_kept_for_the_worker(string eventType, bool settles)
    {
        // Paystack sends every event on the account here. Anything but a successful charge has nothing to apply, and
        // used to be retried until it parked as a failed webhook.
        var body = "{\"event\":\"" + eventType + "\",\"data\":{\"reference\":\"NF_paystack_123\"}}";
        var validator = new PaystackWebhookValidator(new PaymentProviderOptions { SecretKey = Secret });

        var result = validator.Validate(Request(body, Sign(Secret, body)));

        Assert.True(result.IsSuccess);
        Assert.Equal(settles, result.Value.Settles);
    }
}
