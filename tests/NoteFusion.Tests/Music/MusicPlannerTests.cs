using NoteFusion.Application.Music;

namespace NoteFusion.Tests.Music;

public class MusicPlannerTests
{
    private static SongRequestDto Req(string pace = "medium", string length = "short", string meter = "4/4", string voice = "female",
        string style = "afro-gospel", string? words = null)
        => new(words, "thanks", "en", style, null, voice, pace, length, meter);

    private static SongDraft Draft(int sections = 3, int bpm = 95, string key = "G major", IReadOnlyList<string>? styles = null)
        => new("Title",
            Enumerable.Range(1, sections).Select(i => new SongSection($"Verse {i}", [$"line {i} a", $"line {i} b", $"line {i} c", $"line {i} d"])).ToList(),
            bpm, key, styles ?? ["warm band"]);

    [Fact]
    public void Song_chunks_carry_every_fixed_positive_and_negative()
    {
        var plan = MusicPlanner.Song(Draft(), Req(voice: "male", meter: "3/4"));
        Assert.False(plan.Instrumental);
        foreach (var c in plan.Chunks)
        {
            Assert.Contains("solo male vocalist", c.Positive);
            Assert.Contains("one syllable per note", c.Positive);
            Assert.Contains("clear simple melody", c.Positive);
            Assert.Contains("straight 3/4 at 95 BPM", c.Positive);
            Assert.Contains("G major", c.Positive);
            foreach (var n in new[] { "choir", "backing vocals", "harmonies", "ad-libs", "extra lyrics", "swing", "triplet feel" })
                Assert.Contains(n, c.Negative);
        }
    }

    [Fact]
    public void Preset_words_are_used_for_a_preset_style()
    {
        var plan = MusicPlanner.Song(Draft(styles: ["something else"]), Req(style: "highlife"));
        Assert.Contains("West African highlife", plan.Chunks[0].Positive);
    }

    [Fact]
    public void Words_appear_in_order_across_chunks()
    {
        var d = Draft(4);
        var plan = MusicPlanner.Song(d, Req());
        var all = string.Join("\n", plan.Chunks.Select(c => c.Text)).Split('\n');
        Assert.Equal(d.Sections.SelectMany(s => s.Lines), all);
    }

    [Theory]
    [InlineData("short", 60000)]
    [InlineData("full", 150000)]
    public void Durations_sum_to_the_length_and_stay_in_bounds(string length, int total)
    {
        var plan = MusicPlanner.Song(Draft(5), Req(length: length));
        Assert.Equal(total, plan.Chunks.Sum(c => c.DurationMs));
        Assert.All(plan.Chunks, c => Assert.InRange(c.DurationMs, 3000, 120000));
        Assert.True(plan.Chunks.Sum(c => c.DurationMs) <= 180000);
    }

    [Fact]
    public void Many_sections_are_merged_to_at_most_30_chunks_without_losing_words()
    {
        var d = new SongDraft("T", Enumerable.Range(1, 60).Select(i => new SongSection("S", [$"w{i}"])).ToList(), 100, "C major", []);
        var plan = MusicPlanner.Song(d, Req(length: "full"));
        Assert.InRange(plan.Chunks.Count, 1, 30);
        Assert.Equal(d.Sections.SelectMany(s => s.Lines), plan.Chunks.SelectMany(c => c.Text.Split('\n')));
        Assert.All(plan.Chunks, c => Assert.InRange(c.DurationMs, 3000, 120000));

        var shortPlan = MusicPlanner.Song(d, Req(length: "short"));
        Assert.Equal(60000, shortPlan.Chunks.Sum(c => c.DurationMs));
        Assert.All(shortPlan.Chunks, c => Assert.True(c.DurationMs >= 3000));
    }

    [Theory]
    [InlineData("slow", 10, 60)]
    [InlineData("slow", 200, 80)]
    [InlineData("medium", 70, 85)]
    [InlineData("medium", 100, 100)]
    [InlineData("lively", 90, 110)]
    [InlineData("lively", 300, 130)]
    public void Bpm_is_clamped_by_pace(string pace, int claudeBpm, int expected)
    {
        Assert.Equal(expected, MusicPlanner.ClampBpm(claudeBpm, pace));
        var plan = MusicPlanner.Song(Draft(bpm: claudeBpm), Req(pace: pace));
        Assert.Contains($"straight 4/4 at {expected} BPM", plan.Chunks[0].Positive);
    }

    [Fact]
    public void Groove_is_one_thirty_second_instrumental_chunk_with_fixed_words()
    {
        var plan = MusicPlanner.Groove(["Afrobeats drum pattern", "tight hi-hat"], 100, "3/4");
        Assert.True(plan.Instrumental);
        var c = Assert.Single(plan.Chunks);
        Assert.Equal(30000, c.DurationMs);
        Assert.Contains("Afrobeats drum pattern", c.Positive);
        foreach (var w in new[] { "instrumental only", "percussion only", "no melody", "no chords", "no bass", "no vocals", "exactly 100 BPM", "3/4", "starts on beat one", "no intro", "no fade" })
            Assert.Contains(w, c.Positive);
    }

    [Fact]
    public void Clean_drops_artist_naming_and_long_strings()
    {
        var clean = MusicPlanner.Clean(["in the style of Burna Boy", "like Wizkid", "sounds like a hymn", "warm piano",
            new string('x', 61), "  ", "warm piano", "Inspired by Fela"]);
        Assert.Equal(["warm piano"], clean);
    }

    [Fact]
    public void Clean_keeps_ordinary_descriptions()
    {
        Assert.Equal(["Nigerian Afro gospel", "a bit like rain on a roof"], MusicPlanner.Clean(["Nigerian Afro gospel", "a bit like rain on a roof"]));
    }

    [Fact]
    public void Dirty_draft_styles_never_reach_the_plan()
    {
        var plan = MusicPlanner.Song(Draft(styles: ["in the style of Burna Boy", "gentle guitar"]), Req(style: "custom"));
        Assert.DoesNotContain(plan.Chunks[0].Positive, p => p.Contains("Burna"));
        Assert.Contains("gentle guitar", plan.Chunks[0].Positive);
    }

    [Fact]
    public void Custom_style_text_never_reaches_the_plan_raw()
    {
        var req = Req(style: "custom") with { StyleText = "Burna Boy type beat" };
        var plan = MusicPlanner.Song(Draft(styles: ["Burna Boy inspired", "in the style of Fela"]), req);
        Assert.DoesNotContain(plan.Chunks[0].Positive, p => p.Contains("Burna") || p.Contains("Fela"));
        Assert.Equal(5, plan.Chunks[0].Positive.Count);
    }

    [Fact]
    public void Clean_drops_type_beat_and_inspired_and_keeps_every_preset_word()
    {
        Assert.Empty(MusicPlanner.Clean(["Burna Boy type beat", "Burna Boy inspired", "Fela style", "vibe of a market"]));
        foreach (var p in MusicPresets.SongStyles.Concat(MusicPresets.GrooveFeels))
            Assert.Equal(p.Styles, MusicPlanner.Clean(p.Styles));
    }

    [Theory]
    [InlineData("G major", "G major")]
    [InlineData("Bb minor", "Bb minor")]
    [InlineData("F# Minor", "F# Minor")]
    [InlineData("G major, in the style of X", "C major")]
    [InlineData("", "C major")]
    public void Key_is_a_pitch_name_and_a_mode(string key, string expected)
    {
        var plan = MusicPlanner.Song(Draft(key: key), Req());
        Assert.Contains(expected, plan.Chunks[0].Positive);
    }

    [Fact]
    public void A_long_key_becomes_c_major()
    {
        Assert.Contains("C major", MusicPlanner.Song(Draft(key: new string('G', 200) + " major"), Req()).Chunks[0].Positive);
    }

    [Fact]
    public void Many_words_stretch_a_short_song_up_to_180_seconds()
    {
        var d = new SongDraft("T", Enumerable.Range(0, 20).Select(i => new SongSection("S", [new string('a', 100)])).ToList(), 100, "C major", []);
        var plan = MusicPlanner.Song(d, Req());
        var total = plan.Chunks.Sum(c => c.DurationMs);
        Assert.InRange(total, 60001, 180000);
        Assert.All(plan.Chunks, c => Assert.InRange(c.DurationMs, 3000, 120000));
    }

    [Fact]
    public void Few_words_stay_at_the_asked_length_and_durations_follow_characters()
    {
        var d = new SongDraft("T", [new SongSection("A", [new string('a', 30)]), new SongSection("B", [new string('b', 90)])], 100, "C major", []);
        var plan = MusicPlanner.Song(d, Req());
        Assert.Equal(60000, plan.Chunks.Sum(c => c.DurationMs));
        Assert.Equal(15000, plan.Chunks[0].DurationMs);
        Assert.Equal(45000, plan.Chunks[1].DurationMs);
    }
}
