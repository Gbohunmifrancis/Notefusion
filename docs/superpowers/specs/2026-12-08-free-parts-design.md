# Four parts on the free take — design

## Why
A free user asked for alto, tenor and bass, was told to pay, and closed his account. Today a free account gets
four parts once, ever (`users.FreeHarmonyUsedAtUtc`); after that, parts need Pro or a song unlocked with a credit.

## Goal (owner's call)
The month's free take (pay per song's `FreePart` sheet, its first 30 seconds) comes with its four parts: alto,
tenor and bass written under the free part, readable in solfa and on the staff, but never played. Hearing parts,
Learn my part, Sing it back, the rehearsal kit and downloads stay with Pro or a song unlocked with a credit.

Non-goals: no other sheet gets free parts; the one free try on any sheet stays as it is; the free part's own
tune keeps its playback (free on the web, after an ad on the phone); guests and locked takes unchanged.

## Approaches considered
1. Parts free to read on every sheet — declined by the owner.
2. A few free harmonies a month — a counter to explain.
3. **Parts on the free take only, not playable** — chosen.

## Design
- **Server** (`HarmoniseSheetCommand`): a request naming the caller's own `FreePart` job writes the parts from
  that job's free part as the server holds it (`FreePartJson`, like the unlocked-song path), spends no free
  try and needs no Pro. Nothing else changes: other sheets still use the one try, then Pro or a credit.
- **Not kept**: a cut sheet still refuses `PUT …/parts` and drops stored parts on read, so the parts are written
  again when the sheet is opened (about a second). On unlock the song's own whole parts replace them.
- **Not played**: the free part's tune plays, its parts do not. Web (`app.js`): Four parts opens on a free-part
  sheet with no lock and no "(1 free)"; the parts view's players, the part chooser in Rehearse, Learn my part and
  the kit stay locked there, with "Hear the parts and learn yours when you unlock this song." Phone
  (`ResultScreen`, an OTA from main): the same.
- **Words**: CLAUDE.md's pay-per-song paragraph says the free take comes with its parts to read. Terms §2 says so.

## Left to the builder
Exact copy placement in each view; tests for the new server path and the clients' part-player lock.
