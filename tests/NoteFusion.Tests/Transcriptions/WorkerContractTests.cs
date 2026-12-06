using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// The worker's JSON as pydantic spells it, read by the source-generated context. Case matters:
/// <c>parts_musicxml</c> comes over as <c>partsMusicxml</c> (lower x), which the camelCase policy would
/// never derive, so the field is named by hand and this pins it.
/// </summary>
public class WorkerContractTests
{
    [Fact]
    public void A_job_result_keeps_the_four_part_score_and_the_parts()
    {
        const string payload = """
            {"status":"done","progress":1.0,"stage":null,"source":null,"error":null,
             "result":{"key":"C major","keyConfidence":0.9,"tempo":100,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
                       "notes":[{"pitchMidi":60,"startBeat":0.0,"durBeats":1.0,"degree":1,"solfa":"d","octaveMark":"","conf":0.9}],
                       "solfaLines":["Doh is C"],"overallConfidence":0.9,
                       "parts":{"alto":{"notes":[{"pitchMidi":55,"startBeat":0.0,"durBeats":1.0,"degree":5,"solfa":"s","octaveMark":"","conf":1.0}],"solfaLines":["Doh is C","| s |"]}},
                       "partsMusicxml":"<satb/>"}}
            """;

        var job = JsonSerializer.Deserialize(payload, ApiJsonContext.Default.JobResponse)!;

        Assert.Equal("<satb/>", job.Result!.PartsMusicXml);
        Assert.Equal(55, job.Result.Parts!["alto"].Notes[0].PitchMidi);
        Assert.Equal("<s/>", job.Result.MusicXml);
    }

    [Fact]
    public void A_job_result_carries_its_beat_times_and_says_it_has_a_backing()
    {
        const string payload = """
            {"status":"done","progress":1.0,
             "result":{"key":"C major","keyConfidence":0.9,"tempo":100,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
                       "notes":[],"solfaLines":[],"overallConfidence":0.9,"separated":true,
                       "beatOriginSec":0.42,"beatTimesSec":[0.42,1.02,1.61],"backingAudioBase64":"//uQZA=="}}
            """;
        const string older = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":100,"timeSignature":"4/4","musicxml":"<s/>",
             "midiBase64":"","notes":[],"solfaLines":[],"overallConfidence":0.9,"beatOriginSec":0.42}}
            """;

        var job = TranscriptionApiClient.MapJob("job-1", JsonSerializer.Deserialize(payload, ApiJsonContext.Default.JobResponse)!).Value;
        var before = TranscriptionApiClient.MapJob("job-2", JsonSerializer.Deserialize(older, ApiJsonContext.Default.JobResponse)!).Value;

        Assert.Equal([0.42, 1.02, 1.61], job.Result!.BeatTimesSec!);
        Assert.Equal(0.42, job.Result.BeatOriginSec);
        Assert.True(job.Result.HasBacking);
        // A worker without the beat list (or a result with no backing) leaves them out: the clock is then origin + tempo.
        Assert.Null(before.Result!.BeatTimesSec);
        Assert.False(before.Result.HasBacking);
    }

    [Fact]
    public void A_choir_result_says_its_parts_were_heard()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":84,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.9,"partsSource":"heard"}}
            """;

        var job = JsonSerializer.Deserialize(payload, ApiJsonContext.Default.JobResponse)!;

        Assert.Equal("heard", job.Result!.PartsSource);
    }

    [Fact]
    public async Task Choir_mode_reaches_the_worker_as_choir()
    {
        var handler = new CapturingHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://worker/") };
        var client = new TranscriptionApiClient(http, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "choir.wav", new TranscribeOptions { Mode = TranscriptionMode.Choir });

        Assert.Contains("name=mode", handler.Body);
        Assert.Contains("choir", handler.Body);
        Assert.DoesNotContain("melody", handler.Body);
    }

    [Fact]
    public async Task A_job_results_chords_come_through_as_the_worker_named_them()
    {
        const string payload = """
            {"status":"done","progress":1.0,
             "result":{"key":"A major","keyConfidence":0.8,"tempo":96,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
                       "notes":[],"solfaLines":[],"overallConfidence":0.8,
                       "chords":[{"startBeat":0.0,"durBeats":4.0,"root":6,"quality":"min","bass":null,"symbol":"F#m","solfa":"l"},
                                 {"startBeat":4.0,"durBeats":2.0,"root":11,"quality":"maj","bass":3,"symbol":"B/D#","solfa":"r"}],
                       "chordsSource":"heard"}}
            """;
        var client = Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload));

        var job = await client.GetJobAsync("j1");

        var result = job.Value.Result!;
        Assert.Equal("heard", result.ChordsSource);
        Assert.Equal(
            [new ChordSymbolDto(0, 4, 6, "min", null, "F#m", "l"), new ChordSymbolDto(4, 2, 11, "maj", 3, "B/D#", "r")],
            result.Chords!);
    }

    [Fact]
    public async Task An_unsure_dohs_alternatives_come_through_with_their_pitches()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.3,"tempo":84,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.6,
             "keyAlternatives":[{"key":"G major","pitches":[67,66,64],"musicxml":"<g/>"},{"key":"F major","pitches":[67,65,64]}]}}
            """;

        var result = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!;

        Assert.Equal(["G major", "F major"], result.KeyAlternatives!.Select(k => k.Key));
        Assert.Equal([67, 66, 64], result.KeyAlternatives![0].Pitches);
        Assert.Equal("<g/>", result.KeyAlternatives[0].MusicXml);
        Assert.Equal("", result.KeyAlternatives[1].MusicXml);
    }

    [Fact]
    public async Task A_recognised_hymn_comes_through_with_its_hymnbook_version()
    {
        const string payload = """
            {"status":"done","result":{"key":"A major","keyConfidence":0.8,"tempo":84,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.7,
             "hymnMatch":{"slug":"amazing-grace","title":"Amazing Grace","tune":"NEW BRITAIN","url":"https://notefusion.studio/hymns/amazing-grace",
                          "source":"NoteFusion","licence":"Public domain.","credit":"Tune NEW BRITAIN; words by John Newton (1725–1807).",
                          "kind":"score","confidence":0.71,"key":"A major","timeSignature":"3/4","tempo":72,"pickup":1.0,
                          "notes":[{"pitchMidi":64,"startBeat":2.0,"durBeats":1.0,"degree":5,"solfa":"s","octaveMark":",","conf":1.0}],
                          "solfaLines":["Doh is A"],"musicxml":"<hymn/>","lyrics":"A-maz-ing grace"}}}
            """;

        var hymn = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!.HymnMatch!;

        Assert.Equal(("amazing-grace", "score", "3/4", 72, 1.0), (hymn.Slug, hymn.Kind, hymn.TimeSignature, hymn.Tempo, hymn.Pickup));
        Assert.Equal("<hymn/>", hymn.MusicXml);
        Assert.Equal(new NoteEventDto(64, 2.0, 1.0, 5, "s", ",", 1.0), hymn.Notes![0]);
        Assert.StartsWith("Tune NEW BRITAIN", hymn.Credit);
        Assert.Equal("A-maz-ing grace", hymn.Lyrics);
    }

    [Fact]
    public async Task A_songs_singing_score_and_words_come_through_as_the_worker_wrote_them()
    {
        const string payload = """
            {"status":"done","result":{"key":"F# minor","keyConfidence":0.8,"tempo":110,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.7,"separated":true,
             "singing":{"score":57,"label":"Sung and rapped","sungSeconds":18.0,"rappedSeconds":11.0,
                        "sections":[{"start":0.0,"end":11.0,"kind":"rapped"},{"start":11.0,"end":29.0,"kind":"sung"}]},
             "words":{"underlay":"Fa-ther for-give_ me","lines":[{"start":0.5,"end":4.0,"text":"Money dey","kind":"rapped"},
                       {"start":12.0,"end":15.0,"text":"Father forgive me","kind":"sung"}],
                       "unheard":[{"start":20.0,"end":28.0}]}}}
            """;

        var result = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!;

        Assert.Equal((57, "Sung and rapped", 18.0, 11.0), (result.Singing!.Score, result.Singing.Label, result.Singing.SungSeconds, result.Singing.RappedSeconds));
        Assert.Equal(new SingingSectionDto(0.0, 11.0, "rapped"), result.Singing.Sections[0]);
        Assert.Equal("Fa-ther for-give_ me", result.Words!.Underlay);
        Assert.Equal(new LyricLineDto(0.5, 4.0, "Money dey", "rapped"), result.Words.Lines[0]);
        Assert.Equal(new UnheardWordsDto(20.0, 28.0), Assert.Single(result.Words.Unheard));
    }

    [Fact]
    public async Task A_result_from_an_older_worker_has_no_singing_or_words()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":100,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.9}}
            """;

        var result = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!;

        Assert.Null(result.Singing);
        Assert.Null(result.Words);
        Assert.Null(result.FileTags);
    }

    [Fact]
    public async Task An_uploaded_files_own_title_and_artist_come_through()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":100,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.9,"fileTags":{"title":"Last Last","artist":"Burna Boy"}}}
            """;

        var result = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!;

        Assert.Equal(new FileTagsDto("Last Last", "Burna Boy"), result.FileTags);
    }

    [Fact]
    public async Task A_recognised_incipit_names_the_hymn_without_a_score()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":84,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.9,
             "hymnMatch":{"slug":"some-tune","title":"Some Tune","url":"https://example.org/some-tune","source":"Example","licence":"CC0",
                          "credit":"Incipit from Example.","kind":"incipit","confidence":0.6}}}
            """;

        var hymn = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!.HymnMatch!;

        Assert.Equal("incipit", hymn.Kind);
        Assert.Null(hymn.Notes);
        Assert.Null(hymn.MusicXml);
    }

    [Fact]
    public async Task A_result_without_chords_says_so()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":84,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.9}}
            """;

        var job = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1");

        Assert.Null(job.Value.Result!.Chords);
        Assert.Null(job.Value.Result.ChordsSource);
        Assert.Null(job.Value.Result.KeyAlternatives);
        Assert.Null(job.Value.Result.HymnMatch);
    }

    [Fact]
    public async Task The_tuned_settings_go_with_audio_and_link_jobs_once_there_are_any_and_never_with_a_score()
    {
        var handler = new CapturingHandler();
        var state = new NoteFusion.Application.Transcriptions.Tuning.EngineTuningState();
        var client = new TranscriptionApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") },
            new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance, state);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());
        Assert.DoesNotContain("name=tuning", handler.Body);

        state.Set([NoteFusion.Core.Entities.EngineTuning.Start("key_ask_below", 0.55, DateTime.UtcNow)]);
        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());
        Assert.Equal("{\"key_ask_below\":0.55}", FormField(handler.Body, "tuning"));
        await client.SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions());
        Assert.Equal("{\"key_ask_below\":0.55}", FormField(handler.Body, "tuning"));
    }

    [Fact]
    public async Task Chords_mode_and_the_keyboards_transpose_reach_the_worker()
    {
        var handler = new CapturingHandler();
        var client = new TranscriptionApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "keys.wav", new TranscribeOptions { Mode = TranscriptionMode.Chords, KeyboardTranspose = -4 });

        Assert.Equal("chords", FormField(handler.Body, "mode"));
        Assert.Equal("-4", FormField(handler.Body, "keyboard_transpose"));

        await client.SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions { KeyboardTranspose = 3 });
        Assert.Equal("3", FormField(handler.Body, "keyboard_transpose"));
    }

    [Fact]
    public async Task A_named_meter_reaches_the_worker_on_every_route_and_none_is_sent_when_it_is_not_named()
    {
        var handler = new CapturingHandler();
        var client = Client(handler);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "hymn.wav", new TranscribeOptions { TimeSignature = "3/4" });
        Assert.Equal("3/4", FormField(handler.Body, "time_signature"));

        await client.SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions { TimeSignature = "6/8", StartSeconds = 30, EndSeconds = 90 });
        Assert.Equal("6/8", FormField(handler.Body, "time_signature"));

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());
        Assert.DoesNotContain("time_signature", handler.Body);
    }

    [Fact]
    public async Task No_keyboard_transpose_is_sent_when_it_is_off_or_for_a_score()
    {
        var handler = new CapturingHandler();
        var client = new TranscriptionApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());
        Assert.DoesNotContain("keyboard_transpose", handler.Body);

        await client.SubmitScoreAsync(new MemoryStream([1, 2, 3]), "song.musicxml", new TranscribeOptions { KeyboardTranspose = 2 });
        Assert.DoesNotContain("keyboard_transpose", handler.Body);
    }

    [Fact]
    public async Task Asking_for_the_instruments_reaches_the_worker_for_an_upload_or_a_link_and_nothing_else_sends_it()
    {
        var handler = new CapturingHandler();
        var client = Client(handler);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "song.mp3", new TranscribeOptions { Separate = true, Instruments = true });
        Assert.Equal("true", FormField(handler.Body, "instruments"));

        await client.SubmitLinkAsync("https://open.spotify.com/track/x", new TranscribeOptions { Instruments = true, StartSeconds = 17, EndSeconds = 35 });
        Assert.Equal("true", FormField(handler.Body, "instruments"));

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "song.mp3", new TranscribeOptions { Separate = true });
        Assert.DoesNotContain("instruments", handler.Body);
    }

    [Fact]
    public async Task A_sheet_read_from_the_instruments_says_so()
    {
        const string payload = """
            {"status":"done","result":{"key":"C major","keyConfidence":0.9,"tempo":100,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
             "notes":[],"solfaLines":[],"overallConfidence":0.9,"instruments":true}}
            """;

        var result = (await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1")).Value.Result!;

        Assert.True(result.Instruments);
    }

    [Fact]
    public async Task A_listen_take_asks_for_chords_when_no_voice_is_heard_and_nothing_else_does()
    {
        var handler = new CapturingHandler();
        var client = Client(handler);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "take.m4a", new TranscribeOptions { NoVoiceAsChords = true });
        Assert.Equal("true", FormField(handler.Body, "no_voice_as_chords"));

        // A take the person said was chords or an instrument is read as that already: the flag is a melody's alone.
        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "take.m4a", new TranscribeOptions { Mode = TranscriptionMode.Chords, NoVoiceAsChords = true });
        Assert.DoesNotContain("no_voice_as_chords", handler.Body);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());
        Assert.DoesNotContain("no_voice_as_chords", handler.Body);
    }

    [Fact]
    public async Task A_link_sends_its_length_cap_once()
    {
        var handler = new CapturingHandler();
        var client = new TranscriptionApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        await client.SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions { MaxSeconds = 60 });

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(handler.Body, "name=max_seconds"));
        Assert.Equal("60", FormField(handler.Body, "max_seconds"));
    }

    [Fact]
    public async Task A_link_the_worker_refuses_comes_back_as_a_plain_invalid_link()
    {
        var client = Client(StubHttpMessageHandler.Returning(
            HttpStatusCode.UnprocessableEntity, """{"detail":"url must be a YouTube video, Spotify track or Apple Music song"}"""));

        var result = await client.SubmitLinkAsync("https://spotify.link/qKr2CFxMQwb", new TranscribeOptions());

        Assert.True(result.IsFailure);
        Assert.Equal(TranscriptionErrors.InvalidLink, result.Error);
        Assert.DoesNotContain("422", result.Error.Message);
        Assert.DoesNotContain("detail", result.Error.Message);
    }

    [Fact]
    public async Task A_worker_error_comes_back_as_a_plain_sentence_not_the_workers_text()
    {
        const string body = """Traceback (most recent call last): File "/app/app/main.py", line 42, in transcribe""";

        var submitted = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.InternalServerError, body))
            .SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());
        var linked = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.BadRequest, body))
            .SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions());

        Assert.Equal(TranscriptionErrors.ServiceUnavailable, submitted.Error);
        Assert.Equal(TranscriptionErrors.ServiceUnavailable, linked.Error);
        Assert.DoesNotContain("Traceback", submitted.Error.Message);
        Assert.DoesNotContain("500", submitted.Error.Message);
    }

    [Fact]
    public async Task A_file_the_worker_cannot_read_is_told_plainly_not_as_an_outage()
    {
        const string sentence = "This audio file could not be read. Try saving it as an MP3 or WAV and upload it again.";

        var unreadable = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity, $$"""{"detail":"{{sentence}}"}"""))
            .SubmitAsync(new MemoryStream([1, 2, 3]), "broken.m4a", new TranscribeOptions());
        var notJson = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity, "<html>bad gateway</html>"))
            .SubmitAsync(new MemoryStream([1, 2, 3]), "broken.m4a", new TranscribeOptions());
        var full = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.ServiceUnavailable, """{"detail":"The queue is full."}"""))
            .SubmitAsync(new MemoryStream([1, 2, 3]), "hum.wav", new TranscribeOptions());

        Assert.Equal(ErrorType.Validation, unreadable.Error.Type);
        Assert.Equal(sentence, unreadable.Error.Message);
        Assert.Equal(TranscriptionErrors.ServiceUnavailable, notJson.Error);
        Assert.Equal(TranscriptionErrors.ServiceUnavailable, full.Error);
    }

    [Theory]
    [InlineData("live", "TRANS_LINK_LIVE")]
    [InlineData("not_found", "TRANS_LINK_NOT_FOUND")]
    [InlineData("unavailable", "TRANS_LINK_UNAVAILABLE")]
    [InlineData("refused", "TRANS_LINK_REFUSED")]
    [InlineData("post_refused", "TRANS_LINK_POST_REFUSED")]
    [InlineData("impersonate_unavailable", "TRANS_LINK_POST_REFUSED")]
    [InlineData("not_supported", "TRANS_LINK_NOT_SUPPORTED")]
    public async Task A_reason_the_worker_names_by_code_is_told_in_our_own_words(string code, string expected)
    {
        var body = $$$"""{"detail":{"message":"the worker's own sentence","code":"{{{code}}}"}}""";

        var submitted = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity, body))
            .SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions());
        var resolved = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity, body))
            .ResolveLinkAsync("https://youtu.be/dQw4w9WgXcQ");

        Assert.Equal(expected, submitted.Error.Code);
        Assert.Equal(expected, resolved.Error.Code);
        Assert.Equal(ErrorType.Validation, submitted.Error.Type);
        Assert.DoesNotContain("worker's own sentence", submitted.Error.Message);
        Assert.DoesNotContain("worker's own sentence", resolved.Error.Message);
    }

    [Fact]
    public async Task A_video_over_the_cap_is_told_with_the_cap_and_an_unknown_code_is_an_invalid_link()
    {
        var tooLong = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity,
                """{"detail":{"message":"That video runs 3 hours.","code":"too_long","limit_seconds":7200.0}}"""))
            .ResolveLinkAsync("https://youtu.be/dQw4w9WgXcQ");
        var unknown = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity,
                """{"detail":{"message":"something new","code":"novel"}}"""))
            .SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions());

        Assert.Equal("TRANS_LINK_TOO_LONG", tooLong.Error.Code);
        Assert.Contains("up to 2 hours", tooLong.Error.Message);
        Assert.DoesNotContain("3 hours", tooLong.Error.Message);
        Assert.Equal(TranscriptionErrors.InvalidLink, unknown.Error);
    }

    [Fact]
    public async Task The_workers_step_and_reason_ride_on_the_refusal_for_the_log()
    {
        var blocked = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity,
                """{"detail":{"message":"YouTube is refusing.","code":"refused","stage":"metadata"}}"""))
            .ResolveLinkAsync("https://youtu.be/dQw4w9WgXcQ");
        var noMatch = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity,
                """{"detail":{"message":"No copy found.","code":"no_match","stage":"search"}}"""))
            .SubmitLinkAsync("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", new TranscribeOptions());

        Assert.Equal(("TRANS_LINK_REFUSED", "metadata", "refused"), (blocked.Error.Code, blocked.Error.Stage, blocked.Error.Cause));
        Assert.Equal(("TRANS_INVALID_LINK", "search", "no_match"), (noMatch.Error.Code, noMatch.Error.Stage, noMatch.Error.Cause));
    }

    [Fact]
    public async Task A_chosen_section_reaches_the_worker_and_an_unchosen_one_is_not_sent()
    {
        var handler = new CapturingHandler();
        var client = new TranscriptionApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        await client.SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions { MaxSeconds = 360, StartSeconds = 65, EndSeconds = 95.5 });
        Assert.Equal("65", FormField(handler.Body, "start_seconds"));
        Assert.Equal("95.5", FormField(handler.Body, "end_seconds"));
        Assert.Equal("360", FormField(handler.Body, "max_seconds"));

        await client.SubmitLinkAsync("https://youtu.be/dQw4w9WgXcQ", new TranscribeOptions { MaxSeconds = 60 });
        Assert.DoesNotContain("start_seconds", handler.Body);
        Assert.DoesNotContain("end_seconds", handler.Body);
    }

    [Theory]
    [InlineData("""{"provider":"youtube","url":"https://www.youtube.com/watch?v=dQw4w9WgXcQ","title":"Way Maker","artist":"Sinach","thumbnail_url":"https://i.ytimg.com/vi/x/hq.jpg","duration_seconds":213.0}""")]
    [InlineData("""{"provider":"youtube","url":"https://www.youtube.com/watch?v=dQw4w9WgXcQ","title":"Way Maker","artist":"Sinach","thumbnailUrl":"https://i.ytimg.com/vi/x/hq.jpg","durationSeconds":213}""")]
    public async Task A_resolved_link_is_read_in_either_spelling(string payload)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload);

        var source = await Client(handler).ResolveLinkAsync("https://youtu.be/dQw4w9WgXcQ");

        Assert.True(source.IsSuccess);
        Assert.Equal("Way Maker", source.Value.Title);
        Assert.Equal("Sinach", source.Value.Artist);
        Assert.Equal("https://i.ytimg.com/vi/x/hq.jpg", source.Value.ThumbnailUrl);
        Assert.Equal(213, source.Value.DurationSeconds);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://worker/v1/links/resolve", request.Uri!.ToString());
        Assert.Equal("""{"url":"https://youtu.be/dQw4w9WgXcQ"}""", request.Body);
    }

    [Fact]
    public async Task A_resolved_link_without_a_length_says_so()
    {
        const string payload = """{"provider":"spotify","url":"https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT","title":"Never Gonna Give You Up","artist":"Rick Astley","thumbnail_url":null,"duration_seconds":null}""";

        var source = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).ResolveLinkAsync("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT");

        Assert.Null(source.Value.DurationSeconds);
        Assert.Null(source.Value.ThumbnailUrl);
    }

    [Fact]
    public async Task A_link_the_worker_cannot_resolve_is_an_invalid_link_and_a_worker_that_is_away_is_said_so_plainly()
    {
        var refused = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.UnprocessableEntity, """{"detail":"could not read the page"}"""))
            .ResolveLinkAsync("https://spotify.link/qKr2CFxMQwb");
        var broken = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.InternalServerError, "Traceback (most recent call last)"))
            .ResolveLinkAsync("https://youtu.be/dQw4w9WgXcQ");
        var away = await Client(StubHttpMessageHandler.Throwing(new HttpRequestException("Connection refused")))
            .ResolveLinkAsync("https://youtu.be/dQw4w9WgXcQ");

        Assert.Equal(TranscriptionErrors.InvalidLink, refused.Error);
        Assert.Equal(TranscriptionErrors.ServiceUnavailable, broken.Error);
        Assert.Equal(TranscriptionErrors.ServiceUnavailable, away.Error);
        Assert.DoesNotContain("Traceback", broken.Error.Message);
        Assert.DoesNotContain("refused", away.Error.Message);
    }

    [Fact]
    public async Task A_jobs_source_carries_the_section_and_the_songs_length()
    {
        const string payload = """
            {"status":"processing","progress":0.3,"stage":"fetching","queuePosition":null,
             "source":{"provider":"youtube","url":"https://youtu.be/dQw4w9WgXcQ","title":"Way Maker","artist":"Sinach","thumbnailUrl":null,
                       "startSeconds":65.0,"endSeconds":95.0,"durationSeconds":213.0}}
            """;

        var job = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1");

        var source = job.Value.Source!;
        Assert.Equal(65, source.StartSeconds);
        Assert.Equal(95, source.EndSeconds);
        Assert.Equal(213, source.DurationSeconds);
        Assert.Null(source.Preview);

        // Written by the client's own DTO serialiser and read back, as the result cache does.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var json = JsonSerializer.Serialize(source, options);
        Assert.Contains("\"startSeconds\":65", json);
        Assert.Contains("\"durationSeconds\":213", json);
        Assert.Equal(source, JsonSerializer.Deserialize<SourceDto>(json, options));
    }

    [Fact]
    public async Task A_source_from_before_sections_reads_with_none()
    {
        const string payload = """{"status":"processing","source":{"provider":"youtube","url":"https://youtu.be/x","title":"T","artist":"A","thumbnailUrl":null}}""";

        var job = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, payload)).GetJobAsync("j1");

        Assert.Null(job.Value.Source!.StartSeconds);
        Assert.Null(job.Value.Source.EndSeconds);
        Assert.Null(job.Value.Source.DurationSeconds);
    }

    private static TranscriptionApiClient Client(HttpMessageHandler handler)
        => new(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

    /// <summary>The value of one multipart form field, as the request body spelled it.</summary>
    private static string? FormField(string body, string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            body, $"name={name}\\r?\\n(?:[^\\r\\n]+\\r?\\n)*\\r?\\n([^\\r\\n]*)");
        return match.Success ? match.Groups[1].Value : null;
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("""{"jobId":"j1"}""") };
        }
    }

    [Fact]
    public void A_harmonise_answer_keeps_the_four_part_score()
    {
        const string payload = """{"parts":{"bass":{"notes":[],"solfaLines":[]}},"partsMusicxml":"<satb/>"}""";

        var answer = JsonSerializer.Deserialize(payload, ApiJsonContext.Default.HarmoniseResponse)!;

        Assert.Equal("<satb/>", answer.PartsMusicXml);
        Assert.Equal(["bass"], answer.Parts!.Keys);
    }
}

public sealed class QueuedJobContractTests
{
    [Fact]
    public void A_waiting_job_carries_its_place_in_line()
    {
        const string payload = """{"status":"pending","progress":0.0,"stage":"queued","queuePosition":2}""";
        var job = JsonSerializer.Deserialize(payload, ApiJsonContext.Default.JobResponse)!;
        Assert.Equal("queued", job.Stage);
        Assert.Equal(2, job.QueuePosition);
    }
}

public sealed class UnreachableWorkerTests
{
    [Fact]
    public async Task A_worker_that_cannot_be_reached_is_reported_in_plain_words()
    {
        var handler = new ThrowingHandler(new HttpRequestException("Name or service not known (transcriber:8000)"));
        var client = new TranscriptionApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://worker/") }, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);
        var result = await client.GetJobAsync("job-1");
        Assert.True(result.IsFailure);
        Assert.Equal("The transcription service is unavailable. Try again shortly.", result.Error.Message);
        Assert.DoesNotContain("transcriber", result.Error.Message);
    }

    private sealed class ThrowingHandler(Exception ex) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw ex;
    }
}
