using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Persistence;

/// <summary>
/// Tells whoever waits on a row the moment it is saved: rings the loop that works it (<see cref="WorkSignals"/>) and
/// tells the console's live notices (<see cref="AdminLiveFeed"/>). One place, whichever command wrote the row, so the
/// loops can sleep long between sweeps and still answer at once. Only after the save commits: rung any sooner, a loop
/// could look before the row is there.
/// </summary>
public sealed class WorkSignalInterceptor : SaveChangesInterceptor
{
    private static readonly ConditionalWeakTable<DbContext, Staged> Pending = new();

    private readonly WorkSignals _signals;
    private readonly IJobEvents _events;

    public WorkSignalInterceptor(WorkSignals signals, IJobEvents events)
    {
        _signals = signals;
        _events = events;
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
        Ring(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Ring(eventData.Context);
        return ValueTask.FromResult(result);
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
            // The console follows a batch of drafts as it moves, not only when it is queued.
            if (entry.Entity is BlogGenerationRun && entry.State is EntityState.Added or EntityState.Modified)
                staged.Blog = true;
            // The Security page follows admin sessions as they start, are placed and end.
            if (entry.Entity is AdminSession && entry.State is EntityState.Added or EntityState.Modified)
                staged.Security = true;
            if (entry.State != EntityState.Added)
                continue;
            switch (entry.Entity)
            {
                case WebhookEvent:
                    staged.Work.Add(Work.PaymentWebhooks);
                    break;
                case AdminPaymentAlert: // written with a payment's ledger credit: a payment went through
                    staged.Work.Add(Work.PaymentAlerts);
                    staged.Live = true;
                    staged.Attention = true;   // the Payments badge and the bell
                    break;
                case BlogGenerationRun:
                    staged.Work.Add(Work.BlogDrafts);
                    break;
                case BlogSiteRebuild: // a post went live, changed or came down: the site worker starts its quiet time
                    staged.Work.Add(Work.BlogSite);
                    break;
                case SocialPost: // "post now" goes out at once; a later time is the sweep's
                    staged.Work.Add(Work.SocialPosts);
                    break;
                case SupportMessage or UserFeedback: // the assistant answers within a minute
                    staged.Work.Add(Work.SupportReplies);
                    break;
                case AssistantTurn: // a question for Notes: the turn worker runs it at once
                    staged.Work.Add(Work.AssistantTurns);
                    break;
                case AdminSession: // an admin signed in: where from is looked up at once
                    staged.Work.Add(Work.AdminSessionPlaces);
                    break;
                case WhatsAppMessage { Direction: WhatsAppDirection.In }: // someone messaged the WhatsApp number
                    staged.Work.Add(Work.WhatsApp);
                    break;
                case MusicSong or MusicGroove: // a song or groove asked for: the music worker starts it at once
                    staged.Work.Add(Work.Music);
                    break;
                case AccountDevice: // an account on a phone or browser: is another account on it?
                    staged.Work.Add(Work.SharedDevices);
                    break;
                case SharedDeviceFlag: // two accounts on one device: suspend the newer at once
                    staged.Work.Add(Work.AutoSuspend);
                    break;
                case User: // a new account: on an inbox another has?
                    staged.Work.Add(Work.AutoSuspend);
                    staged.Live = true;
                    break;
                case TranscriptionJob or PreviewJob:
                    staged.Live = true;
                    break;
            }
        }
        if (staged.Work.Count > 0 || staged.Live || staged.Blog || staged.Attention || staged.Security)
            Pending.AddOrUpdate(context, staged);
        else
            Pending.Remove(context);
    }

    private void Ring(DbContext? context)
    {
        if (context is null || !Pending.TryGetValue(context, out var staged))
            return;
        Pending.Remove(context);
        foreach (var work in staged.Work)
            _signals.Ring(work);
        if (staged.Live)
            AdminLiveFeed.Tell(_events);
        if (staged.Blog)
            AdminLiveFeed.Tell(_events, AdminLiveFeed.Blog);
        if (staged.Attention)
            AdminLiveFeed.Tell(_events, AdminAttentionRules.FeedEvent);
        if (staged.Security)
            AdminLiveFeed.Tell(_events, AdminLiveFeed.Security);
    }

    private sealed class Staged
    {
        public HashSet<Work> Work { get; } = [];
        public bool Live { get; set; }
        public bool Blog { get; set; }
        public bool Attention { get; set; }
        public bool Security { get; set; }
    }
}
