using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Publishing;

/// <summary>
/// TikTok's publishing, one step a call: the upload begun (to the inbox as a draft, or posted outright with
/// <see cref="SocialSettings.TikTokDirectPost"/>) and the video sent from our store in TikTok's chunks, then looked at
/// until TikTok says it is in the inbox, posted or failed. An unreachable TikTok before the upload began is tried again;
/// an upload cut off is failed for a person (TikTok may have it all), as is anything TikTok refuses. A draft in the inbox
/// is looked at every <see cref="InboxLook"/> until someone posts it in the app (then it is Published, and its files go),
/// for as long as its files are kept.
/// </summary>
public static class TikTokSteps
{
    public const int MaxLooks = 60;
    public static readonly TimeSpan Look = TimeSpan.FromSeconds(30);

    /// <summary>How often a draft waiting in the TikTok inbox is asked about.</summary>
    public static readonly TimeSpan InboxLook = TimeSpan.FromHours(1);

    /// <summary>
    /// TikTok's refusal of a direct post from an app it has not audited to a public account. Such a post goes to the
    /// inbox as a draft instead (the direct scopes include <c>video.upload</c>), so posting works before the audit and
    /// goes out directly once it passes.
    /// </summary>
    public const string UnauditedRefusal = "unaudited_client_can_only_post_to_private_accounts";

    /// <summary>Public when the account may post publicly; TikTok keeps an unaudited app's posts to SELF_ONLY.</summary>
    public const string PreferredPrivacy = "PUBLIC_TO_EVERYONE";

    public static async Task StepAsync(ITikTokApi api, ISocialMediaStore store, SocialSettings settings, SocialPost post,
        SocialPostTarget t, SocialConnection c, string token, DateTime now, CancellationToken ct)
    {
        if (t.Status == SocialTargetStatus.InInbox)
        {
            await LookAtDraftAsync(api, t, c, token, now, ct);
            return;
        }

        if (t.Status == SocialTargetStatus.Pending)
        {
            var video = post.Media.FirstOrDefault(m => m.IsVideo);
            if (video is null)
            {
                t.Failed("TikTok takes one video, and this post has none.", now);
                return;
            }

            string? privacy = null;
            if (settings.TikTokDirectPost)
            {
                var options = await api.GetPrivacyOptionsAsync(token, ct);
                if (options.IsFailure)
                {
                    FailOrRetry(t, options.Error, now);
                    return;
                }
                privacy = options.Value.Contains(PreferredPrivacy) ? PreferredPrivacy
                    : options.Value.FirstOrDefault() ?? "SELF_ONLY";
            }

            var init = await api.InitAsync(token, new TikTokInit(settings.TikTokDirectPost, video.Bytes,
                settings.TikTokDirectPost ? post.Caption : null, privacy), ct);
            if (init.IsFailure && settings.TikTokDirectPost && init.Error.Message.Contains(UnauditedRefusal, StringComparison.Ordinal))
                init = await api.InitAsync(token, new TikTokInit(false, video.Bytes), ct);
            if (init.IsFailure)
            {
                FailOrRetry(t, init.Error, now);
                return;
            }

            await using var file = await store.OpenReadAsync(video.Key, ct);
            if (file is null)
            {
                t.Failed("The video is no longer in storage. Upload it again in a new post.", now);
                return;
            }
            var sent = await api.UploadAsync(init.Value.UploadUrl, file, video.Bytes, video.ContentType, ct);
            if (sent.IsFailure)
            {
                t.Failed($"The upload to TikTok was cut off ({sent.Error.Message}). If nothing arrived in TikTok, press Retry.", now);
                return;
            }
            t.Processing(init.Value.PublishId, null, now + Look);
            return;
        }

        if (t.Attempts > MaxLooks)
        {
            t.Failed("TikTok took too long to take the video in. Check the TikTok app before pressing Retry.", now);
            return;
        }

        var status = await api.GetStatusAsync(token, t.WorkId ?? string.Empty, ct);
        if (status.IsFailure)
        {
            if (status.Error.Type == ErrorType.Network)
                t.Processing(t.WorkId ?? string.Empty, null, now + Look);
            else
                t.Failed(status.Error.Message, now);
            return;
        }
        switch (status.Value.Status)
        {
            case "SEND_TO_USER_INBOX":
                t.SentToInbox(now, now + InboxLook);
                return;
            case "PUBLISH_COMPLETE":
                var id = status.Value.PostId;
                t.Published(id, id is null ? null : $"https://www.tiktok.com/@{c.Handle}/video/{id}", now);
                return;
            case "FAILED":
                t.Failed($"TikTok didn't take the video ({status.Value.FailReason ?? "no reason given"}).", now);
                return;
            default:
                t.Processing(t.WorkId ?? string.Empty, null, now + Look);
                return;
        }
    }

    /// <summary>A draft in the inbox: Published once someone has posted it in the TikTok app, else asked again later.</summary>
    private static async Task LookAtDraftAsync(
        ITikTokApi api, SocialPostTarget t, SocialConnection c, string token, DateTime now, CancellationToken ct)
    {
        var status = await api.GetStatusAsync(token, t.WorkId ?? string.Empty, ct);
        if (status.IsSuccess && status.Value.Status == "PUBLISH_COMPLETE")
        {
            var id = status.Value.PostId;
            t.Published(id, id is null ? null : $"https://www.tiktok.com/@{c.Handle}/video/{id}", now);
            return;
        }
        // Still waiting (or TikTok did not say): it stays in the inbox, and is asked about again.
        t.LookAgainAt(now + InboxLook);
    }

    private static void FailOrRetry(SocialPostTarget t, Error error, DateTime now) =>
        t.Failed(error.Message, now, error.Type == ErrorType.Network ? now.AddMinutes(2 * t.Attempts) : null);
}
