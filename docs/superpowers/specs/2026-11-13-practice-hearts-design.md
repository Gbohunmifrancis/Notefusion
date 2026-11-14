# Practice hearts and rewarded ads — design

Date: 13 Nov 2026. Owner's choice: approach A (hearts replace the free daily drill limit).

## Why

Two goals, in the owner's words: **more ad income** and **more people moving to Pro**. Today a free singer's
practice ends at a flat 10 marked takes a day, which shows no ad and gives a weak reason to pay. Hearts, as in
Duolingo, turn a bad take into a moment to watch an ad or to see what Pro gives, while letting a singer who sings well
practise as long as they like (more sessions, more ad moments).

## Goals

- Free accounts practise with **hearts**: a take marked badly costs one; hearts come back with time, one per rewarded
  ad watched, or never run out with Pro.
- **Rewarded ads only** (the person chooses to watch): "Watch an ad · +1 ♥" when hearts are low or gone, and after a
  good drill "Watch an ad to double this XP".
- Pro (and choir seats, through `ProStatus`) have unlimited hearts, said as a Pro benefit wherever hearts show.
- Phone first. The phone's rewarded ad is already in the store build (react-native-google-mobile-ads), so the phone
  side ships as an OTA.

## Non-goals

- No interstitial, app-open or banner ads in Practice. The project rule "never an interstitial or app-open ad, never
  ads on the sheet or while the microphone records" stands.
- No currency (gems). XP stays what it is: levels, the quest chest, the choir league. It buys nothing.
- No ads on the web. The web app shows hearts and their clock, and offers Pro; it never offers an ad.
- Transcription, the Arcade games, warm-up and the range finder are untouched.

## Anti-goals (a failure even if it works)

- A beginner who is new or in a noisy room locked out on day one: the first 7 days cost no hearts.
- Hearts the client can mint: hearts are read off server rows only, like XP and the path.
- An ad shown without being asked for, or an ad mid-take.
- Pro looking worse than free (today Pro's daily limit, 20, is lower than what free would get).

## Constraints

- XP, levels, streaks and the path are read off `PracticeSession` rows, never client-reported
  (`Application/Practice`, `PracticeMath`). Hearts follow the same rule.
- Rewarded ads unlock only through AdMob's signed server-side verification callback (`GET /api/ads/admob/reward`,
  `Ads/RewardedAds`, `RewardedAdGrant` unique per transaction). Hearts and doubled XP use that same door, told apart by
  the ad's `customData`.
- Wire contract camelCase; `mobile/src/api/types.ts` mirrors the C# DTOs exactly.
- Web and phone pure logic mirrored with the same tests (`assets/practice-progress.js` ↔ `lib/practiceProgress.ts`).

## Approaches considered

- **A. Hearts replace the 10-a-day limit (chosen).** Most ad moments, clearest reason to pay; the most work.
- B. Hearts on top of the daily limit: two limits on one person, reads as stingy, fewer ad moments.
- C. No hearts; an ad buys 3 more drills past 10, plus double XP: least work, but only reaches the few who hit the
  limit.

## The rules (numbers are the owner-facing defaults, all in `PracticeRules`)

- **Max hearts:** 5. A free account with no history starts full.
- **What costs a heart:** a marked take under **50** (`StepBackScore`) of a kind that today spends the daily allowance
  (`UsesDrillAllowance`: path drills, season drills, pitch match, scales, intervals, harmony, runs, rhythm). The singer
  still gets the take's mark and XP; the heart goes after it.
- **First week free:** no heart is spent while the account is under 7 days old (`users.CreatedAtUtc`). The bar shows
  full and says "Hearts start on <date>".
- **Coming back by time:** one heart every **4 hours** while below 5, the clock starting at the moment the count
  dropped below full (so a singer at 3 gets one back 4 h after the first loss, then another 4 h later).
- **Coming back by ad:** one heart per rewarded ad, at most **10 heart ads in any 24 hours**, never above 5.
- **At zero:** a marked take of those kinds is refused before it is marked: `PRACTICE_NO_HEARTS` (with when the next
  heart comes). The phone and the web check first and never start the microphone at zero.
- **Pro:** unlimited; no heart is spent, the bar shows "∞ · Pro".
- **Double XP:** after a take marked 80+ (`PassScore`) a free singer may watch an ad to double that take's XP, once per
  take, at most **5 a day**; the doubled part counts on top of the daily XP cap (as the quest chest does) and is read
  off the grant row.
- **The old limit:** `FreeDrillGradesPerDay` (10) and `ProDrillGradesPerDay` (20) give way to one ceiling for everyone,
  **40 marked takes a day**, which guards the marking server and is never shown as a game rule.

## How it is read

Hearts are computed, not stored: replay the account's marked takes of those kinds (time, score) and its heart grants
(`RewardedAdGrant` rows with the hearts target) in time order from 5, applying the rules above (losses, the 4-hour
returns, the cap of 5, the first week). The replay starts from the newest moment the account was full and had no
loss after it, so it reads only recent rows. The result (`hearts`, `max`, `nextHeartAtUtc`, `unlimited`,
`heartAdsLeftToday`, `firstWeekUntilUtc`) rides on the practice progress the clients already read, and every grade
answer carries the hearts after that take.

## The ads

- The rewarded ad's `customData` names its reward: `hearts`, or `xp:<sessionId>` for doubling. `RewardedAds.Target`
  learns both kinds; each is granted once per transaction, as an unlock is today, with its own daily cap.
- Who may watch (owner's decision): **the ads test ends; ads go to every free account after its trial**, banners
  included, not an admin or team account, while `Ads__Enabled` and the units are set. `AppAds.InTestGroup` and
  `Ads__SharePercent` stop deciding who sees ads, and Growth's Ads test report is retired (or left reading history).
  Claude's call: a free account that once bought a song or had Pro is free now and sees ads like any other; only a
  running membership (Pro, a choir seat, a gift) takes them away.
- The phone shows the ad, then re-reads progress until the server's grant shows (as the sheet unlock does today).

## What people see (phone; the web mirrors without the ad buttons)

- Practice's top bar gains the hearts beside the streak: `♥ 4`, or `∞` for Pro.
- Losing one: a short beat on the result (the heart empties), never a dialog.
- At zero, the drill card is replaced by:

  ```
  You're out of hearts
  [ Watch an ad · +1 ♥ ]        (phone only, while ads are allowed)
  [ Unlimited with Pro ]
  Next heart in 3:42
  ```

- After a take marked 80+: under the marks, `[ Watch an ad · double +15 XP ]` (phone, free only).

## Calls settled after the builder check (Claude's calls, for the owner to check)

- **Ad caps are per reward kind, rolling 24 hours** (as the code counts today): sheet unlocks keep their 5, heart ads
  their 10, double-XP ads their 5. One kind never uses up another.
- **One take at a time:** the hearts check, the marking and the heart spent run under the account's own lock (as the
  quota gate does for transcription), so two takes at one heart cannot both pass. A refused take is not counted toward
  the 40-a-day ceiling.
- **The 4-hour clock** starts when the count first drops below 5 and does not restart on further losses; each return
  starts the next 4 hours. A heart from an ad does not move the clock. Reaching 5, by time or ad, stops it.
- **First week:** a take is free when its time is under 7 days after `users.CreatedAtUtc`; a take on day 8 costs.
- **Launch:** only takes after the day hearts go live count, so every existing free account starts full.
- **Pro and a lapse:** takes while Pro (or a choir seat) cost nothing in the replay, so a lapsed member starts full.
- **Double XP** belongs to one take of the caller's own (`xp:<sessionId>` checked against the owner); the doubled part
  is shown on that take and counts toward level, quests and the choir league, read live from the grant row.
- **Older apps** that do not know `PRACTICE_NO_HEARTS` show the API's own sentence ("You're out of hearts. The next one
  comes back at 15:40."), as they do any refusal.
- **The web at zero** shows the clock and Pro only, by design (no ads on the web).

## Left to the builder

- Exact components, file names and the replay's code, following the existing `PracticePath`/`PracticeMath` style.
- Whether the AdMob rewarded unit is reused or a second one is set up (`Ads__AndroidRewardedUnitId` today).
- The console: a line on Practice analytics for hearts lost, heart ads and double-XP ads a day.
- Privacy policy and terms: one line that ads can be watched for practice rewards.
