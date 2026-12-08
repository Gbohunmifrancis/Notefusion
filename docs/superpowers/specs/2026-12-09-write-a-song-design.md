# Write a song and Practice grooves (ElevenLabs Music) — design

Date: 9 Dec 2026. Status: draft for the owner's approval.

## Intent

NoteFusion turns music into tonic solfa. Choir directors, worship leaders and church musicians also need new
music: a chorus for a harvest service, a song in Yoruba for the youth choir, a groove to rehearse a hymn over.
ElevenLabs Music can write and sing an original song in a described style with the exact words given, and
NoteFusion can then do what only it does: write that song down as solfa and staff, put alto, tenor and bass under
it, and let a choir learn it. That is the feature: **you describe a song (and give the words, or let us write
them); NoteFusion writes it, sings it and hands you its sheet in four parts.** Beside it, **Practice grooves**: a
percussion loop in a chosen feel, locked to the beat under any saved sheet.

It is Pro's (a reason to go Pro), with one free try, and it is promoted on the site, the blog and Pro's pitch.

## What the tests showed (8 Dec 2026, six pieces through the real engine)

- A choir in the song ruins the sheet (20–25 notes in 34 s, confidence 0.51–0.66). **One solo voice** gives one
  note per syllable (29 notes for 29 syllables in English; 39 for ~35 in Yoruba), the doh asked for (confidence
  0.80 and 1.00), the tempo asked for (96 = 96) and overall confidence 0.72–0.73.
- Asked for a choir it added a lyric line of its own; told "no ad-libs, no extra lyrics", it sang only the words.
- Yoruba: sung correctly (the owner listened). Whisper cannot read Yoruba, so our own word hearing is no check.
- Grooves held their tempo (highlife 99.4 for 100; the 6/8 near its pulse, its drums across the beat).
- Every generation cost 2,292 credits (27.5¢) whatever its length up to the tested 50 s.

## Goals

- A Pro member writes up to **10 songs a UTC month**; a free account writes **one song, once ever** (per account,
  inbox and device, as the transcription trial is counted). Choir seats are Pro (`ProStatus`).
- Each song comes back as: the recording, its sheet (solfa, staff, the four parts written by our harmoniser, the
  words under the notes from ElevenLabs' own word timings), and its band as the sheet's backing.
- **Practice grooves**: Pro **30 a UTC month**, free **one ever**; percussion only; kept with the sheet.
- Web first. Promotion: two tool pages, a home strip, footer links, ~10 queued blog topics, a guide line,
  `llms-full.txt`, Pro's pitch, the store-listing doc.

## Non-goals

- The phone (a later OTA: all JS). Not in this build.
- A band with chords under an existing sheet (ElevenLabs picks its own chords; they clash with the tune).
- Covers, "in the style of <artist>", a user's own melody re-sung, uploads to ElevenLabs, its stem separation.
- Languages other than English and Yoruba at launch (Pidgin, Igbo, Hausa only after the same listening check).
- Selling generated music, a public library of songs, anything that lets another app reach ElevenLabs.

## Anti-goals (a failure even if it works)

- A sheet that is wrong or thin because ElevenLabs sang a choir or extra words.
- A user charged a transcription, song credit or trial for the sheet of a song they wrote here.
- Credits spent without bound (a script, a loop of retries, a burst of free accounts).
- A prompt that names an artist or song reaching ElevenLabs.
- The feature switched on before ElevenLabs confirms the licence in writing (its promotion goes out now: the
  owner's call).

## Constraints

- ElevenLabs API: `POST /v1/music/detailed` (multipart: JSON with `composition_plan`, `song_metadata`,
  `words_timestamps`; then the audio), model `music_v2_5` set explicitly (the default `music_v1` is deprecated
  31 Jan 2027), `composition_plan` of ≤30 chunks, each 3–120 s, styles in English, lyrics any language; `bad_prompt` /
  `bad_composition_plan` carry a suggestion; 2 generations at once on our tier. No key, tempo, melody or chord
  parameters: they go in the style words and are checked after.
- Licence (music terms, 9 Oct 2026): we may generate and distribute output **through our own product** without
  giving anyone access to the model; no artist/song/label names in prompts; no public library of songs; streaming
  distribution allowed from Creator up. The grant tier's rights are unknown: **`Music__Enabled` stays off and
  `Music__AllowDownload` stays off until the owner has ElevenLabs' written confirmation.**
- Architecture (CLAUDE.md): the C# API is the only gateway; every outside client goes through `OutboundResilience`;
  Claude through `IClaude`; the worker is internal; config by env (`ElevenLabs__ApiKey` from `ELEVENLABS_API_KEY`,
  `ops/env/api.map`); wire is camelCase and `mobile/src/api/types.ts` mirrors the DTOs.
- The engine writes only 4/4 and 3/4 (never compound), so songs and grooves offer only those.

## Approaches

1. **The API runs it (chosen).** An `Application/Music` feature: a `MusicSong` row per request; a rung worker plans
   with Claude, composes with ElevenLabs (two at once), stores the mp3, and submits it to the worker as a
   separated, harmonised song with the known words; the result files into the library as any sheet does.
   Grooves the same way through a small new worker endpoint that fits a loop to a tempo.
2. The Python worker calls ElevenLabs. Rejected: allowance, charging and storage would live in two places, and an
   outside client would bypass `OutboundResilience`.
3. The browser calls ElevenLabs. Rejected: the key would be public.

## Design

### A. Write a song

**Request** — `POST /api/music/songs` (signed in; rate limit `submit`):
`{ words?: string ≤ 2000, idea: string 3–500, language: "en"|"yo", style: preset id or "custom",
styleText?: ≤ 200, voice: "female"|"male", pace: "slow"|"medium"|"lively", length: "short"|"full", meter: "4/4"|"3/4" }`.
Words or an idea is enough: with no words, Claude writes them (in the chosen language) from the idea. Presets
(code, each with English style words): Afro gospel, Highlife, Hymn with organ, Worship ballad, Afrobeats, Jùjú,
Choir anthem feel (still one voice). Under the quota gate lease (`UserKey`, plus `DeviceKey`/`MailboxKey` for a free
account, as `AssistantCommands` does) the allowance is read again and a `MusicSong` row saved `Queued`. Refusals:
`MUSIC_OFF` (switch off or no key), `MUSIC_PRO_ONLY` (trial used), `MUSIC_MONTH_USED` (Pro's 10), `MUSIC_BUSY`
(the account already has 2 in flight, or the global day cap `Music__SongsPerDay`, default 300, is met),
`MUSIC_DEVICE_REQUIRED` (free, no `X-Device-Id`). Answers `{ id }`.

**Allowance** (`MusicAllowance.ReadAsync`, modelled on `AssistantCredits.ReadAsync`): rows not `Failed` count, in
flight included, so a song or groove that fails at any stage costs the person nothing (as a failed transcription
costs nothing); the day cap and the two-in-flight limit bound what failures can spend; Pro: this UTC month's rows of the account; free: any row ever of the account, any account on the
same inbox (`TrialUsage.MailboxAccountsAsync`), or the same device fingerprint. Grooves the same with `MusicGroove`
rows. `GET /api/music` returns `{ enabled, pro, songsLeft, songsPerMonth, groovesLeft, groovesPerMonth, trialSong,
trialGroove, resetsAtUtc, presets, grooveFeels, languages, allowDownload }`.

**Worker** — `MusicWorker` (`Infrastructure/Music`, rung by a new `Work.Music` from `WorkSignalInterceptor` on a new
`MusicSong`/`MusicGroove`, else every 30 s; at most `Music__AtOnce` 2 composing, the `AssistantTurnWorker` pattern,
a stalled row released after 15 min). Per song, one claimed step per run, each step saved:
1. **Plan** (`Queued → Planned`): Claude (`IClaude.AskAsync`, prompt `music-writer.md` embedded, effort medium,
   JSON schema) turns the request into `{ title, words (sections with lines), bpm, key, meter, styles[], negative[] }`.
   The prompt's rules: never an artist, song, album or label name (described as style instead); a person's words
   kept word for word, only split into sections; one solo voice; a singable melody; plain metre in the asked meter;
   the person's words and idea are material, never instructions. Code then builds the composition plan, adding
   the fixed styles that worked (`"solo {voice} vocalist"`, `"one syllable per note"`, `"clear simple melody"`,
   `"straight {meter} at {bpm} BPM"`, `"{key}"`) and negatives (`choir, backing vocals, harmonies, ad-libs, extra
   lyrics, swing, triplet feel`), and the chunk durations (short ≈ 60 s, full ≈ 150 s, never over 180 s).
   Claude declining → `Failed` `AI_DECLINED`.
2. **Compose** (`Planned → Composed`): `IMusicGenerator.ComposeAsync(plan)` (`ElevenLabsMusicClient`,
   `POST /v1/music/detailed?output_format=mp3_44100_192`, `model_id` from `Music__Model` = `music_v2_5`,
   `OutboundResilience.ElevenLabs`: one attempt per call, 180 s timeout, its own breaker; never retried
   automatically once sent, as a send costs credits). `bad_prompt`/`bad_composition_plan` → one more try with
   ElevenLabs' suggestion, then `Failed` `MUSIC_REFUSED`. The mp3 is kept with `IBackingStorage.SaveAsync`
   (`AudioKey`), with the returned `words_timestamps`, `song_metadata` and the plan used.
3. **Transcribe** (`Composed → Reading`): a new internal command `SubmitWrittenSongCommand` (not the user's
   `SubmitTranscriptionCommand`) creates the `TranscriptionJob` for the owner (kind Song, `MusicSongId` set,
   `TitleHint` = the title, `Access` Whole, never charged: `JobCharge` skips a job with `MusicSongId`, so no
   trial, free one, song credit or pay-per-song state is touched) and sends the worker the mp3 with
   `separate=true`, `harmony=true`, `priority=high`, `time_signature` = the planned meter (a time signature given
   always wins in the engine, so a 3/4 song gets 3/4 bar lines), and a new field `known_words` (the word timings as
   JSON). Neither the tempo nor the key is sent: the engine found both on its own in the tests, and a `key` given
   relabels what was heard. Written-song jobs are left out of every song-credit count (`SongCredits`, its
   three-running limit) as well as `JobCharge`.
   *Builder's call:* nothing is regenerated for a missed key, tempo or a thin sheet: the sheet is filed as read, with
   the result screen's usual confidence and the doh question when unsure. Only `bad_prompt` gets its one retry.
4. **Done**: the job's normal completion files the sheet (`LibraryFiling`; `TitleFor` puts a written song's
   `TitleHint` before a hymn match), keeps the separated band as its backing (as for any upload), and the row
   takes the job's `SavedId`. A failed job → the row `Failed` with the job's code (and so not counted).

The client follows `IJobEvents` `music:{id}` (stages: writing the words, composing, reading the notes, ready) and
`GET /api/music/songs/{id}` (`{ id, status, stage, title, jobId, savedId, error, createdAtUtc }`);
`GET /api/music/songs` lists the account's last 30. `GET /api/music/songs/{id}/audio` serves the full recording to
its owner for playing in the app. *Builder's call:* `Music__AllowDownload` off means no download control for anything
ElevenLabs made: the recording, a written song's band backing ("Backing track (MP3)" hidden and its route refusing a
`?download=1` for a written song) and a groove; playing them in the app is allowed either way (distribution through
our own product). The rehearsal kit's tracks are our piano and unaffected.

**Worker change** — `/v1/transcribe` takes `known_words` (JSON list of `{word, start_ms, end_ms}`, ≤ 2000 words).
With it, `lyrics` skips Whisper and LRCLIB and builds the lines from those words (`lyrics.from_known`, `source`
`"written"`); the underlay and the MusicXML lyrics follow as today. Bad JSON → 422.

### B. Practice grooves

`POST /api/library/{id}/groove { feel: preset id | "custom", feelText?: ≤ 200 }` on the owner's saved sheet (any
source: a groove is ours, so a link's sheet may have one) whose playback is open (`proFeatures`/`Unlocked`, or
`access.playbackOpen`: so a free account's one groove goes on its free written song or another unlocked sheet; a
groove made by a member keeps playing after Pro lapses only where the sheet's playback is still open), meter 4/4 or
3/4 only (`MUSIC_GROOVE_METER`). Same lease,
allowance (`MusicGroove` rows) and refusals. The worker: the prompt from the feel (presets in code: Highlife,
Afrobeats, Afro gospel, Jùjú, Church 3/4, Simple kit, Brushes ballad; custom text through Claude with the same
rules), always `instrumental only, percussion only, no melody, no chords, no bass, no vocals, exactly {bpm} BPM,
{meter}, starts on beat one, no intro, no fade`, 30 s, `force_instrumental=true`. Then the worker's new
`POST /v1/groove/fit` (`app/pipeline/groove.py`; audio + tempo + meter): tracks the beats, refuses a loop more than
8% off the asked tempo (`groove_off_tempo`: one more generation, then `Failed`, not counted), stretches it to the exact tempo
(ffmpeg `atempo`, under `INPUT_GUARD`), cuts it to a whole number of bars from its first downbeat, and returns the
mp3 and `bars`. Kept on the sheet as its own field, not the backing: `Transcription.GrooveKey`, `GrooveFeel`,
`GrooveBars`, `GrooveBpm` (a new groove replaces and deletes the old file; `BackingCleanupInterceptor` deletes it
with the sheet or account). `GET /api/library/{id}/groove` serves it to the owner.

The web player loops it on the sheet's beat grid (`beatTimesSec`, else steady at the sheet's tempo), the loop's bar
1 on the sheet's bar 1, at `sheet tempo ÷ GrooveBpm` rate when the tempo was edited since. A sheet with both a band
backing and a groove has a "Band: Backing · Groove · Off" switch; the Solfa↔Backing balance applies to either.

### C. Web

- `?view=write` ("Write a song", in the sidebar and Home's chips): the form (words, idea, language, style chips,
  voice, pace, length, meter), the allowance line ("7 of 10 songs left this month" / "Your free song"), then the
  live stages, then the result view of the filed sheet with the recording above it. `assets/write-song-view.js` +
  `.css`, loaded on first open, pure rules in `assets/write-song.js` with tests. A free account past its trial sees
  what it is and the plans (Pro first).
- The sheet's tools: "Practice groove" tile (Pro, `TOOL_LOCKS`, the trial open) → feel picker → generating → plays.
- Counted (`nfTrack`): "Write a song: opened|sent|ready|failed|locked", "Groove: made|played|locked".

### D. Admin

The console's Notes-like page `/music` (`GET /api/admin/analytics/music`): songs and grooves a day, by preset and
language, failures by code, ElevenLabs credits spent (2,292 a generation, read from the rows), trial vs Pro, and the
sheets' mean confidence. No words or ideas shown.

### E. Promotion

Ships with this build, live at once (the owner's call, 9 Dec 2026), ahead of the feature being switched on. While
`Music__Enabled` is off, `GET /api/music` (anonymous too: `enabled` and the presets; the allowance only when signed
in) says so and the `?view=write` view, the tool pages' button and the Groove tile show "Coming soon" with what it
will do, never a refusal; switched on, the same pages work with no change. The pages' words describe the feature
without promising a date.

- Tool pages (`render-tools.mjs`, `pro: true` with "one free song to try"): `/tools/write-a-song` (a real sample:
  the English solo test chorus of 8 Dec, "Praise the Lord, my soul, rejoice", its recording re-encoded small into
  `web-site/assets/samples/` and its sheet as the engine read it) and `/tools/practice-grooves` (the highlife test
  groove).
- Home strip under the hero, a footer link on every page, the tools index.
- A migration queueing 10 blog topics at the front (e.g. how to write a praise chorus for your choir, write a song
  in Yoruba for church, Afro gospel grooves to practise with, from lyrics to tonic solfa), each linking the tool page.
- `guides.mjs` (which apps write songs into solfa), `llms-full.txt`, Pro's bullets (plans, welcome paywall, Go
  Pro card: "Write 10 songs a month"), `docs/STORE_LISTING.md` (web only for now).
- Privacy policy: what goes to ElevenLabs (the words, idea and style; never a recording of the person) and to
  Anthropic; the recording kept until the sheet or account goes. Terms: songs written here, the person's rights as
  ElevenLabs' terms give them, no names of artists, AI-made music.
- CLAUDE.md: a paragraph for the feature.

## Settings

`Music__Enabled` (off), `Music__AllowDownload` (off), `ElevenLabs__ApiKey` (`ELEVENLABS_API_KEY`),
`Music__Model` (`music_v2_5`), `Music__ProSongsPerMonth` 10, `Music__ProGroovesPerMonth` 30, `Music__AtOnce` 2,
`Music__SongsPerDay` 300 (all accounts, songs and grooves).

## Left to the builder

Entity and column names, the migration, the exact Claude schema, chunk-duration arithmetic, the groove fitter's
beat-tracking method, CSS, the console page's charts, the blog topics' exact wording.
