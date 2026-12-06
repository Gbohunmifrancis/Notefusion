using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Dtos;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Commands;

/// <summary>
/// Closes a checkout that is still open (Pending or Processing) as incomplete, on an admin's word that the provider has
/// confirmed it will not be paid: the console's "Mark incomplete".
/// </summary>
/// <remarks>
/// A checkout the provider has a page for is asked about once more first (<see cref="ReconcilePaymentCommand"/>, the
/// sweep's own code): a payment that did go through is credited instead of closed, and the admin is told so. When the
/// provider cannot be reached the admin's word stands and the checkout is closed, which loses nothing: it is
/// <see cref="PaymentStatus.Failed"/> like every checkout the hourly sweep closes, so a payment that lands later still
/// reopens and credits it. Audited as <see cref="AdminAuditAction.MarkPaymentIncomplete"/> with the admin's reason.
/// </remarks>
public sealed record MarkPaymentIncompleteCommand(Guid PaymentTransactionId, string? Note = null)
    : IRequest<Result<AdminReconcileResultDto>>;

public static class MarkPaymentIncomplete
{
    public const int NoteMaxLength = 300;

    public static readonly Error NotOpen = Error.Conflict(
        "PAYMENT_NOT_OPEN",
        "Only a checkout still waiting (pending or processing) can be marked incomplete.");

    /// <summary>The checkout's failure reason, as the payment's page shows it.</summary>
    public static string Reason(string? adminEmail, string? note)
    {
        var who = string.IsNullOrWhiteSpace(adminEmail) ? "an admin" : adminEmail.Trim();
        var why = string.IsNullOrWhiteSpace(note) ? "" : $" {note.Trim()}";
        return $"Marked incomplete by {who}: the provider confirmed it will not be paid.{why}";
    }
}

public sealed class MarkPaymentIncompleteCommandHandler(
    IApplicationDbContext db, ISender sender, ICurrentUser currentUser, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<MarkPaymentIncompleteCommand, Result<AdminReconcileResultDto>>
{
    public async Task<Result<AdminReconcileResultDto>> Handle(MarkPaymentIncompleteCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is null)
            return AdminErrors.NotAuthenticated;

        var note = request.Note?.Trim();
        if (note is { Length: > MarkPaymentIncomplete.NoteMaxLength })
            return Error.Validation("PAYMENT_NOTE_TOO_LONG", $"Keep the reason under {MarkPaymentIncomplete.NoteMaxLength} characters.");

        // Tracked, and the same instance the reconciliation loads from this scoped context, so its outcome is read here.
        var tx = await db.PaymentTransactions.FirstOrDefaultAsync(t => t.Id == request.PaymentTransactionId, ct);
        if (tx is null)
            return Error.NotFound(BillingErrors.TransactionNotFound.Code, "That payment could not be found.");
        if (tx.Status is not (PaymentStatus.Pending or PaymentStatus.Processing))
            return MarkPaymentIncomplete.NotOpen;

        var previous = tx.Status;
        var target = await db.Users.FirstOrDefaultAsync(u => u.Id == tx.UserId, ct);

        // One last word from the provider: never close money that moved.
        var askedProvider = false;
        if (tx.Status == PaymentStatus.Processing)
        {
            var reconciled = await sender.Send(new ReconcilePaymentCommand(tx.Id), ct);
            askedProvider = reconciled.IsSuccess;
            if (tx.Status is PaymentStatus.Completed or PaymentStatus.Verified)
            {
                audit.Record(AdminAuditAction.ReconcilePayment, target,
                    $"Asked to mark payment {tx.Reference} incomplete; the provider confirmed it was paid. {previous} → {tx.Status}.",
                    note);
                await db.SaveChangesAsync(ct);
                return new AdminReconcileResultDto(tx.Id, previous.ToString(), tx.Status.ToString(), true,
                    tx.Status == PaymentStatus.Completed
                        ? "It was paid after all: the provider confirmed the payment, so it was credited instead of closed."
                        : "It was paid after all, but applying it did not finish. Escalate it: the customer has paid.");
            }
        }

        // The reconciliation may already have closed it (the provider's final "not paid"); it is still the admin's call.
        if (tx.Status == PaymentStatus.Failed)
        {
            var closedNow = MarkPaymentIncomplete.Reason(currentUser.Email, note);
            audit.Record(AdminAuditAction.MarkPaymentIncomplete, target,
                $"Marked payment {tx.Reference} incomplete; the provider had already closed it.", note);
            await db.SaveChangesAsync(ct);
            return new AdminReconcileResultDto(tx.Id, previous.ToString(), tx.Status.ToString(), true,
                $"The provider confirmed it can no longer be paid, so it is closed. {closedNow}");
        }

        tx.CloseByAdmin(MarkPaymentIncomplete.Reason(currentUser.Email, note), clock.UtcNow);
        audit.Record(AdminAuditAction.MarkPaymentIncomplete, target,
            $"Marked payment {tx.Reference} incomplete. {previous} → Failed."
            + (previous == PaymentStatus.Processing && !askedProvider ? " The provider could not be asked first." : ""),
            note);
        await db.SaveChangesAsync(ct);

        return new AdminReconcileResultDto(tx.Id, previous.ToString(), tx.Status.ToString(), true,
            previous == PaymentStatus.Processing && !askedProvider
                ? "Marked incomplete. The provider couldn't be asked first; if the customer does pay, the payment is still credited."
                : "Marked incomplete. If the customer does pay after all, the payment is still credited.");
    }
}
