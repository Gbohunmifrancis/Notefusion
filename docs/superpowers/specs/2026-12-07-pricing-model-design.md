# Pricing model: pay per song, the free part first

Date: 7 Dec 2026. Status: draft for the owner's approval. Nothing is built until it is approved.

## Why

Few people pay, and Pro members are fewer still. The analytics export of 7 Dec 2026 says why the present structure
does not suit the product:

- People come with one song in mind (a hymn for Sunday, a song a choir is learning), not a habit. A monthly
  subscription is the wrong first thing to ask such a person for; one song is the right one.
- The present free offer gives too much before anyone pays: a whole first transcription with everything Pro has
  (the trial), then one free one every week, then a free 30-second website preview with playback. Someone with one
  song in mind is served in full and never needs to pay.
- What a free account is refused today is refused before it is seen ("Pro only", "1 a week"). The new model shows
  the person their own song, written, and asks for money for the rest of it, which is what they came for.

## Goals

1. More people pay something, sooner: the first payment is one song, not a membership.
2. Every take is read, so a person sees that it worked on their own song before paying.
3. Free stays useful enough to bring people back (the hymn library, practice, one free take a month), but no longer
   answers the whole of a one-song need for free.
4. Pro stays the best value for anyone who does more than a few songs a month.

## Non-goals

- Changing Pro's price or what a Pro member gets (beyond a free account no longer getting Pro things in a trial).
- The choir plan's price: it is sold by hand to directors for now; its codes stay.
- Turning Google Play billing on (owner's call, off since Nov 2026); the phone keeps the website checkout as today.
- New payment providers, local currencies or mobile money (separate work).

## Anti-goals (a failure even if it works)

- A locked sheet whose hidden part can be read from the API answer or the page. What is not paid for never leaves
  the server.
- Charging for a sheet the engine itself thinks is poor. Under the accuracy floor nothing is charged.
- A person who paid and is left with nothing: a paid unlock that turns out poor gives the credit back by itself.
- Breaking shipped phone builds: an older app must still show a sheet (the free part) and must not crash or let a
  locked sheet through.
- Taking anything already paid for away: members, bought transcriptions, unlocked sheets keep what they have.

## Decided with the owner

### The model (Approach A, option 3)

Pay per song first, packs for a few, Pro for regulars.

| What | Price | Note |
|---|---|---|
| One song (unlock one take) | $1.99 / ₦1,500 | naira down from ₦3,000 (a new code; the old row kept) |
| 5 songs | $7.99 / ₦6,000 | five unlock credits, never expire |
| Pro Monthly | $9.99 / ₦7,500 | unchanged; Yearly unchanged |
| Choir | unchanged | sold by hand |

Every take runs. A free account sees part of the sheet free; the rest is behind **Unlock this song**.

### What is free

- **One free take a month** for an account: given at sign-up, then one each month, never accruing (never more than
  one waiting). Its sheet shows the **first 30 seconds of the recording** free: the sheet only, no playback, PDF or
  parts. The rest of it is behind Unlock this song.
- **Any other take** a free account sends (after the month's one, a link, a song with the voice lifted out, a
  photo or PDF) still runs in full, and its whole sheet is behind Unlock this song.
- **Accuracy floor** (today's: 30%, a link 50%, `FreeTrial.TooUnsure`): a take whose whole read is under the floor
  is shown whole, free, marked rough, and not charged. A paid unlock whose read comes back under the floor returns
  the money as a song credit, by itself.
- **The trial ends**: no new account gets a whole first transcription with everything Pro has.
- **The weekly free one ends**: the monthly take replaces it.

### The website and WhatsApp

- **The visitor's try box** still records, uploads or takes a link, and the take is transcribed, but the result is
  hidden (no sheet, no playback) until the visitor signs up or signs in. On sign-in that take becomes the account's
  monthly free take (first 30 seconds shown).
- **The anonymous preview result is removed for good**: no sheet, no playback for anyone not signed in.
- **An unlinked WhatsApp number** is asked to link an account first; it gets no preview.

### The split of features

| Free account | An unlocked song (that sheet) | Pro |
|---|---|---|
| The month's take: first 30 s of the sheet | The whole sheet | 20 songs a month (song credits as today) |
| Under the floor: the whole sheet, rough | Playback, PDF | Every sheet whole, the fast lane |
| Hymn library, hymn pages, Hum to find a hymn | Four parts and Learn my part | Sing it back, instruments, Live Tonic Solfa |
| Practice path and games, 5 hearts | MIDI and MusicXML | Notes 100 a month + packs |
| Notes 10 credits once | Fixing notes by hand on that sheet | Unlimited hearts |
| Listen tile, Silent Night, ads | Backing track MP3 (own upload) | Listen button and notification |
| | The rehearsal kit for that sheet | The carol pack, no ads |
| | Trim, once | |
| | A whole linked or separated song, up to 15 minutes | |

## Approaches considered

- **A. Pay per song first, packs, Pro for regulars (chosen).** Matches one-song visitors; the price is small and
  concrete; Pro is sold to those who come back. Costs: more small payments (provider fees weigh more on $1.99), and
  every free take is read in full on our worker.
- **B. Pro only, cheaper, with a short trial.** Simplest to build. Rejected: still asks a one-song visitor for a
  subscription, which the data shows they will not take.
- **C. Credits only (buy n songs, no subscription).** Fair and simple. Rejected: gives regulars no reason to commit,
  and Pro's other value (practice, Notes, no ads) has nowhere to live.

Within A, how much to show free: (1) nothing until paid, (2) a blurred whole sheet, (3) the first part shown and the
rest locked. **3 chosen**: the person reads their own song, written, and sees exactly what they would be paying for.

Free allowance: (a) one take ever, (b) one a week as today, (c) one a month, not accruing. **c chosen**.

## Constraints

- Movable-do solfa engine, its mirrors and `HymnBookSolfaTests` untouched: the crop cuts notes, it never relabels.
- `src/NoteFusion.Application/Common/ProStatus.cs` stays the one place Pro is read; Pro, a choir seat or a gift
  running sees every sheet whole.
- The wire contract is camelCase; `mobile/src/api/types.ts` mirrors the C# DTOs and changes with them.
- Shipped phone builds and web tabs open from before the change must keep working (see Migration).
- Prices are plan rows: a price change is a new code in `BillingSeeder`, the old row kept for past payments.
- The device, inbox and account rules for free things hold (`TrialUsage`: per account, inbox `Mailbox.Canonical`,
  device), so the monthly take cannot be had again by a new account on the same phone or inbox.
- Mobile first; the Unlock this song action fits 360 px and the checkout is the existing one (Paystack for naira,
  Bachs for dollars; the phone through the website checkout while Play billing is off).
- No secrets, no `appsettings*.json` committed; commits are the owner's.

## How it works (the parts decided)

**A take's state.** A finished job of a free account is one of: *free part* (the month's take, above the floor),
*locked* (any other take, above the floor), *rough* (under the floor, whole and free), *unlocked* (paid, or Pro at
the time, or unlocked before this change). Pro reads every job as unlocked while the membership runs, as today.

**The crop is the server's.** `ProGate.For` (today strips MIDI and parts) becomes the one place a job's answer is
cut for its owner: a free part keeps only the notes that start in the first 30 seconds of the recording, a locked
one keeps no notes, and neither carries MIDI, MusicXML of the whole, parts, words beyond the cut or the backing. The
same cut applies to every route that hands out a job's or a saved sheet's notes (library, share links, choir sheets,
WhatsApp replies, PDFs made on the server, Notes' tools).

**Unlocking.** A song credit (bought one at a time, five in a pack) is spent on one job by the owner's tap, and the
job is unlocked for good (`TranscriptionJob.Unlocked`, `Transcription.Unlock`), like today's rewarded unlock. Credits
are counted from the ledger as bought transcriptions are today (`LedgerEntryReason.TranscriptionPurchase`), so the
existing one-song purchases carry over. With no credit, Unlock this song opens a checkout for one song (the pack
beside it) that, once paid, spends the credit on that job by itself.

**The refund.** A credit spent on a job whose whole read is under the floor is written back to the ledger at once.
(As the read is finished before unlocking, this is the case where a credit was spent before the read settled, or
the floor was read differently at the time; the rule holds whichever.)

**The month.** The free take's month is the calendar month in UTC for everyone (my call: one place for the maths
like `FreeTier.WeekStart`; the refusal names the reset in the account's own time zone as today).

## Settled after the builder check (the owner's answers)

- **How much of a free take is read:** the whole of it, up to 15 minutes (as Pro's), so an unlock is instant and
  shows the very sheet already read. No second job on unlock. A website visitor's take is read the same way.
- **A cap on locked takes:** a free account sends at most **3 locked takes a day** (rolling 24 h, counted per account,
  inbox and device like the free ones; the month's free take is not one of them), and they run in the **lowest
  account lane** (behind Pro and behind free accounts' month's take, ahead of the studio). Past the cap the submit is
  refused with a plain line: unlock one of your songs, or come back tomorrow.
- **Rewarded ads ("Watch an ad to play it"):** an ad now unlocks **playback of the free 30 seconds only**, never the
  rest of the sheet. Shipped phones keep their button; the server grants the narrower unlock.

## Calls I made (the owner to check)

- **Which take is the month's free one:** the account's first take of the month, of any kind (a mic take, an upload,
  a link, a page), chosen automatically. A take shorter than 30 seconds is therefore shown whole (sheet only).
- **The visitor's take at sign-in** is the month's free take if that account has not used it; otherwise it is locked.
- **A rough sheet** (whole read under the floor) shows every note, marked rough, with no playback, PDF or parts,
  like the free part. Today's cap holds: 3 such passes ever per account, inbox and device; past them a rough take is
  locked like any other (and an unlock of it is refunded as above).
- **A sheet made while Pro** stays whole after the membership ends: the job is stamped unlocked when it settles under
  Pro (a choir seat or a gift too), so a lapsed member loses no sheet.
- **Fixing notes by hand** on an unlocked sheet is allowed: `NoteFixing.MayWriteAsync` checks the sheet's unlock as
  well as a running membership.
- **Holding credits changes nothing at submit**: every take is read the same way; credits are spent only by Unlock.

## Migration

- **Jobs submitted before the switch** keep today's rules for good (stamped by date): a weekly free sheet or a trial
  sheet shows what it shows today; the cut applies only to jobs submitted after the switch.

- **Pro, choir and gift members**: unchanged.
- **Bought transcriptions not yet spent** (ledger credits): become song credits one for one, spent on unlocks.
- **Sheets already unlocked** (trial, bought, rewarded, from before the trial): stay unlocked.
- **A trial not yet used** on an existing account: ends; the account has its monthly free take instead.
- **Jobs running at the switch**: settle under the rules they started under.
- **Website visitors' old previews claimed at sign-up**: no longer made; old rows stay for the numbers.
- **Shipped phone builds**: they read `proFeatures` and the notes they are sent, so a locked or cut sheet shows as a
  short sheet with playback locked. They have no Unlock this song button; their "Buy one song" buys a credit, which
  needs a way to reach a job (left to the builder, below).

## Left to the builder

- Where in the clients Unlock this song sits and its words (one button under the cut, a line saying what is hidden:
  "1:52 more of this song, the playback and the parts"), mirrored web and phone.
- How the staff is drawn for a cut sheet (the server sends no whole MusicXML; the clients already write a staff from
  notes: web `assets/musicxml.js`, mobile `lib/musicxml.ts`).
- The order of work and the switch-over date; a feature flag for the change is the builder's call.
- Which analytics, Advisor rules, emails, pushes and tips that speak of "the week's free one", "the trial" or the
  preview change their words or go.
- The privacy policy and terms wording for the visitor's hidden result.
