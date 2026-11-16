using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence;

/// <summary>
/// A support picture lives as long as its message: whichever command deletes a <see cref="SupportMessage"/> carrying one,
/// a <see cref="SupportConversation"/> or a <see cref="User"/> (whose thread the database deletes with it), the stored files
/// are deleted once that delete commits: the message's own, or the thread owner's whole folder
/// (<see cref="SupportPictureRules.FolderOf"/>), a file whose own delete once failed included. One place, as
/// <see cref="BackingCleanupInterceptor"/> is for backings, so no delete path can forget it.
/// </summary>
/// <remarks>
/// Only after the commit: a delete that rolls back keeps its pictures. The store's calls are best effort and bounded by
/// its resilience pipeline; they are not tied to the request, so a client hanging up does not leave a file behind.
/// </remarks>
public sealed class SupportPictureCleanupInterceptor : SaveChangesInterceptor
{
    private static readonly ConditionalWeakTable<DbContext, Staged> Pending = new();

    private readonly ISupportPictureStore _store;

    public SupportPictureCleanupInterceptor(ISupportPictureStore store) => _store = store;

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
                case SupportMessage { PictureKey: { } key }:
                    staged.Keys.Add(key);
                    break;
                case SupportConversation conversation:
                    staged.Folders.Add(SupportPictureRules.FolderOf(conversation));
                    break;
                case User user:
                    staged.Folders.Add(SupportPictureRules.AccountFolder(user.Id));
                    break;
            }
        }
        if (staged.Keys.Count > 0 || staged.Folders.Count > 0)
            Pending.AddOrUpdate(context, staged);
        else
            Pending.Remove(context);
    }

    private async Task CleanAsync(DbContext? context)
    {
        if (context is null || !Pending.TryGetValue(context, out var staged))
            return;
        Pending.Remove(context);

        // A folder's sweep takes its messages' pictures with it.
        var keys = staged.Keys.Where(k => !staged.Folders.Any(f => k.Contains($"/{f}/", StringComparison.Ordinal))).ToList();
        if (keys.Count > 0)
            await _store.DeleteAsync(keys, CancellationToken.None);
        foreach (var folder in staged.Folders)
            await _store.DeleteFolderAsync(folder, CancellationToken.None);
    }

    private sealed class Staged
    {
        public List<string> Keys { get; } = [];
        public HashSet<string> Folders { get; } = [];
    }
}
