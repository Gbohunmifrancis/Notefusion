using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Commands;

/// <summary>
/// The scheduled video run's door (<c>/api/social/automation</c>, behind <see cref="SocialSettings.AutomationKey"/>):
/// it hands over one video at a time, and reads the recent captions so the next video says something else. A video goes
/// to TikTok while TikTok takes more today: posted outright with <see cref="SocialSettings.TikTokDirectPost"/> (private
/// until TikTok has audited the app, which until then takes it as an inbox draft), else to the inbox as a draft for a
/// person to post from the TikTok app; otherwise it waits on the Social page as Ready for a person to send or dismiss.
/// </summary>
public static class SocialAutomation
{
    /// <summary>Automatic videos in any 24 hours: twelve a day on schedule, and room for a few runs by hand.</summary>
    public const int DailyCap = 16;

    /// <summary>
    /// TikTok refuses a sixth pending share in any 24 hours ("at most 5 pending shares within any 24-hour period";
    /// spam_risk_too_many_pending_share), so at most this many TikTok posts of any kind are made in 24 hours here.
    /// </summary>
    public const int TikTokDraftsPerDay = 5;

    /// <summary>How many recent captions the run is shown.</summary>
    public const int RecentCount = 30;

    public const int RecentCaptionLength = 400;
}

/// <summary><c>POST /api/social/automation/videos</c> (multipart <c>file</c>, <c>caption</c>): a TikTok draft, or Ready.</summary>
public sealed record CreateAutomaticTikTokDraftCommand(Stream Content, string ContentType, long Bytes, string? Caption)
    : IRequest<Result<SocialPostDto>>;

public sealed class CreateAutomaticTikTokDraftCommandHandler : IRequestHandler<CreateAutomaticTikTokDraftCommand, Result<SocialPostDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ISocialMediaStore _store;
    private readonly SocialSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents? _events;

    public CreateAutomaticTikTokDraftCommandHandler(IApplicationDbContext db, ISocialMediaStore store, SocialSettings settings,
        IDateTimeProvider clock, IJobEvents? events = null)
    {
        _db = db;
        _store = store;
        _settings = settings;
        _clock = clock;
        _events = events;
    }

    public async Task<Result<SocialPostDto>> Handle(CreateAutomaticTikTokDraftCommand request, CancellationToken ct)
    {
        if (!_settings.Enabled)
            return SocialErrors.AutomationOff;

        var now = _clock.UtcNow;
        var since = now.AddHours(-24);
        var recent = await _db.SocialPosts.CountAsync(p => p.Automatic && p.CreatedAtUtc > since, ct);
        if (recent >= SocialAutomation.DailyCap)
            return SocialErrors.AutomationDailyCap(SocialAutomation.DailyCap);

        // TikTok, when it can still take one today (posted outright with Social__TikTokDirectPost, else an inbox draft);
        // else the Social page keeps it as Ready.
        var tiktok = await _db.SocialConnections.FirstOrDefaultAsync(c => c.Platform == SocialPlatform.TikTok, ct);
        var tiktokToday = await _db.SocialPosts.Where(p => p.CreatedAtUtc > since || p.ScheduledAtUtc > since)
            .SelectMany(p => p.Targets)
            .CountAsync(t => t.Platform == SocialPlatform.TikTok
                && t.Status != SocialTargetStatus.Failed && t.Status != SocialTargetStatus.Cancelled, ct);
        var toTikTok = tiktok is not null && tiktokToday < SocialAutomation.TikTokDraftsPerDay;

        var type = request.ContentType.Split(';')[0].Trim().ToLowerInvariant();
        if (type != "video/mp4")
            return SocialErrors.AutomationVideoOnly;
        if (request.Bytes > SocialUploads.VideoMegabytes * 1024L * 1024)
            return SocialErrors.FileTooBig("video", SocialUploads.VideoMegabytes);
        var caption = (request.Caption ?? string.Empty).Trim();
        if (caption.Length > SocialPost.CaptionMaxLength)
            return SocialErrors.CaptionTooLong;

        var saved = await _store.SaveAsync(request.Content, type, request.Bytes, ct);
        if (saved.IsFailure)
            return saved.Error;
        // On behalf of the admin who connected TikTok (the first admin connection when it isn't): theirs to finish.
        var owner = tiktok?.ConnectedByUserId
            ?? await _db.SocialConnections.OrderBy(c => c.ConnectedAtUtc).Select(c => (Guid?)c.ConnectedByUserId).FirstOrDefaultAsync(ct);
        if (owner is not { } adminId)
            return SocialErrors.NotConnected("TikTok or Instagram");
        var post = toTikTok
            ? SocialPost.Schedule(caption, [saved.Value], [SocialPlatform.TikTok], now, adminId, now, automatic: true)
            : SocialPost.Ready(caption, [saved.Value], adminId, now);
        _db.SocialPosts.Add(post);
        await _db.SaveChangesAsync(ct);
        // A video waiting for a person: the Social badge, told live (the alert worker pushes it within a minute).
        if (!toTikTok && _events is not null)
            AdminLiveFeed.Tell(_events, AdminAttentionRules.FeedEvent);
        return SocialPostDto.From(post);
    }
}

public sealed record SocialRecentCaptionsDto(IReadOnlyList<string> Captions);

/// <summary><c>GET /api/social/automation/recent</c>: the newest posts' captions, so the next video picks another angle.</summary>
public sealed record GetRecentSocialCaptionsQuery : IRequest<Result<SocialRecentCaptionsDto>>;

public sealed class GetRecentSocialCaptionsQueryHandler : IRequestHandler<GetRecentSocialCaptionsQuery, Result<SocialRecentCaptionsDto>>
{
    private readonly IApplicationDbContext _db;

    public GetRecentSocialCaptionsQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<SocialRecentCaptionsDto>> Handle(GetRecentSocialCaptionsQuery request, CancellationToken ct)
    {
        var captions = await _db.SocialPosts.AsNoTracking()
            .OrderByDescending(p => p.CreatedAtUtc)
            .Take(SocialAutomation.RecentCount)
            .Select(p => p.Caption)
            .ToListAsync(ct);
        return new SocialRecentCaptionsDto(captions
            .Where(c => c.Length > 0)
            .Select(c => c.Length > SocialAutomation.RecentCaptionLength ? c[..SocialAutomation.RecentCaptionLength] : c)
            .ToList());
    }
}
