using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Studio;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Api;

/// <summary>
/// The worker's publishing-studio routes (server/app/api/studio.py) and the two submits it rides on, sent with
/// <c>priority=studio</c> and no callback: the queue starts such a job only while no user's job is waiting or running,
/// and nothing about it reaches the API's user paths. Its own client (same base address, key and timeouts as the
/// transcription client), so it adds nothing to what a user's submit sends.
/// </summary>
internal sealed class StudioEngineClient(HttpClient http, ILogger<StudioEngineClient> logger) : IStudioEngine
{
    public async Task<Result<string>> ReadLinkAsync(string url, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(url), "url" },
            { new StringContent("melody"), "mode" },
            { new StringContent("studio"), "priority" },
            { new StringContent("false"), "audio_preview" },
        };
        return await SubmitAsync("v1/transcribe/link", form, ct);
    }

    public async Task<Result<string>> ReadUploadAsync(Stream audio, string fileName, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(fileName) || !Path.HasExtension(fileName) ? "song.mp3" : Path.GetFileName(fileName);
        var content = new StreamContent(audio);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
            Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".mp3" => "audio/mpeg",
                ".wav" => "audio/wav",
                ".ogg" => "audio/ogg",
                ".flac" => "audio/flac",
                ".mp4" => "video/mp4",
                _ => "audio/m4a",
            });
        using var form = new MultipartFormDataContent
        {
            { content, "audio", name },
            { new StringContent("melody"), "mode" },
            { new StringContent("studio"), "priority" },
            { new StringContent("true"), "separate" },
            { new StringContent("false"), "audio_preview" },
        };
        return await SubmitAsync("v1/transcribe", form, ct);
    }

    public async Task<Result<StudioReadingStatus>> ReadingAsync(string jobId, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"v1/studio/jobs/{Uri.EscapeDataString(jobId)}/reading", ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return Error.NotFound("STUDIO_JOB_GONE", "The engine no longer knows this read.");
            if (!response.IsSuccessStatusCode)
                return await RefusedAsync(response, ct);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?.AsObject();
            if (body is null)
                return Error.Failure("STUDIO_ENGINE_EMPTY", "The engine answered with nothing.");
            return new StudioReadingStatus(
                (string?)body["status"] ?? "pending", (string?)body["stage"], (double?)body["progress"] ?? 0,
                (int?)body["queuePosition"], (string?)body["error"], body["reading"]?.ToJsonString());
        }
        catch (Exception ex) when (ex is HttpRequestException || OutboundFailure.IsUnanswered(ex, ct))
        {
            return Unreachable(ex);
        }
    }

    public async Task<Result<StudioArrangement>> ArrangeAsync(StudioArrangeRequest request, CancellationToken ct)
    {
        try
        {
            var body = new JsonObject
            {
                ["reading"] = JsonNode.Parse(request.ReadingJson),
                ["format"] = request.Format,
                ["title"] = request.Title,
                ["writers"] = request.Writers,
                ["copyright"] = request.Copyright,
                ["arranger"] = request.Arranger,
                ["artist"] = request.Artist,
                ["lyrics"] = request.Lyrics,
            };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync("v1/studio/arrange", content, ct);
            if (!response.IsSuccessStatusCode)
                return await RefusedAsync(response, ct);
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?.AsObject();
            var pdf = (string?)answer?["pdfBase64"];
            if (answer is null || string.IsNullOrEmpty(pdf))
                return Error.Failure("STUDIO_ENGINE_EMPTY", "The engine answered without a sheet.");
            return new StudioArrangement(Convert.FromBase64String(pdf), (string?)answer["musicXml"] ?? "",
                answer["checks"]?.ToJsonString() ?? "[]", answer["summary"]?.ToJsonString() ?? "{}");
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Studio arrangement: a reading or an answer that is not JSON");
            return Error.Failure("STUDIO_ENGINE_BAD_ANSWER", "The engine's answer could not be read.");
        }
        catch (Exception ex) when (ex is HttpRequestException || OutboundFailure.IsUnanswered(ex, ct))
        {
            return Unreachable(ex);
        }
    }

    private async Task<Result<string>> SubmitAsync(string path, MultipartFormDataContent form, CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsync(path, form, ct);
            if (!response.IsSuccessStatusCode)
                return await RefusedAsync(response, ct);
            var job = (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?["jobId"];
            return string.IsNullOrEmpty(job)
                ? Error.Failure("STUDIO_ENGINE_EMPTY", "The engine took the song but gave no job id.")
                : job;
        }
        catch (Exception ex) when (ex is HttpRequestException || OutboundFailure.IsUnanswered(ex, ct))
        {
            return Unreachable(ex);
        }
    }

    /// <summary>The worker's refusal in its own words (FastAPI's <c>detail</c>): it is read by an admin, not a user.</summary>
    private async Task<Error> RefusedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        string? detail = null;
        try
        {
            var node = JsonNode.Parse(text)?["detail"];
            detail = node is JsonValue ? (string?)node : node?["message"]?.ToString() ?? node?.ToJsonString();
        }
        catch (JsonException)
        {
        }
        logger.LogWarning("Studio engine refused: {Status} {Detail}", (int)response.StatusCode, detail ?? text);
        var message = string.IsNullOrWhiteSpace(detail) ? $"The engine refused it ({(int)response.StatusCode})." : detail;
        return (int)response.StatusCode >= 500
            ? Error.Failure("STUDIO_ENGINE_FAILED", message)
            : Error.Validation("STUDIO_ENGINE_REFUSED", message);
    }

    private Error Unreachable(Exception ex)
    {
        logger.LogWarning(ex, "Studio engine unreachable");
        return Error.Network("STUDIO_ENGINE_UNREACHABLE", "The transcription engine is not answering just now. Try again in a minute.");
    }
}
