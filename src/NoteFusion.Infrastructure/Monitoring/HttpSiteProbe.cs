using System.Diagnostics;
using NoteFusion.Application.Admin.Status;

namespace NoteFusion.Infrastructure.Monitoring;

/// <summary>
/// Fetches one of our own addresses as a visitor would, through <see cref="Http.OutboundResilience.StatusProbe"/>: the
/// status code and how long the headers took, or why there was no answer. Nothing of the body is read or kept.
/// </summary>
internal sealed class HttpSiteProbe(HttpClient http) : ISiteProbe
{
    public async Task<SiteProbe> ProbeAsync(string url, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("NoteFusion-Status/1.0");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return new SiteProbe((int)response.StatusCode, (int)clock.ElapsedMilliseconds, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new SiteProbe(null, (int)clock.ElapsedMilliseconds, ex switch
            {
                Polly.CircuitBreaker.BrokenCircuitException => "failing again and again, so not asked for a moment",
                Polly.Timeout.TimeoutRejectedException or TaskCanceledException => "timed out",
                HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "its name didn't resolve",
                HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "its certificate or TLS failed",
                HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } => "the connection was refused",
                _ => "unreachable",
            });
        }
    }
}
