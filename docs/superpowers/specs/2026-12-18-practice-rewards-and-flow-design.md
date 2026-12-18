# Practice: real rewards and a Duolingo-smooth screen

Date: 18 Dec 2026. Approved by the owner in conversation ("sounds right, run with it").

## Why

Practice should bring free singers back every day and move more of them to Pro. Today it has Duolingo's parts
(streaks with a weekly freeze, hearts, XP, daily quests and a chest, a path of units and grades, badges), but a
milestone earns nothing real, and the screen is one long scroll of cards with a wait and an extra tap between drills.
The owner wants it proactive, more inviting to look at, frictionless, and to give real incentives: a few free song
transcriptions, and a few days of Pro for people who are really consistent.

## Goals

- A singer who opens Practice sees one thing to do today and sings it in one tap.
- Drills come as a short lesson: three in a row, each started by one tap, then a summary.
- Real prizes for consistency (days practised, not takes), shown as a reward track with the days to the next prize.
- Prizes are granted by the server from its own practice rows, once each, and guarded against farming.
- Phone first (an over-the-air update: JavaScript only), the web's Practice view mirrored.

## Non-goals

- No change to marking, the path's rules, XP numbers, hearts or the games and modes themselves.
- No new native code, no store build, no new art generator (no OpenAI): NoteFusion's own 3D objects and moments.
- No prizes for volume (takes, XP, games): they are what a script or a second account would farm.

## Anti-goals (a failure even if it works)

- A prize a person can collect twice, or collect on a second account on the same phone or inbox.
- A prize that counts as revenue (a purchase) in the console's money numbers.
- Anything that slows the first tap: no blocking sheet, picker, ad or confirmation before singing.

## The prizes (the owner's numbers)

| Earned when | Prize | Key (once per account, ever) |
|---|---|---|
| The practice streak reaches 7 days | 1 free transcription | `streak-7` |
| The streak reaches 14 days | 1 free transcription | `streak-14` |
| The streak reaches 30 days | 7 days of Pro | `streak-30` |
| The streak reaches 60 days | 7 days of Pro | `streak-60` |
| A grade of the path is finished (Grade 1 onward, either track; never a Mastery tier) | 1 free transcription, at most one in any 30 days | `grade-<n>` |

- "Streak" is the one `PracticeMath` already reads (a frozen day keeps it alive; it is the number the app shows).
- A streak prize is earned when the streak is **at or above** its day on a recorded take, so a singer whose streak is
  already past a prize's day collects it on their first take after this ships: someone past 60 days collects all four
  at once (the owner's call, 18 Dec 2026: "collect all passed"). The same rule lets an account that was waiting on its
  email collect on its next take once verified. No backfill job: prizes are granted only on a take.
- Checked after every recorded practice session (`PracticeRecorder`, under the account's gate lock), so the take that
  reaches day 7 earns it and the answer carries it.
- A grade is keyed by its number alone, so finishing Grade 1 on Playful and again on Focused is one prize (builder's
  call, from the review). Mastery tiers raise grade milestones too but never a prize: otherwise a dedicated singer would
  earn one every 30 days for ever.
- A grade prize past the 30-day cap is not owed later: the grade's milestone still shows, without a prize.
- **A free transcription** is a bought transcription in all but money: it adds one to the count `TrialUsage.CountBoughtAsync`
  returns, so with pay per song off it is a bought transcription (any take or a linked song, as a bought one is) and
  with it on a song credit (Unlock this song). Spent and handed back exactly as a bought one is. It never expires.
- **Days of Pro** reuse the invite reward's grant (`ReferralRewards.GrantProWeekAsync`, made shared): seven days onto a
  running period (Google Play's kept as gift days), a fresh gift subscription otherwise, nothing for a lifetime account.

## Who can collect

An account collects a prize only when all hold (read from the server's rows, as the invite checks are):
- not an admin or team account, not suspended or closed;
- a verified email and not a throwaway inbox;
- no other account has used its phone or browser (`ReferralChecks.SharesADeviceAsync`'s rule) and no other account
  on its inbox (`CanonicalEmail`) has collected the same prize key.

An account that fails only on the email is told "Verify your email to collect your prize" and collects on its next take
once verified (the key is written only when granted). One that fails on a device or inbox never collects that key, and
nothing says why (as the invite list says "This one can't count").

## The data

- A new `PracticePrize` row: account, key, kind (`Transcription` | `ProDays`), amount, granted time; unique
  (account, key). It is the only record: no ledger entry, no payment row.
- `CountBoughtAsync` adds the account's transcription prizes as purchases of one song each (never refunded), so every
  count that reads it (the allowance, song credits, the clients' "bought" numbers) includes them. Revenue, the ledger
  reports and Growth read payments and the ledger, which a prize never touches.
- Goes with the account (cascade), as the practice rows do.

## What the API says

- `PracticeRewardDto` (every graded take's answer) adds `prizes`: the prizes this take earned, each with kind, amount,
  key and a line ("A free transcription is yours", "7 days of Pro are yours"), and `prizeWaiting` (email unverified).
- `PracticeProgressDto` adds `prizeTrack`: the ladder in order, each with its streak day, prize, and state (earned |
  next | ahead), the days to the next one, and how many prize transcriptions are still unused.

## The phone screen (Practice tab)

```
 Practice                      Playful ▾
 🔥 6   ♥ 5   💎 340   🎗 Grade 2          (one line, taps to Your progress)
 ┌───────────────────────────────────────┐
 │  Today                                │  the hero: what to do now
 │  1 drill keeps your 6-day streak      │  (or "Lesson done. See you tomorrow")
 │  Grade 2 · Unit 1 · Doh is C          │
 │  | m :r | d :– ||                     │
 │  [        Start lesson  ▶       ]     │  one big button: count-in, then it listens
 └───────────────────────────────────────┘
 Next prize  ●●●●●●○  1 day to a free song  (reward track: 7 · 14 · 30 · 60)
 Today's quests  ▸   Arcade  ▸   More ways to sing  ▸   (folded, one row each)
```

- The hero card replaces the unit card and drill card at the top; the unit's rungs move into it small.
- Start lesson starts the first drill's take at once (the microphone asked for the first time only).
- A lesson is three drills of the path in a row: after a take's marks land, a bar slides up from the bottom (the
  result: stars or score, XP, the heart lost if one was) with Continue. Continue starts the next drill's take straight
  away: one tap a drill. After the third, the summary: XP, how it went, the streak, the reward track moving, and any
  prize unwrapped (the chest's motion, then "A free transcription is yours. Use it now?" → Record; Pro days → "Pro until
  <date>").
- Start lesson and Continue play the drill's tune first, then the count-in, then listen, as a take does today: the
  tune is what the singer matches (builder's call, from the review).
- A free singer who runs out of hearts mid-lesson gets the lesson's summary early, with the out-of-hearts card
  (watch an ad, Pro, the next heart's clock) in place of a next drill.
- After a lesson the hero says "Lesson done" with the streak kept and offers "Another lesson" (the day's 40 marked
  takes and the hearts still apply).
- The break ad (`useBreakAd`) moves to the lesson's summary only, never between drills.
- Quests, the choir league, the season card, the arcade and the modes stay, folded under the hero as one row each that
  opens in place.
- Everything moves as it does now (reanimated, nothing looping, none with Reduce Motion); the hero, the result bar and
  the summary use the existing NightButton, 3D objects and moments.

## Proactive

- The hero says the day's stake in words: "1 drill keeps your 6-day streak", "1 day to a free song", "Your streak is
  frozen today: sing to keep it going".
- Practice reminders (`PracticeReminderCopy`) say the next prize when it is 1 or 2 days away ("One day to a free
  song"), within their existing limits.
- Home's streak chip shows the next prize's days when it is 3 or fewer.

## The web

`/app?view=practice` mirrors the phone: the same hero, lesson, result bar, summary, reward track and folded rows, with
the pure rules shared as the existing mirrors are (`practice-progress.js` ↔ `lib/practiceProgress.ts`, same tests). No
ads on the web.

## The console

The Practice page counts prizes granted by key, and prize transcriptions spent.

## Words elsewhere

Terms (§6): practice prizes, their limits, and that a prize collected by misuse (a second account, a shared device)
may be taken back. CLAUDE.md's Practice paragraph.

## Approaches considered

1. **Prizes as their own rows, counted into the bought allowance (chosen).** One new table, one change to the count
   every allowance already reads; nothing in billing or revenue moves.
2. Prizes as ledger credits with a new `LedgerEntryReason`. Needs `PaymentTransactionId` made optional or a fake
   payment, and every revenue and ledger report taught to leave it out. More places to get wrong.
3. Only Pro days, no free transcriptions. Simplest (the invite grant exists), but not what the owner asked for.

For the screen: rework the existing Practice tab in place (chosen), not a new screen beside it, so the path, hearts,
quests and modes keep working as they do.

## Taking a prize back

Only the words (terms §6) and the console's existing Suspend in this release; no revoke action. A prize found to be
misuse is handled by suspending the account, as same-device abuse is today (builder's call, from the review).

## Left to the builder

- The exact component split, animation timings within the existing motion rules, and the hero's words beyond those
  above (in `lib/practiceLook`, tested).
- Whether the lesson's drills are fetched one by one (`drills/next` after each take, as now) or three at once.
- The console's layout for the prize counts.
