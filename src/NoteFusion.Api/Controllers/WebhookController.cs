using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Preview.Commands;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Infrastructure.Persistence;

using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The ML worker's completion callback. Anonymous to the JWT scheme — the worker has no user — but not
/// open: it must present the same <c>X-Api-Key</c> this API sends the worker (<c>TranscriptionApi__ApiKey</c>).
/// With no key configured (a local stack) the check is off, as it is on the worker's side.
/// </summary>
[ApiController]
[Route("api/internal/webhooks")]
[AllowAnonymous]
[NoActivity]
public sealed class WebhookController : ControllerBase
{
    private const string ApiKeyHeader = "X-Api-Key";

    private readonly ISender _sender;
    private readonly IApplicationDbContext _db;
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;

    public WebhookController(ISender sender, IApplicationDbContext db, IConfiguration config, IWebHostEnvironment env)
    {
        _sender = sender;
        _db = db;
        _config = config;
        _env = env;
    }

    [HttpPost("transcription/{jobId}")]
    public async Task<IActionResult> TranscriptionReady(string jobId, CancellationToken ct)
    {
        if (!IsAuthorised(_config["TranscriptionApi:ApiKey"], Request.Headers[ApiKeyHeader].ToString(), _env.IsDevelopment()))
            return Unauthorized();

        // The id alone: the command reads the row itself, once it is its turn with the job.
        var jobRowId = await _db.TranscriptionJobs.Where(j => j.JobId == jobId).Select(j => (Guid?)j.Id).FirstOrDefaultAsync(ct);
        if (jobRowId is null)
        {
            // A website preview has no account job row. It used to be answered 404 here, so a preview whose
            // visitor had closed the tab was never recorded as finished and showed as running for good.
            var previewId = await _db.PreviewJobs.Where(p => p.JobId == jobId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
            if (previewId is null)
                return NotFound();
            var settled = await _sender.Send(new SettlePreviewJobCommand(previewId.Value), ct);
            return settled.IsSuccess ? Ok() : BadRequest(settled.Error);
        }

        // The worker posts the job's whole answer with the callback, so it is banked from here and the worker is not
        // asked again; with no body, or one that cannot be read, the command asks it as before.
        var reported = await WorkerJobUpdates.ReadEndedAsync(jobId, Request.Body, ct);

        // Not on the request's token: the worker hangs up after ten seconds, and a job settled and then cancelled was
        // never filed, told or pushed (its retry found it settled). The command finishes whatever the caller does.
        var result = await _sender.Send(new NotifyTranscriptionReadyCommand(jobRowId.Value, reported), CancellationToken.None);

        return result.IsSuccess ? Ok() : BadRequest(result.Error);
    }

    /// <summary>
    /// The worker's word that a job moved (its stage, progress or place in line; <c>app.jobs.progress</c>), handed to
    /// the clients watching the job's event stream. Read only when someone is watching, and never touches the database:
    /// who may watch was settled when each stream opened.
    /// </summary>
    [HttpPost("transcription/{jobId}/progress")]
    public async Task<IActionResult> TranscriptionProgress(string jobId, [FromServices] IJobEvents events, CancellationToken ct)
    {
        if (!IsAuthorised(_config["TranscriptionApi:ApiKey"], Request.Headers[ApiKeyHeader].ToString(), _env.IsDevelopment()))
            return Unauthorized();
        if (!events.IsWatched(jobId))
            return NoContent();
        if (Request.ContentLength > WorkerJobUpdates.MaxBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        using var reader = new StreamReader(Request.Body);
        var buffer = new char[WorkerJobUpdates.MaxBytes + 1];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        if (read > WorkerJobUpdates.MaxBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        if (WorkerJobUpdates.Read(jobId, new string(buffer, 0, read)) is not { } update)
            return BadRequest();
        events.Publish(jobId, new JobEvent(JobEvent.Progress, update));
        return NoContent();
    }

    /// <summary>
    /// True when <paramref name="presented"/> is the configured key, or when no key is configured on a
    /// development machine. Outside Development a missing key refuses everyone rather than letting anyone in.
    /// Compared in constant time so the answer's timing does not give the key away a character at a time.
    /// </summary>
    internal static bool IsAuthorised(string? configured, string? presented, bool development)
    {
        if (string.IsNullOrEmpty(configured))
            return development;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(configured),
            Encoding.UTF8.GetBytes(presented ?? string.Empty));
    }
}
