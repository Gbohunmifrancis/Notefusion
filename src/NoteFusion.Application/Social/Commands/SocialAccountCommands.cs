using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Commands;

/// <summary><c>GET /api/admin/social</c>: both platforms' connections and the latest 100 posts, newest time first.</summary>
public sealed record GetSocialOverviewQuery : IRequest<Result<SocialOverviewDto>>;

public sealed class GetSocialOverviewQueryHandler : IRequestHandler<GetSocialOverviewQuery, Result<SocialOverviewDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly SocialSettings _settings;

    public GetSocialOverviewQueryHandler(IApplicationDbContext db, SocialSettings settings)
    {
        _db = db;
        _settings = settings;
    }

    public async Task<Result<SocialOverviewDto>> Handle(GetSocialOverviewQuery request, CancellationToken ct)
    {
        var connections = await _db.SocialConnections.AsNoTracking().ToListAsync(ct);
        var rows = new List<SocialConnectionDto>();
        foreach (var platform in new[] { SocialPlatform.Instagram, SocialPlatform.TikTok })
        {
            var c = connections.FirstOrDefault(x => x.Platform == platform);
            var ready = platform == SocialPlatform.Instagram ? _settings.InstagramReady : _settings.TikTokReady;
            var mode = platform == SocialPlatform.TikTok ? (_settings.TikTokDirectPost ? "direct" : "inbox") : null;
            rows.Add(new SocialConnectionDto(platform.ToString(), ready, c is not null, c?.Handle, c?.ConnectedAtUtc,
                c?.AccessExpiresAtUtc, c?.LastError, mode));
        }

        var posts = await _db.SocialPosts.AsNoTracking().Include(p => p.Targets)
            .Where(p => p.RemovedAtUtc == null)
            .OrderByDescending(p => p.ScheduledAtUtc).Take(100).ToListAsync(ct);
        return new SocialOverviewDto(rows, posts.Select(SocialPostDto.From).ToList());
    }
}

/// <summary>
/// <c>POST /api/admin/social/connect/{platform}</c>: the platform's sign-in address for the console to open. Its
/// <c>state</c> names the admin and the platform, is signed and lasts ten minutes, once.
/// </summary>
public sealed record StartSocialConnectCommand(string Platform) : IRequest<Result<SocialConnectUrlDto>>;

public sealed class StartSocialConnectCommandHandler : IRequestHandler<StartSocialConnectCommand, Result<SocialConnectUrlDto>>
{
    /// <summary>Instagram API with Instagram Login: the account's profile and publishing.</summary>
    public const string InstagramScopes = "instagram_business_basic,instagram_business_content_publish";

    private readonly SocialSettings _settings;
    private readonly ISocialOAuthState _state;
    private readonly ICurrentUser _user;

    public StartSocialConnectCommandHandler(SocialSettings settings, ISocialOAuthState state, ICurrentUser user)
    {
        _settings = settings;
        _state = state;
        _user = user;
    }

    public static string TikTokScopes(bool directPost) =>
        directPost ? "user.info.basic,video.upload,video.publish" : "user.info.basic,video.upload";

    public Task<Result<SocialConnectUrlDto>> Handle(StartSocialConnectCommand request, CancellationToken ct)
    {
        if (SocialNames.Parse(request.Platform) is not { } platform)
            return Task.FromResult<Result<SocialConnectUrlDto>>(SocialErrors.PlatformUnknown);
        var ready = platform == SocialPlatform.Instagram ? _settings.InstagramReady : _settings.TikTokReady;
        if (!ready)
            return Task.FromResult<Result<SocialConnectUrlDto>>(SocialErrors.NotSetUp(SocialNames.Of(platform)));
        if (_user.UserId is not { } adminId)
            throw new InvalidOperationException("Connecting an account needs a signed-in admin.");

        var state = Uri.EscapeDataString(_state.Create(platform, adminId));
        var redirect = Uri.EscapeDataString(_settings.RedirectUri(platform));
        var url = platform == SocialPlatform.Instagram
            ? "https://www.instagram.com/oauth/authorize" +
              $"?client_id={Uri.EscapeDataString(_settings.InstagramAppId)}&redirect_uri={redirect}&response_type=code" +
              $"&scope={Uri.EscapeDataString(InstagramScopes)}&state={state}"
            : "https://www.tiktok.com/v2/auth/authorize/" +
              $"?client_key={Uri.EscapeDataString(_settings.TikTokClientKey)}&redirect_uri={redirect}&response_type=code" +
              $"&scope={Uri.EscapeDataString(TikTokScopes(_settings.TikTokDirectPost))}&state={state}";
        return Task.FromResult<Result<SocialConnectUrlDto>>(new SocialConnectUrlDto(url));
    }
}

/// <summary>
/// The platform's return (<c>GET /api/social/oauth/{platform}/callback</c>, anonymous: the signed state stands for
/// the admin): trades the code for tokens, names the account, and keeps it (encrypted) in place of any earlier one.
/// Written to the audit log under the admin who started it.
/// </summary>
public sealed record CompleteSocialConnectCommand(string Platform, string? Code, string? State, string? Error)
    : IRequest<Result<SocialPlatform>>;

public sealed class CompleteSocialConnectCommandHandler : IRequestHandler<CompleteSocialConnectCommand, Result<SocialPlatform>>
{
    private readonly IApplicationDbContext _db;
    private readonly SocialSettings _settings;
    private readonly ISocialOAuthState _state;
    private readonly ISocialTokenCipher _cipher;
    private readonly IInstagramApi _instagram;
    private readonly ITikTokApi _tiktok;
    private readonly IClientIpAddress _ip;
    private readonly IDateTimeProvider _clock;

    public CompleteSocialConnectCommandHandler(IApplicationDbContext db, SocialSettings settings, ISocialOAuthState state,
        ISocialTokenCipher cipher, IInstagramApi instagram, ITikTokApi tiktok, IClientIpAddress ip, IDateTimeProvider clock)
    {
        _db = db;
        _settings = settings;
        _state = state;
        _cipher = cipher;
        _instagram = instagram;
        _tiktok = tiktok;
        _ip = ip;
        _clock = clock;
    }

    public async Task<Result<SocialPlatform>> Handle(CompleteSocialConnectCommand request, CancellationToken ct)
    {
        if (SocialNames.Parse(request.Platform) is not { } platform)
            return SocialErrors.PlatformUnknown;
        if (_state.Take(request.State) is not { } state || state.Platform != platform)
            return SocialErrors.ConnectExpired;
        var name = SocialNames.Of(platform);
        if (!string.IsNullOrWhiteSpace(request.Error) || string.IsNullOrWhiteSpace(request.Code))
            return SocialErrors.Refused(name, "the sign-in was not completed.");

        var redirect = _settings.RedirectUri(platform);
        var grant = platform == SocialPlatform.Instagram
            ? await _instagram.ExchangeCodeAsync(request.Code, redirect, ct)
            : await _tiktok.ExchangeCodeAsync(request.Code, redirect, ct);
        if (grant.IsFailure)
            return grant.Error;
        var g = grant.Value;
        var profile = platform == SocialPlatform.Instagram
            ? await _instagram.GetProfileAsync(g.AccessToken, ct)
            : await _tiktok.GetProfileAsync(g.AccessToken, g.AccountId, ct);
        if (profile.IsFailure)
            return profile.Error;

        var now = _clock.UtcNow;
        var old = await _db.SocialConnections.Where(c => c.Platform == platform).ToListAsync(ct);
        _db.SocialConnections.RemoveRange(old);
        var connection = SocialConnection.Connect(platform, profile.Value.AccountId, profile.Value.Handle,
            _cipher.Protect(g.AccessToken), g.AccessExpiresAtUtc,
            g.RefreshToken is null ? null : _cipher.Protect(g.RefreshToken), g.RefreshExpiresAtUtc, g.Scopes,
            state.AdminId, now);
        _db.SocialConnections.Add(connection);

        var admin = await _db.Users.AsNoTracking().Where(u => u.Id == state.AdminId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        _db.AdminAuditLogs.Add(AdminAuditLog.Record(state.AdminId, admin ?? $"user:{state.AdminId}",
            AdminAuditAction.ConnectSocialAccount, null, null, _ip.Current,
            $"Connected the {name} account @{profile.Value.Handle} for scheduled posts.", null, now));
        await _db.SaveChangesAsync(ct);
        return platform;
    }
}

/// <summary><c>DELETE /api/admin/social/connections/{platform}</c>: forgets the account (and tells TikTok to drop its token).</summary>
public sealed record DisconnectSocialAccountCommand(string Platform) : IRequest<Result<SocialOverviewDto>>;

public sealed class DisconnectSocialAccountCommandHandler : IRequestHandler<DisconnectSocialAccountCommand, Result<SocialOverviewDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditLogger _audit;
    private readonly ISocialTokenCipher _cipher;
    private readonly ITikTokApi _tiktok;
    private readonly ISender _sender;

    public DisconnectSocialAccountCommandHandler(IApplicationDbContext db, IAuditLogger audit, ISocialTokenCipher cipher,
        ITikTokApi tiktok, ISender sender)
    {
        _db = db;
        _audit = audit;
        _cipher = cipher;
        _tiktok = tiktok;
        _sender = sender;
    }

    public async Task<Result<SocialOverviewDto>> Handle(DisconnectSocialAccountCommand request, CancellationToken ct)
    {
        if (SocialNames.Parse(request.Platform) is not { } platform)
            return SocialErrors.PlatformUnknown;
        var rows = await _db.SocialConnections.Where(c => c.Platform == platform).ToListAsync(ct);
        foreach (var row in rows)
        {
            if (platform == SocialPlatform.TikTok && _cipher.Unprotect(row.AccessTokenCipher) is { } token)
                await _tiktok.RevokeAsync(token, ct);
            _audit.Record(AdminAuditAction.DisconnectSocialAccount, null,
                $"Disconnected the {SocialNames.Of(platform)} account @{row.Handle}.");
        }
        _db.SocialConnections.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return await _sender.Send(new GetSocialOverviewQuery(), ct);
    }
}
