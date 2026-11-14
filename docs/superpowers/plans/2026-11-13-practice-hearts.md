# Practice hearts, rewarded ads and Notes "Coming soon" — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A free account can watch an ad for the fast lane before sending a transcription; free singers practise with 5 hearts that a badly marked take spends and a rewarded ad, time or Pro gives
back; a good take's XP can be doubled by an ad; ads reach every free account; Notes shows "Coming soon" while Claude
is not set up.

**Architecture:** Hearts are replayed from rows (sessions marked `HeartSpent`, heart ad grants), never stored as a
counter, in a pure `PracticeHearts` reader the grade handlers and the progress query share. Rewarded ads keep the one
signed AdMob callback; its `customData` names the reward (`job:`/`sheet:` unlock, `hearts`, `xp:<sessionId>`), each
kind with its own rolling-24-hour cap. Phone (JS only, an OTA) and web mirror the pure helpers with the same tests.

**Tech Stack:** C# .NET 10 (EF Core, MediatR, xUnit), React Native/Expo (TypeScript, `node --test`), plain-JS web
(`node --test`).

**Spec:** `docs/superpowers/specs/2026-11-13-practice-hearts-design.md` (Notes "Coming soon" is the owner's later ask,
specified in Task 1 here).

## Global Constraints

- Numbers live in `PracticeRules`: `MaxHearts = 5`, `HeartLossBelow = 50` (`StepBackScore`), `HeartRefillHours = 4`,
  `HeartAdsPerDay = 10`, `DoubleXpAdsPerDay = 5`, `FirstWeekDays = 7`, `MarkedTakesPerDay = 40`; `RewardedAds.PerDay`
  (sheet unlocks) stays 5. Ad caps are per kind, rolling 24 hours.
- A heart is spent only by a kind where `PracticeRules.UsesDrillAllowance(kind)`, only on a free account (not Pro, not a
  choir seat: `ProStatus.IsProAsync`), only when the take is 7 days or more after `User.CreatedAt`.
- XP, hearts and the path are read off server rows; nothing is client-reported.
- Wire is camelCase; `mobile/src/api/types.ts` mirrors every C# DTO change exactly.
- Web and phone pure helpers are mirrored with the same tests (`web-site/assets/practice-progress.js` ↔
  `mobile/src/lib/practiceProgress.ts`).
- No interstitial, app-open or banner ad in Practice; no ad on the web. Copy as in the spec ("You're out of hearts",
  "Watch an ad · +1 ♥", "Unlimited with Pro", "Next heart in 3:42", "Watch an ad · double +15 XP").
- Commits: author `Gbohunmi Francis <120693899+Gbohunmifrancis@users.noreply.github.com>`, no AI trailers (CLAUDE.md).
- Never commit an `appsettings*.json`. A changed web CSS/JS file gets a new `?v=` in `web-site/app/index.html`.
- CLAUDE.md is updated in the task that changes the behaviour it describes.

## Review Focus

1. Two takes sent at once with one heart left: only one is marked (pinned in Task 3).
2. A heart ad watched at 5 hearts: recorded, not granted, and the cap is not spent (Task 4).
3. Double XP asked for someone else's session, a take under 80, or twice for one take: refused (Task 4).
4. A take exactly 7 days after sign-up costs a heart; one a minute earlier does not (Task 2).
5. A lapsed Pro member: takes made while Pro never cost, so they start full (Task 2 via `HeartSpent` false on those).

---

### Task 1: Notes "Coming soon" while Claude is not set up

**Files:**
- Modify: `src/NoteFusion.Application/Assistant/AssistantDtos.cs` (`AssistantHomeDto` gains `bool ComingSoon = false`)
- Modify: `src/NoteFusion.Application/Assistant/AssistantCommands.cs` (`GetAssistantHomeQueryHandler`: `ComingSoon = !claude.Ready`)
- Modify: `web-site/assets/assistant-view.js`, `web-site/assets/assistant-view.css`, `web-site/app/index.html` (`?v=`)
- Modify: `mobile/src/api/types.ts` (`AssistantHome.comingSoon?: boolean`), `mobile/src/lib/assistantScreen.ts`,
  `mobile/src/screens/AssistantScreen.tsx`, `mobile/src/lib/assistantAvailable.ts`
- Test: `tests/NoteFusion.Tests/Assistant/` (home query), `mobile/src/lib/assistantScreen.test.ts`

**Interfaces:**
- Produces: `AssistantHomeDto.ComingSoon` (wire `comingSoon`); phone `useAssistantAvailable()` returns
  `{ available: boolean; comingSoon: boolean }`.

- [ ] **Step 1: Failing test** — `Home_says_coming_soon_when_Claude_is_not_set_up`: with `IClaude.Ready == false` and
  Notes enabled, `GET` home returns 200 with `ComingSoon == true`; with `Ready == true`, `false`.
- [ ] **Step 2: Run it, see it fail.** `~/.dotnet/dotnet test NoteFusion.slnx --filter FullyQualifiedName~Assistant`
- [ ] **Step 3: Implement** the field and the handler line.
- [ ] **Step 4: Phone pure test** — in `assistantScreen.test.ts`: `boxState({ comingSoon: true, … })` is
  `{ kind: "comingSoon" }` before any other case (restriction, credits).
- [ ] **Step 5: Implement the screens.** Coming soon shows only the "What Notes can do" card, blurred
  (web `filter: blur(3px)`; phone opacity 0.45 under a frosted overlay), with a "Coming soon" pill and the line
  "Notes, our music assistant, is on its way." No conversations, credits line, chips or message box. The nav/Profile
  entry stays; Result › More "Ask Notes about this sheet" and Record › Sheet music's "Read and check it with Notes"
  are hidden while `comingSoon`.
- [ ] **Step 6: Verify** — `~/.dotnet/dotnet test NoteFusion.slnx`, `cd mobile && npm test && npm run lint`,
  `node --test web-site/tests/*.test.mjs`. All pass.
- [ ] **Step 7: CLAUDE.md** (Notes paragraph: "Coming soon" while Claude is not set up) **and commit.**

### Task 2: Hearts reader (pure) and the `HeartSpent` column

**Files:**
- Create: `src/NoteFusion.Application/Practice/PracticeHearts.cs`
- Modify: `src/NoteFusion.Application/Practice/PracticeRules.cs` (constants above; `DrillGradesPerDay` and the two
  per-plan constants replaced by `MarkedTakesPerDay`; update `Analytics/Queries/GetPracticeAnalyticsQuery.cs:520`)
- Modify: `src/NoteFusion.Core/Entities/PracticeSession.cs` (`bool HeartSpent`, `MarkHeartSpent()`)
- Create: EF migration `AddPracticeHearts` (column `HeartSpent`, default false)
- Modify: `src/NoteFusion.Application/Practice/Dtos/PracticeDtos.cs` (`HeartsDto`)
- Test: `tests/NoteFusion.Tests/Practice/PracticeHeartsTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record HeartsDto(int Hearts, int Max, DateTime? NextHeartAtUtc, bool Unlimited, int HeartAdsLeft, int DoubleXpAdsLeft, DateTime? FirstWeekUntilUtc);`
  - `public static class PracticeHearts { public static HeartsDto Read(IReadOnlyList<DateTime> lossesUtc, IReadOnlyList<DateTime> heartAdsUtc, int doubleXpAdsLast24h, DateTime nowUtc, bool unlimited, DateTime accountCreatedUtc); public static bool Costs(PracticeKind kind, int score, bool pro, DateTime takeUtc, DateTime accountCreatedUtc); public static Task<HeartsDto> ReadAsync(IApplicationDbContext db, Guid userId, bool pro, DateTime accountCreatedUtc, DateTime nowUtc, CancellationToken ct); }`

- [ ] **Step 1: Failing tests** (`PracticeHeartsTests`), each a call to `Read`/`Costs` with fixed times:
  - no losses → `Hearts == 5`, `NextHeartAtUtc == null`
  - one loss at T → 4, next at T+4h; at T+4h → 5, next null
  - losses at T and T+2h → 3, next at T+4h (the clock does not restart); at T+4h → 4, next T+8h
  - six losses in a row → 0 (never below 0)
  - an ad at T+1h after one loss at T → 5 and next null; an ad while full does not raise above 5
  - an ad heart does not move the clock: losses at T, T+1h, ad at T+2h → 4, next T+4h
  - `HeartAdsLeft == 10 - ads in the last 24 h`, `DoubleXpAdsLeft == 5 - doubleXpAdsLast24h`, never below 0
  - `unlimited` → `Hearts == Max == 5`, `Unlimited == true`, `NextHeartAtUtc == null`
  - `FirstWeekUntilUtc == created + 7 days` while now is before it, else null
  - `Costs(Drill, 49, pro:false, created+7d, created) == true`; `Costs(Drill, 50, …) == false`;
    `Costs(Drill, 10, pro:false, created+7d-1min, created) == false`; `Costs(Drill, 10, pro:true, …) == false`;
    `Costs(Game, 10, …) == false`
- [ ] **Step 2: Run, see them fail.** `~/.dotnet/dotnet test NoteFusion.slnx --filter PracticeHeartsTests`
- [ ] **Step 3: Implement.** `Read` replays losses and ads in time order from full, applying returns of one heart per
  `HeartRefillHours` from the moment the count first went below `MaxHearts` (each return starting the next period; the
  clock stops at full). `ReadAsync` loads every `PracticeSession` of the user with `HeartSpent` (CreatedAtUtc) and every
  granted `RewardedAdGrant` with `Target == "hearts"`, and counts granted `xp:` grants in the last 24 h.
- [ ] **Step 4: Add the column, the migration and the `MarkedTakesPerDay` swap.** Run the full tests.
- [ ] **Step 5: Commit.**

### Task 3: Grading spends hearts and refuses at zero

**Files:**
- Modify: `src/NoteFusion.Application/Practice/Commands/GradeDrillCommand.cs`, `GradePracticeModeCommand.cs`,
  `src/NoteFusion.Application/Practice/Queries/PracticeModeQueries.cs:87` (the shared ceiling)
- Modify: `src/NoteFusion.Application/Common/Errors/PracticeErrors.cs` (`NoHearts(DateTime? next, string tz)`:
  code `PRACTICE_NO_HEARTS`, message "You're out of hearts. The next one comes back at 15:40." in the singer's time)
- Modify: `src/NoteFusion.Application/Transcriptions/Dtos/TranscriptionDtos.cs` (`GradeResultDto` gains
  `HeartsDto? Hearts = null`, `Guid? SessionId = null`), `src/NoteFusion.Application/Practice/PracticeMath.cs` /
  the progress query (`PracticeProgressDto` gains `HeartsDto? Hearts = null`)
- Test: `tests/NoteFusion.Tests/Practice/DrillGradingTests.cs`, `PracticeModeGradingTests.cs`

**Interfaces:**
- Consumes: `PracticeHearts.ReadAsync`, `PracticeHearts.Costs`, `PracticeSession.MarkHeartSpent()`.
- Produces: grade answers carry `hearts` (after the take) and `sessionId`; progress carries `hearts`.

- [ ] **Step 1: Failing tests:**
  - `A_take_under_50_on_a_free_account_spends_a_heart` (account 8 days old): progress hearts 5 → 4, session `HeartSpent`.
  - `At_zero_hearts_a_take_is_refused_before_marking`: five losses, sixth take → `PRACTICE_NO_HEARTS`, the worker's
    grade never called, no session row, the refusal not counted toward `MarkedTakesPerDay`.
  - `Two_takes_at_one_heart_mark_only_one`: two concurrent grade calls under the real `IQuotaGate` → one marked, one
    `PRACTICE_NO_HEARTS` (Review Focus 1).
  - `Pro_and_first_week_spend_nothing`.
  - `The_ceiling_is_40_for_free_and_Pro`.
- [ ] **Step 2: Run, see them fail.**
- [ ] **Step 3: Implement** inside the existing `_gate` lease: read hearts; at 0 (not unlimited, not first week)
  return `NoHearts`; grade; `if (PracticeHearts.Costs(...)) session.MarkHeartSpent()`; answer with hearts re-read.
- [ ] **Step 4: Run the full suite.** `~/.dotnet/dotnet test NoteFusion.slnx`
- [ ] **Step 5: CLAUDE.md** (Practice paragraph: hearts replace the 10/20 a day; the 40 ceiling) **and commit.**

### Task 4: Rewarded ads for hearts and double XP; ads for every free account

**Files:**
- Modify: `src/NoteFusion.Application/Ads/RewardedAds.cs` (`Target` knows `hearts` and `xp:<guid>`; per-kind caps;
  the callback accepts the practice unit too)
- Modify: `src/NoteFusion.Application/Ads/AppAds.cs` (`AdsSettings.AndroidPracticeRewardedUnitId`; `Show` drops
  `boughtEver` and `InTestGroup`; `InTestGroup` kept for the Growth report's history)
- Modify: `src/NoteFusion.Application/Billing/Dtos/BillingDtos.cs` + `Queries/GetMySubscriptionQuery.cs`
  (`SubscriptionDto.AdPracticeUnitId`, beside `ShowAds` only)
- Modify: `src/NoteFusion.Application/Practice/PracticeRecorder.cs` + `PracticeMath.cs` (`PracticeFact.BonusXp`, added
  outside `DailyXpCap` in `XpByDay`; `FactsAsync` fills it from granted `xp:` grants of that session)
- Modify: `docker-compose.prod.yml` (`Ads__AndroidPracticeRewardedUnitId`), `.github/workflows/deploy.yml`
  (`ADS_ANDROID_PRACTICE_REWARDED_UNIT_ID`, in the env, the list on line ~382 and the `.env` writer), `CLAUDE.md`
  (ads paragraph: the test ended; the practice unit), `web-site/privacy*` (one line: ads can be watched for practice
  rewards on the phone)
- Test: `tests/NoteFusion.Tests/Ads/` (callback), `tests/NoteFusion.Tests/Practice/PracticeRulesTests.cs` (XP)

**Interfaces:**
- Consumes: `PracticeHearts.ReadAsync`, `PracticeRules.HeartAdsPerDay`, `DoubleXpAdsPerDay`.
- Produces: `RewardedAds.Target(string?)` returns `("hearts", "")` or `("xp", "<guid>")` besides job/sheet;
  `SubscriptionDto.AdPracticeUnitId` (wire `adPracticeUnitId`).

- [ ] **Step 1: Failing tests:**
  - `A_heart_ad_gives_one_heart` (after one loss → 5); `A_heart_ad_at_full_is_recorded_not_granted` and does not count
    toward the 10 (Review Focus 2); the 11th heart ad in 24 h is not granted.
  - `Double_xp_doubles_one_good_take_once`: score 85 → that day's XP rises by the take's base XP, outside the cap;
    a second grant for the same session, a session of another user, or a score under 80 → not granted (Review Focus 3).
  - Heart and XP ads never use up the 5 sheet unlocks.
  - `Show` is true for a free account after its trial that once bought a song, false for Pro, admin, internal.
  - The callback accepts both units' numbers and refuses a third.
- [ ] **Step 2: Run, see them fail.**
- [ ] **Step 3: Implement.** Caps count granted rows of the same kind (`Target == "hearts"`, `Target.StartsWith("xp:")`,
  else unlocks) since now − 24 h.
- [ ] **Step 4: Run the full suite.**
- [ ] **Step 5: Commit.**

### Task 5: "Watch an ad · fast lane" before sending a transcription (server and phone)

A free account after its trial may watch a rewarded ad just before sending a recording; the next transcription it
sends within 10 minutes goes in the fast lane Pro uses (`TranscribePriority.High`). At most 3 a rolling 24 hours.
Phone only, the same practice rewarded unit, `customData` `fast`.

**Files:**
- Modify: `src/NoteFusion.Core/Entities/RewardedAdGrant.cs` (`DateTime? UsedAtUtc`, `MarkUsed(DateTime)`) + migration
  `AddRewardedAdGrantUsed`
- Modify: `src/NoteFusion.Application/Ads/RewardedAds.cs` (`Target` knows `fast`; cap `FastLaneAdsPerDay = 3`, its own
  kind; not granted for Pro)
- Modify: `src/NoteFusion.Application/Transcriptions/Commands/SubmitTranscriptionCommand.cs:332` (a free account's
  submit takes the newest granted, unused `fast` grant created in the last 10 minutes: `Priority = High`, the grant
  `MarkUsed(now)` in the same save; previews and the studio never)
- Modify: `src/NoteFusion.Application/Billing/Dtos/BillingDtos.cs` + `GetMySubscriptionQuery.cs`
  (`SubscriptionDto.FastLaneAdsLeft`, null unless `AdPracticeUnitId` is given)
- Modify: `mobile/src/api/types.ts`, `mobile/src/lib/adRules.ts` (+ test), `mobile/src/screens/RecordScreen.tsx` (and
  the link card's send, `mobile/src/screens/LinkScreen.tsx`)
- Test: `tests/NoteFusion.Tests/Ads/`, `tests/NoteFusion.Tests/Transcriptions/` (submit lane)

**Interfaces:**
- Consumes: Task 4's per-kind caps and `AdPracticeUnitId`.
- Produces: `RewardedAds.Target` returns `("fast", "")`; `SubscriptionDto.FastLaneAdsLeft` (wire `fastLaneAdsLeft`);
  phone `FAST_TARGET = "fast"`, `canWatchForFastLane(account): boolean` (a unit, free, `fastLaneAdsLeft > 0`).

- [ ] **Step 1: Failing tests:**
  - `A_fast_lane_ad_puts_the_next_send_in_the_fast_lane`: grant at T, submit at T+5 min → the worker is called with
    `High`, the grant is used.
  - `It_is_spent_once`: a second submit → `Normal`.
  - `It_expires`: submit at T+11 min → `Normal`, grant unused.
  - `The_fourth_in_24_hours_is_not_granted`; `A_Pro_account_is_not_granted` (already fast).
  - Phone: `canWatchForFastLane` false for Pro, without a unit, or at 0 left.
- [ ] **Step 2: Run, see them fail.**
- [ ] **Step 3: Implement.** Phone: on Record (a mic take or an upload) and the link card, before Send, a free
  account sees a quiet secondary "Watch an ad · fast lane" beside Send; earned → re-read the subscription until
  `fastLaneAdsLeft` falls (1.5 s, up to 8 tries), then send as usual, the job card saying "Fast lane". Never while
  recording, never forced; Send without it works as today.
- [ ] **Step 4: Verify** `~/.dotnet/dotnet test NoteFusion.slnx`, `cd mobile && npm test && npm run lint`.
- [ ] **Step 5: CLAUDE.md** (ads paragraph: the fast-lane ad) **and commit.**

### Task 6: Phone — hearts, the out-of-hearts card and the two ad buttons

**Files:**
- Modify: `mobile/src/api/types.ts` (`Hearts`, `PracticeProgress.hearts?`, `GradeResult.hearts?`, `sessionId?`,
  `Subscription.adPracticeUnitId?`)
- Modify: `mobile/src/lib/practiceProgress.ts` (+ test), `mobile/src/lib/adRules.ts` (+ test)
- Modify: `mobile/src/components/practice/PracticeTopBar.tsx`, `ModeResult.tsx`, the drill card and the mode screens'
  take start (`mobile/src/lib/useModeTake.ts`, `mobile/src/screens/PracticeScreen.tsx`)
- Create: `mobile/src/components/practice/OutOfHearts.tsx`

**Interfaces:**
- Consumes: progress/grade `hearts`, `sessionId`; `watchRewardedAd(unit, userId, customData)` from `lib/ads`.
- Produces (pure, tested): `heartsLabel(h: Hearts | null | undefined): string` ("♥ 4", "∞"),
  `nextHeartIn(h, now: Date): string | null` ("3:42"), `canTakeMarked(h, now): boolean`,
  `practiceRewardUnit(account): string | null` (beside `showAds` only), `HEART_TARGET = "hearts"`,
  `xpTarget(sessionId: string): string` (`xp:<id>`), `canDoubleXp(grade, account): boolean` (score ≥ 80, free,
  `doubleXpAdsLeft > 0`, a unit).

- [ ] **Step 1: Failing tests** for each pure function above, including: `heartsLabel` of unlimited is "∞";
  `nextHeartIn` at 0:00:30 left is "0:30"; `canTakeMarked` false at 0 hearts outside the first week, true for unlimited.
- [ ] **Step 2: Run, see them fail.** `cd mobile && npm test`
- [ ] **Step 3: Implement** the helpers, then the screens: hearts beside the streak in the top bar; at 0 the drill card
  and a mode's start become `OutOfHearts` (Watch an ad · +1 ♥ when a unit is given, Unlimited with Pro → Upgrade, the
  countdown); after an earned ad, re-read progress every 1.5 s up to 8 times (as the sheet unlock does) and toast
  "A heart is back." or the not-yet line; under a take marked 80+, "Watch an ad · double +N XP"; a
  `PRACTICE_NO_HEARTS` answer re-reads progress and shows the card. The microphone never starts at 0.
- [ ] **Step 4: Verify** `npm test && npm run lint`.
- [ ] **Step 5: Commit.**

### Task 7: Web — hearts and the out-of-hearts card (no ads)

**Files:**
- Modify: `web-site/assets/practice-progress.js` (the same `heartsLabel`, `nextHeartIn`, `canTakeMarked` as the phone)
  + `web-site/tests/practice-progress.test.mjs` (the phone's cases)
- Modify: `web-site/assets/practice-view.js`, `practice-mode-view.js`, `practice-view.css`; `web-site/app/index.html` `?v=`

- [ ] **Step 1: Failing tests** mirrored from Task 6's pure cases.
- [ ] **Step 2: Run, see them fail.** `node --test web-site/tests/*.test.mjs`
- [ ] **Step 3: Implement**: hearts in the top bar; at 0 the card with "Unlimited with Pro" (the plans) and the
  countdown, no ad button; `PRACTICE_NO_HEARTS` handled as on the phone (replacing the `PRACTICE_DAILY_LIMIT` path at
  `practice-view.js:1327`, which stays for the ceiling).
- [ ] **Step 4: Verify** the web tests, then commit.

### Task 8: Ship

- [ ] **Step 1:** Push the branch, open the PR, CI green.
- [ ] **Step 2:** After the owner's merge: the API deploys on push; the website deploys on push; run
  `mobile-ota.yml` twice as before (build run 42542069625; then `without_ads` with 41710084203 — the pre-ads build
  shows no ad buttons, as it has no ad SDK).
- [ ] **Step 3:** Tell the owner the variables to set: `ADS_ANDROID_PRACTICE_REWARDED_UNIT_ID` (the new unit), and
  `ASSISTANT_ENABLED` deleted or `true` so Notes shows "Coming soon".
