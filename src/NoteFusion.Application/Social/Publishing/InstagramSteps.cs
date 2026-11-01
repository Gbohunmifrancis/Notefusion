using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Social.Publishing;

/// <summary>
/// Instagram's publishing, one step a call: a container for the photo or the Reel (or one per carousel item, then the
/// carousel's), looked at until Instagram has taken the media in (<c>FINISHED</c>), then published and its link read.
/// Publishing a container twice cannot post twice (a published container answers <c>PUBLISHED</c>), so an
/// unanswered publish is looked at again rather than failed. An unreachable Instagram before any container exists is
/// tried again (up to three tries); anything Instagram refuses fails, in its words, for a person to look at.
/// </summary>
public static class InstagramSteps
{
    /// <summary>Looks at a container before giving up (30 s apart, so about half an hour).</summary>
    public const int MaxLooks = 60;

    public static readonly TimeSpan ImageLook = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan VideoLook = TimeSpan.FromSeconds(30);

    public static async Task StepAsync(IInstagramApi api, SocialPost post, SocialPostTarget t, SocialConnection c,
        string token, DateTime now, CancellationToken ct)
    {
        var media = post.Media;
        var look = media.Any(m => m.IsVideo) ? VideoLook : ImageLook;
        var caption = string.IsNullOrWhiteSpace(post.Caption) ? null : post.Caption;

        if (t.Status == Core.Enums.SocialTargetStatus.Pending)
        {
            if (media.Count == 1)
            {
                var m = media[0];
                var made = await api.CreateContainerAsync(token, c.AccountId,
                    m.IsVideo ? new InstagramContainer(VideoUrl: m.Url, Caption: caption)
                              : new InstagramContainer(ImageUrl: m.Url, Caption: caption), ct);
                if (made.IsFailure)
                    FailOrRetry(t, made.Error, now);
                else
                    t.Processing(made.Value, null, now + look);
                return;
            }

            var children = new List<string>();
            foreach (var m in media)
            {
                var item = await api.CreateContainerAsync(token, c.AccountId,
                    m.IsVideo ? new InstagramContainer(VideoUrl: m.Url, CarouselItem: true)
                              : new InstagramContainer(ImageUrl: m.Url, CarouselItem: true), ct);
                if (item.IsFailure)
                {
                    // Containers left unpublished expire by themselves within a day: nothing to clear up.
                    FailOrRetry(t, item.Error, now);
                    return;
                }
                children.Add(item.Value);
            }
            t.Processing(string.Empty, string.Join(',', children), now + look);
            return;
        }

        if (t.Attempts > MaxLooks)
        {
            t.Failed("Instagram took too long to take the media in. Press Retry, or try a smaller file.", now);
            return;
        }

        if (string.IsNullOrEmpty(t.WorkId))
        {
            // A carousel: every item must be FINISHED before the carousel's own container can be made.
            var ids = (t.ChildIds ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
            var waiting = false;
            foreach (var id in ids)
            {
                var status = await api.GetContainerStatusAsync(token, id, ct);
                if (status.IsFailure)
                {
                    LookAgain(t, status.Error, now, look);
                    return;
                }
                if (status.Value is "ERROR" or "EXPIRED")
                {
                    t.Failed($"Instagram couldn't take one of the files in ({status.Value}). Check its size and format.", now);
                    return;
                }
                waiting |= status.Value != "FINISHED";
            }
            if (waiting)
            {
                t.Processing(string.Empty, t.ChildIds, now + look);
                return;
            }
            var carousel = await api.CreateContainerAsync(token, c.AccountId,
                new InstagramContainer(Caption: caption, Children: ids), ct);
            if (carousel.IsFailure)
                LookAgain(t, carousel.Error, now, ImageLook);
            else
                t.Processing(carousel.Value, t.ChildIds, now + ImageLook);
            return;
        }

        var state = await api.GetContainerStatusAsync(token, t.WorkId, ct);
        if (state.IsFailure)
        {
            LookAgain(t, state.Error, now, look);
            return;
        }
        switch (state.Value)
        {
            case "FINISHED":
                var published = await api.PublishAsync(token, c.AccountId, t.WorkId, ct);
                if (published.IsFailure)
                {
                    LookAgain(t, published.Error, now, ImageLook);
                    return;
                }
                var link = await api.GetPermalinkAsync(token, published.Value, ct);
                t.Published(published.Value, link.IsSuccess ? link.Value : null, now);
                return;
            case "PUBLISHED":
                t.Published(null, null, now);
                return;
            case "ERROR":
            case "EXPIRED":
                t.Failed($"Instagram couldn't process the media ({state.Value}). Check its size and format, then press Retry.", now);
                return;
            default:
                t.Processing(t.WorkId, t.ChildIds, now + look);
                return;
        }
    }

    /// <summary>Unreached (nothing made): tried again in 2, then 4 minutes; refused: failed in Instagram's words.</summary>
    private static void FailOrRetry(SocialPostTarget t, Error error, DateTime now) =>
        t.Failed(error.Message, now, error.Type == ErrorType.Network ? now.AddMinutes(2 * t.Attempts) : null);

    /// <summary>While processing, an unanswered look is looked at again; a refusal fails it.</summary>
    private static void LookAgain(SocialPostTarget t, Error error, DateTime now, TimeSpan look)
    {
        if (error.Type == ErrorType.Network)
            t.Processing(t.WorkId ?? string.Empty, t.ChildIds, now + look);
        else
            t.Failed(error.Message, now);
    }
}
