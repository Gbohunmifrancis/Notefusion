using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Application.WhatsApp;

/// <summary>The bot's console switches as the bot reads them (<see cref="Core.Entities.WhatsAppControl"/>).</summary>
public sealed record WhatsAppSwitches(
    bool AnswerMessages, bool ChatReplies, bool Reminders, DateTime? UpdatedAtUtc = null, string? UpdatedByEmail = null);

public static class WhatsAppControls
{
    /// <summary>With no row yet, everything is on.</summary>
    public static readonly WhatsAppSwitches AllOn = new(true, true, true);

    /// <summary>A message skipped because an admin paused the bot's answers.</summary>
    public const string PausedReason = "paused";

    /// <summary>A message skipped because an admin blocked the number.</summary>
    public const string BlockedReason = "blocked";

    public static async Task<WhatsAppSwitches> ReadAsync(IApplicationDbContext db, CancellationToken ct)
    {
        var row = await db.WhatsAppControls.AsNoTracking().OrderByDescending(c => c.UpdatedAtUtc).FirstOrDefaultAsync(ct);
        return row is null
            ? AllOn
            : new WhatsAppSwitches(row.AnswerMessages, row.ChatReplies, row.Reminders, row.UpdatedAtUtc, row.UpdatedByEmail);
    }
}
