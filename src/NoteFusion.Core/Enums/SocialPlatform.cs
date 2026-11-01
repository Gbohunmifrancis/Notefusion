namespace NoteFusion.Core.Enums;

/// <summary>Where a scheduled post goes. Stored as a string.</summary>
public enum SocialPlatform
{
    Instagram = 1,
    TikTok = 2,
}

/// <summary>
/// What became of one platform's copy of a scheduled post. <see cref="Processing"/> is the platform still taking the
/// media in (Instagram's containers, TikTok's upload); <see cref="InInbox"/> is a TikTok draft waiting in the
/// account's inbox for someone to finish it in the app.
/// </summary>
public enum SocialTargetStatus
{
    Pending = 1,
    Processing = 2,
    InInbox = 3,
    Published = 4,
    Failed = 5,
    Cancelled = 6,
}
