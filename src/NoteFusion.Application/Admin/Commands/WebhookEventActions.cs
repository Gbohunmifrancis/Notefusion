using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Commands;

/// <summary>What became of a parked webhook the console acted on: its state now, and one plain sentence.</summary>
public sealed record AdminWebhookActionResultDto(Guid Id, string Status, string Message);

/// <summary>
/// The console's Retry on a parked webhook: back in the queue with its tries started again, and tried once at once, so
/// the admin sees what came of it. Safe to repeat: processing is exactly-once (a payment already credited is left as
/// it is), and a try that fails again is left to the worker's backoff. Audited as <see cref="AdminAuditAction.RetryWebhook"/>.
/// </summary>
public sealed record RetryWebhookEventCommand(Guid WebhookEventId) : IRequest<Result<AdminWebhookActionResultDto>>;

/// <summary>
/// The console's Dismiss on a parked webhook: put away as needing nothing, so the badges and alerts stop counting it.
/// A reason of up to <see cref="WebhookEventActions.NoteMaxLength"/> characters goes to the audit log
/// (<see cref="AdminAuditAction.DismissWebhook"/>).
/// </summary>
public sealed record DismissWebhookEventCommand(Guid WebhookEventId, string? Note = null)
    : IRequest<Result<AdminWebhookActionResultDto>>;

public static class WebhookEventActions
{
    public const int NoteMaxLength = 300;

    public static readonly Error NotFound = Error.NotFound("WEBHOOK_NOT_FOUND", "That webhook could not be found.");

    public static readonly Error NotParked = Error.Conflict(
        "WEBHOOK_NOT_PARKED", "Only a failed webhook can be retried or dismissed.");

    public static readonly Error NoteTooLong = Error.Validation(
        "WEBHOOK_NOTE_TOO_LONG", $"Keep the reason under {NoteMaxLength} characters.");

    /// <summary>The account the event's payment belongs to, for the audit log; none when it names no payment of ours.</summary>
    internal static async Task<User?> OwnerAsync(IApplicationDbContext db, WebhookEvent e, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(e.PaymentReference))
            return null;
        var userId = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.Reference == e.PaymentReference || t.ProviderReference == e.PaymentReference)
            .Select(t => (Guid?)t.UserId)
            .FirstOrDefaultAsync(ct);
        return userId is null ? null : await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
    }

    internal static string Describe(WebhookEvent e)
        => $"{e.Provider} {e.EventType}" + (string.IsNullOrWhiteSpace(e.PaymentReference) ? "" : $" ({e.PaymentReference})");
}

public sealed class RetryWebhookEventCommandHandler(
    IApplicationDbContext db, ISender sender, ICurrentUser currentUser, IAuditLogger audit,
    IDateTimeProvider clock, BillingSettings settings)
    : IRequestHandler<RetryWebhookEventCommand, Result<AdminWebhookActionResultDto>>
{
    public async Task<Result<AdminWebhookActionResultDto>> Handle(RetryWebhookEventCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is null)
            return AdminErrors.NotAuthenticated;

        var e = await db.WebhookEvents.FirstOrDefaultAsync(x => x.Id == request.WebhookEventId, ct);
        if (e is null)
            return WebhookEventActions.NotFound;
        if (e.Status != WebhookStatus.Failed)
            return WebhookEventActions.NotParked;

        var target = await WebhookEventActions.OwnerAsync(db, e, ct);
        e.Requeue();
        audit.Record(AdminAuditAction.RetryWebhook, target, $"Retried webhook {WebhookEventActions.Describe(e)}.");
        await db.SaveChangesAsync(ct);

        // One try now, as the worker would make it. A failure is recorded as the worker records one, so the row goes
        // on through the backoff from here.
        var processed = await sender.Send(new ProcessWebhookEventCommand(e.Id), ct);
        if (processed.IsSuccess)
        {
            return new AdminWebhookActionResultDto(e.Id, e.Status.ToString(),
                e.Status == WebhookStatus.Processed
                    ? "Applied. The webhook went through this time."
                    : "Queued again. The worker will apply it shortly.");
        }

        if (ProviderErrors.IsUnavailable(processed.Error))
        {
            // The provider's breaker refused the check unsent: not a failed try, as the worker counts it.
            return new AdminWebhookActionResultDto(e.Id, WebhookStatus.Received.ToString(),
                "Queued again. The payment provider can't be reached right now, so the worker will apply it once it can.");
        }

        // The processing refuses before it changes anything, so the tracked row is as it was saved above.
        var again = e;
        if (again.Status == WebhookStatus.Received)
        {
            again.RecordFailure(processed.Error.Message, settings.MaxWebhookAttempts, clock.UtcNow);
            await db.SaveChangesAsync(ct);
        }

        return new AdminWebhookActionResultDto(again.Id, again.Status.ToString(),
            $"It failed again: {processed.Error.Message} The worker will keep trying; dismiss it if it needs nothing.");
    }
}

public sealed class DismissWebhookEventCommandHandler(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<DismissWebhookEventCommand, Result<AdminWebhookActionResultDto>>
{
    public async Task<Result<AdminWebhookActionResultDto>> Handle(DismissWebhookEventCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is null)
            return AdminErrors.NotAuthenticated;

        var note = request.Note?.Trim();
        if (note is { Length: > WebhookEventActions.NoteMaxLength })
            return WebhookEventActions.NoteTooLong;

        var e = await db.WebhookEvents.FirstOrDefaultAsync(x => x.Id == request.WebhookEventId, ct);
        if (e is null)
            return WebhookEventActions.NotFound;
        if (e.Status != WebhookStatus.Failed)
            return WebhookEventActions.NotParked;

        var target = await WebhookEventActions.OwnerAsync(db, e, ct);
        e.Dismiss(clock.UtcNow);
        audit.Record(AdminAuditAction.DismissWebhook, target, $"Dismissed webhook {WebhookEventActions.Describe(e)}.",
            string.IsNullOrEmpty(note) ? null : note);
        await db.SaveChangesAsync(ct);

        return new AdminWebhookActionResultDto(e.Id, e.Status.ToString(),
            "Dismissed. It is kept on the Webhooks page and no longer counted as a problem.");
    }
}
