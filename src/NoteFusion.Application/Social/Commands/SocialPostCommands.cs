using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Commands;

/// <summary>What the Social page takes: photos (made JPEG for Instagram) and MP4/MOV videos, within the platforms' sizes.</summary>
public static class SocialUploads
{
    /// <summary>Instagram's limit for a photo.</summary>
    public const int ImageMegabytes = 8;

    /// <summary>A video, kept under the 100 MB a request may carry through the proxy in front of the API.</summary>
    public const int VideoMegabytes = 95;

    public static readonly IReadOnlySet<string> ImageTypes = new HashSet<string> { "image/jpeg", "image/png", "image/webp" };
    public static readonly IReadOnlySet<string> VideoTypes = new HashSet<string> { "video/mp4", "video/quicktime" };

    public static bool IsImage(string contentType) => ImageTypes.Contains(contentType);
    public static bool IsVideo(string contentType) => VideoTypes.Contains(contentType);
}

/// <summary><c>POST /api/admin/social/media</c> (multipart): stores one file for a post to carry.</summary>
public sealed record UploadSocialMediaCommand(Stream Content, string ContentType, long Bytes) : IRequest<Result<SocialMediaDto>>;

public sealed class UploadSocialMediaCommandHandler : IRequestHandler<UploadSocialMediaCommand, Result<SocialMediaDto>>
{
    private readonly ISocialMediaStore _store;

    public UploadSocialMediaCommandHandler(ISocialMediaStore store) => _store = store;

    public async Task<Result<SocialMediaDto>> Handle(UploadSocialMediaCommand request, CancellationToken ct)
    {
        var type = request.ContentType.Split(';')[0].Trim().ToLowerInvariant();
        if (SocialUploads.IsImage(type))
        {
            if (request.Bytes > SocialUploads.ImageMegabytes * 1024L * 1024)
                return SocialErrors.FileTooBig("photo", SocialUploads.ImageMegabytes);
        }
        else if (SocialUploads.IsVideo(type))
        {
            if (request.Bytes > SocialUploads.VideoMegabytes * 1024L * 1024)
                return SocialErrors.FileTooBig("video", SocialUploads.VideoMegabytes);
        }
        else
        {
            return SocialErrors.FileType;
        }

        var saved = await _store.SaveAsync(request.Content, type, request.Bytes, ct);
        return saved.IsFailure ? saved.Error : SocialMediaDto.From(saved.Value);
    }
}

/// <summary>
/// <c>POST /api/admin/social/posts</c>: schedules a post (or posts it now, with no time) to the connected platforms.
/// Instagram takes one photo, one video (a Reel) or 2–10 of them (a carousel), a caption of 2,200 characters and 30
/// hashtags; TikTok takes one video. At most 60 days ahead. Written to the audit log; the worker is rung on save.
/// </summary>
public sealed record ScheduleSocialPostCommand(
    string? Caption, IReadOnlyList<string> MediaKeys, IReadOnlyList<string> Platforms, DateTime? ScheduledAtUtc)
    : IRequest<Result<SocialPostDto>>;

public sealed partial class ScheduleSocialPostCommandHandler : IRequestHandler<ScheduleSocialPostCommand, Result<SocialPostDto>>
{
    public const int MaxMedia = 10;
    public const int MaxHashtags = 30;
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(60);

    /// <summary>A time a few minutes past still counts as "now" (the form was open a while).</summary>
    public static readonly TimeSpan PastGrace = TimeSpan.FromMinutes(5);

    private readonly IApplicationDbContext _db;
    private readonly ISocialMediaStore _store;
    private readonly IAuditLogger _audit;
    private readonly ICurrentUser _user;
    private readonly IDateTimeProvider _clock;

    public ScheduleSocialPostCommandHandler(IApplicationDbContext db, ISocialMediaStore store, IAuditLogger audit,
        ICurrentUser user, IDateTimeProvider clock)
    {
        _db = db;
        _store = store;
        _audit = audit;
        _user = user;
        _clock = clock;
    }

    [GeneratedRegex(@"(?<!\w)#\w+")]
    private static partial Regex Hashtag();

    public static int Hashtags(string caption) => Hashtag().Matches(caption).Count;

    public async Task<Result<SocialPostDto>> Handle(ScheduleSocialPostCommand request, CancellationToken ct)
    {
        var platforms = new List<SocialPlatform>();
        foreach (var name in request.Platforms ?? [])
        {
            if (SocialNames.Parse(name) is not { } p)
                return SocialErrors.PlatformUnknown;
            if (!platforms.Contains(p))
                platforms.Add(p);
        }
        if (platforms.Count == 0)
            return SocialErrors.NoPlatform;

        var connected = await _db.SocialConnections.Select(c => c.Platform).ToListAsync(ct);
        foreach (var p in platforms.Where(p => !connected.Contains(p)))
            return SocialErrors.NotConnected(SocialNames.Of(p));

        var keys = (request.MediaKeys ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
        if (keys.Count == 0)
            return SocialErrors.NoMedia;
        if (keys.Count > MaxMedia)
            return SocialErrors.TooMuchMedia;
        var media = new List<SocialMediaItem>();
        foreach (var key in keys)
        {
            if (await _store.FindAsync(key, ct) is not { } item)
                return SocialErrors.MediaUnknown;
            media.Add(item);
        }
        if (platforms.Contains(SocialPlatform.TikTok) && (media.Count != 1 || !media[0].IsVideo))
            return SocialErrors.TikTokOneVideo;

        var caption = (request.Caption ?? string.Empty).Trim();
        if (caption.Length > SocialPost.CaptionMaxLength)
            return SocialErrors.CaptionTooLong;
        if (platforms.Contains(SocialPlatform.Instagram) && Hashtags(caption) > MaxHashtags)
            return SocialErrors.TooManyHashtags;

        var now = _clock.UtcNow;
        var at = request.ScheduledAtUtc is { } when ? DateTime.SpecifyKind(when, DateTimeKind.Utc) : now;
        if (at < now - PastGrace)
            return SocialErrors.TimeInPast;
        if (at > now + MaxAhead)
            return SocialErrors.TimeTooFar;
        if (at < now)
            at = now;

        if (_user.UserId is not { } adminId)
            throw new InvalidOperationException("Scheduling a post needs a signed-in admin.");
        var post = SocialPost.Schedule(caption, media, platforms, at, adminId, now);
        _db.SocialPosts.Add(post);
        var where = string.Join(" and ", platforms.Select(SocialNames.Of));
        _audit.Record(AdminAuditAction.ScheduleSocialPost, null,
            at <= now ? $"Posted to {where} now ({media.Count} file{(media.Count == 1 ? "" : "s")})."
                      : $"Scheduled a post to {where} for {at:ddd d MMM HH:mm} UTC ({media.Count} file{(media.Count == 1 ? "" : "s")}).");
        await _db.SaveChangesAsync(ct);
        return SocialPostDto.From(post);
    }
}

/// <summary>
/// <c>DELETE /api/admin/social/posts/{id}</c>: cancels every platform's copy not yet handed over (one already processing
/// or posted stays as it is), and deletes the files once nothing needs them. Written to the audit log.
/// </summary>
public sealed record CancelSocialPostCommand(Guid Id) : IRequest<Result<SocialPostDto>>;

public sealed class CancelSocialPostCommandHandler : IRequestHandler<CancelSocialPostCommand, Result<SocialPostDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ISocialMediaStore _store;
    private readonly IAuditLogger _audit;
    private readonly IDateTimeProvider _clock;

    public CancelSocialPostCommandHandler(IApplicationDbContext db, ISocialMediaStore store, IAuditLogger audit, IDateTimeProvider clock)
    {
        _db = db;
        _store = store;
        _audit = audit;
        _clock = clock;
    }

    public async Task<Result<SocialPostDto>> Handle(CancelSocialPostCommand request, CancellationToken ct)
    {
        var post = await _db.SocialPosts.Include(p => p.Targets).FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (post is null || post.RemovedAtUtc is not null)
            return SocialErrors.PostNotFound;
        var now = _clock.UtcNow;
        if (post.IsReady)
        {
            post.Dismiss(now);
            await _store.DeleteAsync(post.Media.Select(m => m.Key).ToList(), ct);
            post.MediaDeleted(now);
            _audit.Record(AdminAuditAction.CancelSocialPost, null, "Dismissed a ready video.");
            await _db.SaveChangesAsync(ct);
            return SocialPostDto.From(post);
        }
        if (!post.Cancel(now))
            return SocialErrors.NothingToCancel;

        if (post.Targets.All(t => t.Status == SocialTargetStatus.Cancelled))
        {
            await _store.DeleteAsync(post.Media.Select(m => m.Key).ToList(), ct);
            post.MediaDeleted(now);
        }
        _audit.Record(AdminAuditAction.CancelSocialPost, null,
            $"Cancelled the post scheduled for {post.ScheduledAtUtc:ddd d MMM HH:mm} UTC.");
        await _db.SaveChangesAsync(ct);
        return SocialPostDto.From(post);
    }
}

/// <summary>
/// <c>POST /api/admin/social/posts/{id}/send</c>: a Ready video (the scheduled run's, past TikTok's daily drafts) goes to
/// the platforms chosen, now, under the same checks as a new post. Written to the audit log.
/// </summary>
public sealed record SendReadySocialPostCommand(Guid Id, IReadOnlyList<string> Platforms) : IRequest<Result<SocialPostDto>>;

public sealed class SendReadySocialPostCommandHandler : IRequestHandler<SendReadySocialPostCommand, Result<SocialPostDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditLogger _audit;
    private readonly ICurrentUser _user;
    private readonly IDateTimeProvider _clock;

    public SendReadySocialPostCommandHandler(IApplicationDbContext db, IAuditLogger audit, ICurrentUser user, IDateTimeProvider clock)
    {
        _db = db;
        _audit = audit;
        _user = user;
        _clock = clock;
    }

    public async Task<Result<SocialPostDto>> Handle(SendReadySocialPostCommand request, CancellationToken ct)
    {
        var post = await _db.SocialPosts.Include(p => p.Targets).FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (post is null || post.RemovedAtUtc is not null)
            return SocialErrors.PostNotFound;
        if (!post.IsReady)
            return SocialErrors.NotReady;

        var platforms = new List<SocialPlatform>();
        foreach (var name in request.Platforms ?? [])
        {
            if (SocialNames.Parse(name) is not { } p)
                return SocialErrors.PlatformUnknown;
            if (!platforms.Contains(p))
                platforms.Add(p);
        }
        if (platforms.Count == 0)
            return SocialErrors.NoPlatform;
        var connected = await _db.SocialConnections.Select(c => c.Platform).ToListAsync(ct);
        foreach (var p in platforms.Where(p => !connected.Contains(p)))
            return SocialErrors.NotConnected(SocialNames.Of(p));
        var media = post.Media;
        if (platforms.Contains(SocialPlatform.TikTok) && (media.Count != 1 || !media[0].IsVideo))
            return SocialErrors.TikTokOneVideo;
        if (platforms.Contains(SocialPlatform.Instagram) && ScheduleSocialPostCommandHandler.Hashtags(post.Caption) > ScheduleSocialPostCommandHandler.MaxHashtags)
            return SocialErrors.TooManyHashtags;

        if (_user.UserId is not { } adminId)
            throw new InvalidOperationException("Sending a post needs a signed-in admin.");
        post.Send(platforms, adminId, _clock.UtcNow);
        _audit.Record(AdminAuditAction.ScheduleSocialPost, null,
            $"Sent a ready video to {string.Join(" and ", platforms.Select(SocialNames.Of))} now.");
        await _db.SaveChangesAsync(ct);
        return SocialPostDto.From(post);
    }
}

/// <summary><c>POST /api/admin/social/posts/{id}/retry</c>: every failed platform copy starts again. Written to the audit log.</summary>
public sealed record RetrySocialPostCommand(Guid Id) : IRequest<Result<SocialPostDto>>;

public sealed class RetrySocialPostCommandHandler : IRequestHandler<RetrySocialPostCommand, Result<SocialPostDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditLogger _audit;

    public RetrySocialPostCommandHandler(IApplicationDbContext db, IAuditLogger audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<Result<SocialPostDto>> Handle(RetrySocialPostCommand request, CancellationToken ct)
    {
        var post = await _db.SocialPosts.Include(p => p.Targets).FirstOrDefaultAsync(p => p.Id == request.Id, ct);
        if (post is null || post.RemovedAtUtc is not null)
            return SocialErrors.PostNotFound;
        if (post.MediaDeletedAtUtc is not null)
            return SocialErrors.MediaUnknown;
        var retried = post.Targets.Where(t => t.Retry()).Select(t => SocialNames.Of(t.Platform)).ToList();
        if (retried.Count == 0)
            return SocialErrors.NothingToRetry;
        _audit.Record(AdminAuditAction.RetrySocialPost, null, $"Retried a failed post to {string.Join(" and ", retried)}.");
        await _db.SaveChangesAsync(ct);
        return SocialPostDto.From(post);
    }
}
