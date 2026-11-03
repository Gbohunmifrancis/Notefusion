using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Publishing;

/// <summary>What one run did: steps taken, platform copies posted (or sent to the TikTok inbox), and failures.</summary>
public sealed record SocialRunResult(int Steps, int Done, int Failed);

/// <summary>
/// The publishing worker's run (<c>SocialPublishWorker</c>, every 30 s and rung when a post is saved): refreshes the
/// accounts' tokens before they lapse, then takes every due platform copy one step on (<see cref="InstagramSteps"/>,
/// <see cref="TikTokSteps"/>), claiming each step (committed) before it calls the platform, and asks after the drafts
/// waiting in the TikTok inbox. A post is cleared off the Social page with its files <see cref="KeepAfterPosted"/> after
/// every platform has confirmed it posted, or once it has sat idle <see cref="SocialSettings.IdlePostHours"/> (a ready video
/// nobody sent, a draft left in TikTok's inbox, a failed, cancelled or dismissed post); its row is deleted for good
/// <see cref="KeepRemoved"/> later. Any other settled post's files go <see cref="KeepMedia"/> after its time.
/// </summary>
public sealed record PublishDueSocialPostsCommand : IRequest<SocialRunResult>;

public sealed class PublishDueSocialPostsCommandHandler : IRequestHandler<PublishDueSocialPostsCommand, SocialRunResult>
{
    /// <summary>Copies worked in one run.</summary>
    public const int Batch = 20;

    /// <summary>Instagram's tokens last 60 days and are refreshed once fewer than this are left (and a day has passed).</summary>
    public static readonly TimeSpan InstagramRefreshWithin = TimeSpan.FromDays(20);

    /// <summary>TikTok's last a day; refreshed in their last hour (which also keeps the year-long refresh token turning).</summary>
    public static readonly TimeSpan TikTokRefreshWithin = TimeSpan.FromHours(1);

    public static readonly TimeSpan KeepMedia = TimeSpan.FromDays(30);

    /// <summary>How long a post's files are kept once every platform has confirmed it posted.</summary>
    public static readonly TimeSpan KeepAfterPosted = TimeSpan.FromHours(3);

    /// <summary>
    /// A cleared post's row is kept this long (the scheduled videos' 24-hour caps and their memory of recent captions read
    /// it), then deleted.
    /// </summary>
    public static readonly TimeSpan KeepRemoved = TimeSpan.FromDays(14);

    private readonly IApplicationDbContext _db;
    private readonly SocialSettings _settings;
    private readonly ISocialTokenCipher _cipher;
    private readonly IInstagramApi _instagram;
    private readonly ITikTokApi _tiktok;
    private readonly ISocialMediaStore _store;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<PublishDueSocialPostsCommandHandler> _logger;

    public PublishDueSocialPostsCommandHandler(IApplicationDbContext db, SocialSettings settings, ISocialTokenCipher cipher,
        IInstagramApi instagram, ITikTokApi tiktok, ISocialMediaStore store, IDateTimeProvider clock,
        ILogger<PublishDueSocialPostsCommandHandler> logger)
    {
        _db = db;
        _settings = settings;
        _cipher = cipher;
        _instagram = instagram;
        _tiktok = tiktok;
        _store = store;
        _clock = clock;
        _logger = logger;
    }

    public async Task<SocialRunResult> Handle(PublishDueSocialPostsCommand request, CancellationToken ct)
    {
        if (!_settings.Enabled)
            return new SocialRunResult(0, 0, 0);

        var connections = await _db.SocialConnections.ToListAsync(ct);
        foreach (var connection in connections)
            await RefreshIfDueAsync(connection, ct);
        await _db.SaveChangesAsync(ct);

        var now = _clock.UtcNow;
        var inboxSince = now - KeepMedia;
        var open = await _db.SocialPosts.Include(p => p.Targets)
            .Where(p => p.RemovedAtUtc == null && p.Targets.Any(t => t.Status == SocialTargetStatus.Pending || t.Status == SocialTargetStatus.Processing
                || (t.Status == SocialTargetStatus.InInbox && t.DoneAtUtc > inboxSince)))
            .ToListAsync(ct);
        // Posting first; the drafts waiting in the TikTok inbox are only asked after.
        var due = open
            .SelectMany(p => p.Targets.Select(t => (Post: p, Target: t)))
            .Where(x => IsDue(x.Post, x.Target, now))
            .OrderBy(x => x.Target.Status == SocialTargetStatus.InInbox)
            .ThenBy(x => x.Post.ScheduledAtUtc)
            .Take(Batch)
            .ToList();

        int steps = 0, done = 0, failed = 0;
        foreach (var (post, target) in due)
        {
            now = _clock.UtcNow;
            var connection = connections.FirstOrDefault(c => c.Platform == target.Platform);
            var token = connection is null ? null : _cipher.Unprotect(connection.AccessTokenCipher);
            var before = target.Status;
            target.Begin(now);
            if (connection is null || token is null)
            {
                target.Failed(connection is null
                    ? $"The {SocialNames.Of(target.Platform)} account isn't connected."
                    : $"Reconnect the {SocialNames.Of(target.Platform)} account: its sign-in can't be read.", now);
            }
            else
            {
                // The claim, committed before the platform is called (a crash mid-call is never repeated blindly).
                await _db.SaveChangesAsync(ct);
                try
                {
                    if (target.Platform == SocialPlatform.Instagram)
                        await InstagramSteps.StepAsync(_instagram, post, target, connection, token, now, ct);
                    else
                        await TikTokSteps.StepAsync(_tiktok, _store, _settings, post, target, connection, token, now, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _logger.LogError(ex, "A {Platform} step for post {PostId} threw.", target.Platform, post.Id);
                    target.Failed("Something went wrong on our side while posting. Press Retry.", now);
                }
            }

            steps++;
            if (target.Status != before && target.Status is SocialTargetStatus.Published or SocialTargetStatus.InInbox)
                done++;
            else if (target.Status == SocialTargetStatus.Failed)
            {
                failed++;
                _logger.LogWarning("A {Platform} post failed: {Error}", target.Platform, target.Error);
            }
            await _db.SaveChangesAsync(ct);
        }

        await ClearDoneWithAsync(ct);
        await DeleteOldMediaAsync(ct);
        return new SocialRunResult(steps, done, failed);
    }

    public static bool IsDue(SocialPost post, SocialPostTarget target, DateTime now) => target.Status switch
    {
        SocialTargetStatus.Pending => post.ScheduledAtUtc <= now && (target.NextStepAtUtc is null || target.NextStepAtUtc <= now),
        SocialTargetStatus.Processing => target.NextStepAtUtc is null || target.NextStepAtUtc <= now,
        // A draft in the TikTok inbox, asked about until it is posted, for as long as its files are kept.
        SocialTargetStatus.InInbox => target.DoneAtUtc > now - KeepMedia
                                      && (target.NextStepAtUtc is null || target.NextStepAtUtc <= now),
        _ => false,
    };

    private async Task RefreshIfDueAsync(SocialConnection connection, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        Result<SocialTokenGrant>? grant = null;
        if (connection.Platform == SocialPlatform.Instagram)
        {
            var issued = connection.RefreshedAtUtc ?? connection.ConnectedAtUtc;
            if (connection.AccessExpiresAtUtc - now > InstagramRefreshWithin || now - issued < TimeSpan.FromDays(1)
                || connection.AccessExpiresAtUtc <= now)
                return;
            if (_cipher.Unprotect(connection.AccessTokenCipher) is not { } token)
                return;
            grant = await _instagram.RefreshAsync(token, ct);
        }
        else
        {
            if (connection.AccessExpiresAtUtc - now > TikTokRefreshWithin || connection.RefreshTokenCipher is null)
                return;
            if (_cipher.Unprotect(connection.RefreshTokenCipher) is not { } refresh)
                return;
            grant = await _tiktok.RefreshAsync(refresh, ct);
        }

        if (grant.IsFailure)
        {
            connection.RefreshFailed(grant.Error.Message);
            _logger.LogWarning("The {Platform} token was not refreshed: {Error}", connection.Platform, grant.Error.Message);
            return;
        }
        var g = grant.Value;
        connection.Refreshed(_cipher.Protect(g.AccessToken), g.AccessExpiresAtUtc,
            g.RefreshToken is null ? null : _cipher.Protect(g.RefreshToken), g.RefreshExpiresAtUtc, now);
    }

    /// <summary>
    /// Clears what is done with off the Social page, its files first (<see cref="SocialPost.DoneWith"/>), and deletes the
    /// rows cleared <see cref="KeepRemoved"/> ago. A file the store would not delete leaves the post for the next run.
    /// </summary>
    private async Task ClearDoneWithAsync(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var idleFor = TimeSpan.FromHours(Math.Max(1, _settings.IdlePostHours));
        var oldest = now - KeepAfterPosted;
        var candidates = await _db.SocialPosts.Include(p => p.Targets)
            .Where(p => p.RemovedAtUtc == null && p.CreatedAtUtc <= oldest
                && !p.Targets.Any(t => t.Status == SocialTargetStatus.Pending || t.Status == SocialTargetStatus.Processing))
            .OrderBy(p => p.CreatedAtUtc)
            .Take(Batch * 5)
            .ToListAsync(ct);
        var cleared = 0;
        foreach (var post in candidates.Where(p => p.DoneWith(now, KeepAfterPosted, idleFor)).Take(Batch))
        {
            if (post.MediaDeletedAtUtc is null)
                await _store.DeleteAsync(post.Media.Select(m => m.Key).ToList(), ct);
            post.Remove(now);
            cleared++;
        }
        if (cleared > 0)
        {
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("Cleared {Count} social post(s) off the Social page.", cleared);
        }

        var gone = now - KeepRemoved;
        await _db.SocialPosts.Where(p => p.RemovedAtUtc != null && p.RemovedAtUtc < gone).ExecuteDeleteAsync(ct);
    }

    private async Task DeleteOldMediaAsync(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var before = now - KeepMedia;
        var postedBefore = now - KeepAfterPosted;
        var old = await _db.SocialPosts.Include(p => p.Targets)
            .Where(p => p.MediaDeletedAtUtc == null
                && ((p.ScheduledAtUtc < before
                     && p.Targets.All(t => t.Status != SocialTargetStatus.Pending && t.Status != SocialTargetStatus.Processing))
                    // Confirmed posted everywhere it was sent, a few hours ago: no platform needs our copy again.
                    || (p.Targets.Any()
                        && p.Targets.All(t => t.Status == SocialTargetStatus.Published && t.DoneAtUtc <= postedBefore))))
            .Take(Batch)
            .ToListAsync(ct);
        foreach (var post in old)
        {
            await _store.DeleteAsync(post.Media.Select(m => m.Key).ToList(), ct);
            post.MediaDeleted(_clock.UtcNow);
        }
        if (old.Count > 0)
            await _db.SaveChangesAsync(ct);
    }
}
