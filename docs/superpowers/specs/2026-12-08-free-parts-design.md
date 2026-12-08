# Four parts free to read — design

## Why
A free user asked for alto, tenor and bass, was told to pay, and closed his account. Today a free
account gets four parts once, ever (`users.FreeHarmonyUsedAtUtc`); after that, parts need Pro or a song
unlocked with a credit. Most people spend the one try on a test sheet and meet the paywall when it matters.

## Goal (owner's choice, option 1)
Every signed-in free account can have the four parts written under any sheet it can see, and read them
(solfa and staff), as often as it likes. Hearing them stays paid: playback, Learn my part, Sing it back, the
rehearsal kit (part tracks, parts PDF, choir link) and downloads (MusicXML, MIDI, PDF) keep today's locks.

Non-goals: no change to what a free part shows (still its first 30 seconds), to playback rules, to the price,
or to guests (a visitor's preview still asks them to sign up).

## Approaches considered
1. **Free to read, Pro to hear** — chosen.
2. A few free harmonies a month — still a wall, and a counter to explain.
3. Parts free on the month's free take only — generous at first try, strict after.

## Design
- **Server, writing parts** (`HarmoniseSheetCommand`): a free account is no longer refused or charged a try;
  the notes it sends are harmonised. The unlocked-song path (parts from the server's own whole song) stays.
  The `submit` rate limit (30 a minute an address) stays the only ceiling. `FreeHarmonyAvailable` is sent true to
  every free account, so shipped phone apps show the button open; `FreeHarmonyUsedAtUtc` is no longer read.
- **Server, handing parts over**: `ProGate.ForFree` (legacy free jobs, a choir's heard parts) keeps the parts and
  still drops MIDI. A rough sheet keeps its parts (its notes are shown whole). A free part or locked take still
  drops stored parts, which cover the whole song: on a free part the client writes the parts of the 30 seconds
  it holds, and they are not kept with the sheet (my call: keeping them would mean letting a cut sheet store
  parts and re-cutting them on unlock; writing them again on open costs a second).
- **Web** (`app.js`): Four parts is never locked for a signed-in account; the button reads "Write the four
  parts", the "(1 free)" note goes, and the parts view says "Free to read. Hear them and learn your part with
  Pro." where their players are locked. Phone (`ResultScreen`, an OTA from main): the same.
- **Words**: terms §2/§6/§8, the privacy page, the home page and the store listings no longer say four parts are
  Pro's; they say hearing them is. CLAUDE.md follows.

## Left to the builder
Exact copy placement in each view; which tests to update for the removed one-try rule.
