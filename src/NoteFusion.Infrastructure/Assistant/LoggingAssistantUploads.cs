using Microsoft.Extensions.Logging;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Assistant;

/// <summary>
/// Default <see cref="IAssistantUploads"/> when R2 is not configured (a local run), as <c>LoggingBackingStorage</c> is for
/// backings: nothing is kept, so a page sent to Notes is refused as the store being unavailable, and there is nothing to
/// read back or delete.
/// </summary>
internal sealed class LoggingAssistantUploads(ILogger<LoggingAssistantUploads> logger) : IAssistantUploads
{
    public Task<Result<string>> SaveAsync(Guid userId, byte[] data, string mediaType, CancellationToken ct)
    {
        logger.LogInformation("[notes] no R2 bucket configured: a {Bytes}-byte page for {UserId} was not kept.", data.Length, userId);
        return Task.FromResult<Result<string>>(ProviderErrors.Unavailable);
    }

    public Task<Result<byte[]>> ReadAsync(string key, CancellationToken ct)
        => Task.FromResult<Result<byte[]>>(AssistantErrors.NotFound);

    // Nothing was ever kept, so there is nothing left behind.
    public Task<IReadOnlyCollection<string>> DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
        => Task.FromResult<IReadOnlyCollection<string>>([]);

    public Task DeleteAllForUserAsync(Guid userId, CancellationToken ct) => Task.CompletedTask;
}
