using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// Sends the sheet back for every WhatsApp message whose transcription has settled. An account's job is read off its
/// own row (settled by the worker's webhook or the completion sweep, as every job is), a preview's off its row and then
/// the worker. Done: the solfa as text (title, doh, meter and pace, the lines in monospace, the full result's link), the
/// solfa as a PDF, the hymn book version when the tune is a hymn we hold, and the tune played as a voice note when its
/// owner may hear it played (<see cref="WhatsAppPlayback"/>; a locked sheet gets one line with Pro's link). Failed: what makes a good take. A job not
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
    private readonly WhatsAppPlayback _playback;

    public FollowWhatsAppJobsCommandHandler(
        IApplicationDbContext db, IWhatsAppClient client, ISender sender, ISolfaSheetPdf pdf, IDateTimeProvider clock,
        WhatsAppSettings settings, ITranscriptionApi worker, ILogger<FollowWhatsAppJobsCommandHandler> logger)
    {
        _db = db;
        _sender = sender;
        _pdf = pdf;
        _clock = clock;
        _settings = settings;
        _logger = logger;
        _reply = new WhatsAppReplier(db, client, clock);
        _playback = new WhatsAppPlayback(db, worker, client, _reply, clock, settings, logger);
    }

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
        var outcome = row.JobId is null ? new WhatsAppSheetRead.Failed("NO_JOB")
            : row.IsPreview ? await WhatsAppSheetReader.PreviewAsync(_db, _sender, row.JobId, ct)
            : await WhatsAppSheetReader.AccountAsync(_db, _clock, row.JobId, ct);

        var overdue = now - row.CreatedAtUtc > GiveUpAfter;
        if (outcome is WhatsAppSheetRead.Pending && !overdue)
            return;
        if (contact.OptedOut)
        {
            row.Skip(now, "opted out");
            return;
        }
        if (contact.Blocked)
        {
            row.Skip(now, WhatsAppControls.BlockedReason);
            return;
        }
        if (!contact.InWindow(now))
        {
            // Past the 24-hour window only an approved template may go: an account's finished sheet, once.
            if (outcome is WhatsAppSheetRead.Done ready && !row.IsPreview && _settings.ReadyTemplate.Length > 0)
                await SendReadyTemplateAsync(row, contact, ready.Sheet, ct);
            else
                row.Skip(now, "window closed");
            return;
        }

        switch (outcome)
        {
            case WhatsAppSheetRead.Pending:
                await _reply.TextAsync(contact, WhatsAppReplies.TookTooLong, "timed_out", ct);
                row.Fail(now, "TIMED_OUT");
                break;
            case WhatsAppSheetRead.Failed f:
                await _reply.TextAsync(contact, WhatsAppReplies.JobFailed, "job_failed", ct);
                row.Fail(now, f.Code);
                break;
            case WhatsAppSheetRead.Done d:
                await SendSheetAsync(row, contact, d.Sheet, ct);
                break;
        }
    }

    private async Task SendSheetAsync(WhatsAppMessage row, WhatsAppContact contact, WhatsAppSheet done, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // Pay per song: a locked song is told it is ready and where to unlock it, with no solfa and no PDF.
        if (done.State == SongView.Locked)
        {
            var told = await _reply.TextAsync(contact, WhatsAppReplies.LockedSong(_settings.Site, row.JobId!),
                WhatsAppPlayback.SheetKind, ct, row.JobId);
            if (told.IsFailure)
                row.SendFailed(now, told.Error.Code);
            else
                row.MarkReplied(now);
            return;
        }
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
        var sent = await _reply.TextAsync(contact, WhatsAppReplies.Sheet(done.Title, subtitle, lines, linkLine),
            WhatsAppPlayback.SheetKind, ct, row.JobId);
        if (sent.IsFailure)
        {
            // Nothing went: the whole answer is tried again on the next run, three times in all.
            row.SendFailed(now, sent.Error.Code);
            return;
        }
        row.MarkReplied(now);

        // The rest is extra: one that does not go is logged, never sent twice by trying the whole answer again.
        // Pay per song: a free part and a rough song are the text alone, with no PDF (the unlock's).
        byte[]? pdf = null;
        try
        {
            if (done.State is not (SongView.FreePart or SongView.Rough))
                pdf = _pdf.Build(done.Title, subtitle, lines);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The solfa PDF could not be made for WhatsApp ({MessageId}).", row.Id);
        }
        if (pdf is not null)
            Log(row, await _reply.DocumentAsync(contact, WhatsAppDocument.FromBytes(pdf, "application/pdf"),
                WhatsAppReplies.PdfFileName(done.Title), PdfCaption, WhatsAppPlayback.SheetPdfKind, ct, row.JobId), "PDF");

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

        // Last, the tune played (or the line saying playback is Pro's). It never takes back what went before: a failure
        // is said in the chat or logged, by its code alone.
        try
        {
            var (outcome, played, code) = await _playback.SendAsync(contact, done, new WhatsAppPlaybackAsk(), afterSheet: true, null, ct);
            if (played.IsFailure || outcome is WhatsAppPlaybackOutcome.Failed or WhatsAppPlaybackOutcome.DayUsed)
                _logger.LogInformation("WhatsApp's playback for {MessageId}: {Outcome} {Code}.", row.Id, outcome,
                    played.IsFailure ? played.Error.Code : code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("WhatsApp's playback for {MessageId} failed ({Kind}).", row.Id, ex.GetType().Name);
        }
    }

    /// <summary>The kind an outgoing ready template is logged as.</summary>
    public const string ReadyTemplateKind = "ready_template";

    /// <summary>
    /// The ready template (<see cref="WhatsAppSettings.ReadyTemplate"/>): the sheet's title, and its button opens the
    /// job's result ("app?job=…" after the template's own address). Sent once: the row is answered when it goes, and
    /// tried again on the next run (three times in all) when it does not.
    /// </summary>
    private async Task SendReadyTemplateAsync(WhatsAppMessage row, WhatsAppContact contact, WhatsAppSheet done, CancellationToken ct)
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
