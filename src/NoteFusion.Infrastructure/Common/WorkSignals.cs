using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;

namespace NoteFusion.Infrastructure.Common;

/// <summary>The background loops woken the moment their work is saved, instead of looking for it every few seconds.</summary>
public enum Work
{
    /// <summary>A provider's webhook was stored (<see cref="WebhookEvent"/>): <c>PaymentWebhookWorker</c>.</summary>
    PaymentWebhooks,

    /// <summary>A payment staged the admins' alert (<see cref="AdminPaymentAlert"/>): <c>PaymentAlertWorker</c>.</summary>
    PaymentAlerts,

    /// <summary>A batch of blog drafts was asked for (<see cref="BlogGenerationRun"/>): <c>BlogDraftWorker</c>.</summary>
    BlogDrafts,

    /// <summary>
    /// A blog change asked for the website to be rebuilt (<see cref="BlogSiteRebuild"/>): <c>BlogSiteWorker</c>, which
    /// then follows it through its quiet time.
    /// </summary>
    BlogSite,

    /// <summary>A post was scheduled from the Social page (<see cref="SocialPost"/>): <c>SocialPublishWorker</c>.</summary>
    SocialPosts,

    /// <summary>
    /// A support message (<see cref="SupportMessage"/>) or feedback (<see cref="UserFeedback"/>) was saved:
    /// <c>SupportAssistantWorker</c>, which answers it within a minute.
    /// </summary>
    SupportReplies,

    /// <summary>A member asked Notes something (<see cref="AssistantTurn"/>): <c>AssistantTurnWorker</c>, which runs it at once.</summary>
    AssistantTurns,

    /// <summary>An admin signed in (<see cref="AdminSession"/>): <c>AdminSessionPlaceWorker</c> looks up where from.</summary>
    AdminSessionPlaces,

    /// <summary>Someone messaged the WhatsApp number (<see cref="WhatsAppMessage"/>, incoming): <c>WhatsAppWorker</c> answers at once.</summary>
    WhatsApp,

    /// <summary>
    /// An account signed up or signed in on a device (<see cref="AccountDevice"/>): <c>SharedDeviceWorker</c> looks at once
    /// for another account on it.
    /// </summary>
    SharedDevices,

    /// <summary>
    /// A same-device pair was flagged (<see cref="SharedDeviceFlag"/>) or an account made (<see cref="User"/>):
    /// <c>AutoSuspendWorker</c> looks at once whether to suspend it.
    /// </summary>
    AutoSuspend,

    /// <summary>A member asked for a song or a practice groove (<see cref="MusicSong"/>, <see cref="MusicGroove"/>): the music worker starts it at once.</summary>
    Music,
}

/// <summary>
/// Wakes a waiting loop when its work arrives (<see cref="WorkSignalInterceptor"/> rings it as the rows are saved), so
/// the loop can sleep for a long while in between and still answer at once. A ring while the loop is busy is kept, so
/// work saved mid-pass is picked up on the next one; several rings are one. One API instance, as the loops assume.
/// </summary>
public sealed class WorkSignals
{
    private readonly Dictionary<Work, SemaphoreSlim> _bells =
        Enum.GetValues<Work>().ToDictionary(w => w, _ => new SemaphoreSlim(0, 1));

    public void Ring(Work work)
    {
        var bell = _bells[work];
        try
        {
            if (bell.CurrentCount == 0)
                bell.Release();
        }
        catch (SemaphoreFullException)
        {
            // Rung twice at once: already ringing.
        }
    }

    /// <summary>Waits until <paramref name="work"/> is rung or <paramref name="idle"/> has passed; true when it was rung.</summary>
    public Task<bool> WaitAsync(Work work, TimeSpan idle, CancellationToken ct) => _bells[work].WaitAsync(idle, ct);

    /// <summary>A loop's wait between passes: until it is rung, or <paramref name="idle"/> with no bells (a test's worker).</summary>
    public static Task Between(WorkSignals? signals, Work work, TimeSpan idle, CancellationToken ct)
        => signals is null ? Task.Delay(idle, ct) : signals.WaitAsync(work, idle, ct);
}
