# Christmas 2026 custom store listings

The Play Console custom store listings for carol season (Advent Sunday 29 Nov 2026 to Epiphany 6 Jan 2027), kept here
like the main listing in [STORE_LISTING.md](STORE_LISTING.md) so a change is reviewed. Why these listings and these dates:
the research report "Christmas custom store listings" (23 Nov 2026). Every claim below was checked against the code on
23 Nov 2026 (the hymn line too: the pack holds 376 hymns with words and 551 more tunes; the main listing still says 250): 20 carols carry the Christmas occasion in `web-site/hymns/pack.json`; the Hymns tab's "Carols for Christmas"
shelf and Practice's carol path show only while the `christmas` season flag is on; any carol opened from Hymns offers
"Write alto, tenor and bass" once free, then Pro (`ResultScreen` `writeParts`, `freeHarmony`), and a hymn is never
playback-locked, so Learn my part works on it once it has parts; song links are Pro, the trial or a bought song.

Never in these listings: the web-only carol pack, any price, discount or "free" in a title or image, another app's name.
Play's limits: title 30, short description 80, full description 4000 (each listing below is within them).

## Before anything goes live

1. **Turn on managed publishing** (Publishing overview › Managed publishing), so an approved listing waits for you.
2. **Switch the `christmas` season flag on by Sat 28 Nov** (admin console › System › Feature flags; last day 6 Jan).
   The carol screenshots show the carol shelf, which exists only while the flag is on. Its default switch-off is the
   midnight (WAT) after 6 Jan; the listings must be back to normal before then.
3. **Record the baseline:** Statistics › store listing visitors, unique install clicks and click-through rate by
   country, for the last 28 days.
4. **Look at keyword suggestions** (Create custom listing › Targeting › Search keywords). If none of the choir or carol
   terms in listing 4 is offered or findable, skip listing 4.

Create each listing at Grow users › Store presence › Store listings › **Create custom listing**. Put them all in one
store listing group named **Christmas 2026** (a group's name cannot be changed later). Submit all of them on
**Wed 25 Nov** (review can take up to 7 days), apart from any app update.

## Graphics (`mobile/store/christmas/out/`, built by `node mobile/store/christmas/render.mjs`)

| Field | File |
|---|---|
| App icon (listings 1, 2, 3, 4, 5) | `icon-512.png`: the icon wearing the app's own Christmas cap |
| Feature graphic (listings 1, 2, 3, 4, 5) | `feature-graphic.png` |
| Christmas screenshots | `xmas-01-carols.png` (the carol shelf), `xmas-02-parts.png` (Silent Night's four parts), `xmas-03-staff.png` (Silent Night in staff) |
| The rest | the main listing's `mobile/store/out/screenshots/01-hum-it.png` … `06-hymns-offline.png` |

Upload screenshots in the order given per listing. The main set is one panorama, so keep 01–06 in their own order.
Promo video: keep the main listing's.

## 1. Christmas NG-GH (country)

- **Targeting:** Country/region: Nigeria, Ghana, Kenya, Cameroon, Malawi, Zimbabwe, Zambia, Botswana. Kenya and Cameroon
  from the 90-day analytics export (23 Nov 2026: Kenya 21 accounts, Cameroon 15 with 25 transcriptions, both choir
  countries that read tonic solfa); the last four the next "tonic solfa" countries on Google Trends. A country can be in
  only one custom listing at a time; these stay in it as the standing listing after 6 Jan.
- **Title (30):** NoteFusion: Tonic Solfa Carols
- **Short description (75):** Carols in tonic solfa and staff, choir parts, and any song you hum or link.
- **Screenshots:** xmas-01-carols, xmas-02-parts, 01-hum-it, 02-solfa-and-staff, 03-own-band, 04-learn-your-part,
  05-practice-a-day, 06-hymns-offline
- **Full description (3647):**

```text
Turn a song into tonic solfa notes and sheet music. Hum a tune, sing a hymn, record your choir or paste a song link, and NoteFusion writes it out in tonic solfa (movable doh) and staff notation, with the words under the notes.

Made for church choirs, choir directors, worship teams and music teachers, and every singer who reads solfa.

<b>Carols for Christmas</b>
• Silent Night, Joy to the World, Hark! The Herald Angels Sing, O Come, All Ye Faithful, The First Noel and 15 more carols in tonic solfa and staff notation, in the Hymns tab
• Alto, tenor and bass written under any carol, the way a hymn book prints them, so your choir has every part (Pro; one free to try)
• Learn my part: your part loud and the others soft, slowed down if you need it, before rehearsal
• A Nigerian carol or a worship song no book holds? Hum it or sing it, or paste its link (Pro, or a song you buy), and get its solfa
• Sing six carol lines in Practice and have each note marked

<b>Try it properly, for free</b>
• Your first transcription has everything Pro has, up to six minutes, no card needed
• Then 1 free a week, its first minute, to see it work on anything
• Need one more song this week? Buy that one song, with no subscription

<b>What you get</b>
• Tonic solfa written the hymn-book way: doh from the key, la-based minor, chromatics named de, ra, fe, ta and the rest
• Staff notation of the same notes, in bars, with the key and time signature
• Not sure of the doh? NoteFusion shows the likely ones and lets you choose, instead of guessing
• Transpose for your choir in one tap: the solfa stays the same, the staff moves to the new key
• Correct any note, and play it back (Pro; your first transcription plays too)
• Download a PDF to print or share
• Every sheet is kept in your Library, and the ones you open stay on your phone for when you are offline

<b>From any source</b>
• Hum, sing or play into the microphone
• Upload a recording or a video from your phone
• Paste a YouTube, Spotify or Apple Music link and choose the part of the song you want (Pro, or a song you buy)
• Choose a photo of a printed page, staff or tonic solfa, or its PDF, and get it back in both
• Import sheet music (MusicXML, MIDI or ABC) and read it in tonic solfa

<b>For choirs</b>
• Record your choir singing in parts: soprano, alto, tenor and bass come back as separate lines
• Alto, tenor and bass written under any tune, the way a hymn book prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, two bars looped, slowed to half speed if you need it (any hymn, and your own sheets with Pro)
• The choir plan: one plan for a director and up to 25 singers, with sheets shared to the whole choir

<b>Hymns</b>
• Over 350 hymns with their words and over 500 more hymn tunes in tonic solfa and staff notation, on your phone
• Sing a hymn we hold and NoteFusion recognises it and offers you the hymnbook's version

<b>Practice</b>
• An ear-training and sight-singing path in ten grades, with streaks and badges
• Pitch matching, intervals, scales, rhythm, harmony and runs, and quick games such as Which note? and Name that hymn
• Sing it back: your take is marked note by note (Pro)

<b>Pro</b>
• Songs from links, and recordings with a band with the voice taken out: 20 songs a month, up to six minutes each
• Your transcriptions go first in the queue
• Alto, tenor and bass under any tune, whenever you ask
• MIDI and MusicXML downloads, and PDFs without the NoteFusion mark

The same account works on the web at notefusion.studio/app.

Questions or ideas? Write to us from Profile › Send feedback in the app. We read every message.
```

## 2. Christmas link (URL)

- **Targeting:** Unique URL, parameter `christmas`. The link: https://play.google.com/store/apps/details?id=com.notefusion.com&listing=christmas
- **Text and graphics:** exactly listing 1's.
- **The website already uses it:** every Christmas carol page and the Christmas hub end their call to action with
  "On Android? Get NoteFusion on Google Play" to this URL (`utm_medium=carol-page` / `christmas-hub`,
  `utm_campaign=xmas26`; `PLAY_CHRISTMAS` in `tools/blog/lib/layout.mjs`). Before the listing is published Play shows
  the main listing.
- **Use it** wherever NoteFusion shares a Play link this season: choir WhatsApp groups, social posts and videos, Christmas
  blog posts, emails. Tag the source, e.g. `https://play.google.com/store/apps/details?id=com.notefusion.com&listing=christmas&utm_source=whatsapp&utm_campaign=xmas26`. Open one tagged link once on a
  phone and check Play still shows this listing (no source confirms Play keeps `listing=` with UTM tags).

## 3. Christmas US-GB (country)

- **Targeting:** Country/region: United States, United Kingdom.
- **Title (29):** NoteFusion: Carol Sheet Music
- **Short description (73):** Hum or sing a carol and get its sheet music, tonic solfa and choir parts.
- **Screenshots:** xmas-03-staff, xmas-01-carols, 01-hum-it, 02-solfa-and-staff, 03-own-band, 04-learn-your-part,
  05-practice-a-day, 06-hymns-offline
- **Full description (3460):**

```text
Hum a carol, sing a hymn, record your choir or paste a song link. NoteFusion writes it out as sheet music (staff notation) and in tonic solfa, with the words under the notes.

Made for choir directors, church musicians, music teachers and every singer learning a part.

<b>Carols for Christmas</b>
• Silent Night, Joy to the World, Hark! The Herald Angels Sing, O Come, All Ye Faithful, The First Noel and 15 more carols in staff notation and tonic solfa, in the Hymns tab
• Hum or sing a carol and NoteFusion writes it out as sheet music, in bars, with the key and time signature
• Alto, tenor and bass written under any carol, the way a hymnal prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, slowed down if you need it, before rehearsal

<b>Try it properly, for free</b>
• Your first transcription has everything Pro has, up to six minutes, no card needed
• Then 1 free a week, its first minute, to see it work on anything
• Need one more song this week? Buy that one song, with no subscription

<b>What you get</b>
• Tonic solfa written the hymn-book way: doh from the key, la-based minor, chromatics named de, ra, fe, ta and the rest
• Staff notation of the same notes, in bars, with the key and time signature
• Not sure of the doh? NoteFusion shows the likely ones and lets you choose, instead of guessing
• Transpose for your choir in one tap: the solfa stays the same, the staff moves to the new key
• Correct any note, and play it back (Pro; your first transcription plays too)
• Download a PDF to print or share
• Every sheet is kept in your Library, and the ones you open stay on your phone for when you are offline

<b>From any source</b>
• Hum, sing or play into the microphone
• Upload a recording or a video from your phone
• Paste a YouTube, Spotify or Apple Music link and choose the part of the song you want (Pro, or a song you buy)
• Choose a photo of a printed page, staff or tonic solfa, or its PDF, and get it back in both
• Import sheet music (MusicXML, MIDI or ABC) and read it in tonic solfa

<b>For choirs</b>
• Record your choir singing in parts: soprano, alto, tenor and bass come back as separate lines
• Alto, tenor and bass written under any tune, the way a hymn book prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, two bars looped, slowed to half speed if you need it (any hymn, and your own sheets with Pro)
• The choir plan: one plan for a director and up to 25 singers, with sheets shared to the whole choir

<b>Hymns</b>
• Over 350 hymns with their words and over 500 more hymn tunes in tonic solfa and staff notation, on your phone
• Sing a hymn we hold and NoteFusion recognises it and offers you the hymnbook's version

<b>Practice</b>
• An ear-training and sight-singing path in ten grades, with streaks and badges
• Pitch matching, intervals, scales, rhythm, harmony and runs, and quick games such as Which note? and Name that hymn
• Sing it back: your take is marked note by note (Pro)

<b>Pro</b>
• Songs from links, and recordings with a band with the voice taken out: 20 songs a month, up to six minutes each
• Your transcriptions go first in the queue
• Alto, tenor and bass under any tune, whenever you ask
• MIDI and MusicXML downloads, and PDFs without the NoteFusion mark

The same account works on the web at notefusion.studio/app.

Questions or ideas? Write to us from Profile › Send feedback in the app. We read every message.
```

## 4. Christmas choir keywords (only if Play offers the terms)

- **Targeting:** Search keywords, from the Console's suggestions; try choir parts, satb, carol solfa, silent night
  solfa, christmas carols solfa, joy to the world tonic solfa, tonic solfa of songs. Leave out any term Play does not
  offer or find. A custom listing changes the page, not the ranking: it only reaches searches Play already shows us in.
- **Title (30):** NoteFusion: Choir Parts, Solfa
- **Short description (77):** Learn your carol part: solfa, staff, and alto, tenor and bass for your choir.
- **Screenshots:** xmas-02-parts, xmas-01-carols, 01-hum-it, 02-solfa-and-staff, 03-own-band, 04-learn-your-part,
  05-practice-a-day, 06-hymns-offline
- **Full description (3499):**

```text
Turn a song into tonic solfa notes and sheet music. Hum a tune, sing a hymn, record your choir or paste a song link, and NoteFusion writes it out in tonic solfa (movable doh) and staff notation, with the words under the notes.

Made for choir directors, church musicians, worship teams, music teachers and every singer who reads solfa.

<b>Every part for your choir</b>
• Alto, tenor and bass written under any tune or carol, the way a hymn book prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, two bars looped, slowed down if you need it (any hymn, and your own sheets with Pro)
• Record your choir singing in parts and get soprano, alto, tenor and bass back as separate lines
• Carols for Christmas: Silent Night, Joy to the World and 18 more in tonic solfa and staff notation

<b>Try it properly, for free</b>
• Your first transcription has everything Pro has, up to six minutes, no card needed
• Then 1 free a week, its first minute, to see it work on anything
• Need one more song this week? Buy that one song, with no subscription

<b>What you get</b>
• Tonic solfa written the hymn-book way: doh from the key, la-based minor, chromatics named de, ra, fe, ta and the rest
• Staff notation of the same notes, in bars, with the key and time signature
• Not sure of the doh? NoteFusion shows the likely ones and lets you choose, instead of guessing
• Transpose for your choir in one tap: the solfa stays the same, the staff moves to the new key
• Correct any note, and play it back (Pro; your first transcription plays too)
• Download a PDF to print or share
• Every sheet is kept in your Library, and the ones you open stay on your phone for when you are offline

<b>From any source</b>
• Hum, sing or play into the microphone
• Upload a recording or a video from your phone
• Paste a YouTube, Spotify or Apple Music link and choose the part of the song you want (Pro, or a song you buy)
• Choose a photo of a printed page, staff or tonic solfa, or its PDF, and get it back in both
• Import sheet music (MusicXML, MIDI or ABC) and read it in tonic solfa

<b>For choirs</b>
• Record your choir singing in parts: soprano, alto, tenor and bass come back as separate lines
• Alto, tenor and bass written under any tune, the way a hymn book prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, two bars looped, slowed to half speed if you need it (any hymn, and your own sheets with Pro)
• The choir plan: one plan for a director and up to 25 singers, with sheets shared to the whole choir

<b>Hymns</b>
• Over 350 hymns with their words and over 500 more hymn tunes in tonic solfa and staff notation, on your phone
• Sing a hymn we hold and NoteFusion recognises it and offers you the hymnbook's version

<b>Practice</b>
• An ear-training and sight-singing path in ten grades, with streaks and badges
• Pitch matching, intervals, scales, rhythm, harmony and runs, and quick games such as Which note? and Name that hymn
• Sing it back: your take is marked note by note (Pro)

<b>Pro</b>
• Songs from links, and recordings with a band with the voice taken out: 20 songs a month, up to six minutes each
• Your transcriptions go first in the queue
• Alto, tenor and bass under any tune, whenever you ask
• MIDI and MusicXML downloads, and PDFs without the NoteFusion mark

The same account works on the web at notefusion.studio/app.

Questions or ideas? Write to us from Profile › Send feedback in the app. We read every message.
```

## 5. Welcome back (churned and lapsed users)

- **Targeting:** User state: churned users and lapsed users.
- **Title:** NoteFusion: Tonic Solfa Notes (the main listing's)
- **Short description (75):** Your choir's carols are back: tonic solfa, staff and parts for every voice.
- **Screenshots, full description:** listing 1's.

## The dates

| Date | What to do |
|---|---|
| Mon 23 – Tue 24 Nov | Baseline; keyword suggestions; graphics checked on a phone. |
| Wed 25 Nov | Submit listings 1–5, the year-round keyword listings B and D, and the main listing's corrected text and French and Portuguese translations ([STORE_LISTING_CUSTOM.md](STORE_LISTING_CUSTOM.md)), with managed publishing on. |
| Sat 28 Nov | `christmas` season flag on for everyone. |
| Sun 29 Nov (Advent) | Publish the approved listings. A go-live by 1 Dec still clears the carol-service weeks. |
| 6 – 20 Dec | No edits (each restarts review). Read the numbers each Monday: the Christmas countries against the rest. |
| Fri 18 Dec | Submit the 26 Dec edits below. |
| Sat 26 Dec | Publish them. Then submit the 6 Jan edits. |
| Wed 6 Jan (Epiphany) | Publish the 6 Jan edits, before the season flag switches itself off at midnight. |
| Mon 11 Jan | Read the season: Christmas countries against the rest, before against during, installs to first transcription. |

### 26 Dec edits

- **Listing 1 (and 2):** title `NoteFusion: Tonic Solfa Notes`; short description (76) `Crossover and worship songs in tonic solfa: hum it, sing it or paste a link.`; screenshots the main
  listing's 01–08 in order (no carol shots); full description (3370):

```text
Turn a song into tonic solfa notes and sheet music. Hum a tune, sing a hymn, record your choir or paste a song link, and NoteFusion writes it out in tonic solfa (movable doh) and staff notation, with the words under the notes.

Made for church choirs, choir directors, worship teams and music teachers, and every singer who reads solfa.

<b>Crossover and worship songs</b>
• Heard a worship song at crossover night? Hum it or sing it, or paste its link (Pro, or a song you buy), and get its tonic solfa and staff
• Alto, tenor and bass written under any tune (Pro; one free to try), and Learn my part for rehearsal
• The Carols for Christmas shelf stays in the Hymns tab through 6 January

<b>Try it properly, for free</b>
• Your first transcription has everything Pro has, up to six minutes, no card needed
• Then 1 free a week, its first minute, to see it work on anything
• Need one more song this week? Buy that one song, with no subscription

<b>What you get</b>
• Tonic solfa written the hymn-book way: doh from the key, la-based minor, chromatics named de, ra, fe, ta and the rest
• Staff notation of the same notes, in bars, with the key and time signature
• Not sure of the doh? NoteFusion shows the likely ones and lets you choose, instead of guessing
• Transpose for your choir in one tap: the solfa stays the same, the staff moves to the new key
• Correct any note, and play it back (Pro; your first transcription plays too)
• Download a PDF to print or share
• Every sheet is kept in your Library, and the ones you open stay on your phone for when you are offline

<b>From any source</b>
• Hum, sing or play into the microphone
• Upload a recording or a video from your phone
• Paste a YouTube, Spotify or Apple Music link and choose the part of the song you want (Pro, or a song you buy)
• Choose a photo of a printed page, staff or tonic solfa, or its PDF, and get it back in both
• Import sheet music (MusicXML, MIDI or ABC) and read it in tonic solfa

<b>For choirs</b>
• Record your choir singing in parts: soprano, alto, tenor and bass come back as separate lines
• Alto, tenor and bass written under any tune, the way a hymn book prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, two bars looped, slowed to half speed if you need it (any hymn, and your own sheets with Pro)
• The choir plan: one plan for a director and up to 25 singers, with sheets shared to the whole choir

<b>Hymns</b>
• Over 350 hymns with their words and over 500 more hymn tunes in tonic solfa and staff notation, on your phone
• Sing a hymn we hold and NoteFusion recognises it and offers you the hymnbook's version

<b>Practice</b>
• An ear-training and sight-singing path in ten grades, with streaks and badges
• Pitch matching, intervals, scales, rhythm, harmony and runs, and quick games such as Which note? and Name that hymn
• Sing it back: your take is marked note by note (Pro)

<b>Pro</b>
• Songs from links, and recordings with a band with the voice taken out: 20 songs a month, up to six minutes each
• Your transcriptions go first in the queue
• Alto, tenor and bass under any tune, whenever you ask
• MIDI and MusicXML downloads, and PDFs without the NoteFusion mark

The same account works on the web at notefusion.studio/app.

Questions or ideas? Write to us from Profile › Send feedback in the app. We read every message.
```

- **Listing 3:** remove its countries (the US and UK see the main listing). **Listing 4:** becomes the year-round
  choir listing, keeping its keywords: listing C in [STORE_LISTING_CUSTOM.md](STORE_LISTING_CUSTOM.md). Publish the
  year-round song-to-solfa listing (A there) in the same batch.

### 6 Jan edits

- **Listing 1** becomes the standing Nigeria/Ghana listing: the main listing's title, short description, icon, feature
  graphic and screenshots, and this full description (3017), the main one with church choirs first:

```text
Turn a song into tonic solfa notes and sheet music. Hum a tune, sing a hymn, record your choir or paste a song link, and NoteFusion writes it out in tonic solfa (movable doh) and staff notation, with the words under the notes.

Made for church choirs, worship teams and music teachers, choir directors and every singer who reads solfa.

<b>Try it properly, for free</b>
• Your first transcription has everything Pro has, up to six minutes, no card needed
• Then 1 free a week, its first minute, to see it work on anything
• Need one more song this week? Buy that one song, with no subscription

<b>What you get</b>
• Tonic solfa written the hymn-book way: doh from the key, la-based minor, chromatics named de, ra, fe, ta and the rest
• Staff notation of the same notes, in bars, with the key and time signature
• Not sure of the doh? NoteFusion shows the likely ones and lets you choose, instead of guessing
• Transpose for your choir in one tap: the solfa stays the same, the staff moves to the new key
• Correct any note, and play it back (Pro; your first transcription plays too)
• Download a PDF to print or share
• Every sheet is kept in your Library, and the ones you open stay on your phone for when you are offline

<b>From any source</b>
• Hum, sing or play into the microphone
• Upload a recording or a video from your phone
• Paste a YouTube, Spotify or Apple Music link and choose the part of the song you want (Pro, or a song you buy)
• Choose a photo of a printed page, staff or tonic solfa, or its PDF, and get it back in both
• Import sheet music (MusicXML, MIDI or ABC) and read it in tonic solfa

<b>For choirs</b>
• Record your choir singing in parts: soprano, alto, tenor and bass come back as separate lines
• Alto, tenor and bass written under any tune, the way a hymn book prints them (Pro; one free to try)
• Learn my part: your part loud and the others soft, two bars looped, slowed to half speed if you need it (any hymn, and your own sheets with Pro)
• The choir plan: one plan for a director and up to 25 singers, with sheets shared to the whole choir

<b>Hymns</b>
• Over 350 hymns with their words and over 500 more hymn tunes in tonic solfa and staff notation, on your phone
• Sing a hymn we hold and NoteFusion recognises it and offers you the hymnbook's version

<b>Practice</b>
• An ear-training and sight-singing path in ten grades, with streaks and badges
• Pitch matching, intervals, scales, rhythm, harmony and runs, and quick games such as Which note? and Name that hymn
• Sing it back: your take is marked note by note (Pro)

<b>Pro</b>
• Songs from links, and recordings with a band with the voice taken out: 20 songs a month, up to six minutes each
• Your transcriptions go first in the queue
• Alto, tenor and bass under any tune, whenever you ask
• MIDI and MusicXML downloads, and PDFs without the NoteFusion mark

The same account works on the web at notefusion.studio/app.

Questions or ideas? Write to us from Profile › Send feedback in the app. We read every message.
```

- **Listings 2 and 5:** set to the main listing's content (keep listing 2's URL alive: links to it are out there).
