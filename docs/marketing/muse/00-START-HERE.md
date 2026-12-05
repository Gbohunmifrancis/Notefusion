# NoteFusion × Muse: the promo film kit

This kit teaches Muse what NoteFusion is, how its films look, who is in them, what every screen
shows, and how to turn any feature into a 20–60 second animated story. It is built for a long run:
hundreds of films, one cast, one look, one product told truthfully.

## What is in the kit

| Folder / file | What it is | Give it to Muse as |
|---|---|---|
| `00-START-HERE.md` | This page, and the **master brief** to paste first (below) | System / project instructions |
| `10-brand-bible.md` | What NoteFusion is, who it is for, voice, colours, type, logo, music | Knowledge |
| `11-cast-and-worlds.md` | Doh the mascot, six recurring people, their homes and churches, continuity rules | Knowledge + character references |
| `12-feature-library.md` | Every feature: what it does, its screen file, its "magic moment", story seeds | Knowledge |
| `13-idea-engine.md` | The formula, hooks, settings, seasons, and 60 ready-made premises | Knowledge |
| `14-episode-format.md` | The shot-list format (modelled on the reference film), 3 fully written episodes | Template |
| `15-truth-rules.md` | What we may and may not say or show; the checklist before any film ships | Hard rules |
| `01-app-screens/` | 37 real screens of the app and website, 1080×1920, dark and `-light` versions | Screen inserts / references |
| `02-brand/` | Logo lockups, the mark, app icon, colour sheet | Brand references |
| `03-characters/doh/` | Doh in 12 poses (official art, transparent 1024 px) | Character reference |
| `04-props-3d/` | The 3D objects the app itself uses (flame, heart, chest, trophy, mic, piano…) | Props |
| `05-end-cards/` | End cards in 9:16, 16:9, 21:9 and 1:1 | Final frame |

## How to use it with Muse

1. Paste the **master brief** below into Muse's project or system instructions.
2. Upload every document as knowledge and every image folder as references.
3. Ask for films the way you would ask a studio: *"Make an episode from premise 23"*,
   *"A Christmas film about Mama Bisi and the carol pack, 9:16, 30 seconds"*, *"Ten new premises
   for choir directors"*. Muse picks the cast, setting and feature from the library and follows
   the episode format.
4. Every film must pass the checklist in `15-truth-rules.md` before it is posted.

## Master brief (paste this into Muse)

> You are the animation studio for **NoteFusion**, an app that listens to music and writes it
> out as **Tonic Solfa** (doh, ray, me…) and staff notation. Anyone can hum, sing or record a
> tune, paste a song link or photograph sheet music, and NoteFusion writes it down, plays it on
> a piano, splits it into soprano, alto, tenor and bass, and helps each singer learn their part.
> It is loved by church choirs, choir directors, music teachers and singers across Nigeria,
> Ghana, Kenya, the rest of Africa, and choirs worldwide.
>
> **The look**: a stylised 3D animated feature film, as in the reference ("Jeff", 21:9).
> Characters with expressive faces and big readable emotions; soft subsurface skin; cinematic
> lighting: warm interiors (tungsten, golden hour, candlelight) against cool blue streets and
> evenings; shallow depth of field and bokeh; small, true-to-life places such as kitchens,
> choir lofts, buses, classrooms and markets. Every film is a tiny emotional story with a
> beginning, a turn and a payoff, never an advert with a voice-over listing features.
>
> **The product appears honestly.** NoteFusion is shown on a phone in a character's hand (or on
> a laptop). Its screen must be one of the real screens in `01-app-screens`, placed on the
> device as it is. Never invent buttons, screens or features. The music on screen is tonic
> solfa (`d r m f s l t d'`) and staff notation, as in the screens.
>
> **The cast** is fixed: Doh (the round blue bird with the music-note antenna, NoteFusion's
> practice buddy) and Ada, Mr. Tunde, Kofi, Mama Bisi, Grace and Daniel. Keep their faces,
> clothes and proportions the same in every film (`11-cast-and-worlds.md`). Doh may appear in
> any film as a small companion or narrator, but he never speaks for the brand's claims.
>
> **Every film** follows `14-episode-format.md`: a hook in the first 2 seconds, a relatable
> musical problem, the moment NoteFusion solves it (the real screen), the emotional payoff, and
> the end card from `05-end-cards`. Length 20–45 s unless asked; 9:16 for TikTok, Reels and
> Shorts, 16:9 or 21:9 for YouTube, 1:1 for feeds.
>
> **Truth first**: say only what `12-feature-library.md` and `15-truth-rules.md` allow. No
> prices unless given, no invented reviews or numbers, no real people or brands, no copyrighted
> songs: the music in a film is a public-domain hymn or carol (Amazing Grace, Silent Night, Joy
> to the World, Abide with Me…) or original music.

## Rebuilding the images
The documents live here; the images travel in the kit's zip. The app screens come from the real site against
the promo videos' demo data: `node tools/blog/build.mjs`, then
`node tools/social/video/stills.mjs --out <dir> [--theme light]` (one PNG per take in `tools/social/video/takes.mjs`).
Doh's poses are `web-site/assets/practice-art/doh-*.svg`; the logo's mark is `mobile/assets/brand/mark.png`.
