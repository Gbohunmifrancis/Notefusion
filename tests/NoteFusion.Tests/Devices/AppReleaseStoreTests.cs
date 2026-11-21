using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Infrastructure.Billing.GooglePlay;

namespace NoteFusion.Tests.Devices;

/// <summary>
/// The update prompt's newest build, read from Google Play's production track (<see cref="AppReleaseSettings.FromStore"/>):
/// the newest release rolled out to everyone, its version and notes, and how it meets the configured values.
/// </summary>
public class AppReleaseStoreTests
{
    [Fact]
    public void The_production_tracks_newest_completed_release_is_read()
    {
        const string raw = """
            {"track":"production","releases":[
              {"name":"74 (1.0.1)","versionCodes":["74"],"status":"completed",
               "releaseNotes":[{"language":"fr-FR","text":"Corrections"},{"language":"en-US","text":"Faster transcriptions."}]},
              {"name":"80 (1.1.0)","versionCodes":["80"],"status":"inProgress","userFraction":0.2},
              {"name":"70 (1.0.0)","versionCodes":["70"],"status":"completed"}]}
            """;
        var read = GooglePlayClient.ParseProductionRelease(raw);
        Assert.True(read.IsSuccess);
        Assert.Equal(new AppReleaseSettings.StoreRelease(74, "1.0.1", "Faster transcriptions."), read.Value);
    }

    [Fact]
    public void A_name_without_a_version_and_no_notes_still_reads()
    {
        var read = GooglePlayClient.ParseProductionRelease("""{"releases":[{"name":"Spring","versionCodes":["75"],"status":"completed"}]}""");
        Assert.Equal(new AppReleaseSettings.StoreRelease(75, "Spring", ""), read.Value);
        var unnamed = GooglePlayClient.ParseProductionRelease("""{"releases":[{"versionCodes":["76"],"status":"completed"}]}""");
        Assert.Equal("76", unnamed.Value.Version);
    }

    [Fact]
    public void A_track_with_no_release_out_to_everyone_reads_nothing()
    {
        Assert.True(GooglePlayClient.ParseProductionRelease("""{"releases":[{"versionCodes":["80"],"status":"inProgress"}]}""").IsFailure);
        Assert.True(GooglePlayClient.ParseProductionRelease("""{"track":"production"}""").IsFailure);
        Assert.True(GooglePlayClient.ParseProductionRelease("not json").IsFailure);
    }

    [Fact]
    public void The_store_answers_when_it_is_newer_and_the_minimum_stays_configured()
    {
        var settings = new AppReleaseSettings { LatestBuild = 0, LatestVersion = "1.0.0", MinimumBuild = 74 };
        Assert.Equal(0, settings.LatestBuild);

        settings.FromStore(new AppReleaseSettings.StoreRelease(74, "1.0.1", "Faster transcriptions."));
        Assert.Equal(74, settings.LatestBuild);
        Assert.Equal("1.0.1", settings.LatestVersion);
        Assert.Equal("Faster transcriptions.", settings.ReleaseNotes);
        Assert.Equal(74, settings.MinimumBuild);
    }

    [Fact]
    public void A_configured_build_ahead_of_the_store_keeps_its_own_words()
    {
        var settings = new AppReleaseSettings { LatestBuild = 80, LatestVersion = "1.1.0", ReleaseNotes = "Our words." };
        settings.FromStore(new AppReleaseSettings.StoreRelease(74, "1.0.1", "Play's words."));
        Assert.Equal(80, settings.LatestBuild);
        Assert.Equal("1.1.0", settings.LatestVersion);
        Assert.Equal("Our words.", settings.ReleaseNotes);
    }

    [Fact]
    public void Configured_notes_win_over_plays()
    {
        var settings = new AppReleaseSettings { ReleaseNotes = "Our words." };
        settings.FromStore(new AppReleaseSettings.StoreRelease(74, "1.0.1", "Play's words."));
        Assert.Equal("Our words.", settings.ReleaseNotes);
    }

    [Fact]
    public void The_deploys_values_still_bind_as_the_environment_gives_them()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AppRelease:LatestBuild"] = "72",
            ["AppRelease:LatestVersion"] = "1.0.1",
            ["AppRelease:MinimumBuild"] = "74",
            ["AppRelease:ReleaseNotes"] = "Notes",
        }).Build();
        var settings = config.GetSection("AppRelease").Get<AppReleaseSettings>()!;
        Assert.Equal(72, settings.LatestBuild);
        Assert.Equal("1.0.1", settings.LatestVersion);
        Assert.Equal(74, settings.MinimumBuild);
        Assert.Equal("Notes", settings.ReleaseNotes);
    }
}
