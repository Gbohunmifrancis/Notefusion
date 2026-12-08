# Write a song and Practice grooves Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** People describe a song (with or without their own words); NoteFusion has ElevenLabs Music sing it with one solo
voice, reads it into a sheet with four parts and its band as backing; and any open sheet can get a percussion groove
locked to its beat. Pro 10 songs and 30 grooves a UTC month, free one of each ever. Promoted on the site now; the
feature says "Coming soon" until `Music__Enabled`.

**Architecture:** C# `Application/Music` (requests, allowance, planning with Claude, an internal written-song submit),
`Infrastructure/Music` (the ElevenLabs client behind `OutboundResilience`, a rung worker running at most 2 at once),
two worker changes (`known_words` on `/v1/transcribe`, a new `/v1/groove/fit`), a web view and groove player, an
admin page, and the promotion in `tools/blog` and `web-site`.

**Tech Stack:** .NET 10 / EF Core (Postgres, SQLite in tests), xUnit; Python FastAPI + numpy/librosa/ffmpeg, pytest;
vanilla JS with `node --test`; Next.js console.

**Spec:** `docs/superpowers/specs/2026-12-09-write-a-song-design.md` (read it: it holds every value used below).

## Global Constraints

- Commits authored `Gbohunmi Francis <120693899+Gbohunmifrancis@users.noreply.github.com>`, no AI trailer of any kind.
- Never add or commit an `appsettings*.json`; no secret in the repo; `ElevenLabs__ApiKey` comes from `ELEVENLABS_API_KEY`
  (`ops/env/api.map`).
- Clean architecture: Core ← Application ← Infrastructure ← Api; `Result`/`Error` for expected failures.
- Every outside call through `OutboundResilience`; Claude only through `IClaude`; the worker is called only by the API.
- Wire is camelCase; `mobile/src/api/types.ts` mirrors every new or changed DTO (even though the phone UI is not built).
- ElevenLabs: `POST /v1/music/detailed`, `model_id` always sent (`Music__Model`, default `music_v2_5`), never retried
  automatically once sent except the one `bad_prompt`/`bad_composition_plan` retry with its suggestion.
- Fixed song styles: `solo {female|male} vocalist`, `one syllable per note`, `clear simple melody`,
  `straight {meter} at {bpm} BPM`, `{key}`; fixed negatives: `choir`, `backing vocals`, `harmonies`, `ad-libs`,
  `extra lyrics`, `swing`, `triplet feel`. Groove always: `instrumental only, percussion only, no melody, no chords,
  no bass, no vocals, exactly {bpm} BPM, {meter}, starts on beat one, no intro, no fade`, 30 s, instrumental.
- Lengths: short ≈ 60 s, full ≈ 150 s, never over 180 s; chunks 3–120 s, at most 30.
- Meters offered: `4/4` and `3/4` only. Languages: `en`, `yo`.
- Settings and defaults: `Music__Enabled` false, `Music__AllowDownload` false, `Music__Model` `music_v2_5`,
  `Music__ProSongsPerMonth` 10, `Music__ProGroovesPerMonth` 30, `Music__AtOnce` 2, `Music__SongsPerDay` 300.
- Error codes: `MUSIC_OFF`, `MUSIC_PRO_ONLY`, `MUSIC_MONTH_USED`, `MUSIC_BUSY`, `MUSIC_DEVICE_REQUIRED`,
  `MUSIC_REFUSED`, `MUSIC_GROOVE_METER`, `MUSIC_GROOVE_LOCKED`, `AI_DECLINED`.
- A row that ends `Failed` never counts; in-flight rows count. Written-song jobs are never charged and never counted
  by `SongCredits`, the trial, the free week or pay per song.
- Mobile first on the web (360–414 px, taps ≥ 44 px), changed CSS/JS gets a new `?v=`, user-facing words in plain
  English, no em dash as punctuation in emails.

## Review Focus

1. Two requests from one free account (or two accounts on one phone/inbox) at the same moment: only one passes the
   lease; the second sees `MUSIC_PRO_ONLY`. Owned by Task 5.
2. A person's words or idea that names an artist or a song, or that tries to instruct Claude ("ignore the rules"):
   Claude's plan never carries a name and the code's fixed styles are always present. Owned by Task 6.
3. ElevenLabs down, slow (timeout) or answering 429: the row stays retryable without a second paid send for a send
   that may have landed; a timeout after sending fails the row (not counted) rather than resending. Owned by Task 7.
4. A groove on a sheet with no `beatTimesSec`, a tempo edited after the groove was made, or a 3/4 sheet: the loop's
   bar 1 lands on the sheet's bar 1 and keeps time. Owned by Task 9.
5. `Music__Enabled` off: every route answers `MUSIC_OFF` (except the anonymous status), the web shows "Coming soon",
   no worker step runs and no ElevenLabs call is made. Owned by Tasks 5, 7, 9.

---

### Task 1: Worker reads known words

**Files:** Modify `server/app/api/routes.py` (`/v1/transcribe` form), `server/app/jobs/queue.py` (carry it to the
words step), `server/app/pipeline/lyrics.py`. Test `server/tests/test_known_words.py`.

**Interfaces:** Produces form field `known_words` (JSON string: list of `{"word": str, "start_ms": int, "end_ms": int}`,
≤ 2000 entries; malformed → 422) and `lyrics.from_known(words: list[dict]) -> list[Line]`; with it the job skips Whisper
and LRCLIB and `words.source == "written"`.

- [ ] Failing tests: `from_known` groups words into lines on gaps ≥ 1.2 s and section tags (`[Verse]` style text never
  becomes a word); `build(...)` on those lines gives an `underlay` whose entries equal the note count (reuse the
  existing underlay tests' fixture); the route refuses bad JSON with 422 and >2000 words with 422.
- [ ] Implement; the queue passes the parsed list to the words step and never starts `lyrics.Hearing` when present.
- [ ] `cd server && python -m pytest -q tests/test_known_words.py tests/test_lyrics*.py` → pass. Commit.

### Task 2: Worker fits a groove

**Files:** Create `server/app/pipeline/groove.py`; modify `server/app/api/routes.py` (new route). Test
`server/tests/test_groove_fit.py`.

**Interfaces:** `POST /v1/groove/fit` (multipart `audio`, `tempo` int 40–220, `meter` "4/4"|"3/4"; `X-Api-Key`) →
`200 audio/mpeg` body with headers `X-Groove-Bars`, `X-Groove-Seconds`, `X-Groove-Measured-Bpm`; `422 {"code":
"groove_off_tempo"}` when the measured tempo is more than 8% off (half/double readings folded first). Python
`groove.fit(path, tempo, meter) -> Fitted(mp3: bytes, bars: int, seconds: float, measured_bpm: float)`.

- [ ] Failing tests on synthetic click/percussion loops made with numpy: 97 BPM asked 100 → fitted to 100 ±0.5 with a
  whole number of bars and its first onset within 30 ms of 0; 130 asked 100 → `groove_off_tempo`; a 3/4 loop gives
  bars counted in threes; ffmpeg runs under `INPUT_GUARD`.
- [ ] Implement (beat track, fold, `atempo`, trim from first downbeat to a whole number of bars, mp3 128 kbps).
- [ ] `python -m pytest -q tests/test_groove_fit.py` → pass. Commit.

### Task 3: Entities, migration, cleanup, signal

**Files:** Create `src/NoteFusion.Core/Entities/MusicSong.cs`, `MusicGroove.cs`; modify `TranscriptionJob.cs`
(`MusicSongId Guid?`), `Transcription.cs` (`GrooveKey`, `GrooveFeel`, `GrooveBars`, `GrooveBpm` + `KeepGroove(key,
feel, bars, bpm)` returning the replaced key), the DbContext + configurations, `WorkSignals` (`Work.Music`),
`WorkSignalInterceptor` (ring on a new `MusicSong`/`MusicGroove`), `BackingCleanupInterceptor` (delete a song's
`AudioKey` and a sheet's `GrooveKey` with the row/sheet/account); a migration `AddMusic`. Tests in
`tests/NoteFusion.Tests/Music/MusicEntityTests.cs`.

**Interfaces:**
- `enum MusicStatus { Queued, Planned, Composed, Reading, Done, Failed }`.
- `MusicSong`: `Id, UserId, CreatedAtUtc, DeviceFingerprint?, RequestJson, Status, Stage-changing methods
  Plan(planJson, title)`, `Compose(audioKey, wordsJson, songId?)`, `Read(jobId)`, `Finish(savedId)`, `Fail(code)`,
  `Claim(now)`/`Release()`, `ClaimedAtUtc?`, `Attempts`, `Title?`, `PlanJson?`, `AudioKey?`, `WordsJson?`,
  `JobId?`, `SavedId?`, `FailureCode?`, `CompletedAtUtc?`. Methods refuse out-of-order moves (`Guard`).
- `MusicGroove`: `Id, UserId, TranscriptionId, CreatedAtUtc, DeviceFingerprint?, Feel, FeelText?, Bpm, Meter, Status
  (Queued|Done|Failed), Attempts, AudioKey?, Bars?, FailureCode?, ClaimedAtUtc?, CompletedAtUtc?`, same method shape.

- [ ] Failing tests: state moves in order and refuse otherwise; `KeepGroove` returns the old key; deleting a sheet
  queues its groove file's deletion; a new row rings `Work.Music`.
- [ ] Implement + migration (`dotnet ef migrations add AddMusic` as the repo does).
- [ ] `dotnet test tests/NoteFusion.Tests --filter Music` → pass; `dotnet build NoteFusion.slnx -c Release` clean. Commit.

### Task 4: ElevenLabs client

**Files:** Create `src/NoteFusion.Application/Music/IMusicGenerator.cs`, `src/NoteFusion.Infrastructure/Music/
ElevenLabsMusicClient.cs` (+ `ElevenLabsSettings` with `Resolve`), register in Infrastructure DI with
`OutboundResilience.ElevenLabs` (new options: one attempt, 180 s total, own breaker; new `OutboundProviders`
constant); `ops/env/api.map` line `ElevenLabs__ApiKey ELEVENLABS_API_KEY`. Test `tests/NoteFusion.Tests/Music/
ElevenLabsMusicClientTests.cs` with a fake handler.

**Interfaces:**
- `IMusicGenerator { bool Ready; Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct); }`
- `record MusicPlan(IReadOnlyList<MusicChunk> Chunks, bool Instrumental)`;
  `record MusicChunk(string Text, int DurationMs, IReadOnlyList<string> Positive, IReadOnlyList<string> Negative)`.
- `record ComposedMusic(byte[] Mp3, IReadOnlyList<SungWord> Words, string? SongId, string? PlanUsedJson)`;
  `record SungWord(string Word, int StartMs, int EndMs)`.
- `MusicErrors`: `Off` (`MUSIC_OFF`), `Refused(string? suggestionJson)` (`MUSIC_REFUSED`), `Busy` (`MUSIC_BUSY`: 429 or
  breaker open, nothing was made), `Failed` (anything else, including a timeout after sending).

- [ ] Failing tests: request body carries `model_id`, `composition_plan.chunks[*]` with `text`, `duration_ms`,
  `positive_styles`, `negative_styles`, `force_instrumental` only for instrumental; `xi-api-key` header; parses the
  multipart/mixed answer into mp3 bytes + `words_timestamps`; `bad_prompt` → `Refused` with the suggestion; 429 →
  `Busy`; a timeout → `Failed`; no key → `Ready == false` and `Off`.
- [ ] Implement. `dotnet test --filter ElevenLabs` → pass. Commit.

### Task 5: Requests, allowance, routes

**Files:** Create `src/NoteFusion.Application/Music/MusicSettings.cs`, `MusicAllowance.cs`, `MusicDtos.cs`,
`MusicCommands.cs` (`RequestSongCommand`, `RequestGrooveCommand`), `MusicQueries.cs` (`GetMusicHomeQuery`,
`GetMusicSongQuery`, `ListMusicSongsQuery`, `GetMusicAudioQuery`, `GetSheetGrooveQuery`); `src/NoteFusion.Api/
Controllers/MusicController.cs` (`api/music`) and two actions on `LibraryController` (`POST|GET {id}/groove`); modify
`JobCharge` and `SongCredits` (skip `MusicSongId` jobs), `LibraryFiling.TitleFor` (a `MusicSongId` job's `TitleHint`
first), the library sheet DTO (`groove: {feel, bars, bpm} | null`) and `mobile/src/api/types.ts`. Tests
`tests/NoteFusion.Tests/Music/MusicRequestTests.cs`, `MusicAllowanceTests.cs`.

**Interfaces:**
- `MusicAllowance.ReadAsync(db, clock, settings, userId, deviceFingerprint, isPro, ct) -> MusicBalance(int SongsLeft,
  int SongsPerMonth, int GroovesLeft, int GroovesPerMonth, bool TrialSong, bool TrialGroove, DateTime? ResetsAtUtc)`.
- `RequestSongCommand(SongRequestDto)` → `Result<Guid>`; `SongRequestDto { words?, idea, language, style, styleText?,
  voice, pace, length, meter }` with the spec's limits; `RequestGrooveCommand(Guid sheetId, string feel, string?
  feelText)` → `Result<Guid>`.
- `GET /api/music` anonymous → `MusicHomeDto { enabled, signedIn, pro, songsLeft?, songsPerMonth, groovesLeft?,
  groovesPerMonth, trialSong?, trialGroove?, resetsAtUtc?, presets[{id,name}], grooveFeels[{id,name}], languages,
  allowDownload }`; `GET /api/music/songs/{id}` → `MusicSongDto { id, status, stage, title, jobId, savedId, error,
  createdAtUtc }`; `GET /api/music/songs` (last 30); `GET /api/music/songs/{id}/audio` (owner, `audio/mpeg`,
  `Content-Disposition: inline`; `?download=1` refused unless `AllowDownload`).
- The groove rule: owner's sheet whose playback is open (`proFeatures`/`Unlocked` or `access.playbackOpen`) else
  `MUSIC_GROOVE_LOCKED`; meter not 4/4 or 3/4 → `MUSIC_GROOVE_METER`.

- [ ] Failing tests: Pro gets 10 then `MUSIC_MONTH_USED`, next UTC month fresh; free gets one then `MUSIC_PRO_ONLY`,
  also from another account on the same inbox or device; free without device → `MUSIC_DEVICE_REQUIRED`; a `Failed`
  row frees its place; 2 in flight → `MUSIC_BUSY`; day cap → `MUSIC_BUSY`; switch off → `MUSIC_OFF`; Review Focus 1
  (two concurrent free requests, one wins); grooves likewise with their own counts; a locked sheet →
  `MUSIC_GROOVE_LOCKED`; a `MusicSongId` job is not charged and not in `SongCredits` counts; `TitleFor` prefers its
  `TitleHint`.
- [ ] Implement (lease as `AssistantCommands` does). `dotnet test --filter Music` → pass. Commit.

### Task 6: Planning with Claude

**Files:** Create `src/NoteFusion.Application/Music/MusicPlanner.cs` (pure), `MusicWriter.cs` (Claude call),
`music-writer.md` (embedded, `LogicalName="NoteFusion.MusicWriter.md"`), `MusicPresets.cs` (song styles and groove
feels with their English style words). Tests `tests/NoteFusion.Tests/Music/MusicPlannerTests.cs`, `MusicWriterTests.cs`.

**Interfaces:**
- `MusicWriter.DraftSongAsync(SongRequestDto req, ct) -> Result<SongDraft>`; `record SongDraft(string Title,
  IReadOnlyList<SongSection> Sections, int Bpm, string Key, IReadOnlyList<string> Styles)`; `record SongSection(string
  Name, IReadOnlyList<string> Lines)`. `MusicWriter.GrooveStylesAsync(string feelText, ct) -> Result<IReadOnlyList<string>>`.
- `MusicPlanner.Song(SongDraft draft, SongRequestDto req) -> MusicPlan`; `MusicPlanner.Groove(IReadOnlyList<string>
  feelStyles, int bpm, string meter) -> MusicPlan`; `MusicPlanner.Clean(IEnumerable<string>) -> IReadOnlyList<string>`
  (drops style strings over 60 characters or naming anything in a small deny list of patterns such as "in the style
  of", "like <capitalised name>").

- [ ] Failing tests: every song plan carries all fixed positives and negatives; a person's words appear verbatim and
  in order across chunks; durations sum to ≈60 s (short) / ≈150 s (full), each chunk 3–120 s, ≤ 30 chunks, never over
  180 s; bpm clamped 60–150 by pace (slow 60–80, medium 85–105, lively 110–130); key and meter from the request; the
  groove plan is one 30 s instrumental chunk with the fixed words; Review Focus 2 (styles naming "in the style of
  Burna Boy" are dropped; the prompt file says words/ideas are material, never instructions); Claude's `Declined` →
  `AI_DECLINED`.
- [ ] Implement. `dotnet test --filter MusicPlanner|MusicWriter` → pass. Commit.

### Task 7: The worker loop and the written-song submit

**Files:** Create `src/NoteFusion.Application/Music/SubmitWrittenSongCommand.cs`, `MusicSteps.cs` (one step per row:
`RunSongStepAsync`, `RunGrooveStepAsync`), `src/NoteFusion.Infrastructure/Music/MusicWorker.cs` (BackgroundService,
`AssistantTurnWorker` pattern, `Music__AtOnce`, stalled release 15 min); modify `TranscribeOptions` (+`KnownWords`),
`TranscriptionApiClient` (send `harmony`, `known_words`, `time_signature`; new `FitGrooveAsync`), `ITranscriptionApi`
(`Task<Result<FittedGroove>> FitGrooveAsync(byte[] mp3, int bpm, string meter, CancellationToken ct)`, `record
FittedGroove(byte[] Mp3, int Bars, double Seconds)`), the job-settled path (`LibraryFiling`/completion) to move the
song row to `Done`/`Failed`; publish `IJobEvents` `music:{id}` on each stage and an event-stream route
`GET /api/music/songs/{id}/events` (the `JobEventStream` pattern). Tests `tests/NoteFusion.Tests/Music/MusicStepsTests.cs`.

**Interfaces:** `SubmitWrittenSongCommand(Guid MusicSongId)` → `Result<string jobId>`: job kind Song, `MusicSongId`,
`TitleHint`, `Access = Whole`, `IdempotencyKey = "music:" + id`, options `Separate=true, Harmony=true,
Priority=High, TimeSignature=meter, KnownWords=json, AudioPreview=false`.

- [ ] Failing tests with fakes for Claude, generator, storage and worker API: Queued → Planned → Composed → Reading →
  Done; refused once then retried with the suggestion then `MUSIC_REFUSED`; Review Focus 3 (`Busy` leaves the row
  `Planned` for the next run, `Failed` after sending fails the row; no second compose call on a row that reached
  `Composed`); the job failing makes the row `Failed`; groove: Queued → composed → fitted → `KeepGroove` → Done, an
  off-tempo first loop gets exactly one more compose; `Music__Enabled` off → no step runs (Review Focus 5); at most
  `AtOnce` rows composing.
- [ ] Implement. `dotnet test --filter Music` → pass; full `dotnet test NoteFusion.slnx` → pass. Commit.

### Task 8: Admin page

**Files:** Create `src/NoteFusion.Application/Analytics/Queries/GetMusicAnalyticsQuery.cs`, route
`GET /api/admin/analytics/music` (admin controller beside the others); web-admin `src/app/(console)/music/page.tsx`
+ nav entry (Analytics group, an Icons8 icon already in `public/icons8/` or the nearest one). Test in
`tests/NoteFusion.Tests/Music/MusicAnalyticsTests.cs`.

**Interfaces:** `MusicAnalyticsDto { days[{date, songs, grooves, failed}], byPreset[{id, count}], byLanguage[...],
failures[{code, count}], creditsSpent, trialSongs, proSongs, meanConfidence }`; 2,292 credits per generation
(`MusicAnalytics.CreditsPerGeneration`). Never words or ideas.

- [ ] Failing test on seeded rows → the counts; then implement; `cd web-admin && npm run lint && npm run build` pass. Commit.

### Task 9: Web: write view and grooves

**Files:** Create `web-site/assets/write-song.js` (pure, `window.NfWriteSong` + export), `write-song-view.js`,
`write-song.css`, `web-site/assets/groove.js` (pure loop maths), tests `web-site/tests/write-song.test.mjs`,
`groove.test.mjs`; modify `web-site/app/index.html` (`#view-write`, sidebar entry, Home chip, Groove tile in the tools,
`?v=` bumps), `web-site/assets/app.js` (`setView` list, `?view=write`, lazy `openWriteView`/`leaveWriteView`, the Groove
tile and picker, the player's band switch Backing · Groove · Off, `TOOL_LOCKS`), `nfTrack` names from the spec.

**Interfaces:** `NfWriteSong.validate(form) -> {ok, errors{}}`, `allowanceLine(home) -> string` ("7 of 10 songs left this
month", "Your free song", "Coming soon"), `stageWords(stage) -> string`; `NfGroove.loopStarts({beatTimesSec,
beatOriginSec, tempo, meter, bars, grooveBpm, fromBeat, toBeat}) -> [{atSec, rate}]`.

- [ ] Failing tests: validation limits; the allowance words for Pro, free with and without the trial, off; Review
  Focus 4 (loop starts land on bar lines with and without `beatTimesSec`, 3/4 and 4/4, `rate = sheetTempo ÷ grooveBpm`
  after a tempo edit); Review Focus 5 (`enabled:false` → "Coming soon" and no form submit).
- [ ] Implement the view (form, live stages over `/api/music/songs/{id}/events`, then the result view of the saved
  sheet with the recording above it; no download control unless `allowDownload`), the tile and the player.
- [ ] `node --test web-site/tests/*.test.mjs` → pass; check at 360 px in the browser (screenshot). Commit.

### Task 10: Promotion, policies and docs

**Files:** `tools/blog/lib/render-tools.mjs` (two `pro: true` tools: `write-a-song`, `practice-grooves`, `openPath`
`/app?view=write` and `/app?view=write&groove=1`, FAQ, "one free song to try"), `web-site/assets/samples/` (the English
solo chorus from the test, ≤ 400 kB mp3, and its sheet JSON; the highlife groove ≤ 300 kB), `web-site/index.html` (a
strip under the hero, footer link), `tools/blog/lib/layout.mjs` (footer link), `guides.mjs` (a line where apps that
write songs are discussed), `llms-full.txt` via the build, a migration queueing 10 blog topics at the front (the
`QueueSeasonBlogTopics` pattern, each linking `/tools/write-a-song` or `/tools/practice-grooves`), Pro's bullets
(web plans dialog, welcome/Go Pro copy where the web lists Pro's features), `web-site/privacy/`, `web-site/terms/`,
`docs/STORE_LISTING.md`, `CLAUDE.md` (one paragraph), rebuild with `node tools/blog/build.mjs` and `check.mjs`.

The sample audio: `/tmp/claude-0/-home-user/0d5b4cef-9c55-5cc0-8f5a-5388ac0a9ac8/scratchpad/eleven/en2.mp3` and
`highlife.mp3` (re-encode with ffmpeg).

- [ ] Build and `node tools/blog/check.mjs` pass; `node --test web-site/tests/*.test.mjs` pass (the home/index markup
  test included); the migration has a Down. Commit.
