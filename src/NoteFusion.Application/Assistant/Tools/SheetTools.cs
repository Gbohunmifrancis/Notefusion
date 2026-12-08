using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common;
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
            // Its opening as its owner may see it (pay per song): a locked song's is none.
            var bars = SheetSummary.FromSheet(t, await SongView.OwnerAsync(db, clock, t, ct)).Bars;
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

    /// <summary>
    /// The sheet (<paramref name="sheetId"/>, when given) or the job's result (<paramref name="jobId"/>) the caller may read, as
    /// Notes reads it. Someone else's, or nothing named, is <see cref="AssistantErrors.NotFound"/>; a job with no result yet is
    /// <see cref="AssistantErrors.StillReading"/>, and one that ended without one <see cref="AssistantErrors.NotRead"/>.
    /// </summary>
    public async Task<Result<SheetSummary>> SummaryAsync(Guid userId, Guid? sheetId, string? jobId, CancellationToken ct = default)
    {
        if (sheetId is { } id)
        {
            var sheet = await db.Transcriptions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
            if (sheet is null || (sheet.UserId != userId && !await InCallersChoirAsync(userId, sheet.ChoirId, sheet.UserId, ct)))
                return AssistantErrors.NotFound;
            // As its owner may see it (pay per song); anyone else in the choir sees what a stranger does.
            return SheetSummary.FromSheet(sheet, sheet.UserId == userId ? await SongView.OwnerAsync(db, clock, sheet, ct) : null);
        }

        if (string.IsNullOrWhiteSpace(jobId))
            return AssistantErrors.NotFound;
        var job = await db.TranscriptionJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == jobId && j.UserId == userId, ct);
        if (job is null)
            return AssistantErrors.NotFound;
        var result = job.ResultJson is null ? null : TranscriptionResultCache.Deserialize(job.ResultJson);
        if (result is null)
            return job.SettledAtUtc is null ? AssistantErrors.StillReading : AssistantErrors.NotRead;
        return SheetSummary.FromJob(job, SongView.Result(result, job, await ProStatus.IsProAsync(db, clock, userId, ct)));
    }

    public async Task<Result<JsonNode>> GetSheetAsync(Guid userId, Guid sheetId, CancellationToken ct = default)
    {
        var summary = await SummaryAsync(userId, sheetId, null, ct);
        return summary.IsSuccess ? ToJson(summary.Value) : summary.Error;
    }

    /// <summary>A job's result as <see cref="GetSheetAsync"/> gives a sheet, or <c>{id, status}</c> while it has none.</summary>
    public async Task<Result<JsonNode>> GetJobAsync(Guid userId, string jobId, CancellationToken ct = default)
    {
        var summary = await SummaryAsync(userId, null, jobId, ct);
        if (summary.IsSuccess)
            return await JobJsonAsync(userId, summary.Value, ct);
        if (summary.Error == AssistantErrors.StillReading || summary.Error == AssistantErrors.NotRead)
            return new JsonObject { ["id"] = jobId, ["status"] = summary.Error == AssistantErrors.StillReading ? "running" : "failed" };
        return summary.Error;
    }

    /// <summary>
    /// A job's summary with <c>savedSheetId</c>, the Library sheet the finished job was filed as (null when there is none), so a fix
    /// can be offered on it.
    /// </summary>
    public async Task<JsonNode> JobJsonAsync(Guid userId, SheetSummary job, CancellationToken ct = default)
    {
        var saved = await db.Transcriptions.AsNoTracking()
            .Where(t => t.UserId == userId && t.SourceJobId == job.Id)
            .OrderBy(t => t.CreatedAtUtc)
            .Select(t => (Guid?)t.Id)
            .FirstOrDefaultAsync(ct);
        var json = ToJson(job);
        json["savedSheetId"] = saved?.ToString();
        return json;
    }

    /// <summary>A summary as the tools send it: camelCase, nulls left out.</summary>
    public static JsonNode ToJson(SheetSummary summary) => JsonSerializer.SerializeToNode(summary, Wire)!;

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
