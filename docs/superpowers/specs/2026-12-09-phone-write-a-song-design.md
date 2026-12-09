# Write a song and Practice grooves on the phone

Date: 9 Dec 2026. Owner's ask: "make the write a song feature for the phone too", both parts, the phone looping the
groove itself (option 1).

## Why

Write a song and Practice grooves opened on the web on 9 Dec 2026. Most people use the phone app, so they should get both
there. JS only: it ships as an OTA to build 79, with no server change.

## Goals

- A Write a song screen with the web's form, rules and words (`web-site/assets/write-song.js`, ported as
  `mobile/src/lib/writeSong.ts` with the same tests). It shows the stages while the song is made. A ready song opens as
  its saved sheet, where its band already plays under the solfa as a song's backing.
- The song's own recording (the voice and the band), playable from the screen's "Your songs" list. It is never offered
  as a file while `allowDownload` is off.
- Practice grooves on a saved sheet: pick a feel, follow it while it is made, then hear it looped under the solfa on
  the bar, following speed, seeks and the A–B loop.
- Ways in: a "Write a song" chip among Home's ways in, and a Profile row. Both show only while `GET /api/music` says
  `enabled` for a signed-in account. A sheet's "Practice groove" sits under Result › More.

## Non-goals

- No purchase on the phone beyond the app's own Upgrade screen. A free account past its try sees "part of Pro" and
  Upgrade, never the website.
- No groove in Rehearse's card beyond what the dock's control already does, and none in Learn my part's part tracks.
- No server or worker change.

## Anti-goals

- A second song asked for by a retried tap. A failed send is looked for among the account's songs before Send comes
  back, as the web does.
- A groove that drifts off the bar and stays there.
- A written song's audio handed out as a file while downloads are off.

## Approaches (picked in conversation)

1. **The phone loops the groove itself (picked).** A second expo-audio player loops the groove file natively at the
   rate that fits the sheet's tempo. It is kept on the bar by the same drift watch that keeps a song's backing in step
   (`useBacking`), extended with a wrap length.
2. The server renders one long groove track over the whole sheet. Exact on every sheet, but it needs API and worker
   work, a deploy and a re-render on every tempo edit.

## Design

### Write a song (`screens/WriteSongScreen`, route `WriteSong`)

- **Gates**, from `lib/writeSong` `gate(home)`:
  - "soon": Coming soon.
  - "signin": cannot happen, since the screen is reached signed in only.
  - "pro": "Writing songs is part of Pro", with See Pro opening `Upgrade`.
  - "month": the month's songs are used; they come back on a date.
  - "form": the form.
- **The form**:
  - what the song is about, and "Have your own words?" folded;
  - language (the home's `languages`);
  - style chips (the home's presets, plus "Something else" with its own words);
  - voice, pace, length, and beats in a bar;
  - the allowance line;
  - "Write my song".
- **Sending.** Send is `POST /api/music/songs`. A failure with no status or a 5xx looks for a new song among
  `GET /api/music/songs` before saying the error.
- **Following.** The song is read with `GET /api/music/songs/{id}` every 5 s while the screen is in front and the app is
  active. Phone call: no event stream, since a song takes minutes and a 5 s read costs little.
  - Ready: `openSheet` with `savedId`.
  - Failed: the failure words and Try again.
  - A song still being made when the screen opens is followed again.
- **Your songs.** The last 20. A ready one opens its sheet and has a play button. The play button fetches
  `GET /api/music/songs/{id}/audio` once into the cache and plays it with expo-audio.

### Practice groove (`components/result/GrooveSheet`, `lib/useSheetGroove`)

- **Where it is offered.** Result › More "Practice groove", on a signed-in owner's saved sheet only (`savedId`). Never
  on a guest's, the example, a choir sheet or a hymn from the Hymns tab, and only while the music home says `enabled`.
- **What the sheet shows.**
  - The grooves line (`grooveLine`).
  - Locked (`grooveLocked`): "Practice grooves are part of Pro" and Upgrade.
  - A meter other than 4/4 or 3/4: the web's sentence.
  - Otherwise the feel chips, "Something else" with its words, and "Make my groove".
  - A sheet that has one says so, with "Make a new one".
- **Making and following.** `POST /api/library/{id}/groove`, then `GET /api/music/grooves/{id}` every 4 s while the
  sheet is open.
  - Ready: re-read the sheet for its `groove` and fetch the bytes.
  - Failed: `grooveFailureWords`.
- **The file.** `GET /api/library/{id}/groove` is fetched into the cache, as the backing is, when the sheet has a
  `groove` and the switch is on.

### Groove playback

- **Pure rules.** `lib/groove.ts` ports `assets/groove.js` (same tests) and adds `grooveAt(audioSec, opts)`:
  - the place in the loop's own timeline, unwrapped (`k * loopSec + offsetIn`), and its rate;
  - null before bar 1, so nothing plays under a pickup.
- **The player.** `useBacking` gains `wrapSec`: the player loops natively, the target is taken modulo `wrapSec`, the
  drift is measured round the circle and the end is never reached. Without `wrapSec` it is exactly as before.
- **The clock.** A sheet with a backing uses the song's clock. Any other sheet uses a steady clock at its current tempo
  from beat 0.
- **The rate.** The player's rate is the pass's rate times the solfa's (and the slower render's) scale. It is re-read on
  each position tick, so a song with beat times moves its rate pass by pass.
- **Which band plays.** A sheet with both a backing and a groove shows Band: Backing · Groove (kept per phone in the
  backing prefs as `band`), as the web does. A sheet with a groove alone shows "Practice groove" with the same switch
  and balance. The groove sits out while the backing's rows say a link's sheet reopened, as there is no backing. It
  plays when the sheet is transposed, since drums have no key.

## Left to the builder

The control's exact layout, the copy of small lines not taken from the web, and the tests' exact cases beyond the
ported ones.
