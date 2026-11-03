using System.Text.Json;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>One file a post carries, kept in the file store under <see cref="Key"/> and fetched by the platform from
/// <see cref="Url"/>. <see cref="Kind"/> is "image" or "video".</summary>
public sealed record SocialMediaItem(string Key, string Url, string Kind, string ContentType, long Bytes)
{
    public bool IsVideo => Kind == "video";
}

/// <summary>
/// A post an admin scheduled from the console's Social page: the caption, its media (in order), when it goes, and one
/// <see cref="SocialPostTarget"/> per platform it goes to. The publishing worker posts each target when it is due.
/// </summary>
public class SocialPost : BaseEntity
{
    public const int CaptionMaxLength = 2200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly List<SocialPostTarget> _targets = [];

    private SocialPost() { } // EF Core

    public string Caption { get; private set; } = string.Empty;

    /// <summary>The media as JSON (<see cref="Media"/> reads it).</summary>
    public string MediaJson { get; private set; } = "[]";

    public DateTime ScheduledAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }

    /// <summary>Made by the scheduled video run (<c>social-video.yml</c>), not by an admin on the page: always a TikTok draft.</summary>
    public bool Automatic { get; private set; }

    public DateTime? CancelledAtUtc { get; private set; }

    /// <summary>When its files were deleted from the file store (cancelled, or kept long enough after posting).</summary>
    public DateTime? MediaDeletedAtUtc { get; private set; }

    /// <summary>
    /// When it was cleared off the Social page (posted, or idle too long; its files go with it). The row stays a while so
    /// the scheduled videos' daily caps and caption memory still see it, then is deleted for good.
    /// </summary>
    public DateTime? RemovedAtUtc { get; private set; }

    public IReadOnlyCollection<SocialPostTarget> Targets => _targets;

    public IReadOnlyList<SocialMediaItem> Media =>
        JsonSerializer.Deserialize<List<SocialMediaItem>>(MediaJson, Json) ?? [];

    public static SocialPost Schedule(string caption, IReadOnlyList<SocialMediaItem> media,
        IReadOnlyCollection<SocialPlatform> platforms, DateTime scheduledAtUtc, Guid adminId, DateTime utcNow,
        bool automatic = false)
    {
        if (media.Count == 0 || platforms.Count == 0)
            throw new ArgumentException("A post carries at least one file and goes to at least one platform.");
        var post = new SocialPost
        {
            Id = Guid.NewGuid(),
            Caption = caption.Trim(),
            MediaJson = JsonSerializer.Serialize(media, Json),
            ScheduledAtUtc = scheduledAtUtc,
            CreatedAtUtc = utcNow,
            CreatedByUserId = Guard.AgainstEmpty(adminId),
            Automatic = automatic,
        };
        foreach (var platform in platforms.Distinct())
            post._targets.Add(SocialPostTarget.For(post.Id, platform));
        return post;
    }

    /// <summary>
    /// A video the scheduled run made beyond TikTok's daily drafts: kept on the Social page with no platform yet, for a
    /// person to send (<see cref="Send"/>) or dismiss. Its files go with the rest 30 days on if nobody does.
    /// </summary>
    public static SocialPost Ready(string caption, IReadOnlyList<SocialMediaItem> media, Guid adminId, DateTime utcNow)
    {
        if (media.Count == 0)
            throw new ArgumentException("A post carries at least one file.");
        return new SocialPost
        {
            Id = Guid.NewGuid(),
            Caption = caption.Trim(),
            MediaJson = JsonSerializer.Serialize(media, Json),
            ScheduledAtUtc = utcNow,
            CreatedAtUtc = utcNow,
            CreatedByUserId = Guard.AgainstEmpty(adminId),
            Automatic = true,
        };
    }

    /// <summary>Waiting for a person: no platform chosen yet, not dismissed, its files still kept.</summary>
    public bool IsReady => _targets.Count == 0 && CancelledAtUtc is null && MediaDeletedAtUtc is null && RemovedAtUtc is null;

    /// <summary>Sends a ready video to the platforms now. Returns false when it is not ready.</summary>
    public bool Send(IReadOnlyCollection<SocialPlatform> platforms, Guid adminId, DateTime utcNow)
    {
        if (!IsReady || platforms.Count == 0)
            return false;
        foreach (var platform in platforms.Distinct())
            _targets.Add(SocialPostTarget.For(Id, platform));
        ScheduledAtUtc = utcNow;
        CreatedByUserId = Guard.AgainstEmpty(adminId);
        return true;
    }

    /// <summary>Puts a ready video aside for good. Returns false when it is not ready.</summary>
    public bool Dismiss(DateTime utcNow)
    {
        if (!IsReady)
            return false;
        CancelledAtUtc = utcNow;
        return true;
    }

    /// <summary>Cancels every target not yet handed to its platform. Returns whether anything was left to go.</summary>
    public bool Cancel(DateTime utcNow)
    {
        var any = false;
        foreach (var target in _targets.Where(t => t.Status == SocialTargetStatus.Pending))
        {
            target.Cancel(utcNow);
            any = true;
        }
        if (any)
            CancelledAtUtc = utcNow;
        return any;
    }

    /// <summary>Whether every target has settled (posted, in the inbox, failed or cancelled).</summary>
    public bool Settled => _targets.All(t => t.Status is not (SocialTargetStatus.Pending or SocialTargetStatus.Processing));

    public void MediaDeleted(DateTime utcNow) => MediaDeletedAtUtc = utcNow;

    /// <summary>Clears it off the Social page (the caller deletes its files first).</summary>
    public void Remove(DateTime utcNow)
    {
        MediaDeletedAtUtc ??= utcNow;
        RemovedAtUtc = utcNow;
    }

    /// <summary>
    /// Whether it is done with and can leave the Social page: confirmed posted everywhere it went at least
    /// <paramref name="keepAfterPosted"/> ago, or nothing has happened to it for <paramref name="idleFor"/> — a ready video nobody
    /// sent, a draft left in TikTok's inbox, a failed, cancelled or dismissed post. A post still to go or on its way never is.
    /// </summary>
    public bool DoneWith(DateTime utcNow, TimeSpan keepAfterPosted, TimeSpan idleFor)
    {
        if (RemovedAtUtc is not null || !Settled)
            return false;
        if (_targets.Count > 0 && _targets.All(t => t.Status == SocialTargetStatus.Published))
            return _targets.Max(t => t.DoneAtUtc ?? t.LastAttemptAtUtc ?? ScheduledAtUtc) <= utcNow - keepAfterPosted;
        var last = new[] { CreatedAtUtc, ScheduledAtUtc, CancelledAtUtc ?? DateTime.MinValue }
            .Concat(_targets.Select(t => t.DoneAtUtc ?? t.LastAttemptAtUtc ?? DateTime.MinValue))
            .Max();
        return last <= utcNow - idleFor;
    }
}

/// <summary>
/// One platform's copy of a <see cref="SocialPost"/>. Claimed before each step (<see cref="Begin"/>, committed), so a
/// crash mid-call is never repeated blindly: a step that may have created the post on the platform is never retried
/// automatically (the console's Retry is a person's decision). Only a failure before anything was made (the platform
/// unreachable) is tried again, up to <see cref="MaxAttempts"/>.
/// </summary>
public class SocialPostTarget : BaseEntity
{
    public const int ErrorMaxLength = 400;
    public const int MaxAttempts = 3;

    private SocialPostTarget() { } // EF Core

    public Guid PostId { get; private set; }
    public SocialPlatform Platform { get; private set; }
    public SocialTargetStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }

    /// <summary>Not to be worked again before this (a retry's wait, or the next look at a platform still processing).</summary>
    public DateTime? NextStepAtUtc { get; private set; }

    /// <summary>The platform's id for the work in progress: Instagram's container, TikTok's publish_id.</summary>
    public string? WorkId { get; private set; }

    /// <summary>Instagram's carousel item containers, comma-separated, while they are processed.</summary>
    public string? ChildIds { get; private set; }

    /// <summary>The post on the platform once it is up (Instagram's media id, TikTok's post id).</summary>
    public string? ExternalId { get; private set; }
    public string? Permalink { get; private set; }
    public DateTime? DoneAtUtc { get; private set; }
    public string? Error { get; private set; }

    internal static SocialPostTarget For(Guid postId, SocialPlatform platform) => new()
    {
        Id = Guid.NewGuid(),
        PostId = postId,
        Platform = platform,
        Status = SocialTargetStatus.Pending,
    };

    public void Begin(DateTime utcNow)
    {
        Attempts++;
        LastAttemptAtUtc = utcNow;
        Error = null;
    }

    /// <summary>The platform took the media and is processing it: look again at <paramref name="nextLookUtc"/>.</summary>
    public void Processing(string workId, string? childIds, DateTime nextLookUtc)
    {
        Status = SocialTargetStatus.Processing;
        WorkId = workId;
        ChildIds = childIds;
        NextStepAtUtc = nextLookUtc;
    }

    public void Published(string? externalId, string? permalink, DateTime utcNow)
    {
        Status = SocialTargetStatus.Published;
        ExternalId = externalId;
        Permalink = permalink;
        DoneAtUtc = utcNow;
        NextStepAtUtc = null;
    }

    /// <summary>
    /// A TikTok draft sent to the account's inbox: someone finishes it in the TikTok app. It is asked about again at
    /// <paramref name="nextLookUtc"/>, to learn when it is posted.
    /// </summary>
    public void SentToInbox(DateTime utcNow, DateTime nextLookUtc)
    {
        Status = SocialTargetStatus.InInbox;
        DoneAtUtc = utcNow;
        NextStepAtUtc = nextLookUtc;
    }

    /// <summary>A draft still waiting in the inbox: asked about again at <paramref name="nextLookUtc"/>.</summary>
    public void LookAgainAt(DateTime nextLookUtc) => NextStepAtUtc = nextLookUtc;

    /// <summary>
    /// A failure. <paramref name="retryAtUtc"/> set (and tries left) keeps it pending for another try then; otherwise
    /// it is failed for good, until someone presses Retry.
    /// </summary>
    public void Failed(string error, DateTime utcNow, DateTime? retryAtUtc = null)
    {
        Error = error.Length > ErrorMaxLength ? error[..ErrorMaxLength] : error;
        if (retryAtUtc is { } at && Attempts < MaxAttempts && Status == SocialTargetStatus.Pending)
        {
            NextStepAtUtc = at;
            return;
        }
        Status = SocialTargetStatus.Failed;
        DoneAtUtc = utcNow;
        NextStepAtUtc = null;
    }

    /// <summary>The console's Retry: a failed target starts again from the beginning.</summary>
    public bool Retry()
    {
        if (Status != SocialTargetStatus.Failed)
            return false;
        Status = SocialTargetStatus.Pending;
        Attempts = 0;
        WorkId = null;
        ChildIds = null;
        NextStepAtUtc = null;
        DoneAtUtc = null;
        Error = null;
        return true;
    }

    internal void Cancel(DateTime utcNow)
    {
        Status = SocialTargetStatus.Cancelled;
        DoneAtUtc = utcNow;
        NextStepAtUtc = null;
    }
}
