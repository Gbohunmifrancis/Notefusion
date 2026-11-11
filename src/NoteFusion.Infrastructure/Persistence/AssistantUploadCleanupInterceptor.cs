using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Assistant;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence;

/// <summary>
/// A photo or PDF sent to Notes lives no longer than the turn that carried it: whichever command deletes an
/// <see cref="AssistantTurn"/> it has loaded, the turn's page is deleted from the store once that delete commits; and a closed
/// account's whole Notes folder goes with the <see cref="User"/>, a page whose own delete once failed included. The same one
/// place for every delete path as <see cref="BackingCleanupInterceptor"/> is for backings. A deleted conversation keeps its
/// turns (they count its credits), so its delete deletes their pages itself (<c>DeleteAssistantConversationCommand</c>), and the
/// 7-day sweep (<c>AssistantWork.SweepAsync</c>) deletes the rest.
/// </summary>
/// <remarks>
/// Only after the commit: a delete that rolls back keeps its turn, and the turn its page. The store's calls are best effort
/// and not tied to the request, so a client hanging up does not leave the file behind.
/// </remarks>
public sealed class AssistantUploadCleanupInterceptor : SaveChangesInterceptor
{
    private static readonly ConditionalWeakTable<DbContext, Staged> Pending = new();

    private readonly IAssistantUploads _uploads;
    private readonly ILogger _logger;

    public AssistantUploadCleanupInterceptor(IAssistantUploads uploads, ILogger<AssistantUploadCleanupInterceptor>? logger = null)
    {
        _uploads = uploads;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stage(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stage(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        CleanAsync(eventData.Context).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await CleanAsync(eventData.Context);
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Context is { } context)
            Pending.Remove(context);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        SaveChangesFailed(eventData);
        return Task.CompletedTask;
    }

    private static void Stage(DbContext? context)
    {
        if (context is null)
            return;
        var staged = new Staged();
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Deleted)
                continue;
            switch (entry.Entity)
            {
                case AssistantTurn { PageUploadKey: { } key } turn:
                    staged.Pages.Add((turn.UserId, key));
                    break;
                case User user:
                    staged.Accounts.Add(user.Id);
                    break;
            }
        }
        if (staged.Pages.Count > 0 || staged.Accounts.Count > 0)
            Pending.AddOrUpdate(context, staged);
        else
            Pending.Remove(context);
    }

    private async Task CleanAsync(DbContext? context)
    {
        if (context is null || !Pending.TryGetValue(context, out var staged))
            return;
        Pending.Remove(context);

        // A closed account's folder sweep takes its turns' pages with it.
        var keys = staged.Pages.Where(p => !staged.Accounts.Contains(p.UserId)).Select(p => p.Key).ToList();
        if (keys.Count > 0 && (await _uploads.DeleteAsync(keys, CancellationToken.None)).Count is > 0 and var left)
        {
            // The turns are gone, so nothing will name these again; the account's own folder sweep still finds them.
            _logger.LogWarning("{Count} Notes pages of deleted turns were left in the store.", left);
        }
        foreach (var account in staged.Accounts)
            await _uploads.DeleteAllForUserAsync(account, CancellationToken.None);
    }

    private sealed class Staged
    {
        public List<(Guid UserId, string Key)> Pages { get; } = [];
        public HashSet<Guid> Accounts { get; } = [];
    }
}
