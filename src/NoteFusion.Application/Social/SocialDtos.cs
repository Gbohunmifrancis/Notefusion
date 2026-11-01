using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Social;

public sealed record SocialMediaDto(string Key, string Url, string Kind, string ContentType, long Bytes)
{
    public static SocialMediaDto From(SocialMediaItem m) => new(m.Key, m.Url, m.Kind, m.ContentType, m.Bytes);
}

/// <summary>A platform on the Social page: whether its app is set up, the account connected, and how TikTok posts.</summary>
public sealed record SocialConnectionDto(
    string Platform, bool Ready, bool Connected, string? Handle, DateTime? ConnectedAtUtc, DateTime? AccessExpiresAtUtc,
    string? LastError, string? Mode);

public sealed record SocialTargetDto(string Platform, string Status, string? Permalink, string? Error, DateTime? DoneAtUtc);

public sealed record SocialPostDto(
    Guid Id, string Caption, IReadOnlyList<SocialMediaDto> Media, DateTime ScheduledAtUtc, DateTime CreatedAtUtc,
    DateTime? CancelledAtUtc, IReadOnlyList<SocialTargetDto> Targets, bool Automatic, bool Ready)
{
    public static SocialPostDto From(SocialPost p) => new(
        p.Id, p.Caption, p.Media.Select(SocialMediaDto.From).ToList(), p.ScheduledAtUtc, p.CreatedAtUtc, p.CancelledAtUtc,
        p.Targets.OrderBy(t => t.Platform)
            .Select(t => new SocialTargetDto(t.Platform.ToString(), t.Status.ToString(), t.Permalink, t.Error, t.DoneAtUtc))
            .ToList(),
        p.Automatic,
        p.IsReady);
}

public sealed record SocialOverviewDto(IReadOnlyList<SocialConnectionDto> Connections, IReadOnlyList<SocialPostDto> Posts);

public sealed record SocialConnectUrlDto(string Url);

internal static class SocialNames
{
    public static string Of(SocialPlatform platform) => platform == SocialPlatform.TikTok ? "TikTok" : "Instagram";

    public static SocialPlatform? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "instagram" => SocialPlatform.Instagram,
        "tiktok" => SocialPlatform.TikTok,
        _ => null,
    };
}
