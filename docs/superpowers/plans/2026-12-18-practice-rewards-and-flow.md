# Practice prizes and a smoother Practice screen: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Real prizes for practising on consecutive days (free transcriptions, days of Pro), and a Practice screen that leads with today's one thing and runs drills as a three-drill lesson.

**Architecture:** The server grants prizes from its own practice rows when a take is recorded: a `PracticePrize` row per prize, counted into the bought-transcription count every allowance reads, and Pro days through the invite reward's grant. The phone's Practice tab (an over-the-air update, JS only) and the web's Practice view get a hero card, a lesson flow and a reward track, with the pure rules mirrored between `mobile/src/lib` and `web-site/assets` under the same tests.

**Tech Stack:** C# .NET 10 (EF Core, MediatR, xUnit on SQLite), Expo SDK 56 / React Native (TypeScript strict, node --test), vanilla JS web (node --test).

**Spec:** `docs/superpowers/specs/2026-12-18-practice-rewards-and-flow-design.md`

## Global Constraints

- Prizes, once per account ever: streak 7 → 1 transcription (`streak-7`); 14 → 1 transcription (`streak-14`); 30 → 7 days of Pro (`streak-30`); 60 → 7 days of Pro (`streak-60`); a finished grade (never a Mastery tier) → 1 transcription (`grade-<tier>`), at most one grade prize in any 30 days.
- A streak prize is due when the streak is **at or above** its day on a recorded take (a singer already past collects every passed one on the next take; no backfill job).
- Collect only when: not admin or `IsInternal`, active, not closed, `EmailVerified`, not a throwaway inbox (`DisposableEmailDomains.IsDisposable`), `ReferralChecks.SharesADeviceAsync` false, and no other account on the same `CanonicalEmail` holds the same key. Unverified email only: "waiting", granted on a later take once verified. Device or inbox: never, and no reason is shown.
- A prize never writes a ledger entry or payment row.
- Pro days: the invite reward's grant on `ReferralRewards.ProGiftPlanCode` ("pro_monthly_ngn"); Google Play's kept as gift days; nothing for a lifetime account.
- Wire contract camelCase; `mobile/src/api/types.ts` mirrors the C# DTOs exactly.
- Commits authored `Gbohunmi Francis <120693899+Gbohunmifrancis@users.noreply.github.com>`, no AI trailers. Never commit an `appsettings*.json`.
- Phone changes JS only (no native module, plugin or package): an OTA. Motion with reanimated, nothing looping, none with Reduce Motion. Web: a changed CSS/JS file gets a new `?v=`.
- No ads between a lesson's drills; the break ad only at the lesson's summary. No ads on the web.

## Review Focus

1. Two takes finishing at once on the day a prize falls due: one prize, not two (the grade handlers hold `PracticeRecorder.GateKey`; the unique index is the backstop and its violation must not fail the take). Test in Task 3.
2. A prize grant that hits a `Subscription` concurrency conflict (a payment landing at the same moment): the take is still recorded and answered; the prize comes on a later take. Test in Task 3.
3. A singer on a 61-day streak whose first take after launch is a game or a mode, not a drill: they still collect (prizes are checked on every recorded kind). Test in Task 5.
4. An account deleted or erased: its prizes go with it (cascade), and the inbox check still works for a new account on that inbox (it reads live rows only, so a closed-and-purged account's prizes free the inbox; accepted). Test in Task 1.
5. The phone's lesson when the network drops between drills: Continue keeps the fetched next drill; with none fetched, the error shows in the result bar and Continue retries, never a blank hero. Test in Task 8 (pure rule `lessonAfter`) and checked by hand in Task 9.

---

### Task 1: The `PracticePrize` row

**Files:**
- Create: `src/NoteFusion.Core/Entities/PracticePrize.cs`
- Create: `src/NoteFusion.Infrastructure/Persistence/Configurations/PracticePrizeConfiguration.cs` (copy `ReferralWeekConfiguration.cs`'s shape)
- Modify: `src/NoteFusion.Application/Common/Interfaces/IApplicationDbContext.cs`, `src/NoteFusion.Infrastructure/Persistence/ApplicationDbContext.cs`
- Create: migration `PracticePrizes` in `src/NoteFusion.Infrastructure/Persistence/Migrations`
- Test: `tests/NoteFusion.Tests/Practice/PracticePrizeTests.cs`

**Interfaces:**
- Produces: `public enum PracticePrizeKind { Transcription = 1, ProDays = 2 }` (in `Core/Enums`); `public sealed class PracticePrize { Guid Id; Guid UserId; string Key (≤ 40); PracticePrizeKind Kind; int Amount; DateTime GrantedAtUtc; static PracticePrize Grant(Guid userId, string key, PracticePrizeKind kind, int amount, DateTime utcNow) }`; `DbSet<PracticePrize> PracticePrizes` (table `practice_prizes`, unique index (UserId, Key), FK to users with cascade delete).

- [ ] **Step 1: Write the failing tests** `A_prize_key_is_held_once_per_account` (adding a second row with the same user and key throws `DbUpdateException`) and `Prizes_go_with_the_account` (deleting the user leaves no `PracticePrizes` rows), using `TestHarness`.
- [ ] **Step 2: Run** `dotnet test tests/NoteFusion.Tests --filter PracticePrizeTests` → FAIL (type missing).
- [ ] **Step 3: Implement** the enum, the entity (`Guard.AgainstEmpty` on key and user, amount > 0), the configuration and both DbSets.
- [ ] **Step 4: Add the migration:** `dotnet ef migrations add PracticePrizes -p src/NoteFusion.Infrastructure -s src/NoteFusion.Api` (install `dotnet-ef` at the EF Core version in `Directory.Packages.props` if missing). Check the generated `Up` creates only `practice_prizes` and its index.
- [ ] **Step 5: Run** the filter again → PASS.
- [ ] **Step 6: Commit** `git commit -m "Practice prizes: the row"`.

### Task 2: The prize rules (pure)

**Files:**
- Create: `src/NoteFusion.Application/Practice/Prizes/PracticePrizeRules.cs`
- Modify: `src/NoteFusion.Application/Practice/Dtos/PracticeDtos.cs`
- Test: `tests/NoteFusion.Tests/Practice/PracticePrizeRulesTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record PrizeRung(string Key, int Day, PracticePrizeKind Kind, int Amount)`; `PracticePrizeRules.StreakLadder` = the four rungs of Global Constraints, in order; `PracticePrizeRules.GradeCapDays = 30`; `PracticePrizeRules.ProDays = 7`.
  - `static IReadOnlyList<PrizeRung> DueForStreak(int streak, IReadOnlySet<string> held)`: every rung with `Day <= streak` not in `held`, in ladder order.
  - `static string? GradeKey(PathMilestone milestone)`: `"grade-" + milestone.Unit.Tier` for `MilestoneKind.Grade` when `!MasteryCatalogue.IsMastery(milestone.Unit.Tier)`, else null.
  - `static bool GradeCapAllows(IEnumerable<DateTime> gradePrizesGrantedUtc, DateTime utcNow)`: none within the last 30 days.
  - `static PrizeTrackDto Track(int streak, IReadOnlySet<string> held, int unusedTranscriptions, bool waiting)`.
  - DTOs (camelCase on the wire): `PracticePrizeDto(string Key, string Kind, int Amount, string Title, string Line, DateTime? ProUntilUtc)` with `Kind` "transcription" | "proDays"; `PrizeStepDto(string Key, int Day, string Kind, int Amount, string State)` with `State` "earned" | "next" | "ahead"; `PrizeTrackDto(IReadOnlyList<PrizeStepDto> Steps, int? DaysToNext, string? NextKind, int UnusedTranscriptions, bool Waiting)`.
  - `static PracticePrizeDto Describe(PrizeRung rung, DateTime? proUntilUtc)` and `static PracticePrizeDto DescribeGrade(string key, string gradeLabel)` with these words, exactly: transcription from a streak: Title "A free transcription is yours", Line "{day} days in a row. Use it on any song or recording."; grade: Title "A free transcription is yours", Line "You finished {gradeLabel}. Use it on any song or recording."; Pro: Title "7 days of Pro are yours", Line "{day} days in a row. Pro until {d MMM}." (`proUntilUtc` formatted invariant, e.g. "25 Dec").

- [ ] **Step 1: Write the failing tests:**
  - `DueForStreak(6, ∅)` is empty; `DueForStreak(7, ∅)` is `[streak-7]`; `DueForStreak(61, ∅)` is all four in order; `DueForStreak(61, {streak-7, streak-14})` is `[streak-30, streak-60]`.
  - `GradeKey` of a Grade milestone on tier 2 is `"grade-2"`; on a Mastery tier, null; of a Unit milestone, null.
  - `GradeCapAllows([now - 29 days], now)` false; `[now - 31 days]` true; `[]` true.
  - `Track(5, ∅, 0, false)`: `streak-7` "next", the rest "ahead", `DaysToNext` 2, `NextKind` "transcription"; `Track(64, all four, 1, false)`: all "earned", `DaysToNext` null.
  - `Describe` of `streak-30` with `ProUntilUtc` 25 Dec 2026 → Line "30 days in a row. Pro until 25 Dec.".
- [ ] **Step 2: Run** `dotnet test tests/NoteFusion.Tests --filter PracticePrizeRulesTests` → FAIL.
- [ ] **Step 3: Implement** `PracticePrizeRules` and the DTOs.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `git commit -m "Practice prizes: the ladder and its words"`.

### Task 3: Granting a prize

**Files:**
- Create: `src/NoteFusion.Application/Practice/Prizes/PracticePrizes.cs`
- Modify: `src/NoteFusion.Application/Referrals/ReferralRewards.cs` (`GrantProWeekAsync` → `GrantProDaysAsync(db, userId, planId, days, utcNow, ct)`, the week calling it with `ProWeekDays`)
- Test: `tests/NoteFusion.Tests/Practice/PracticePrizeGrantTests.cs`

**Interfaces:**
- Consumes: Task 1's entity, Task 2's rules, `ReferralChecks.SharesADeviceAsync(db, userId, ct)`, `DisposableEmailDomains.IsDisposable(email)`.
- Produces: `public sealed record PrizeOutcome(IReadOnlyList<PracticePrizeDto> Granted, bool Waiting)` with `PrizeOutcome.None`; `public static Task<PrizeOutcome> PracticePrizes.GrantAsync(IApplicationDbContext db, Guid userId, int streak, PathMilestone? milestone, DateTime utcNow, CancellationToken ct)`. Saves its own changes after the take's own save; on `DbUpdateException` (the unique index, a subscription's concurrency token) it detaches what it added, logs nothing secret, and returns `PrizeOutcome.None`.
- Eligibility order (cheapest first, the device query last and only when some prize is due): account facts → email verified (else `Waiting: true`) → throwaway → inbox key held by another account on `CanonicalEmail` (per key) → `SharesADeviceAsync`.

- [ ] **Step 1: Write the failing tests** (seed sessions as `PracticeBadgeTests` does with `PracticeSession.Record`):
  - `Seven_days_in_a_row_earn_a_free_transcription`: verified account, streak 7 → one `streak-7` row, `Granted[0].Kind == "transcription"`.
  - `A_singer_already_past_sixty_days_collects_every_prize_at_once`: streak 61 → four rows; a free account then has an active Pro subscription ending 14 days on.
  - `A_prize_is_collected_once`: a second call with streak 8 grants nothing.
  - `An_unverified_email_waits_then_collects`: unverified → `Waiting`, no rows; verify, call again → granted.
  - `A_shared_phone_never_collects`: another account's job carries the same device hash → no rows, not waiting.
  - `A_second_account_on_the_same_inbox_never_collects_the_same_prize`.
  - `Admins_and_team_accounts_collect_nothing`.
  - `A_grade_prize_comes_at_most_once_in_thirty_days` and `A_mastery_tier_earns_no_prize`.
  - `Pro_days_stack_onto_a_google_play_membership_as_gift_days`: active GooglePlay subscription → `StoreGiftDays` +7, period end +7.
  - `A_conflict_while_granting_leaves_no_prize_and_no_error`: pre-insert the same key for the user through a second context, then call → `PrizeOutcome.None`, no exception.
  - `ReferralRewardTests` still pass (the week now calls `GrantProDaysAsync`).
- [ ] **Step 2: Run** `dotnet test tests/NoteFusion.Tests --filter "PracticePrizeGrantTests|Referral"` → the new ones FAIL.
- [ ] **Step 3: Implement** `GrantProDaysAsync` (the old body, days a parameter) and `PracticePrizes.GrantAsync`.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `git commit -m "Practice prizes: granted from the server's own rows, guarded like invites"`.

### Task 4: A prize transcription is a bought one

**Files:**
- Modify: `src/NoteFusion.Application/Common/TrialUsage.cs` (`CountBoughtAsync`)
- Test: `tests/NoteFusion.Tests/Practice/PracticePrizeAllowanceTests.cs`

**Interfaces:**
- Consumes: Task 1's rows.
- Produces: `CountBoughtAsync` counts each `Transcription` prize as a purchase of `Amount` songs at its `GrantedAtUtc`, never refunded, in the same replay as payments (its own id as the purchase key), so `TrialUsage.ReadAsync(...).Bought` and `CountSongCreditsAsync(...).Bought` include it.

- [ ] **Step 1: Write the failing tests:** `A_prize_transcription_adds_one_bought` (`ReadAsync` Bought 0 → 1 after a prize row); `A_prize_transcription_is_a_song_credit_under_pay_per_song` (`CountSongCreditsAsync` Remaining 1); `A_refunded_purchase_never_takes_a_prize` (a one-song purchase refunded after one prize leaves Bought 1); `A_prize_writes_no_ledger_entry` (`LedgerEntries` empty after Task 3's grant).
- [ ] **Step 2: Run** `dotnet test tests/NoteFusion.Tests --filter PracticePrizeAllowanceTests` → FAIL.
- [ ] **Step 3: Implement** in `CountBoughtAsync`: read the account's transcription prizes and add them as purchases in `credits` and in the replay.
- [ ] **Step 4: Run** this filter and `--filter "TrialUsage|PayPerSong|SongCredit|Billing"` → PASS.
- [ ] **Step 5: Commit** `git commit -m "Practice prizes: a free transcription counts as a bought one"`.

### Task 5: The API answers with prizes

**Files:**
- Modify: `src/NoteFusion.Application/Practice/Dtos/PracticeDtos.cs` (`PracticeRewardDto` gains `IReadOnlyList<PracticePrizeDto>? Prizes = null, bool PrizeWaiting = false`; `PracticeProgressDto` gains `PrizeTrackDto? Prizes = null`)
- Modify: `src/NoteFusion.Application/Practice/Commands/GradeDrillCommand.cs`, `GradePracticeModeCommand.cs`, `GradePracticeGameCommand.cs`, `src/NoteFusion.Application/Practice/Queries/PracticeQueries.cs` (`GetPracticeProgressQueryHandler`)
- Modify: `mobile/src/api/types.ts` (`PracticeReward.prizes?`, `prizeWaiting?`, `PracticeProgress.prizes?`, types `PracticePrize`, `PrizeStep`, `PrizeTrack`)
- Test: `tests/NoteFusion.Tests/Practice/PracticePrizeApiTests.cs`

**Interfaces:**
- Consumes: `PracticePrizes.GrantAsync` (Task 3), `PracticePrizeRules.Track` (Task 2).
- Produces: every graded take's `reward.prizes` / `reward.prizeWaiting`; `GET /api/practice/progress` → `prizes` (the track). The drill handler passes its `milestone` (from `reading.ReachedBy`; the grade's label is `milestone.Unit.Grade.Label`); mode and game handlers pass `milestone: null`. `UnusedTranscriptions` = min(transcription prizes, `TrialAllowance.Bought - BoughtUsed`).

- [ ] **Step 1: Write the failing tests:** `The_take_that_reaches_day_seven_says_so` (drill grade with six prior days → `Reward.Prizes` one transcription); `A_game_take_collects_too` (game grade on a 61-day streak → four prizes); `Progress_shows_the_track_with_days_to_the_next_prize` (streak 5 → `Prizes.DaysToNext` 2); a JSON round trip of `PracticeProgressDto` with `prizes` in camelCase.
- [ ] **Step 2: Run** `dotnet test tests/NoteFusion.Tests --filter PracticePrizeApiTests` → FAIL.
- [ ] **Step 3: Implement** the DTO fields, the three calls after `RecordAsync` (the streak from the reward's `Streak`), the progress handler's `with { Prizes = ... }`, and the TS mirror.
- [ ] **Step 4: Run** the filter, `--filter Practice`, and `cd mobile && npm run lint` → PASS.
- [ ] **Step 5: Commit** `git commit -m "Practice prizes: every take and the progress say what was earned and what is next"`.

### Task 6: Reminders name the next prize

**Files:**
- Modify: `src/NoteFusion.Application/Practice/Reminders/PracticeReminderCopy.cs`, `PracticeReminderService.cs`
- Test: `tests/NoteFusion.Tests/Practice/PracticeReminderTests.cs`

**Interfaces:**
- Produces: `public static ReminderText PracticeReminderCopy.WithPrize(ReminderText text, PracticeReminderKind kind, int? daysToNext, string? nextKind)`: for `Ordinary`, `StreakAtRisk` and `LastChance` with `daysToNext` 1 or 2, the body becomes exactly "One day to a free song. Sing a drill to get there." / "Two days to a free song. Sing a drill to keep going." (`nextKind` "transcription") or "One day to a week of Pro. Sing a drill to get there." / "Two days to a week of Pro. Sing a drill to keep going." (`proDays`); the title is kept; every other case returns `text` unchanged. The service reads the account's held keys and streak once per reminder.

- [ ] **Step 1: Write the failing tests:** the four bodies above; `StreakLost` unchanged; every body ≤ 120 characters (the existing length test covers the new ones).
- [ ] **Step 2: Run** `--filter PracticeReminderTests` → FAIL.
- [ ] **Step 3: Implement** `WithPrize` and call it in the service where the copy is chosen.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `git commit -m "Practice reminders: name the next prize when it is a day or two away"`.

### Task 7: The console counts prizes

**Files:**
- Modify: `GetPracticeAnalyticsQuery` (find with `grep -rn GetPracticeAnalyticsQuery src`) and its DTO; `web-admin/src/api/types.ts`; the console's `/practice` page under `web-admin/src/app/(console)/practice`
- Test: the existing practice analytics test file (`grep -rln GetPracticeAnalytics tests`)

**Interfaces:**
- Produces: the analytics DTO's `prizes: { key: string; granted: number }[]` (in ladder order, then grade keys summed as `grade`) and `prizeAccounts: number`, team accounts left out as the page already leaves them. (The spec's "prize transcriptions spent" is replaced by accounts holding a prize: a spend is not tied to which bought one it used. Builder's call.)

- [ ] **Step 1: Write the failing test** `Practice_analytics_count_prizes_by_key` (two `streak-7`, one `streak-30` → counts 2 and 1; an admin's prize left out).
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement**, with a "Prizes" card on the page listing each key's count. **Step 4: Run** the test and `cd web-admin && npx tsc --noEmit` → PASS.
- [ ] **Step 5: Commit** `git commit -m "Console: practice prizes granted"`.

### Task 8: The lesson and prize rules, phone and web (pure, mirrored)

**Files:**
- Create: `mobile/src/lib/practiceLesson.ts`, `mobile/src/lib/practiceLesson.test.ts`
- Create: `web-site/assets/practice-lesson.js` (the same module shape as `practice-look.js`: `window.NfPracticeLesson` and an ES export for the tests), `web-site/tests/practice-lesson.test.mjs` (the same cases)

**Interfaces:**
- Produces (both files, same names):
  - `LESSON_DRILLS = 3`
  - `heroLine(streak: {current, best, todayDone, frozenYesterday}, lessonDone: boolean): { title: string; line: string }`: not done and `current ≥ 1` → title "Today", line "1 drill keeps your {n}-day streak"; `frozenYesterday` and not done → line "Your streak is frozen today: sing to keep it going"; `current` 0 and `best` 0 → "Sing your first drill today"; `current` 0 and `best` > 0 → "Start a new streak today"; `todayDone` and `lessonDone` → title "Lesson done", line "Your {n}-day streak is safe"; `todayDone` not lesson → line "Your {n}-day streak is safe. One more lesson?".
  - `prizeLine(track: PrizeTrack | null): string | null`: `waiting` → "Verify your email to collect your prize"; `daysToNext` 1 → "1 day to a free song" / "1 day to a week of Pro"; n → "{n} days to a free song" / "{n} days to a week of Pro"; none next and all earned → "Every streak prize collected"; null track → null.
  - `lessonAfter(s: { done: number; heartsLeft: number | null; pro: boolean; marksLeftToday: number; nextReady: boolean; error: boolean }): "next" | "summary" | "outOfHearts" | "retry"`: `done >= LESSON_DRILLS` → "summary"; `!pro && heartsLeft === 0` → "outOfHearts"; `marksLeftToday <= 0` → "summary"; `error && !nextReady` → "retry"; else "next".
  - `prizeUnwrap(p: PracticePrize): { title: string; line: string; action: "record" | "none"; actionLabel: string | null }`: transcription → action "record", label "Use it now"; Pro → "none".
- [ ] **Step 1: Write the failing tests** for every case above, identical in both test files.
- [ ] **Step 2: Run** `cd mobile && node --test src/lib/practiceLesson.test.ts` and `node --test web-site/tests/practice-lesson.test.mjs` → FAIL.
- [ ] **Step 3: Implement** both.
- [ ] **Step 4: Run** both → PASS; `cd mobile && npm run lint` → ok.
- [ ] **Step 5: Commit** `git commit -m "Practice lesson and prize rules, phone and web"`.

### Task 9: The phone's Practice tab

**Files:**
- Create: `mobile/src/components/practice/HeroCard.tsx` (today's line, the unit's rungs small, the drill's hymn line, one `NightButton` "Start lesson ▶" / "Another lesson"), `LessonBar.tsx` (the result sliding up from the bottom: stars or score, XP, heart lost, Continue; the error with Retry), `LessonSummary.tsx` (XP of the lesson, how it went, streak, the reward track moving, each prize unwrapped with the chest's motion; Use it now → `navigation.navigate("Record")`), `PrizeTrack.tsx` (four dots 7 · 14 · 30 · 60 and `prizeLine`), `FoldedRow.tsx` (a row that opens its card in place)
- Modify: `mobile/src/screens/PracticeScreen.tsx`

**Interfaces:**
- Consumes: Task 5's `reward.prizes`, `progress.prizes`; Task 8's rules; the screen's existing `sing()`, `mark()`, `goNext()`, `useBreakAd`, `Moments`, `Confetti`, `OutOfHearts`, `QuestsCard`, `ChoirLeagueCard`, `SeasonPathCard`, `GameTiles`, `ModeList`.
- Behaviour: the top is `PracticeTopBar` then `HeroCard` then `PrizeTrack`; `UnitCard` and the drill card leave the top (the hero carries the drill). Start lesson = today's `sing("main")` (the tune, the count-in, then it listens). After the marks land, `LessonBar` rises; Continue = `goNext()` then `sing("main")` at once when `lessonAfter` says "next"; "summary" shows `LessonSummary` (and then, only there, `breakAd`); "outOfHearts" shows the summary with `OutOfHearts` in place of a next drill. The season card, quests, league, arcade and modes are `FoldedRow`s under the track, closed by default, the quests row's title from `questsDone`.

- [ ] **Step 1: Build** the components and rewire the screen.
- [ ] **Step 2: Run** `cd mobile && npm run lint && npm test` → ok, all pass.
- [ ] **Step 3: Check by hand** in the web build of the app if it bundles (`cd mobile && npx expo export --platform web` succeeds), and read the three states (idle, mid-lesson, summary) against the spec's sketch.
- [ ] **Step 4: Commit** `git commit -m "Practice tab: one hero, three-drill lessons, the prize track"`.

### Task 10: Home's streak chip names the next prize

**Files:**
- Modify: the Home screen's practice streak chip (`mobile/src/screens/HomeScreen.tsx`, the chip reading practice progress)

- [ ] **Step 1:** When `progress.prizes.daysToNext` ≤ 3, the chip's second line is `prizeLine(...)`; else as today.
- [ ] **Step 2: Run** `npm run lint && npm test` → ok. **Step 3: Commit** `git commit -m "Home: the streak chip names a prize three days away or less"`.

### Task 11: The web's Practice view

**Files:**
- Modify: `web-site/assets/practice-view.js`, `web-site/assets/practice-view.css`, `web-site/assets/app.js` (`PRACTICE_ASSETS`: add `/assets/practice-lesson.js?v=1`, bump `practice-view.css` to `?v=24` and `practice-view.js` to `?v=34`)

**Interfaces:**
- Consumes: Task 5's fields, Task 8's `NfPracticeLesson`, the view's existing `sing()`, `burst()`, `toast()`, `rewardMoment`, `heartsCard`, `questsCard`, `leagueCard`, `arcadeSection`, `modesSection`, `seasonPathCard`.
- Behaviour: as Task 9 (hero, track, lesson bar, summary, folded sections); no ads; Use it now → the app's Record view (`/app` home).

- [ ] **Step 1:** Rework `render()` and the take flow. **Step 2: Run** `node --test web-site/tests/*.test.mjs` → all pass. **Step 3: Check by hand** with Playwright at 390 × 844: open `/app?view=practice` against a mocked API (the screenshot fixtures in `tools/social` show how), screenshot idle, mid-lesson and summary. **Step 4: Commit** `git commit -m "Web Practice view: one hero, three-drill lessons, the prize track"`.

### Task 12: Words and the PR

**Files:**
- Modify: `web-site/terms/index.html` (§6: practice prizes, once each, the checks, may be taken back on misuse), `web-site/privacy/index.html` (what the prize checks read: the account's devices and inbox, as for invites), `CLAUDE.md` (the Practice paragraph: prizes, keys, checks, the lesson)

- [ ] **Step 1:** Write the three. **Step 2: Run** everything: `dotnet build NoteFusion.slnx -c Release`, `dotnet test NoteFusion.slnx`, `cd mobile && npm run lint && npm test`, `node --test web-site/tests/*.test.mjs`, `cd web-admin && npx tsc --noEmit` → all pass. **Step 3: Commit**, push `dev/hopeful-cori-eithzj`, open a draft PR.
