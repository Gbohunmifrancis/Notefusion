using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Carols;

/// <summary>
/// Who may rehearse every carol in the pack: a Pro member (a choir seat included, through <see cref="ProStatus"/>), or an
/// account that bought the pack (a <see cref="LedgerEntryReason.CarolPack"/> credit, kept for good). Everyone else has
/// <see cref="CarolCatalogue.FreeSlug"/> alone.
/// </summary>
public static class CarolAccess
{
    public enum Kind
    {
        /// <summary>Signed out: the free carol only, and signing up comes first.</summary>
        Guest,

        /// <summary>A free account without the pack: the free carol, and the pack or Pro for the rest.</summary>
        Free,

        /// <summary>Bought the pack.</summary>
        Owned,

        /// <summary>Pro or a choir seat: every carol, nothing to buy.</summary>
        Pro,
    }

    public static async Task<Kind> ForAsync(IApplicationDbContext db, IDateTimeProvider clock, Guid? userId, CancellationToken ct)
    {
        if (userId is not { } id)
            return Kind.Guest;
        if (await ProStatus.IsProAsync(db, clock, id, ct))
            return Kind.Pro;
        return await OwnsAsync(db, id, ct) ? Kind.Owned : Kind.Free;
    }

    /// <summary>The account bought the pack (and was not refunded for that payment).</summary>
    public static Task<bool> OwnsAsync(IApplicationDbContext db, Guid userId, CancellationToken ct) =>
        db.LedgerEntries.AnyAsync(
            e => e.UserId == userId
                 && e.Reason == LedgerEntryReason.CarolPack
                 && e.Direction == LedgerDirection.Credit
                 && !db.LedgerEntries.Any(r => r.PaymentTransactionId == e.PaymentTransactionId
                                               && r.Reason == LedgerEntryReason.Refund),
            ct);

    public static bool HasEveryCarol(Kind kind) => kind is Kind.Owned or Kind.Pro;

    public static string Wire(Kind kind) => kind switch
    {
        Kind.Pro => "pro",
        Kind.Owned => "owned",
        Kind.Free => "free",
        _ => "guest",
    };
}
