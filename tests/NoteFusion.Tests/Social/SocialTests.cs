using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Commands;
using NoteFusion.Application.Social.Publishing;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Infrastructure.Social;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using Xunit;

namespace NoteFusion.Tests.Social;

/// <summary>The console's scheduled posts: tokens kept encrypted, the sign-in's state, the scheduling rules, and each
/// platform's publishing steps against stand-ins for Instagram and TikTok.</summary>
public sealed class SocialTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);

    private static readonly SocialSettings Settings = new()
    {
        InstagramAppId = "123", InstagramAppSecret = "ig-secret", TikTokClientKey = "tt-key", TikTokClientSecret = "tt-secret",
    };

    // ── Tokens and the sign-in's state ─────────────────────────────────────────

    [Fact]
    public void Tokens_are_kept_encrypted_and_read_back_only_under_the_same_signing_key()
    {
        using var h = new TestHarness(Now);
        var cipher = new AesSocialTokenCipher(h.Keys);
        var stored = cipher.Protect("IGQVJ-secret-token");
        Assert.DoesNotContain("secret", stored);
        Assert.NotEqual(stored, cipher.Protect("IGQVJ-secret-token")); // a fresh nonce each time
        Assert.Equal("IGQVJ-secret-token", cipher.Unprotect(stored));

        var tampered = stored[..^2] + (stored[^2] == 'A' ? "BA" : "AA");
        Assert.Null(cipher.Unprotect(tampered));
        Assert.Null(cipher.Unprotect("plain-token"));
        using var otherKey = new RsaKeyProvider(new JwtSettings());
        Assert.Null(new AesSocialTokenCipher(otherKey).Unprotect(stored));
    }

    [Fact]
    public void A_sign_in_state_names_its_admin_and_platform_is_good_once_and_expires()
    {
        using var h = new TestHarness(Now);
        var states = new HmacSocialOAuthState(h.Keys, h.Clock);
        var admin = Guid.NewGuid();

        var state = states.Create(SocialPlatform.TikTok, admin);
        Assert.Equal((SocialPlatform.TikTok, admin), states.Take(state));
        Assert.Null(states.Take(state)); // once

        var forged = states.Create(SocialPlatform.Instagram, admin).Replace(".1.", ".2.");
        Assert.Null(states.Take(forged.Replace($".{admin:N}.", $".{Guid.NewGuid():N}.")));

        var late = states.Create(SocialPlatform.Instagram, admin);
        h.Clock.UtcNow += HmacSocialOAuthState.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Null(states.Take(late));
        Assert.Null(states.Take(null));
        Assert.Null(states.Take("not.a.state"));
    }

    [Fact]
    public void Tiktok_chunks_are_five_to_sixty_four_megabytes_with_the_remainder_on_the_last()
    {
        Assert.Equal((3_000_000L, 1), TikTokApiClient.Chunks(3_000_000));
        Assert.Equal((8_000_000L, 1), TikTokApiClient.Chunks(8_000_000));
        var (size, count) = TikTokApiClient.Chunks(95L * 1024 * 1024);
        Assert.Equal(TikTokApiClient.ChunkBytes, size);
        Assert.Equal(9, count); // 9 × 10 MB, the last carrying the 5 MB over
    }

    // ── Connecting ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Connecting_keeps_the_account_with_its_tokens_encrypted_and_writes_the_audit_trail()
    {
        using var h = new TestHarness(Now);
        var admin = AddAdmin(h);
        var states = new HmacSocialOAuthState(h.Keys, h.Clock);
        var cipher = new AesSocialTokenCipher(h.Keys);
        var tiktok = new FakeTikTok();
        var handler = new CompleteSocialConnectCommandHandler(h.Db, Settings, states, cipher, new FakeInstagram(h.Clock),
            tiktok, h.ClientIp, h.Clock);

        var done = await handler.Handle(new CompleteSocialConnectCommand("tiktok", "the-code",
            states.Create(SocialPlatform.TikTok, admin.Id), null), default);

        Assert.True(done.IsSuccess);
        var row = await h.Db.SocialConnections.SingleAsync();
        Assert.Equal(("open-1", "NoteFusion"), (row.AccountId, row.Handle));
        Assert.Equal("tt-access-1", cipher.Unprotect(row.AccessTokenCipher));
        Assert.Equal("tt-refresh-1", cipher.Unprotect(row.RefreshTokenCipher!));
        Assert.Contains(h.Db.AdminAuditLogs, a => a.Action == AdminAuditAction.ConnectSocialAccount && a.ActorUserId == admin.Id);

        // The same state again, or another platform's, is refused.
        var again = await handler.Handle(new CompleteSocialConnectCommand("instagram", "x",
            states.Create(SocialPlatform.TikTok, admin.Id), null), default);
        Assert.Equal(SocialErrors.ConnectExpired, again.Error);
    }

    // ── Scheduling ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_post_is_refused_until_its_platforms_media_caption_and_time_fit()
    {
        using var h = new TestHarness(Now);
        var admin = AddAdmin(h);
        var store = new FakeStore();
        var photo = store.Add("image");
        var video = store.Add("video");
        Connect(h, SocialPlatform.Instagram);

        Task<Result<SocialPostDto>> Schedule(string caption, string[] media, string[] platforms, DateTime? at = null) =>
            new ScheduleSocialPostCommandHandler(h.Db, store, h.AuditAs(admin), Caller(admin), h.Clock)
                .Handle(new ScheduleSocialPostCommand(caption, media, platforms, at), default);

        Assert.Equal(SocialErrors.NoPlatform, (await Schedule("Hi", [photo], [])).Error);
        Assert.Equal(SocialErrors.PlatformUnknown, (await Schedule("Hi", [photo], ["myspace"])).Error);
        Assert.Equal("SOCIAL_NOT_CONNECTED", (await Schedule("Hi", [photo], ["tiktok"])).Error.Code);
        Assert.Equal(SocialErrors.NoMedia, (await Schedule("Hi", [], ["instagram"])).Error);
        Assert.Equal(SocialErrors.MediaUnknown, (await Schedule("Hi", ["social/nope.jpg"], ["instagram"])).Error);
        Assert.Equal(SocialErrors.CaptionTooLong, (await Schedule(new string('a', 2201), [photo], ["instagram"])).Error);
        Assert.Equal(SocialErrors.TooManyHashtags,
            (await Schedule(string.Join(' ', Enumerable.Range(0, 31).Select(i => $"#tag{i}")), [photo], ["instagram"])).Error);
        Assert.Equal(SocialErrors.TimeInPast, (await Schedule("Hi", [photo], ["instagram"], Now.AddMinutes(-10))).Error);
        Assert.Equal(SocialErrors.TimeTooFar, (await Schedule("Hi", [photo], ["instagram"], Now.AddDays(61))).Error);

        Connect(h, SocialPlatform.TikTok);
        Assert.Equal(SocialErrors.TikTokOneVideo, (await Schedule("Hi", [photo], ["tiktok"])).Error);
        Assert.Equal(SocialErrors.TikTokOneVideo, (await Schedule("Hi", [video, photo], ["tiktok", "instagram"])).Error);

        var ok = await Schedule("Sing it in solfa #tonicsolfa", [video], ["instagram", "tiktok", "instagram"], Now.AddHours(3));
        Assert.True(ok.IsSuccess);
        Assert.Equal(["Instagram", "TikTok"], ok.Value.Targets.Select(t => t.Platform));
        Assert.All(ok.Value.Targets, t => Assert.Equal("Pending", t.Status));
        Assert.Contains(h.Db.AdminAuditLogs, a => a.Action == AdminAuditAction.ScheduleSocialPost);
    }

    // ── Publishing: Instagram ──────────────────────────────────────────────────

    [Fact]
    public async Task An_instagram_photo_waits_for_its_time_then_is_published_with_its_link()
    {
        using var h = new TestHarness(Now);
        var ig = new FakeInstagram(h.Clock);
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now.AddHours(1));

        await Run(h, ig, new FakeTikTok(), store);
        Assert.Empty(ig.Containers); // not due

        h.Clock.UtcNow += TimeSpan.FromHours(1);
        await Run(h, ig, new FakeTikTok(), store);
        var target = Target(h, post);
        Assert.Equal(SocialTargetStatus.Processing, target.Status);
        Assert.Equal("Sing along", ig.Containers.Single().Caption);

        h.Clock.UtcNow += InstagramSteps.ImageLook;
        await Run(h, ig, new FakeTikTok(), store);
        target = Target(h, post);
        Assert.Equal(SocialTargetStatus.Published, target.Status);
        Assert.Equal("https://www.instagram.com/p/media-1/", target.Permalink);
        Assert.Single(ig.Published);
    }

    [Fact]
    public async Task An_instagram_carousel_makes_its_items_then_the_carousel_and_publishes_once()
    {
        using var h = new TestHarness(Now);
        var ig = new FakeInstagram(h.Clock) { InProgressLooks = 1 };
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.Instagram], ["image", "video", "image"], Now);

        for (var i = 0; i < 6 && Target(h, post).Status != SocialTargetStatus.Published; i++)
        {
            await Run(h, ig, new FakeTikTok(), store);
            h.Clock.UtcNow += InstagramSteps.VideoLook;
        }

        Assert.Equal(SocialTargetStatus.Published, Target(h, post).Status);
        Assert.Equal(3, ig.Containers.Count(c => c.CarouselItem));
        var carousel = ig.Containers.Single(c => c.Children is not null);
        Assert.Equal(3, carousel.Children!.Count);
        Assert.Equal("Sing along", carousel.Caption);
        Assert.Single(ig.Published);
    }

    [Fact]
    public async Task An_unreachable_instagram_is_tried_three_times_then_failed_and_a_lost_publish_answer_never_posts_twice()
    {
        using var h = new TestHarness(Now);
        var ig = new FakeInstagram(h.Clock) { Unreachable = true };
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now);

        for (var i = 0; i < 4; i++)
        {
            await Run(h, ig, new FakeTikTok(), store);
            h.Clock.UtcNow += TimeSpan.FromMinutes(10);
        }
        var target = Target(h, post);
        Assert.Equal(SocialTargetStatus.Failed, target.Status);
        Assert.Equal(SocialPostTarget.MaxAttempts, target.Attempts);

        // A publish whose answer is lost: the next look finds the container PUBLISHED, and nothing posts again.
        var second = AddPost(h, store, [SocialPlatform.Instagram], ["image"], h.Clock.UtcNow);
        var ig2 = new FakeInstagram(h.Clock) { LosePublishAnswer = true };
        for (var i = 0; i < 4; i++)
        {
            await Run(h, ig2, new FakeTikTok(), store);
            h.Clock.UtcNow += InstagramSteps.ImageLook;
        }
        Assert.Equal(SocialTargetStatus.Published, Target(h, second).Status);
        Assert.Single(ig2.Published);
    }

    // ── Publishing: TikTok ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_tiktok_video_is_uploaded_to_the_inbox_and_settles_there()
    {
        using var h = new TestHarness(Now);
        var tiktok = new FakeTikTok();
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.TikTok], ["video"], Now);

        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Equal(SocialTargetStatus.Processing, Target(h, post).Status);
        Assert.False(tiktok.Inits.Single().DirectPost);
        Assert.Equal(store.Bytes, tiktok.Uploaded);

        tiktok.Status = "SEND_TO_USER_INBOX";
        h.Clock.UtcNow += TikTokSteps.Look;
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Equal(SocialTargetStatus.InInbox, Target(h, post).Status);
    }

    [Fact]
    public async Task A_draft_in_the_tiktok_inbox_is_asked_after_until_it_is_posted_and_its_files_go_three_hours_on()
    {
        using var h = new TestHarness(Now);
        var tiktok = new FakeTikTok();
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.TikTok], ["video"], Now);
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        tiktok.Status = "SEND_TO_USER_INBOX";
        h.Clock.UtcNow += TikTokSteps.Look;
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        var looks = tiktok.StatusLooks;

        // Not asked again before the hour, and still waiting when it is.
        h.Clock.UtcNow += TimeSpan.FromMinutes(30);
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Equal(looks, tiktok.StatusLooks);
        h.Clock.UtcNow += TikTokSteps.InboxLook;
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Equal(looks + 1, tiktok.StatusLooks);
        Assert.Equal(SocialTargetStatus.InInbox, Target(h, post).Status);

        // Someone posts it in the app: it is Published, and its files go three hours later, not before.
        tiktok.Status = "PUBLISH_COMPLETE";
        h.Clock.UtcNow += TikTokSteps.InboxLook;
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Equal("https://www.tiktok.com/@NoteFusion/video/7001", Target(h, post).Permalink);
        h.Clock.UtcNow += PublishDueSocialPostsCommandHandler.KeepAfterPosted - TimeSpan.FromMinutes(1);
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Empty(store.Deleted);
        h.Clock.UtcNow += TimeSpan.FromMinutes(2);
        await Run(h, new FakeInstagram(h.Clock), tiktok, store);
        Assert.Equal(post.Media.Select(m => m.Key), store.Deleted);
    }

    [Fact]
    public async Task A_direct_post_tiktok_refuses_before_its_audit_goes_to_the_inbox_instead()
    {
        using var h = new TestHarness(Now);
        var tiktok = new FakeTikTok { RefuseUnaudited = true };
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.TikTok], ["video"], Now);
        var direct = new SocialSettings { TikTokDirectPost = true, TikTokClientKey = "k", TikTokClientSecret = "s" };

        await Run(h, new FakeInstagram(h.Clock), tiktok, store, direct);

        Assert.Equal([true, false], tiktok.Inits.Select(i => i.DirectPost));
        Assert.Equal(SocialTargetStatus.Processing, Target(h, post).Status);
        Assert.Equal(store.Bytes, tiktok.Uploaded);
    }

    [Fact]
    public async Task Files_are_kept_while_any_platform_has_not_confirmed_and_go_three_hours_after_all_have()
    {
        using var h = new TestHarness(Now);
        var store = new FakeStore();
        var posted = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now);
        var refused = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now);
        var half = AddPost(h, store, [SocialPlatform.Instagram, SocialPlatform.TikTok], ["video"], Now);
        foreach (var p in h.Db.SocialPosts.Include(p => p.Targets).ToList())
            foreach (var t in p.Targets)
            {
                // A failed copy is not posted, nor one still in the TikTok inbox: their posts keep their files until they sit idle.
                if (p.Id == refused.Id)
                    t.Failed("Instagram refused: the image is too small.", Now);
                else if (t.Platform == SocialPlatform.TikTok)
                    t.SentToInbox(Now, Now.AddDays(40));
                else
                    t.Published("media-1", null, Now);
            }
        h.Db.SaveChanges();
        h.Clock.UtcNow += PublishDueSocialPostsCommandHandler.KeepAfterPosted + TimeSpan.FromMinutes(1);
        await Run(h, new FakeInstagram(h.Clock), new FakeTikTok(), store);

        Assert.Equal(posted.Media.Select(m => m.Key), store.Deleted);
    }

    [Fact]
    public async Task Posted_posts_and_idle_ones_are_cleared_off_the_page_with_their_files_and_deleted_later()
    {
        using var h = new TestHarness(Now);
        var store = new FakeStore();
        var posted = AddPost(h, store, [SocialPlatform.TikTok], ["video"], Now);
        var inbox = AddPost(h, store, [SocialPlatform.TikTok], ["video"], Now);
        var failed = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now);
        var later = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now.AddDays(5)); // scheduled ahead: never cleared
        var ready = SocialPost.Ready("Ready one", [store.Find(store.Add("video"))!], Guid.NewGuid(), Now);
        h.Db.SocialPosts.Add(ready);
        foreach (var p in h.Db.SocialPosts.Include(p => p.Targets).ToList())
            foreach (var t in p.Targets)
            {
                if (p.Id == posted.Id)
                    t.Published("7001", "https://www.tiktok.com/@NoteFusion/video/7001", Now);
                else if (p.Id == inbox.Id)
                    t.SentToInbox(Now, Now.AddHours(1));
                else if (p.Id == failed.Id)
                    t.Failed("Instagram refused it.", Now);
            }
        h.Db.SaveChanges();
        IReadOnlyList<Guid> OnPage() => new GetSocialOverviewQueryHandler(h.Db, Settings).Handle(new GetSocialOverviewQuery(), default)
            .Result.Value.Posts.Select(p => p.Id).ToList();

        // Posted: off the page three hours after TikTok confirmed it, its file deleted.
        h.Clock.UtcNow = Now + PublishDueSocialPostsCommandHandler.KeepAfterPosted + TimeSpan.FromMinutes(1);
        await Run(h, new FakeInstagram(h.Clock), new FakeTikTok { Status = "SEND_TO_USER_INBOX" }, store);
        Assert.DoesNotContain(posted.Id, OnPage());
        Assert.Equal(posted.Media.Select(m => m.Key), store.Deleted);
        Assert.Contains(inbox.Id, OnPage());

        // Idle for 48 hours: the inbox draft, the failed post and the ready video nobody sent; the scheduled one stays.
        h.Clock.UtcNow = Now.AddHours(Settings.IdlePostHours).AddMinutes(1);
        await Run(h, new FakeInstagram(h.Clock), new FakeTikTok { Status = "SEND_TO_USER_INBOX" }, store);
        Assert.Equal([later.Id], OnPage());
        Assert.Equal(4, store.Deleted.Count);
        Assert.Equal(0, await AdminAttentionRules.SocialReadyAsync(h.Db, h.Clock.UtcNow, default));

        // Their rows still count for the scheduled videos' caps and caption memory, then go for good.
        Assert.Equal(5, h.Db.SocialPosts.Count());
        h.Clock.UtcNow += PublishDueSocialPostsCommandHandler.KeepRemoved + TimeSpan.FromHours(1);
        await Run(h, new FakeInstagram(h.Clock), new FakeTikTok(), store);
        h.Db.ChangeTracker.Clear();
        Assert.Equal([later.Id], h.Db.SocialPosts.Select(p => p.Id).ToList());
    }

    [Fact]
    public async Task A_direct_tiktok_post_goes_public_when_allowed_and_links_the_video()
    {
        using var h = new TestHarness(Now);
        var tiktok = new FakeTikTok { Privacy = ["SELF_ONLY", "PUBLIC_TO_EVERYONE"], Status = "PUBLISH_COMPLETE" };
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.TikTok], ["video"], Now);
        var direct = new SocialSettings { TikTokDirectPost = true, TikTokClientKey = "k", TikTokClientSecret = "s" };

        await Run(h, new FakeInstagram(h.Clock), tiktok, store, direct);
        h.Clock.UtcNow += TikTokSteps.Look;
        await Run(h, new FakeInstagram(h.Clock), tiktok, store, direct);

        Assert.Equal(("PUBLIC_TO_EVERYONE", "Sing along"), (tiktok.Inits.Single().Privacy, tiktok.Inits.Single().Title));
        var target = Target(h, post);
        Assert.Equal(SocialTargetStatus.Published, target.Status);
        Assert.Equal("https://www.tiktok.com/@NoteFusion/video/7001", target.Permalink);
    }

    [Fact]
    public async Task A_tiktok_token_in_its_last_hour_is_refreshed_and_the_new_one_kept()
    {
        using var h = new TestHarness(Now);
        var cipher = new AesSocialTokenCipher(h.Keys);
        Connect(h, SocialPlatform.TikTok, expires: Now.AddMinutes(30));
        var tiktok = new FakeTikTok();

        await Run(h, new FakeInstagram(h.Clock), tiktok, new FakeStore());

        var row = await h.Db.SocialConnections.SingleAsync();
        Assert.Equal("tt-access-2", cipher.Unprotect(row.AccessTokenCipher));
        Assert.Equal("tt-refresh-2", cipher.Unprotect(row.RefreshTokenCipher!));
        Assert.Equal(Now.AddDays(1), row.AccessExpiresAtUtc);
    }

    // ── Cancel and retry ───────────────────────────────────────────────────────

    [Fact]
    public async Task Cancelling_stops_what_has_not_gone_and_deletes_its_files_and_retry_starts_a_failed_copy_again()
    {
        using var h = new TestHarness(Now);
        var admin = AddAdmin(h);
        var store = new FakeStore();
        var post = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now.AddDays(1));

        var cancelled = await new CancelSocialPostCommandHandler(h.Db, store, h.AuditAs(admin), h.Clock)
            .Handle(new CancelSocialPostCommand(post.Id), default);
        Assert.Equal("Cancelled", cancelled.Value.Targets.Single().Status);
        Assert.Equal(post.Media.Select(m => m.Key), store.Deleted);
        Assert.Equal(SocialErrors.NothingToCancel,
            (await new CancelSocialPostCommandHandler(h.Db, store, h.AuditAs(admin), h.Clock)
                .Handle(new CancelSocialPostCommand(post.Id), default)).Error);

        var failed = AddPost(h, store, [SocialPlatform.Instagram], ["image"], Now);
        await Run(h, new FakeInstagram(h.Clock) { Refuse = true }, new FakeTikTok(), store);
        Assert.Equal(SocialTargetStatus.Failed, Target(h, failed).Status);
        var retried = await new RetrySocialPostCommandHandler(h.Db, h.AuditAs(admin)).Handle(new RetrySocialPostCommand(failed.Id), default);
        Assert.Equal("Pending", retried.Value.Targets.Single().Status);
        Assert.Contains(h.Db.AdminAuditLogs, a => a.Action == AdminAuditAction.RetrySocialPost);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static User AddAdmin(TestHarness h)
    {
        var admin = User.CreateAdmin("Ada Admin", "ada@notefusion.studio", "hash", Now);
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        return admin;
    }

    private static StubCurrentUser Caller(User admin) => new(admin.Id, UserRole.Admin, admin.Email, admin.FullName);

    // ── The scheduled video run's door ─────────────────────────────────────────

    private static CreateAutomaticTikTokDraftCommandHandler Automation(TestHarness h, FakeStore store, SocialSettings? settings = null) =>
        new(h.Db, store, settings ?? Settings, h.Clock);

    private static CreateAutomaticTikTokDraftCommand Video(string caption = "Hum it, read it. #tonicsolfa", string type = "video/mp4") =>
        new(new MemoryStream(new byte[1000]), type, 1000, caption);

    [Fact]
    public async Task An_automatic_video_becomes_a_tiktok_draft_on_behalf_of_whoever_connected_tiktok()
    {
        using var h = new TestHarness(Now);
        Connect(h, SocialPlatform.TikTok);
        Connect(h, SocialPlatform.Instagram);
        var store = new FakeStore();

        var made = await Automation(h, store).Handle(Video(), default);

        Assert.True(made.IsSuccess, made.IsFailure ? made.Error.Message : "");
        Assert.True(made.Value.Automatic);
        var post = h.Db.SocialPosts.Include(p => p.Targets).Single();
        Assert.True(post.Automatic);
        Assert.Equal(SocialPlatform.TikTok, post.Targets.Single().Platform);
        Assert.Equal(Now, post.ScheduledAtUtc);
        Assert.Equal(h.Db.SocialConnections.Single(c => c.Platform == SocialPlatform.TikTok).ConnectedByUserId, post.CreatedByUserId);
        Assert.Equal("Hum it, read it. #tonicsolfa", post.Caption);
    }

    [Fact]
    public async Task Automatic_videos_wait_as_ready_when_tiktok_cannot_take_them_and_stop_while_posting_is_off()
    {
        using var h = new TestHarness(Now);
        var store = new FakeStore();
        Assert.Equal("SOCIAL_NOT_CONNECTED", (await Automation(h, store).Handle(Video(), default)).Error.Code);

        // Only Instagram connected: kept Ready, never posted there by itself.
        Connect(h, SocialPlatform.Instagram);
        var ready = await Automation(h, store).Handle(Video(), default);
        Assert.True(ready.Value.Ready);
        Assert.Empty(ready.Value.Targets);

        // TikTok set to post directly: the video goes to TikTok, to be posted outright.
        Connect(h, SocialPlatform.TikTok);
        var direct = new SocialSettings { TikTokClientKey = "k", TikTokClientSecret = "s", TikTokDirectPost = true };
        var posted = (await Automation(h, store, direct).Handle(Video(), default)).Value;
        Assert.False(posted.Ready);
        Assert.Equal("TikTok", posted.Targets.Single().Platform);

        var off = new SocialSettings { TikTokClientKey = "k", TikTokClientSecret = "s", Enabled = false };
        Assert.Equal("SOCIAL_AUTOMATION_OFF", (await Automation(h, store, off).Handle(Video(), default)).Error.Code);
        Assert.Equal("SOCIAL_AUTOMATION_VIDEO_ONLY", (await Automation(h, store).Handle(Video(type: "image/jpeg"), default)).Error.Code);
        Assert.Equal("SOCIAL_CAPTION_TOO_LONG", (await Automation(h, store).Handle(Video(new string('a', 2201)), default)).Error.Code);
        Assert.Equal(2, h.Db.SocialPosts.Count());
    }

    [Fact]
    public async Task Five_tiktok_drafts_a_day_then_the_rest_wait_ready_to_send_or_dismiss()
    {
        using var h = new TestHarness(Now);
        var admin = AddAdmin(h);
        Connect(h, SocialPlatform.TikTok);
        Connect(h, SocialPlatform.Instagram);
        var store = new FakeStore();
        for (var i = 0; i < SocialAutomation.TikTokDraftsPerDay; i++)
            Assert.False((await Automation(h, store).Handle(Video(), default)).Value.Ready);

        var sixth = (await Automation(h, store).Handle(Video("#a #b"), default)).Value;
        var seventh = (await Automation(h, store).Handle(Video(), default)).Value;
        Assert.True(sixth.Ready);
        Assert.Equal(SocialAutomation.TikTokDraftsPerDay,
            h.Db.SocialPosts.Include(p => p.Targets).SelectMany(p => p.Targets).Count(t => t.Platform == SocialPlatform.TikTok));

        h.Clock.UtcNow = Now.AddMinutes(30);
        var send = new SendReadySocialPostCommandHandler(h.Db, h.AuditAs(admin), Caller(admin), h.Clock);
        Assert.Equal(SocialErrors.NoPlatform, (await send.Handle(new SendReadySocialPostCommand(sixth.Id, []), default)).Error);
        var sent = await send.Handle(new SendReadySocialPostCommand(sixth.Id, ["Instagram"]), default);
        Assert.False(sent.Value.Ready);
        Assert.Equal("Instagram", sent.Value.Targets.Single().Platform);
        Assert.Equal(Now.AddMinutes(30), sent.Value.ScheduledAtUtc);
        Assert.Equal(SocialErrors.NotReady, (await send.Handle(new SendReadySocialPostCommand(sixth.Id, ["TikTok"]), default)).Error);
        Assert.Contains(h.Db.AdminAuditLogs, a => a.Summary == "Sent a ready video to Instagram now.");

        var dismissed = await new CancelSocialPostCommandHandler(h.Db, store, h.AuditAs(admin), h.Clock)
            .Handle(new CancelSocialPostCommand(seventh.Id), default);
        Assert.False(dismissed.Value.Ready);
        Assert.NotNull(dismissed.Value.CancelledAtUtc);
        Assert.Contains(seventh.Media.Single().Key, store.Deleted);

        // A day on, TikTok takes drafts again.
        h.Clock.UtcNow = Now.AddHours(24).AddMinutes(31);
        Assert.False((await Automation(h, store).Handle(Video(), default)).Value.Ready);
    }

    [Fact]
    public async Task Automatic_drafts_stop_at_the_daily_cap_and_start_again_a_day_later()
    {
        using var h = new TestHarness(Now);
        Connect(h, SocialPlatform.TikTok);
        var store = new FakeStore();
        for (var i = 0; i < SocialAutomation.DailyCap; i++)
            Assert.True((await Automation(h, store).Handle(Video(), default)).IsSuccess);

        var refused = await Automation(h, store).Handle(Video(), default);
        Assert.Equal("SOCIAL_AUTOMATION_DAILY_CAP", refused.Error.Code);

        h.Clock.UtcNow = Now.AddHours(24).AddMinutes(1);
        Assert.True((await Automation(h, store).Handle(Video(), default)).IsSuccess);
    }

    [Fact]
    public async Task The_recent_captions_are_the_newest_posts_first_and_trimmed()
    {
        using var h = new TestHarness(Now);
        Connect(h, SocialPlatform.TikTok);
        var store = new FakeStore();
        await Automation(h, store).Handle(Video("first"), default);
        h.Clock.UtcNow = Now.AddHours(5);
        await Automation(h, store).Handle(Video(new string('b', 900)), default);

        var recent = await new GetRecentSocialCaptionsQueryHandler(h.Db).Handle(new GetRecentSocialCaptionsQuery(), default);

        Assert.Equal(2, recent.Value.Captions.Count);
        Assert.Equal(SocialAutomation.RecentCaptionLength, recent.Value.Captions[0].Length);
        Assert.Equal("first", recent.Value.Captions[1]);
    }

    [Fact]
    public void The_automation_key_must_match_exactly_and_be_long()
    {
        var key = new string('k', 40);
        Assert.True(NoteFusion.Api.Controllers.SocialAutomationController.KeyMatches(key, key));
        Assert.False(NoteFusion.Api.Controllers.SocialAutomationController.KeyMatches(key + "x", key));
        Assert.False(NoteFusion.Api.Controllers.SocialAutomationController.KeyMatches("", key));
        Assert.False(new SocialSettings { AutomationKey = "short" }.AutomationReady);
        Assert.True(new SocialSettings { AutomationKey = key }.AutomationReady);
    }

    private static void Connect(TestHarness h, SocialPlatform platform, DateTime? expires = null)
    {
        var cipher = new AesSocialTokenCipher(h.Keys);
        var tiktok = platform == SocialPlatform.TikTok;
        h.Db.SocialConnections.Add(SocialConnection.Connect(platform, tiktok ? "open-1" : "17841", "NoteFusion",
            cipher.Protect(tiktok ? "tt-access-1" : "ig-access-1"), expires ?? Now.AddDays(50),
            tiktok ? cipher.Protect("tt-refresh-1") : null, tiktok ? Now.AddDays(300) : null, "scopes", Guid.NewGuid(), Now));
        h.Db.SaveChanges();
    }

    private static SocialPost AddPost(TestHarness h, FakeStore store, SocialPlatform[] platforms, string[] kinds, DateTime at)
    {
        foreach (var p in platforms.Where(p => !h.Db.SocialConnections.Any(c => c.Platform == p)))
            Connect(h, p);
        var media = kinds.Select(k => store.Find(store.Add(k))!).ToList();
        var post = SocialPost.Schedule("Sing along", media, platforms, at, Guid.NewGuid(), h.Clock.UtcNow);
        h.Db.SocialPosts.Add(post);
        h.Db.SaveChanges();
        return post;
    }

    private static SocialPostTarget Target(TestHarness h, SocialPost post)
    {
        h.Db.ChangeTracker.Clear();
        return h.Db.SocialPosts.Include(p => p.Targets).Single(p => p.Id == post.Id).Targets.Single();
    }

    private static Task<SocialRunResult> Run(TestHarness h, FakeInstagram ig, FakeTikTok tiktok, FakeStore store,
        SocialSettings? settings = null) =>
        new PublishDueSocialPostsCommandHandler(h.Db, settings ?? Settings, new AesSocialTokenCipher(h.Keys), ig, tiktok, store,
            h.Clock, NullLogger<PublishDueSocialPostsCommandHandler>.Instance).Handle(new PublishDueSocialPostsCommand(), default);

    private sealed class FakeStore : ISocialMediaStore
    {
        private readonly Dictionary<string, SocialMediaItem> _items = [];
        public long Bytes { get; } = 6_000_000;
        public List<string> Deleted { get; } = [];

        public string Add(string kind)
        {
            var key = $"social/{Guid.NewGuid():N}.{(kind == "video" ? "mp4" : "jpg")}";
            _items[key] = new SocialMediaItem(key, $"https://media.example/{key}", kind,
                kind == "video" ? "video/mp4" : "image/jpeg", Bytes);
            return key;
        }

        public SocialMediaItem? Find(string key) => _items.GetValueOrDefault(key);
        public Task<SocialMediaItem?> FindAsync(string key, CancellationToken ct) => Task.FromResult(Find(key));
        public Task<Result<SocialMediaItem>> SaveAsync(Stream content, string contentType, long bytes, CancellationToken ct)
        {
            var key = $"social/{Guid.NewGuid():N}.mp4";
            _items[key] = new SocialMediaItem(key, $"https://media.example/{key}", "video", contentType, bytes);
            return Task.FromResult<Result<SocialMediaItem>>(_items[key]);
        }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) =>
            Task.FromResult<Stream?>(_items.ContainsKey(key) ? new MemoryStream(new byte[Bytes]) : null);
        public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
        {
            Deleted.AddRange(keys);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeInstagram(FixedClock clock) : IInstagramApi
    {
        public bool Unreachable { get; init; }
        public bool Refuse { get; init; }
        public bool LosePublishAnswer { get; init; }
        public int InProgressLooks { get; init; }
        public List<InstagramContainer> Containers { get; } = [];
        public List<string> Published { get; } = [];
        private readonly Dictionary<string, int> _looks = [];
        private readonly HashSet<string> _published = [];

        public Task<Result<SocialTokenGrant>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) =>
            Task.FromResult<Result<SocialTokenGrant>>(new SocialTokenGrant("ig-access-1", clock.UtcNow.AddDays(60), null, null, "17841", "basic"));
        public Task<Result<SocialProfile>> GetProfileAsync(string accessToken, CancellationToken ct) =>
            Task.FromResult<Result<SocialProfile>>(new SocialProfile("17841", "notefusion"));
        public Task<Result<SocialTokenGrant>> RefreshAsync(string accessToken, CancellationToken ct) =>
            Task.FromResult<Result<SocialTokenGrant>>(new SocialTokenGrant("ig-access-2", clock.UtcNow.AddDays(60), null, null, "", ""));

        public Task<Result<string>> CreateContainerAsync(string accessToken, string accountId, InstagramContainer c, CancellationToken ct)
        {
            if (Unreachable)
                return Task.FromResult<Result<string>>(SocialErrors.Unavailable("Instagram"));
            if (Refuse)
                return Task.FromResult<Result<string>>(SocialErrors.Refused("Instagram", "the image is too small."));
            Containers.Add(c);
            return Task.FromResult<Result<string>>($"container-{Containers.Count}");
        }

        public Task<Result<string>> GetContainerStatusAsync(string accessToken, string containerId, CancellationToken ct)
        {
            if (_published.Contains(containerId))
                return Task.FromResult<Result<string>>("PUBLISHED");
            var looks = _looks[containerId] = _looks.GetValueOrDefault(containerId) + 1;
            return Task.FromResult<Result<string>>(looks > InProgressLooks ? "FINISHED" : "IN_PROGRESS");
        }

        public Task<Result<string>> PublishAsync(string accessToken, string accountId, string containerId, CancellationToken ct)
        {
            _published.Add(containerId);
            Published.Add(containerId);
            return Task.FromResult<Result<string>>(LosePublishAnswer
                ? SocialErrors.Unavailable("Instagram")
                : $"media-{Published.Count}");
        }

        public Task<Result<string?>> GetPermalinkAsync(string accessToken, string mediaId, CancellationToken ct) =>
            Task.FromResult<Result<string?>>($"https://www.instagram.com/p/{mediaId}/");
    }

    private sealed class FakeTikTok : ITikTokApi
    {
        public IReadOnlyList<string> Privacy { get; init; } = ["SELF_ONLY"];
        public string Status { get; set; } = "PROCESSING_UPLOAD";
        public bool RefuseUnaudited { get; init; }
        public int StatusLooks { get; private set; }
        public List<TikTokInit> Inits { get; } = [];
        public long Uploaded { get; private set; }

        public Task<Result<SocialTokenGrant>> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) =>
            Task.FromResult<Result<SocialTokenGrant>>(new SocialTokenGrant("tt-access-1", Now.AddDays(1), "tt-refresh-1", Now.AddDays(365), "open-1", "video.upload"));
        public Task<Result<SocialTokenGrant>> RefreshAsync(string refreshToken, CancellationToken ct) =>
            Task.FromResult<Result<SocialTokenGrant>>(refreshToken == "tt-refresh-1"
                ? new SocialTokenGrant("tt-access-2", Now.AddDays(1), "tt-refresh-2", Now.AddDays(365), "open-1", "video.upload")
                : SocialErrors.Refused("TikTok", "invalid_grant"));
        public Task<Result<SocialProfile>> GetProfileAsync(string accessToken, string openId, CancellationToken ct) =>
            Task.FromResult<Result<SocialProfile>>(new SocialProfile(openId, "NoteFusion"));
        public Task<Result<IReadOnlyList<string>>> GetPrivacyOptionsAsync(string accessToken, CancellationToken ct) =>
            Task.FromResult<Result<IReadOnlyList<string>>>(Result.Success(Privacy));
        public Task<Result<TikTokUpload>> InitAsync(string accessToken, TikTokInit init, CancellationToken ct)
        {
            Inits.Add(init);
            if (RefuseUnaudited && init.DirectPost)
                return Task.FromResult<Result<TikTokUpload>>(SocialErrors.Refused("TikTok",
                    "unaudited_client_can_only_post_to_private_accounts: Please review our integration guidelines."));
            return Task.FromResult<Result<TikTokUpload>>(new TikTokUpload($"pub-{Inits.Count}", "https://upload.example/u"));
        }
        public async Task<Result> UploadAsync(string uploadUrl, Stream video, long bytes, string contentType, CancellationToken ct)
        {
            var buffer = new MemoryStream();
            await video.CopyToAsync(buffer, ct);
            Uploaded = buffer.Length;
            return Result.Success();
        }
        public Task<Result<TikTokStatus>> GetStatusAsync(string accessToken, string publishId, CancellationToken ct)
        {
            StatusLooks++;
            return Task.FromResult<Result<TikTokStatus>>(new TikTokStatus(Status, null, Status == "PUBLISH_COMPLETE" ? "7001" : null));
        }
        public Task RevokeAsync(string accessToken, CancellationToken ct) => Task.CompletedTask;
    }
}
