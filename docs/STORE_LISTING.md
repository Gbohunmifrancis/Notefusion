# Google Play listing

The text the Play Console listing carries (Grow › Store presence › Main store listing), kept here so a change to it is
reviewed like any other. Written from what people type into Play and Google (October 2026: "tonic solfa", "tonic solfa
notes", "convert audio/song to tonic solfa", "hum to sheet music", "sing to notes app", "choir parts", "hymn solfa") and
from the one-star reviews of the apps beside us (a 20-second free taste, ads, trials that charge, wrong keys). Every claim
below is checked against the code (last on 23 Nov 2026: the hymn count, photos and PDFs of printed music, the
practice games, and playback and Learn my part being Pro on a free account's own sheets); change one only with the feature.

Play's limits: title 30 characters, short description 80, full description 4000. No "free", "best", "#1", "new" or a
price in the title (Play's metadata policy); no other app named anywhere.

## Title (29)

NoteFusion: Tonic Solfa Notes

## Short description (71)

Hum, sing or paste a song link and get its tonic solfa and sheet music.

## Full description (3017)

Copy everything inside the box, as it is: the line breaks are part of it, and Play shows `<b>…</b>` as bold headings.
(Copied from a rendered view of this page, the lines outside a box run together.)

```text
Turn a song into tonic solfa notes and sheet music. Hum a tune, sing a hymn, record your choir or paste a song link, and NoteFusion writes it out in tonic solfa (movable doh) and staff notation, with the words under the notes.

Made for choir directors, church musicians, worship teams, music teachers and every singer who reads solfa.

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
• Over 380 hymns with their words and over 550 hymn tunes in tonic solfa and staff notation, on your phone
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

## When pay per song starts

The description above speaks of the trial and the free one a week, which hold only while `Pricing__PayPerSong` is off.
The day the owner turns it on (GitHub variable `PRICING_PAY_PER_SONG`), replace these lines in it, each with its
counterpart below, and leave the rest as it is (the length stays under Play's 4,000):

```text
<b>Try it properly, for free</b>
• Every recording is read in full, and once a month you see its first 30 seconds free, no card needed
• Like it? Unlock that song to read all of it: one song, or five at a lower price, never expiring
• Pro opens every song you write out
```

- "Correct any note, and play it back (Pro; your first transcription plays too)" becomes "Correct any note, and play
  it back (Pro, or a song you unlock)".
- The screenshots' "one free a week" becomes the month's free 30 seconds; the Christmas and custom listings
  ([STORE_LISTING_CHRISTMAS.md](STORE_LISTING_CHRISTMAS.md), [STORE_LISTING_CUSTOM.md](STORE_LISTING_CUSTOM.md)) are
  read for the same lines.

## Write a song and practice grooves (web only for now)

Not in the Play description: the Android app does not write songs or make grooves yet (a later update; all JS, so an
OTA), and the feature stays "Coming soon" until `MUSIC_ENABLED` is set (after ElevenLabs confirms the licence in
writing). Play's policy is that the listing describes what the app does, so nothing goes in until both hold. Then add
these two lines under **Pro** (about 170 characters, still under 4,000), and nothing else:

```text
• Write a song: describe it or bring your words, in English or Yoruba; one voice sings it and NoteFusion writes its solfa, staff and SATB parts (10 a month; one free to try)
• Practice grooves: a drum loop in the feel you choose, locked to your sheet's beats (30 a month)
```

Before that release, read Play's AI-generated content policy against the feature (it asks apps that generate content
for a way to report offensive output in the app). Never an artist's name, and never a date. On the web the
promotion is live: `/tools/write-a-song`, `/tools/practice-grooves`, the home page's strip and every footer.

## Elsewhere in the listing

- **App category:** Music & Audio. **Tags** (Store settings › App tags, up to 5, from Play's own list): the closest to
  music education, sheet music, singing and music notation.
- **Promo video:** the 9:16 promo (the Afrobeat track transcribed live) on YouTube, unlisted is enough; its link goes in
  the listing's video field. Listings with a video show it above the screenshots.
- **Screenshots:** the approved panorama set (board 49). Search results show only the first two or three, so those
  should carry the solfa from a tune and the one free a week.
- **Contact email and website:** notefusion.studio, so Play links the site and the site's App structured data points back.
- **Translations:** French and Portuguese (Brazil), in [STORE_LISTING_CUSTOM.md](STORE_LISTING_CUSTOM.md).
- **Custom store listings:** the Christmas set in [STORE_LISTING_CHRISTMAS.md](STORE_LISTING_CHRISTMAS.md) (its listing 1
  becomes the standing Nigeria/Ghana listing on 6 Jan), and the year-round keyword listings and the Easter 2027 set in
  [STORE_LISTING_CUSTOM.md](STORE_LISTING_CUSTOM.md).

## Replying to reviews

Every review gets a reply within a day, from a person, in plain words: thank the 5-star ones in a line; for anything
lower, say what we changed or will change, and invite them to write from Profile › Send feedback. Play shows the reply under the
review, and people read the replies to low ratings before installing.
