using System.Net;
using System.Text.Json;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// One call to a platform, read as JSON. No answer (a timeout, a dropped connection, an open breaker) or a 5xx is
/// <see cref="SocialErrors.Unavailable"/> (a <see cref="ErrorType.Network"/> error: the caller may try again); any
/// other refusal is <see cref="SocialErrors.Refused"/> with the platform's own message, for the console only.
/// </summary>
internal static class SocialHttp
{
    public static async Task<Result<JsonElement>> SendAsync(
        HttpClient http, HttpRequestMessage request, string platform, Func<JsonElement, string?> readError, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
        {
            return SocialErrors.Unavailable(platform);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonElement json = default;
            var parsed = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    json = JsonDocument.Parse(text).RootElement.Clone();
                    parsed = true;
                }
            }
            catch (JsonException)
            {
            }

            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                return SocialErrors.Unavailable(platform);
            var error = parsed ? readError(json) : null;
            if (!response.IsSuccessStatusCode || error is not null)
                return SocialErrors.Refused(platform, Short(error ?? $"HTTP {(int)response.StatusCode}"));
            return parsed ? json : JsonDocument.Parse("{}").RootElement.Clone();
        }
    }

    public static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    public static long? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt64(out var n) ? n : null;

    public static string Short(string message) => message.Length > 300 ? message[..300] : message;
}
