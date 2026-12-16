using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Application.Library;

/// <summary>One kept note of a sheet, as the reports that compare sheets with what the engine wrote need it.</summary>
public readonly record struct KeptNote(int PitchMidi, double DurationBeats, double StartBeat = 0);

/// <summary>
/// The notes of many sheets in one query of their own. A sheet's notes are their own table, so loading sheets with their
/// notes in one query repeated each sheet's scores (and whatever was joined to it, a job's whole result) on every note row:
/// 600 sheets took 23 s on a fast machine, and the console's Engine feedback page timed out.
/// </summary>
public static class SheetNotes
{
    /// <summary>Each sheet's notes in the order they were written, by sheet id (a sheet with none is absent).</summary>
    public static async Task<Dictionary<Guid, List<KeptNote>>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> sheetIds, CancellationToken ct)
    {
        if (sheetIds.Count == 0)
            return [];
        // Only the sheet's id beside its notes: the join carries no score or result, so nothing large is repeated.
        var rows = await db.Transcriptions.AsNoTracking()
            .Where(t => sheetIds.Contains(t.Id))
            .Select(t => new
            {
                t.Id,
                Notes = t.Notes
                    .OrderBy(n => EF.Property<int>(n, "Id"))
                    .Select(n => new KeptNote(n.PitchMidi, n.DurationBeats, n.StartBeat))
                    .ToList(),
            })
            .ToListAsync(ct);
        return rows.Where(r => r.Notes.Count > 0).ToDictionary(r => r.Id, r => r.Notes);
    }
}
