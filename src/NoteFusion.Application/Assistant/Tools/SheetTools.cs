using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>
/// What Notes can read of a person's sheets: <c>list_sheets</c>, <c>get_sheet</c> and <c>get_job</c>. Only the caller's own, or a
/// sheet shared with the choir they are in now; anything else is <see cref="AssistantErrors.NotFound"/>, never an exception.
/// </summary>
public sealed class SheetTools(IApplicationDbContext db, IDateTimeProvider clock)
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<JsonNode> ListAsync(Guid userId, string? query, int limit, CancellationToken ct = default)
    {
        var sheets = db.Transcriptions.AsNoTracking().Where(t => t.UserId == userId);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var needle = query.Trim().ToLower();
            sheets = sheets.Where(t => t.Title.ToLower().Contains(needle));
        }

        var rows = await sheets.OrderByDescending(t => t.CreatedAtUtc).Take(Math.Clamp(limit, 1, 20)).ToListAsync(ct);
        var list = new JsonArray();
        foreach (var t in rows)
        {
            var bars = SheetSummary.BarsOf(SolfaLabels.Label(t.Notes, t.Key), t.TimeSignature, null);
            list.Add(new JsonObject
            {
                ["id"] = t.Id.ToString(),
                ["title"] = t.Title,
                ["doh"] = t.Key.DohHeader(),
                ["timeSignature"] = t.TimeSignature,
                ["opening"] = bars.Count == 0 ? "" : string.Join(' ', bars[0].Notes.Select(n => n.Syllable + n.OctaveMark)),
                ["date"] = t.CreatedAtUtc.ToString("yyyy-MM-dd"),
                ["daysAgo"] = Math.Max(0, (int)(clock.UtcNow - t.CreatedAtUtc).TotalDays)
            });
        }
        return new JsonObject { ["sheets"] = list };
    }

    public async Task<Result<JsonNode>> GetSheetAsync(Guid userId, Guid sheetId, CancellationToken ct = default)
    {
        var sheet = await db.Transcriptions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == sheetId, ct);
        if (sheet is null || (sheet.UserId != userId && !await InCallersChoirAsync(userId, sheet.ChoirId, sheet.UserId, ct)))
            return AssistantErrors.NotFound;

        return JsonSerializer.SerializeToNode(SheetSummary.FromSheet(sheet), Wire)!;
    }

    public async Task<Result<JsonNode>> GetJobAsync(Guid userId, string jobId, CancellationToken ct = default)
    {
        var job = await db.TranscriptionJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == jobId && j.UserId == userId, ct);
        if (job is null)
            return AssistantErrors.NotFound;

        var result = job.ResultJson is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson);
        if (result is null)
            return new JsonObject { ["id"] = job.JobId, ["status"] = job.SettledAtUtc is null ? "running" : "failed" };

        return JsonSerializer.SerializeToNode(SheetSummary.FromJob(job, result), Wire)!;
    }

    /// <summary>The choir's rule (<c>GetChoirSheetQuery</c>): the caller sits in a choir whose plan runs, the sheet is shared with it and its owner is still in it.</summary>
    private async Task<bool> InCallersChoirAsync(Guid userId, Guid? sheetChoirId, Guid ownerId, CancellationToken ct)
    {
        if (sheetChoirId is not { } choirId)
            return false;
        var membership = await ChoirAccess.FindAsync(db, userId, clock.UtcNow, ct);
        if (membership is null || membership.Choir.Id != choirId || !membership.Choir.IsActiveAt(clock.UtcNow))
            return false;
        return ownerId == membership.Choir.OwnerId
            || await db.ChoirMembers.AnyAsync(m => m.ChoirId == choirId && m.UserId == ownerId, ct);
    }
}
