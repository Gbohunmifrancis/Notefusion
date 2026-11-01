using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Commands;

/// <summary>
/// The scheduled video run's door (<c>/api/social/automation</c>, behind <see cref="SocialSettings.AutomationKey"/>):
/// it can hand one video to TikTok's inbox as a draft, which nobody sees until a person posts it from the TikTok app,
/// and read the recent captions so the next video says something else. Never Instagram, never a direct post.
/// </summary>
public static class SocialAutomation
{
    /// <summary>Automatic drafts in any 24 hours: three a day on schedule, and room for a few runs by hand.</summary>
    public const int DailyCap = 6;

    /// <summary>How many recent captions the run is shown.</summary>
    public const int RecentCount = 12;

    public const int RecentCaptionLength = 400;
}

/// <summary><c>POST /api/social/automation/tiktok-drafts</c> (multipart <c>file</c>, <c>caption</c>).</summary>
public sealed record CreateAutomaticTikTokDraftCommand(Stream Content, string ContentType, long Bytes, string? Caption)
    : IRequest<Result<SocialPostDto>>;

public sealed class CreateAutomaticTikTokDraftCommandHandler : IRequestHandler<CreateAutomaticTikTokDraftCommand, Result<SocialPostDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ISocialMediaStore _store;
    private readonly SocialSettings _settings;
    private readonly IDateTimeProvider _clock;

    public CreateAutomaticTikTokDraftCommandHandler(IApplicationDbContext db, ISocialMediaStore store, SocialSettings settings,
        IDateTimeProvider clock)
    {
        _db = db;
        _store = store;
        _settings = settings;
        _clock = clock;
    }

    public async Task<Result<SocialPostDto>> Handle(CreateAutomaticTikTokDraftCommand request, CancellationToken ct)
    {
        if (!_settings.Enabled)
            return SocialErrors.AutomationOff;
        if (_settings.TikTokDirectPost)
            return SocialErrors.AutomationDraftsOnly;
        var tiktok = await _db.SocialConnections.FirstOrDefaultAsync(c => c.Platform == SocialPlatform.TikTok, ct);
        if (tiktok is null)
            return SocialErrors.NotConnected("TikTok");

        var now = _clock.UtcNow;
        var since = now.AddHours(-24);
        var recent = await _db.SocialPosts.CountAsync(p => p.Automatic && p.CreatedAtUtc > since, ct);
        if (recent >= SocialAutomation.DailyCap)
            return SocialErrors.AutomationDailyCap(SocialAutomation.DailyCap);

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
        // On behalf of the admin who connected the account: the post is theirs to finish in the TikTok app.
        var post = SocialPost.Schedule(caption, [saved.Value], [SocialPlatform.TikTok], now, tiktok.ConnectedByUserId, now, automatic: true);
        _db.SocialPosts.Add(post);
        await _db.SaveChangesAsync(ct);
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
