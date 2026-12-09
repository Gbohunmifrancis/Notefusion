using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Music;
using NoteFusion.Infrastructure.Music;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Music;

/// <summary>ElevenLabs' music client: what is sent, the multipart answer read back, and each failure its own error.</summary>
public class ElevenLabsMusicClientTests
{
    private static readonly byte[] Mp3 = [0xFF, 0xFB, 0x90, 0x00, 0x0D, 0x0A, 0x2D, 0x2D, 0x00, 0xFF]; // holds CRLF and "--" bytes on purpose

    private static readonly MusicPlan Plan = new(
        [new MusicChunk("[Verse] Amazing grace", 30000, ["gospel", "choir"], ["rock"]), new MusicChunk("[Chorus] How sweet", 20000, ["gospel"], [])],
        Instrumental: false);

    private const string Json = """
        {"composition_plan":{"chunks":[{"text":"x"}]},"song_metadata":{"title":"T"},
         "words_timestamps":[{"word":"Amazing","start_ms":100,"end_ms":600},{"word":"grace","start_ms":600,"end_ms":1200}]}
        """;

    private static byte[] Multipart(string boundary, string eol = "\r\n")
    {
        using var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.UTF8.GetBytes(s));
        W($"preamble{eol}--{boundary}{eol}Content-Type: application/json{eol}{eol}{Json}{eol}--{boundary}{eol}Content-Type: audio/mpeg{eol}Content-Disposition: attachment; filename=\"song.mp3\"{eol}{eol}");
        ms.Write(Mp3);
        W($"{eol}--{boundary}--{eol}");
        return ms.ToArray();
    }

    private static HttpResponseMessage Answer(byte[] body, string contentType, string? songId = "song_123")
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        r.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        if (songId is not null)
            r.Headers.Add("song-id", songId);
        return r;
    }

    private static (ElevenLabsMusicClient Client, StubHttpMessageHandler Http) Make(StubHttpMessageHandler http, string key = "el-test-key")
        => (new ElevenLabsMusicClient(new HttpClient(http), new ElevenLabsSettings { ApiKey = key }, NullLogger<ElevenLabsMusicClient>.Instance), http);

    [Fact]
    public async Task Sends_the_key_the_model_and_every_chunk_without_force_instrumental_for_a_sung_song()
    {
        var (client, http) = Make(new StubHttpMessageHandler((_, _) => Answer(Multipart("b0"), "multipart/mixed; boundary=b0")));

        await client.ComposeAsync(Plan, default);

        var sent = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://api.elevenlabs.io/v1/music/detailed?output_format=mp3_44100_192", sent.Uri!.ToString());
        Assert.Equal("el-test-key", sent.Headers["xi-api-key"]);
        using var body = JsonDocument.Parse(sent.Body!);
        var root = body.RootElement;
        Assert.Equal("music_v2_5", root.GetProperty("model_id").GetString());
        Assert.False(root.TryGetProperty("force_instrumental", out _));
        // The sung words' times come back only when asked (ElevenLabs' default is off): without them the worker heard the
        // words with Whisper instead of laying the written ones under the notes.
        Assert.True(root.GetProperty("with_timestamps").GetBoolean());
        var chunks = root.GetProperty("composition_plan").GetProperty("chunks");
        Assert.Equal(2, chunks.GetArrayLength());
        var first = chunks[0];
        Assert.Equal("[Verse] Amazing grace", first.GetProperty("text").GetString());
        Assert.Equal(30000, first.GetProperty("duration_ms").GetInt32());
        Assert.Equal(["gospel", "choir"], first.GetProperty("positive_styles").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["rock"], first.GetProperty("negative_styles").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, chunks[1].GetProperty("negative_styles").GetArrayLength());
    }

    [Fact]
    public async Task An_instrumental_plan_says_so_in_its_styles_and_never_sends_force_instrumental()
    {
        var (client, http) = Make(new StubHttpMessageHandler((_, _) => Answer(Multipart("b0"), "multipart/mixed; boundary=b0")));
        var plan = new MusicPlan(
            [new MusicChunk("[Verse] words", 30000, ["Instrumental", "funk"], ["Vocals", "rock"]), new MusicChunk("more words", 20000, [], [])],
            Instrumental: true);

        await client.ComposeAsync(plan, default);

        using var body = JsonDocument.Parse(http.Requests[0].Body!);
        Assert.False(body.RootElement.TryGetProperty("force_instrumental", out _));
        Assert.False(body.RootElement.TryGetProperty("with_timestamps", out _), "a groove has no words to time");
        var chunks = body.RootElement.GetProperty("composition_plan").GetProperty("chunks");
        string[] List(JsonElement c, string name) => c.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();
        foreach (var c in chunks.EnumerateArray())
        {
            Assert.Equal("", c.GetProperty("text").GetString());
            var pos = List(c, "positive_styles");
            var neg = List(c, "negative_styles");
            Assert.Single(pos, p => p.Equals("instrumental", StringComparison.OrdinalIgnoreCase));
            foreach (var v in new[] { "vocals", "singing", "lyrics" })
                Assert.Single(neg, n => n.Equals(v, StringComparison.OrdinalIgnoreCase));
        }
        Assert.Equal(["Instrumental", "funk"], List(chunks[0], "positive_styles"));
        Assert.Equal(["Vocals", "rock", "singing", "lyrics"], List(chunks[0], "negative_styles"));
    }

    [Theory]
    [InlineData("multipart/mixed; boundary=b0", "\r\n")]
    [InlineData("multipart/mixed; boundary=\"b0\"", "\r\n")]
    [InlineData("multipart/mixed; boundary=\"b0\"", "\n")]
    public async Task Reads_the_audio_words_plan_and_song_id_whatever_the_quoting_and_line_ends(string contentType, string eol)
    {
        var (client, _) = Make(new StubHttpMessageHandler((_, _) => Answer(Multipart("b0", eol), contentType)));

        var result = await client.ComposeAsync(Plan, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(Mp3, result.Value.Mp3);
        Assert.Equal([new SungWord("Amazing", 100, 600), new SungWord("grace", 600, 1200)], result.Value.Words);
        Assert.Equal("song_123", result.Value.SongId);
        Assert.Contains("\"chunks\"", result.Value.PlanUsedJson);
    }

    [Fact]
    public async Task A_bad_prompt_is_refused_with_the_suggestion()
    {
        const string error = """{"detail":{"status":"bad_prompt","message":"no","data":{"prompt_suggestion":"A hymn of praise"}}}""";
        var (client, _) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity, error));

        var result = await client.ComposeAsync(Plan, default);

        Assert.True(result.IsFailure);
        Assert.Equal("MUSIC_REFUSED", result.Error.Code);
        Assert.Equal("A hymn of praise", result.Error.Cause);
    }

    [Fact]
    public async Task A_bad_composition_plan_is_refused_with_the_suggested_plan()
    {
        const string error = """{"detail":{"code":"bad_composition_plan","data":{"composition_plan_suggestion":{"chunks":[]}}}}""";
        var (client, _) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.BadRequest, error));

        var result = await client.ComposeAsync(Plan, default);

        Assert.Equal("MUSIC_REFUSED", result.Error.Code);
        Assert.Equal("""{"chunks":[]}""", result.Error.Cause);
    }

    [Fact]
    public async Task Too_many_requests_is_busy()
    {
        var (client, _) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.TooManyRequests, "{}"));
        Assert.Equal(MusicErrors.Busy, (await client.ComposeAsync(Plan, default)).Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.UnprocessableEntity)] // not a prompt or plan refusal
    public async Task Everything_else_fails(HttpStatusCode status)
    {
        var (client, _) = Make(StubHttpMessageHandler.Returning(status, """{"detail":{"status":"other"}}"""));
        Assert.Equal(MusicErrors.Failed, (await client.ComposeAsync(Plan, default)).Error);
    }

    [Fact]
    public async Task A_timeout_fails_and_nothing_is_sent_twice()
    {
        var (client, http) = Make(StubHttpMessageHandler.Throwing(new TaskCanceledException("timed out")));

        var result = await client.ComposeAsync(Plan, default);

        Assert.Equal(MusicErrors.Failed, result.Error);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task No_key_is_not_ready_and_sends_nothing()
    {
        var (client, http) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.OK, "{}"), key: "");

        Assert.False(client.Ready);
        Assert.Equal(MusicErrors.Off, (await client.ComposeAsync(Plan, default)).Error);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public void Settings_read_the_key_the_address_and_the_model_from_their_own_sections()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ElevenLabs:ApiKey"] = " k ", ["Music:Model"] = "music_v3",
        }).Build();
        var s = ElevenLabsSettings.Resolve(config);
        Assert.Equal(("k", "https://api.elevenlabs.io", "music_v3", true), (s.ApiKey, s.BaseUrl, s.Model, s.Ready));

        var blank = ElevenLabsSettings.Resolve(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Music:Model"] = "" }).Build());
        Assert.Equal(("music_v2_5", false), (blank.Model, blank.Ready));
    }
}
