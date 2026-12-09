# Write a song: the launch card (design)

9 Dec 2026. Write a song and Practice grooves opened today. The owner wants them seen by everyone who comes, without
getting in the way: "a popup on the landing page or something, but don't make it intrusive", for both the home page's
visitors and signed-in people in the web app ("Both, go ahead").

## Intent

Tell people the feature exists, once, at a quiet moment, with one tap to try it. Visitors on the home page learn what it
is and that the first song is free; signed-in people in `/app` are taken straight to the Write a song screen.

Success: taps on the card ("Write a song card: tap") and songs started after it, on the console's Traffic and Music
pages. Failure even if it works: anything that covers the try box, the record button, the cookie notice, the install
nudge or the chat; anything that comes back after the person said no; a modal.

## Goals, non-goals, anti-goals

- Goals: one small card, home page and `/app` Home, shown while `GET /api/music` says `enabled`, gone for good after a tap
  or its ×.
- Non-goals: the phone app (the feature is web only); other pages (blog, hymns, tools: the footer and the tool pages
  already carry it); a waitlist or email capture (it is open).
- Anti-goals: a modal or a veil; a card over another floating notice; sound or a looping animation; a second card on
  the same page; showing it to someone already on the Write a song screen or page.

## Approaches

1. **One small floating card, shared rules (chosen).** A card in the bottom-left corner on a wide screen (Intercom's
   launcher has the right) and across the bottom on a phone, as the install nudge is drawn. Pure rules in one script,
   tested; the home page wires it itself, `/app` through `app.js` so its button opens the view in place.
2. Inline cards only (a line under the home hero, a card on `/app` Home). Nothing floats, so nothing can overlap; but the
   home page already has the inline "Write a song for your choir" strip below the fold, and `/app` Home already has the
   Write chip, so an inline card adds little that people would notice. Not chosen.
3. A modal on arrival. Seen by everyone, and exactly what the owner ruled out. Not chosen.

## The card

```
┌──────────────────────────────────────────────┐
│ [♪]  New: Write a song                     × │
│      Give it your words or an idea. One      │
│      voice sings it, and you get the solfa,  │
│      staff and four parts. Your first song   │
│      is free.                                │
│      [ Try it ]                               │
└──────────────────────────────────────────────┘
```

- Words: title "New: Write a song". Body for a visitor or a free account: "Give it your words or an idea. One voice sings
  it, and you get the solfa, staff and four parts. Your first song is free." For a Pro member (a choir seat included):
  "…four parts. 10 songs a month are part of your Pro." No dash as punctuation, no artist, never a date.
- Button "Try it": the home page goes to `/tools/write-a-song` (the sample, the FAQ, then into the app); `/app` opens the
  write view in place.
- When: 6 s after the page settles, and only when the cookie notice has been answered, no install nudge or other
  floating card is on screen, the support chat is closed, and (in `/app`) Home is the view in sight with no sheet open.
  If anything else floats, it waits for the next page view.
- How often: gone for good after Try it or ×. Otherwise shown on at most 3 page views, then never again. It stops for
  everyone after 31 Jan 2027 (a launch notice is not forever).
- Not shown: when `GET /api/music` is not `enabled` or cannot be read; on `/tools/write-a-song`; in `/app` while the
  write view is open; to a signed-in account that has already made a song (`GET /api/music` says so, if it already
  carries it; otherwise not checked).
- Motion: a short rise and fade in; none with reduced motion.
- Counted: "Write a song card: shown", "…: tap", "…: hide" (`nfTrack`).
- Mobile first: full width minus the 16 px gutters at the bottom on a phone, above the safe area; tap targets 44 px;
  it never adds horizontal scroll.

## Left to the builder

The file names, the storage key, how `/app` reads "already made a song" if the home answer does not carry it, and the
exact CSS, in the house style (`install-prompt.css`, `keys.css` for the button). A changed asset gets a new `?v=`.
