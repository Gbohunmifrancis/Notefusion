using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

public static class SocialErrors
{
    public static readonly Error PlatformUnknown =
        Error.Validation("SOCIAL_PLATFORM_UNKNOWN", "Choose Instagram or TikTok.");

    public static Error NotSetUp(string platform) =>
        Error.Validation("SOCIAL_NOT_SET_UP", $"{platform} isn't set up on the server yet: its app keys are missing.");

    public static Error NotConnected(string platform) =>
        Error.Validation("SOCIAL_NOT_CONNECTED", $"Connect the {platform} account first.");

    public static readonly Error ConnectExpired =
        Error.Validation("SOCIAL_CONNECT_EXPIRED", "That sign-in link has expired or was used. Start again from the console.");

    public static readonly Error NoPlatform =
        Error.Validation("SOCIAL_NO_PLATFORM", "Choose where the post goes.");

    public static readonly Error NoMedia =
        Error.Validation("SOCIAL_NO_MEDIA", "Add a photo or a video.");

    public static readonly Error TooMuchMedia =
        Error.Validation("SOCIAL_TOO_MUCH_MEDIA", "A post carries at most 10 photos or videos.");

    public static readonly Error MediaUnknown =
        Error.Validation("SOCIAL_MEDIA_UNKNOWN", "One of the files wasn't uploaded here. Upload it again.");

    public static readonly Error TikTokOneVideo =
        Error.Validation("SOCIAL_TIKTOK_ONE_VIDEO", "TikTok takes one video per post.");

    public static readonly Error CaptionTooLong =
        Error.Validation("SOCIAL_CAPTION_TOO_LONG", "The caption is longer than 2,200 characters.");

    public static readonly Error TooManyHashtags =
        Error.Validation("SOCIAL_TOO_MANY_HASHTAGS", "Instagram takes at most 30 hashtags.");

    public static readonly Error TimeInPast =
        Error.Validation("SOCIAL_TIME_IN_PAST", "That time has passed. Choose a later one, or post now.");

    public static readonly Error TimeTooFar =
        Error.Validation("SOCIAL_TIME_TOO_FAR", "Schedule at most 60 days ahead.");

    public static readonly Error FileType =
        Error.Validation("SOCIAL_FILE_TYPE", "Use a JPEG, PNG or WebP photo, or an MP4 or MOV video.");

    public static Error FileTooBig(string what, int megabytes) =>
        Error.Validation("SOCIAL_FILE_TOO_BIG", $"That {what} is over {megabytes} MB. Export it smaller and try again.");

    public static readonly Error StorageOff =
        Error.Validation("SOCIAL_STORAGE_OFF", "File storage isn't set up on the server (R2), so posts can't carry files yet.");

    public static readonly Error UploadFailed =
        Error.Network("SOCIAL_UPLOAD_FAILED", "The file didn't upload. Check the connection and try again.");

    public static readonly Error PostNotFound =
        Error.NotFound("SOCIAL_POST_NOT_FOUND", "There is no post by that id.");

    public static readonly Error NothingToCancel =
        Error.Conflict("SOCIAL_NOTHING_TO_CANCEL", "Everything in that post has already gone out.");

    public static readonly Error NothingToRetry =
        Error.Conflict("SOCIAL_NOTHING_TO_RETRY", "Nothing in that post failed.");

    public static readonly Error WriterOff =
        Error.Validation("SOCIAL_WRITER_OFF", "Drafting with Claude isn't set up on the server yet (Anthropic__ApiKey).");

    public static readonly Error IdeaMissing =
        Error.Validation("SOCIAL_IDEA_MISSING", "Say what the post is about.");

    public static readonly Error IdeaTooLong =
        Error.Validation("SOCIAL_IDEA_TOO_LONG", "Keep the idea under 1,000 characters.");

    public static readonly Error FormatUnknown =
        Error.Validation("SOCIAL_FORMAT_UNKNOWN", "Choose a video, a carousel, a flyer or a photo.");

    public static readonly Error SlideCount =
        Error.Validation("SOCIAL_SLIDE_COUNT", "Make 1 card (a flyer) or 2 to 10 (a carousel).");

    public static readonly Error SlideTooLong =
        Error.Validation("SOCIAL_SLIDE_TOO_LONG", "Keep each slide's title under 80 characters and its words under 300.");

    public static readonly Error WriterBusy =
        Error.Network("SOCIAL_WRITER_BUSY", "Claude is busy right now. Try again in a minute.");

    public static Error WriterFailed(string reason) =>
        Error.Failure("SOCIAL_WRITER_FAILED", $"Claude couldn't draft it: {reason}");

    /// <summary>The platform could not be reached (nothing was made there), so it may be tried again.</summary>
    public static Error Unavailable(string platform) =>
        Error.Network("SOCIAL_UNAVAILABLE", $"{platform} didn't answer. It will be tried again.");

    /// <summary>The platform refused, in its own words (admin-only).</summary>
    public static Error Refused(string platform, string reason) =>
        Error.Failure("SOCIAL_REFUSED", $"{platform} refused: {reason}");

    public static readonly Error AutomationOff =
        Error.Validation("SOCIAL_AUTOMATION_OFF", "Posting is switched off on the server (Social__Enabled).");

    public static readonly Error AutomationDraftsOnly =
        Error.Validation("SOCIAL_AUTOMATION_DRAFTS_ONLY",
            "TikTok is set to post directly (Social__TikTokDirectPost), and automatic videos only ever go to the inbox as drafts.");

    public static Error AutomationDailyCap(int cap) =>
        Error.Validation("SOCIAL_AUTOMATION_DAILY_CAP", $"{cap} automatic drafts were sent in the last 24 hours; that is the most.");

    public static readonly Error NotReady =
        Error.Validation("SOCIAL_NOT_READY", "This video has already been sent or dismissed.");

    public static readonly Error AutomationVideoOnly =
        Error.Validation("SOCIAL_AUTOMATION_VIDEO_ONLY", "Send one MP4 video.");
}
