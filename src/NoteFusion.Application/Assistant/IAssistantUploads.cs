using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// The photos and PDFs members send Notes, kept under the owner's folder until the 7-day sweep deletes them. A key is
/// <c>assistant/{userId:N}/{32 hex}.{ext}</c>; the turn that carried the page holds it (<c>AssistantTurn.PageUploadKey</c>).
/// </summary>
public interface IAssistantUploads
{
    Task<Result<string>> SaveAsync(Guid userId, byte[] data, string mediaType, CancellationToken ct);

    Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct);

    /// <summary>
    /// Deletes the named pages and returns the keys it could not delete (the store refusing or unreachable), so a caller never
    /// forgets a page whose file is still there. A key that was already gone counts as deleted.
    /// </summary>
    Task<IReadOnlyCollection<string>> DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct);

    Task DeleteAllForUserAsync(Guid userId, CancellationToken ct);
}
