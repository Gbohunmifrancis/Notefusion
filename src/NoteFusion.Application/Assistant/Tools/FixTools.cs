using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>
/// Notes' <c>offer_fix</c>: stores the changes it would make as short phrases for the person to accept. It never touches the sheet,
/// and only the sheet's owner is offered one (a choir member may read a choir sheet, not change it).
/// </summary>
public sealed class FixTools(IApplicationDbContext db, IDateTimeProvider clock)
{
    public const int MaxEdits = 10;
    public const int MaxPhraseLength = 120;

    public async Task<Result<JsonNode>> OfferAsync(
        Guid userId, Guid turnId, Guid sheetId, IReadOnlyList<string> edits, string reason, CancellationToken ct = default)
    {
        var phrases = (edits ?? []).Select(e => (e ?? string.Empty).Trim()).ToList();
        if (phrases.Count is 0 or > MaxEdits || phrases.Any(p => p.Length is 0 or > MaxPhraseLength))
            return AssistantErrors.TooManyEdits;

        if (!await db.Transcriptions.AsNoTracking().AnyAsync(t => t.Id == sheetId && t.UserId == userId, ct))
            return AssistantErrors.NotFound;

        // The reason is shown on the card as Claude wrote it, less any web address (as the answer's text is).
        var proposal = AssistantProposal.Offer(
            turnId, userId, sheetId, JsonSerializer.Serialize(phrases), AssistantAnswer.WithoutAddresses(reason) ?? "", clock.UtcNow);
        db.AssistantProposals.Add(proposal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Taken back out of the change tracker, so the caller's next save does not try it again.
            db.AssistantProposals.Remove(proposal);
            throw;
        }
        return new JsonObject { ["proposalId"] = proposal.Id.ToString() };
    }
}
