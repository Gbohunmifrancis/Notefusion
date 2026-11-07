# Selling arrangements on ArrangeMe

The admin console's **Publishing studio** (`/studio`) makes arrangements of approved songs for sale on
[ArrangeMe](https://www.arrangeme.com) (Hal Leonard). This page is what we found about the rules and the market
(researched 7 Nov 2026, from ArrangeMe's Terms of Use of 18 Nov 2024 and its Help Center as of Sep 2026), and how
the studio meets them. It is not legal advice; read the current terms before relying on any of it.

## The rules that shape the studio

**Only approved songs.** A copyrighted song may be arranged only if it is in ArrangeMe's Song Catalog (Terms §2.3:
"No Seller shall arrange any Copyrighted Work into a COArrangement unless the Copyrighted Work already exists in the
Song Catalog"). Pick the catalogue entry whose **writers** match the recording: "Selecting and uploading your chart to
a matching title without the correct writer name(s) is a violation of our Terms of Use and your title will be taken
down" ([blog](https://blog.arrangeme.com/blog/common-questions-about-copyrighted-arrangements)). Title, artist and
writer credits come from the publisher and cannot be edited. Many big Nigerian worship songs are **not** approved
(Moses Bliss "Too Good", Nathaniel Bassey "Imela", Dunsin Oyekan, Prospa Ochimana "Ekwueme", Sinach "I Know Who I
Am"); ask support@arrangeme.com for those.

**An arrangement, not a transcription.** Terms §2.3(d): "Each Seller represents and warrants that any Arrangement
includes such Seller's own creative elements which make it unique from the Copyrighted Work … and that such Seller
did not copy another Arrangement." The Song Search page: "All uploaded arrangements must be your original
arrangements. We will immediately suspend anyone who submits music that is not their own original work." We found no
rule on AI or on transcribing recordings. So the studio never sells the engine's reading as it is: it writes an
arrangement on it (key and register for the format, rhythms for its readers, SATB voicing, a left hand from the
chords), and the admin reviews and fixes every sheet. Never work from someone else's published arrangement.

**Exclusive, and not ours.** "Seller may only sell and distribute a COArrangement through the Service" (§2.9): the
PDF is sold on ArrangeMe only, never on our site or elsewhere. The arrangement is a work made for hire owned by the
song's copyright owners, who may have it removed. No medleys, mashups or collections (Pro allows medleys of up to 5
approved songs). No private commissions for one ensemble.

**The PDF** ([General PDF guidelines](https://help.arrangeme.com/en-us/articles/17053552-general-pdf-guidelines)):
copyright information at the bottom of the first page of music; standard fonts; US Letter or A4; one orientation;
under 15 MB; no password or encryption; 3/8" free at the bottom of every page for the receipt watermark. Score and
parts of an ensemble in one PDF.

**The copyright notice** ([Credits and copyright](https://help.arrangeme.com/en-us/articles/17053553-credits-and-copyright)):
copy the whole notice from the song's Song Search window. "Do not paraphrase or abbreviate it."

**Previews and audio.** Sheet Music Direct shows only the first page; Sheet Music Plus up to six pages or half. A demo
MP3 may be added at upload (no MP3 sales of copyrighted songs).

**Prices and pay.** Minimums for copyrighted arrangements: lead sheet $3.99, piano/vocal/solo $4.99–5.99, choral $2.99
with a 10-copy minimum, small ensemble $12.99, large ensemble $49.99. The arranger earns 10% of each sale (12% on Pro,
$79.99/year; worth it past about $4,000 a year). Paid monthly by PayPal outside the US, $20 minimum; PayPal reaches
Nigeria through Paga only since January 2026, so check it before relying on it. A W-8BEN may be needed.

**Live within about three days**, no human review, and removable at any time. Write a description: titles with none
and no sales in two years are taken down from Sheet Music Plus. No emojis and no links in it.

## What could sell (Nov 2026)

ArrangeMe publishes no sales figures, so this measures competition (uploads per approved song) more than demand.

1. **SATB choir of approved Afro-pop hits with no choir version**: Rema & Selena Gomez "Calm Down" (104 uploads, no
   choral), Tyla "Water" (one SAT only), CKay "Love Nwantiti" (none), Davido "Unavailable" (no arrangements), Tems
   "Free Mind" (none), Burna Boy "Last Last" (one). A choral sale is at least 10 × $2.99, so about $2.99 to us against
   about $0.50 for a piano sale, and J.W. Pepper only picks up educational ensemble arrangements. Schools already buy
   African pop for ensembles ("Jerusalema"; "Dai Dai" drew 80 uploads in six months). Pick songs whose words suit a
   school.
2. **Easy piano of approved songs with no arrangements**: Asake "Sungba", "Joha", "Terminator"; Wizkid "Ojuelegba",
   "Essence" (1); Tems "Me & U"; Ayra Starr "Commas"; Rema "Charm"; Burna Boy "City Boys". Easy piano is the format
   arrangers most credit for sales (students and teachers). Zero uploads can also mean zero demand: test a few first.
3. **African worship, narrow**: approved with no arrangements: Tim Godfrey "Imela", Judikay "Imela", "Olowogbogboro",
   Mercy Chinwo "Okaka", Limoblaze's titles. Check the writer credits match the song you know.
4. **Lead sheets** are cheap to make but pay about $0.40 a sale, and most hits already have one.

Volume is what earns: "you can't expect to make a hundred dollars unless you've got a hundred charts" (Hal Leonard's
Scott Harris, [Selling Sheet Music ep. 4](https://sellingsheetmusic.com/ep-4-getting-the-most-out-of-arrangeme/)).

## How the studio works

1. **New song**: paste the catalogue entry's title, artist, writer credit and copyright notice exactly; the arranger
   credit defaults to **NoteFusion Editions**; choose SATB choir or easy piano; type the words for a choir (spaces
   between words, hyphens between syllables, `_` for a held note).
2. **Read the song** from a link or a recording. It goes to the worker's `/v1/transcribe[/link]` with
   `priority=studio`: the queue's lowest lane, started only while no other job is waiting or running
   (`JobQueue._take`), with no callback, so no user path hears of it; a breaker of its own on the API side
   (`OutboundResilience.Studio`). The engine reads it exactly as it reads anyone's song; nothing it does for users
   changed. The reading is kept on the song (`StudioProject.ReadingJson`).
3. **Arrange** (seconds, as often as wanted): `POST /v1/studio/arrange` (`server/app/studio`): rhythm on eighths
   (`rhythm.for_print`), a key and register for the format (easy piano at most one sharp or flat, the right hand C4–C6,
   a left hand of root-and-fifth a bar at a time from the song's own chords; SATB at most three, the tune in the
   soprano's range, alto, tenor and bass voiced by `harmony.harmonise`, words under every part, a held close), engraved
   by Verovio on US Letter with the head laid out as ArrangeMe's own guide shows it (the title in capitals in the middle,
   a show credit under it when there is one, "Arranged by" and the arranger top-left, the song credit top-right with the
   names in capitals, the page number top-right) and the copyright footer at the bottom of page 1, all word for word
   (`engrave.py`), then checked (`checks.py`: Letter portrait, under 15 MB, unencrypted, fonts embedded, the notice on
   page 1, nothing in the bottom 3/8", credits filled; and ranges, key, rhythm, words).
4. **Download** the PDF (and the MusicXML to polish in MuseScore), and upload it on ArrangeMe by hand, with the drafted
   description. Nothing is uploaded from here.
