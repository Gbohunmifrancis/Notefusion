using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Video;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Blog;
using Xunit;

namespace NoteFusion.Tests.Social;

public sealed class SocialVideoSchedulerTests
{
    private static readonly string Key = new('k', 40);
    private static SocialSettings On(int every = 2) => new() { AutomationKey = Key, VideoEveryHours = every };
    private static DateTime At(int day, int hour, int minute = 0) => new(2026, 11, day, hour, minute, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(2, 0, 0, 0)]
    [InlineData(2, 1, 59, 0)]
    [InlineData(2, 7, 30, 6)]
    [InlineData(2, 23, 59, 22)]
    [InlineData(3, 10, 0, 9)]
    [InlineData(24, 17, 0, 0)]
    public void Windows_are_whole_multiples_of_the_hours_from_midnight_utc(int every, int hour, int minute, int startHour)
        => Assert.Equal(At(2, startHour), SocialVideoScheduler.WindowStart(At(2, hour, minute), every));

    [Fact]
    public async Task One_run_a_window_is_started_with_the_video_handed_over()
    {
        var github = new FakeGitHub();
        var clock = new SocialVideoScheduler(On());

        Assert.Equal(SocialVideoTick.Started, await clock.TickAsync(github, At(2, 8, 1), default));
        Assert.Equal(SocialVideoTick.Done, await clock.TickAsync(github, At(2, 9, 59), default));
        Assert.Equal(SocialVideoTick.Started, await clock.TickAsync(github, At(2, 10, 0), default));

        Assert.Equal(2, github.WorkflowDispatches.Count);
        var (workflow, inputs) = github.WorkflowDispatches[0];
        Assert.Equal("social-video.yml", workflow);
        Assert.Equal("true", inputs["send_to_tiktok"]);
        Assert.Equal("auto", inputs["theme"]);
    }

    [Fact]
    public async Task A_run_already_in_the_window_is_never_doubled_after_a_restart_or_a_run_by_hand()
    {
        var github = new FakeGitHub();
        github.Runs.Add(At(2, 8, 5));
        var restarted = new SocialVideoScheduler(On());

        Assert.Equal(SocialVideoTick.Done, await restarted.TickAsync(github, At(2, 9, 0), default));
        Assert.Empty(github.WorkflowDispatches);

        // A run from the window before does not count for this one.
        Assert.Equal(SocialVideoTick.Started, await restarted.TickAsync(github, At(2, 10, 1), default));
    }

    [Fact]
    public async Task A_failure_is_tried_again_after_ten_minutes()
    {
        var github = new FakeGitHub { CountFailsWith = Error.Network("GITHUB_UNAVAILABLE", "down") };
        var clock = new SocialVideoScheduler(On());

        Assert.Equal(SocialVideoTick.Failed, await clock.TickAsync(github, At(2, 8, 0), default));
        Assert.Equal(SocialVideoTick.Waiting, await clock.TickAsync(github, At(2, 8, 9), default));

        github.CountFailsWith = null;
        github.FailWith = Error.Failure("GITHUB_REFUSED", "no");
        Assert.Equal(SocialVideoTick.Failed, await clock.TickAsync(github, At(2, 8, 10), default));

        github.FailWith = null;
        Assert.Equal(SocialVideoTick.Started, await clock.TickAsync(github, At(2, 8, 20), default));
        Assert.Single(github.WorkflowDispatches);
    }

    [Fact]
    public async Task It_is_off_without_the_hours_the_automation_key_github_or_posting()
    {
        var github = new FakeGitHub();
        Assert.Equal(SocialVideoTick.Off, await new SocialVideoScheduler(On(0)).TickAsync(github, At(2, 8), default));
        Assert.Equal(SocialVideoTick.Off, await new SocialVideoScheduler(new SocialSettings { VideoEveryHours = 2 }).TickAsync(github, At(2, 8), default));
        Assert.Equal(SocialVideoTick.Off, await new SocialVideoScheduler(new SocialSettings { AutomationKey = Key, Enabled = false }).TickAsync(github, At(2, 8), default));
        Assert.Equal(SocialVideoTick.Off, await new SocialVideoScheduler(On()).TickAsync(new FakeGitHub { IsConfigured = false }, At(2, 8), default));
        Assert.Empty(github.WorkflowDispatches);
    }
}
