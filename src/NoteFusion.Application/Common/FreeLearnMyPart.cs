using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Common;

/// <summary>
/// One free Learn my part session a week, on the weekly free sheet only.
/// A session is a graded sing-back (PracticeKind.Part, POST /api/transcriptions/grade): the row the server
/// writes itself when the worker answers, so the count cannot be faked from a client. The sheet must be the
/// owner's own and not unlocked: a trial or bought sheet already has Learn my part, and Pro has it everywhere.
/// The week is the free tier's week (FreeTier.WeekStart: Friday 17:00 UTC), so the session comes back with the
/// week's free transcription.
/// </summary>
public static class FreeLearnMyPart
{
    /// <summary>Free Learn my part sessions a week, on the weekly free sheet.</summary>
    public const int SessionsPerWeek = 1;

    /// <summary>True when the account has no graded sing-back in the current free week.</summary>
    public static async Task<bool> AvailableAsync(IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        var weekStart = FreeTier.WeekStart(utcNow);
        return !await db.PracticeSessions.AnyAsync(
            s => s.UserId == userId && s.Kind == PracticeKind.Part && s.CreatedAtUtc >= weekStart, ct);
    }

    /// <summary>True when the sheet is the owner's own weekly free sheet: theirs, and not unlocked.</summary>
    public static async Task<bool> IsWeeklyFreeSheetAsync(IApplicationDbContext db, Guid userId, Guid transcriptionId, CancellationToken ct)
    {
        var sheet = await db.Transcriptions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == transcriptionId, ct);
        return sheet is not null && sheet.UserId == userId && !sheet.Unlocked;
    }

    /// <summary>True when a free grade may be spent on <paramref name="transcriptionId"/> this week.</summary>
    public static async Task<bool> AllowedAsync(IApplicationDbContext db, Guid userId, Guid? transcriptionId, DateTime utcNow, CancellationToken ct)
        => transcriptionId is not null
            && await IsWeeklyFreeSheetAsync(db, userId, transcriptionId.Value, ct)
            && await AvailableAsync(db, userId, utcNow, ct);
}
