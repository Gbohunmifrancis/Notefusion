using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Transcriptions.SolfaPages;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Api;

/// <summary>
/// The worker's own solfa page reader (<c>POST /v1/solfa/read</c>), on the transcription client's own HttpClient (its
/// key, timeouts and breaker): the page posted as a form, the answer read as Claude's is (<see cref="SolfaPageRead.Parse"/>)
/// with its <c>confidence</c>. Any failure is <see cref="SolfaPageErrors.ReaderUnavailable"/>, never the worker's text.
/// </summary>
internal sealed partial class TranscriptionApiClient : ISolfaPageWorker
{
    internal static readonly TimeSpan SolfaPageTimeout = TimeSpan.FromSeconds(60);

    public async Task<Result<WorkerSolfaPageRead>> ReadSolfaPageAsync(byte[] file, string fileName, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SolfaPageTimeout);
        try
        {
            using var form = new MultipartFormDataContent();
            var page = new ByteArrayContent(file);
            page.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var name = string.IsNullOrWhiteSpace(fileName) || !Path.HasExtension(fileName) ? "page.jpg" : Path.GetFileName(fileName);
            form.Add(page, "page", name);

            using var response = await http.PostAsync("v1/solfa/read", form, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Solfa page read returned {Status}: {Body}", (int)response.StatusCode, body.Length > 300 ? body[..300] : body);
                return SolfaPageErrors.ReaderUnavailable;
            }
            using var doc = JsonDocument.Parse(body);
            var confidence = doc.RootElement.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : 0;
            return SolfaPageRead.Parse(body) is { } read
                ? new WorkerSolfaPageRead(read, Math.Clamp(confidence, 0, 1))
                : SolfaPageErrors.ReaderUnavailable;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Solfa page read: the worker could not be reached.");
            return SolfaPageErrors.ReaderUnavailable;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Solfa page read: the worker's answer could not be read.");
            return SolfaPageErrors.ReaderUnavailable;
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct))
        {
            logger.LogWarning(ex, "Solfa page read: the worker did not answer in time.");
            return SolfaPageErrors.ReaderUnavailable;
        }
    }
}
