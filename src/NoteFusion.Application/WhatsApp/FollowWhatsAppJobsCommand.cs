using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library;
using NoteFusion.Application.Preview.Queries;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Sends the sheet back for every WhatsApp message whose transcription has settled. An account's job is read off its
/// own row (settled by the worker's webhook or the completion sweep, as every job is), a preview's off its row and then
/// the worker. Done: the solfa as text (title, doh, meter and pace, the lines in monospace, the full result's link), the
/// solfa as a PDF, and the hymn book version when the tune is a hymn we hold. Failed: what makes a good take. A job not
/// settled in <see cref="GiveUpAfter"/> is given up with a word. Once the 24-hour window has closed only an account's
/// finished sheet is told, by the approved ready template when one is set (<see cref="WhatsAppSettings.ReadyTemplate"/>);
/// anything else is skipped.
/// </summary>
public sealed record FollowWhatsAppJobsCommand : IRequest<WhatsAppFollowRun>;

public sealed record WhatsAppFollowRun(int Waiting, int Replied, int Failed);

public sealed class FollowWhatsAppJobsCommandHandler : IRequestHandler<FollowWhatsAppJobsCommand, WhatsAppFollowRun>
{
    public const int Batch = 50;

    /// <summary>Far past any job's longest run in a busy queue: past it the person is told and the row given up.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(3);

    public const string PdfCaption = "Tonic Solfa by NoteFusion";

    private readonly IApplicationDbContext _db;
    private readonly ISender _sender;
    private readonly ISolfaSheetPdf _pdf;
    private readonly IDateTimeProvider _clock;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<FollowWhatsAppJobsCommandHandler> _logger;
    private readonly WhatsAppReplier _reply;

    public FollowWhatsAppJobsCommandHandler(
        IApplicationDbContext db, IWhatsAppClient client, ISender sender, ISolfaSheetPdf pdf, IDateTimeProvider clock,
        WhatsAppSettings settings, ILogger<FollowWhatsAppJobsCommandHandler> logger)
    {
        _db = db;
        _sender = sender;
        _pdf = pdf;
        _clock = clock;
        _settings = settings;
        _logger = logger;
        _reply = new WhatsAppReplier(db, client, clock);
    }

    private abstract record Outcome;
    private sealed record Pending : Outcome;
    private sealed record Failed(string Code) : Outcome;
    private sealed record Done(TranscriptionResultDto Result, string Title) : Outcome;

    public async Task<WhatsAppFollowRun> Handle(FollowWhatsAppJobsCommand request, CancellationToken ct)
    {
        var rows = await _db.WhatsAppMessages
            .Where(m => m.Direction == WhatsAppDirection.In && m.Status == WhatsAppMessageStatus.Waiting)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(Batch)
            .ToListAsync(ct);

        int waiting = 0, replied = 0, failed = 0;
        foreach (var row in rows)
        {
            // The number's minute of sends is full: the rest stay waiting for the next run.
            if (await WhatsAppLimits.OutboundBusyAsync(_db, _settings, _clock.UtcNow, ct))
                break;
            try
            {
                await FollowAsync(row, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "A WhatsApp reply could not be sent ({MessageId}).", row.Id);
                row.SendFailed(_clock.UtcNow, "ERROR"); // left waiting for the next run, three times in all
            }
            await _db.SaveChangesAsync(ct);

            switch (row.Status)
            {
                case WhatsAppMessageStatus.Waiting: waiting++; break;
                case WhatsAppMessageStatus.Replied: replied++; break;
                case WhatsAppMessageStatus.Failed: failed++; break;
            }
        }
        return new WhatsAppFollowRun(waiting, replied, failed);
    }

    private async Task FollowAsync(WhatsAppMessage row, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var contact = await _db.WhatsAppContacts.FirstAsync(c => c.Id == row.ContactId, ct);
        var outcome = row.JobId is null ? new Failed("NO_JOB")
            : row.IsPreview ? await PreviewAsync(row.JobId, ct)
            : await AccountJobAsync(row.JobId, ct);

        var overdue = now - row.CreatedAtUtc > GiveUpAfter;
        if (outcome is Pending && !overdue)
            return;
        if (contact.OptedOut)
        {
            row.Skip(now, "opted out");
            return;
        }
        if (!contact.InWindow(now))
        {
            // Past the 24-hour window only an approved template may go: an account's finished sheet, once.
            if (outcome is Done ready && !row.IsPreview && _settings.ReadyTemplate.Length > 0)
                await SendReadyTemplateAsync(row, contact, ready, ct);
            else
                row.Skip(now, "window closed");
            return;
        }

        switch (outcome)
        {
            case Pending:
                await _reply.TextAsync(contact, WhatsAppReplies.TookTooLong, "timed_out", ct);
                row.Fail(now, "TIMED_OUT");
                break;
            case Failed f:
                await _reply.TextAsync(contact, WhatsAppReplies.JobFailed, "job_failed", ct);
                row.Fail(now, f.Code);
                break;
            case Done d:
                await SendSheetAsync(row, contact, d, ct);
                break;
        }
    }

    private async Task<Outcome> AccountJobAsync(string jobId, CancellationToken ct)
    {
        var job = await _db.TranscriptionJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == jobId, ct);
        if (job is null)
            return new Failed("JOB_NOT_FOUND");
        if (job.SettledAtUtc is null)
            return new Pending();
        if (job.ResultJson is null || TranscriptionResultCache.Deserialize(job.ResultJson) is not { } result)
            return new Failed(job.FailureCode ?? "FAILED");

        // The name the library filed it under, unless that is only when it was sent.
        var sheet = await LibraryFiling.FindAsync(_db, job.UserId, job.JobId, ct);
        var filed = sheet?.Title is { } t && !t.StartsWith("Recording · ", StringComparison.Ordinal) ? t : null;
        return new Done(result, Named(result) ?? filed ?? "Your tune");
    }

    private async Task<Outcome> PreviewAsync(string jobId, CancellationToken ct)
    {
        var preview = await _db.PreviewJobs.AsNoTracking().FirstOrDefaultAsync(p => p.JobId == jobId, ct);
        if (preview is null)
            return new Failed("JOB_NOT_FOUND");
        if (preview.CompletedAtUtc is null)
            return new Pending();
        if (!preview.Succeeded)
            return new Failed("PREVIEW_FAILED");

        // A preview's result lives on the worker; read as the website reads it (a free account's view).
        var job = await _sender.Send(new GetPreviewJobQuery(jobId), ct);
        if (job.IsFailure || job.Value.Result is not { } result)
            return new Failed(job.IsFailure ? job.Error.Code : "NO_RESULT");
        return new Done(result, Named(result) ?? preview.SourceTitle ?? "Your tune");
    }

    /// <summary>The hymn it was recognised as, else a linked song's title and artist.</summary>
    private static string? Named(TranscriptionResultDto result)
    {
        if (result.HymnMatch is { } hymn && !string.IsNullOrWhiteSpace(hymn.ShownTitle()))
            return hymn.ShownTitle().Trim();
        if (result.Source is { } source && !string.IsNullOrWhiteSpace(source.Title))
            return source.Title.Trim() + (string.IsNullOrWhiteSpace(source.Artist) ? "" : " — " + source.Artist.Trim());
        return null;
    }

    private async Task SendSheetAsync(WhatsAppMessage row, WhatsAppContact contact, Done done, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var result = done.Result;
        var lines = WhatsAppReplies.SolfaLines(result);
        if (lines.Count == 0)
        {
            await _reply.TextAsync(contact, WhatsAppReplies.JobFailed, "job_failed", ct);
            row.Fail(now, "NO_NOTES");
            return;
        }

        var subtitle = WhatsAppReplies.Subtitle(result);
        var linkLine = row.IsPreview
            ? WhatsAppReplies.PreviewLinkLine(_settings.Site)
            : WhatsAppReplies.AccountLinkLine(_settings.Site, row.JobId!);
        var sent = await _reply.TextAsync(contact, WhatsAppReplies.Sheet(done.Title, subtitle, lines, linkLine), "sheet", ct);
        if (sent.IsFailure)
        {
            // Nothing went: the whole answer is tried again on the next run, three times in all.
            row.SendFailed(now, sent.Error.Code);
            return;
        }
        row.MarkReplied(now);

        // The rest is extra: one that does not go is logged, never sent twice by trying the whole answer again.
        byte[]? pdf = null;
        try
        {
            pdf = _pdf.Build(done.Title, subtitle, lines);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The solfa PDF could not be made for WhatsApp ({MessageId}).", row.Id);
        }
        if (pdf is not null)
            Log(row, await _reply.DocumentAsync(contact, WhatsAppDocument.FromBytes(pdf, "application/pdf"),
                WhatsAppReplies.PdfFileName(done.Title), PdfCaption, "sheet_pdf", ct), "PDF");

        if (result.HymnMatch is { } hymn && !string.IsNullOrWhiteSpace(hymn.Url))
        {
            var chosen = hymn.ChosenSetting();
            var slug = chosen?.Slug ?? hymn.Slug;
            var url = chosen?.Url ?? hymn.Url;
            var bookVersion = hymn.Kind == "score" && hymn.Category != "piece";
            Log(row, await _reply.TextAsync(contact, bookVersion
                ? WhatsAppReplies.HymnMatch(hymn.ShownTitle(), url)
                : $"This sounds like *{hymn.ShownTitle()}*.\n{url}", "hymn_match", ct), "hymn match");
            if (bookVersion)
                Log(row, await _reply.DocumentAsync(contact, WhatsAppDocument.FromLink(WhatsAppReplies.HymnPdfUrl(_settings.Site, slug)),
                    slug + "-tonic-solfa.pdf", hymn.ShownTitle(), "hymn_pdf", ct), "hymn PDF");
        }
    }

    /// <summary>The kind an outgoing ready template is logged as.</summary>
    public const string ReadyTemplateKind = "ready_template";

    /// <summary>
    /// The ready template (<see cref="WhatsAppSettings.ReadyTemplate"/>): the sheet's title, and its button opens the
    /// job's result ("app?job=…" after the template's own address). Sent once: the row is answered when it goes, and
    /// tried again on the next run (three times in all) when it does not.
    /// </summary>
    private async Task SendReadyTemplateAsync(WhatsAppMessage row, WhatsAppContact contact, Done done, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var sent = await _reply.TemplateAsync(contact, _settings.ReadyTemplate, _settings.TemplateLanguage,
            [done.Title], ReadyPath(row.JobId!), ReadyTemplateKind, ct);
        if (sent.IsSuccess)
            row.MarkReplied(now);
        else
            row.SendFailed(now, sent.Error.Code);
    }

    /// <summary>The ready template's URL suffix: the result's path on the site, the template's button being <c>{site}/{{1}}</c>.</summary>
    public static string ReadyPath(string jobId) => "app?job=" + Uri.EscapeDataString(jobId);

    private void Log(WhatsAppMessage row, Shared.Results.Result sent, string what)
    {
        if (sent.IsFailure)
            _logger.LogWarning("WhatsApp's {What} for {MessageId} did not go: {Code}.", what, row.Id, sent.Error.Code);
    }
}
