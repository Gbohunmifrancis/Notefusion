# Pay per song pricing Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every take a free account sends is read; the month's free take shows its first 30 seconds, every other take is behind Unlock this song (a song credit: one at a time or five in a pack); Pro is unchanged.

**Architecture:** The worker cuts the free part itself (it owns the solfa engine's renderers) and returns it beside the whole result; the API banks both, stamps every job and saved sheet with a `SongAccess`, and hands each owner only what that access allows, through one gate. Unlocking spends a ledger-counted song credit on one job. A switch (`Pricing__PayPerSong`, off by default) decides whether new submits are stamped the new way, so every part ships dark and is turned on at once.

**Tech Stack:** C# .NET 10 (EF Core, Postgres, xUnit on SQLite), Python FastAPI worker (pytest), web plain JS (`node --test`), React Native/Expo (TypeScript, `npm run lint`, its node tests).

**Spec:** `docs/superpowers/specs/2026-12-07-pricing-model-design.md`

## Global Constraints

- Commits authored `Gbohunmi Francis <120693899+Gbohunmifrancis@users.noreply.github.com>`, no `Co-Authored-By`, `Claude-Session` or AI trailer; no model name anywhere in the repo.
- Never commit or push an `appsettings*.json`; no secret in the repo.
- Wire contract camelCase; `mobile/src/api/types.ts` mirrors the C# DTOs and changes in the same task as them.
- Solfa engine, its mirrors and `HymnBookSolfaTests` untouched: the cut drops notes, never relabels them.
- `ProStatus` stays the one Pro check; Pro, a choir seat or a gift running reads every job whole.
- Prices are plan rows; a changed price is a new code in `BillingSeeder`, the old row kept and retired the way it already retires codes.
- Prices: one song `$1.99` (`one_song_usd`, unchanged) and `₦1,500` (new code `one_song_ngn_v3`, 150_000 minor; `one_song_ngn_v2` retired); five songs `$7.99` (`songs_5_usd`, 799) and `₦6,000` (`songs_5_ngn`, 600_000); Pro unchanged.
- Free take: `PayPerSong.FreeSeconds = 30`; one a calendar month in UTC (`FreeTier.MonthStart`), never accruing, counted per account, inbox and device as today.
- Locked takes: at most `PayPerSong.LockedPerDay = 3` in a rolling 24 h, per account, inbox and device; lane `locked` (after `normal`, before `preview`).
- Every new-model take is read up to `SongCredits.ProMaxSeconds` (900 s).
- Accuracy floor unchanged (`FreeTrial.MinConfidence` 0.30, link 0.50, `LowAccuracyPasses` 3).
- A rewarded ad on a new-model job opens playback of the free part only (a rough sheet's too), never the rest.
- Jobs and sheets made before the switch (`SongAccess.Legacy`) keep today's rules for good.
- Mobile first: every new control fits 360 px, tap target ≥ 44 px; changed web CSS/JS gets a new `?v=`.

## Review Focus

1. **A locked or free-part job's hidden notes leaking** through a route the gate missed (library list preview, saved sheet, share link, folder share, choir sheet, Notes' `get_sheet`/`get_job`, WhatsApp text and PDF, key alternatives, hymn match, words underlay, chords, MIDI, parts, backing). Expected: no note, chord, word or staff past the cut on any route. Test pinned in Task 5.
2. **One credit, two unlock paths at once** (the client's Unlock tap and a checkout's fulfilment for the same job, or a double tap). Expected: one credit spent, one unlock. Test pinned in Task 6.
3. **The switch flipped while jobs run, and old clients.** Expected: a job submitted before the switch settles and reads as Legacy; an old phone or web tab with no notion of `access` still shows the free part as a short sheet with playback locked, and never the whole. Tests pinned in Tasks 3 and 5.
4. **The month's free take shared across accounts** on one phone or inbox, and a visitor's take claimed by an account whose month is used. Expected: one free take per device/inbox/account a month; the claimed take is locked. Tests pinned in Tasks 4 and 8.
5. **A rough take past its 3 passes.** Expected: it is treated as free part or locked, as its kind says, and an unlock of it is never charged when the floor holds. Test pinned in Task 4.

---

### Task 1: The worker cuts the free part and has a `locked` lane

**Files:**
- Create: `server/app/pipeline/free_part.py`
- Modify: `server/app/pipeline/transcriber.py` (`TranscriptionResult` gains `free_part`), `server/app/jobs/queue.py` (`_PRIORITY_RANK`, `PRIORITY_LOCKED`, attaching the cut once words and staff are final), `server/app/api/schemas.py` (`FreePartOut`, request field), `server/app/api/routes.py` (`free_part_seconds` on `/v1/transcribe`, `/v1/transcribe/link`, `/v1/transcribe/score`; `_priority` accepts `locked`), `server/app/jobs/journal.py` (journal the new field)
- Test: `server/tests/test_free_part.py`, `server/tests/test_queue_priority.py` (or the existing queue test file)

**Interfaces:**
- Produces: `free_part.cut(result: TranscriptionResult, seconds: float) -> dict | None` returning `{"seconds", "notes", "solfa_lines", "musicxml", "words", "chords", "hidden_seconds"}` (same shapes as the result's own fields; `words` the result's `SongLyricsOut` shape cut to the notes); wire field `free_part` on a finished job, present only when the submit asked `free_part_seconds`.
- Produces: priority string `"locked"`, rank between `normal` and `preview`; ranks become high 0, normal 1, locked 2, preview 3, studio 4.

- [ ] **Step 1: Write the failing tests** — `test_cut_keeps_only_notes_starting_before_the_cut` (a 90 s result at 60 BPM with `beat_origin_sec` 2.0: notes whose start time `beat_origin_sec + beat*60/tempo` is under 30 s kept, others dropped; when `beat_times_sec` is present it is used instead, as `web-site/assets/backing-clock.js` `audioTimeOfBeat` does); `test_cut_relabels_nothing` (kept notes equal the originals field for field); `test_cut_solfa_lines_and_staff_match_the_kept_notes` (`solfa_lines == solfa_render.render_lines(kept, …)` with the result's header; the staff's note heads count equals the kept notes); `test_cut_words_underlay_has_one_entry_per_kept_note`; `test_cut_chords_end_at_the_cut`; `test_cut_of_a_take_shorter_than_the_cut_is_the_whole_take` (`hidden_seconds == 0`); `test_locked_ranks_after_normal_and_before_preview`; `test_unknown_priority_still_reads_as_normal`.
- [ ] **Step 2: Run them to see them fail** — Run: `cd server && python -m pytest -q tests/test_free_part.py tests/test_queue_priority.py` — Expected: FAIL (module `app.pipeline.free_part` missing, rank of `locked` missing).
- [ ] **Step 3: Implement `cut`** using the transcriber's own staff export for the kept notes (the same helpers that make `result.musicxml`, ties over bar lines included) and `solfa_render.render_lines`; attach in the queue after `lyrics.attach_to_musicxml`, so the cut staff carries its words. Add the lane. Every ffmpeg call stays under `INPUT_GUARD` (none is added here).
- [ ] **Step 4: Run them to see them pass** — same command — Expected: PASS; then `cd server && python -m pytest -q` — Expected: all pass.
- [ ] **Step 5: Commit** — `git commit -m "Worker: cut a sheet's free part and add a locked lane"`

### Task 2: The model — access, banked free part, credits, the switch

**Files:**
- Create: `src/NoteFusion.Core/Enums/SongAccess.cs`, `src/NoteFusion.Application/Common/PayPerSong.cs`
- Modify: `src/NoteFusion.Core/Entities/TranscriptionJob.cs`, `src/NoteFusion.Core/Entities/Transcription.cs`, `src/NoteFusion.Core/Entities/PreviewJob.cs`, `src/NoteFusion.Core/Entities/Billing/PaymentTransaction.cs`, `src/NoteFusion.Core/Entities/Billing/Plan.cs`, their EF configurations, `src/NoteFusion.Application/Transcriptions/Dtos/TranscriptionDtos.cs` (`TranscribePriority.Locked = 3`, `FreePartDto`), `src/NoteFusion.Infrastructure/Api/TranscriptionApiClient.cs` + `TranscriptionApiContracts.cs` (send `free_part_seconds` and `"locked"`, read `free_part`), `src/NoteFusion.Application/Transcriptions/WorkerJobUpdates.cs` (bank it), a new migration `PayPerSong`
- Test: `tests/NoteFusion.Tests/Transcriptions/PayPerSongModelTests.cs`

**Interfaces:**
- Produces: `enum SongAccess { Legacy = 0, Whole = 1, FreePart = 2, Locked = 3 }`.
- Produces on `TranscriptionJob`: `SongAccess Access` (default Legacy), `string? FreePartJson`, `DateTime? CreditUnlockedAtUtc`, `void UnlockWithCredit(DateTime utcNow)` (idempotent; throws for Legacy/Whole), `bool Rough => LowAccuracyWaivedAtUtc != null`, and `Unlocked` becomes: Legacy → today's expression; Whole → true; FreePart/Locked → `CreditUnlockedAtUtc != null`. `IsSong` is false for FreePart/Locked. `bool PlaybackOpen` = `Unlocked || (Access is FreePart or Locked && (Rough || Access == FreePart) && RewardUnlockedAtUtc != null)`.
- Produces on `Transcription`: `SongAccess Access`, `string? FreePartJson`; `Unlock()` also sets Access Whole (Legacy stays Legacy) and clears `FreePartJson`.
- Produces on `PreviewJob`: `string? ResultJson`, `string? FreePartJson`, `Guid? ClaimedJobId`.
- Produces on `PaymentTransaction`: `string? UnlockJobId`. On `Plan`: `int Songs` (1 for every existing Single row, filled by the migration).
- Produces: `PayPerSong` static: `FreeSeconds = 30`, `LockedPerDay = 3`, `bool On(IConfiguration)` reading `Pricing:PayPerSong` (default false); register as an options class `PricingSettings { bool PayPerSong }` bound from `Pricing`.
- Produces: `FreePartDto(double Seconds, IReadOnlyList<NoteEventDto> Notes, IReadOnlyList<string> SolfaLines, string MusicXml, SongLyricsDto? Words, IReadOnlyList<ChordSymbolDto>? Chords, double HiddenSeconds)`.

- [ ] **Step 1: Write the failing tests** — `Legacy_job_unlocks_as_today`, `FreePart_job_is_unlocked_only_by_a_credit`, `UnlockWithCredit_twice_keeps_the_first_time`, `Locked_job_is_not_a_song`, `Reward_on_a_locked_job_opens_no_playback`, `Reward_on_a_free_part_opens_playback_but_not_the_sheet`, `Completion_banks_the_free_part_beside_the_result` (a worker body with `free_part` lands in `FreePartJson`), `Submit_sends_locked_lane_and_free_part_seconds` (contract serialisation).
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter PayPerSongModelTests` — Expected: FAIL to compile.
- [ ] **Step 3: Implement** the entities, configurations, contract and banking; generate the migration with `dotnet ef migrations add PayPerSong` (Infrastructure project, Api startup), its `Songs` default 1.
- [ ] **Step 4: Run** — same filter, then `dotnet build NoteFusion.slnx -c Release` — Expected: PASS, build clean.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: job and sheet access, banked free part, the switch"`

### Task 3: Submits stamp the access; the month's take; the locked cap

**Files:**
- Modify: `src/NoteFusion.Application/Common/FreeTier.cs` (`MonthStart`, `NextMonth`), `src/NoteFusion.Application/Common/TrialUsage.cs` (new-model counts beside the old), `src/NoteFusion.Application/Transcriptions/Commands/SubmitTranscriptionCommand.cs` (allowance gate :261–319, `MaxSeconds` :364, `Priority` :367, row :430–439), `src/NoteFusion.Application/Transcriptions/Commands/SubmitLinkTranscriptionCommand.cs` (:133–192), `src/NoteFusion.Application/Transcriptions/Queries/GetLinkInfoQuery.cs` (:56 `maxSeconds`), `src/NoteFusion.Application/Common/Errors/BillingErrors.cs`
- Test: `tests/NoteFusion.Tests/Transcriptions/PayPerSongSubmitTests.cs`

**Interfaces:**
- Consumes: Task 2's `SongAccess`, `PayPerSong`, `TranscribePriority.Locked`.
- Produces: `FreeTier.MonthStart(DateTime utcNow) -> DateTime` (00:00 UTC on the 1st), `FreeTier.NextMonth(DateTime utcNow)`; `TrialUsage.ReadFreeTakeAsync(db, userId, deviceFingerprint, utcNow, ct, accounts?) -> FreeTakeAllowance(bool Available, DateTime ResetsAtUtc, int LockedToday)`; `BillingErrors.LockedTakesLimit(DateTime nextUtc, string? timeZone)` code `BILLING_LOCKED_TAKES_LIMIT`.
- Rule (switch on, account not Pro): the month's take not yet used (FreePart jobs charged or running within `HeldFor`, created since `MonthStart`, by the account, its inbox's accounts or its device) → `Access = FreePart`, lane `normal`; else `LockedToday >= 3` → refuse `LockedTakesLimit`; else `Access = Locked`, lane `locked`. Pro (incl. choir seat, gift) → `Access = Whole`, today's Pro path. Every new-model job: `MaxSeconds = SongCredits.ProMaxSeconds`, `free_part_seconds = 30` unless Whole, separation and links allowed (no `BILLING_SONG_NOT_FREE`, no `BILLING_SONG_PREVIEW_USED`), no `IsTrial`, no `PaidByCredit`; a submit without `X-Device-Id` is refused `TRANS_DEVICE_REQUIRED`. Switch off: today's code path, untouched. The fast-lane ad still lifts a free job to `High`. `GetLinkInfoQuery` answers `maxSeconds` 900 for any signed-in account while the switch is on.

- [ ] **Step 1: Write the failing tests** — `First_take_of_the_month_is_the_free_part`, `Second_take_is_locked_in_the_locked_lane`, `Fourth_locked_take_in_a_day_is_refused` (message names the time in the account's zone), `Free_take_used_on_one_account_is_used_for_the_same_device_and_inbox`, `Month_turns_at_midnight_UTC_on_the_first`, `A_link_and_a_separated_upload_are_allowed_and_read_to_fifteen_minutes`, `Pro_submit_is_whole_and_unchanged`, `Switch_off_keeps_todays_trial_and_week`, `Repeat_by_Idempotency_Key_spends_nothing_new`, `Job_submitted_before_the_switch_stays_legacy`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter PayPerSongSubmitTests` — Expected: FAIL.
- [ ] **Step 3: Implement** inside the existing per-subject lease (the device and mailbox keys already taken for a free account), so two submits at once cannot both be the free take.
- [ ] **Step 4: Run** — same filter, then `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~Transcriptions"` — Expected: PASS (today's quota tests unchanged with the switch off).
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: the month's free take, locked takes and their cap"`

### Task 4: What a finished job costs; credits counted with packs and unlocks

**Files:**
- Modify: `src/NoteFusion.Application/Transcriptions/JobCharge.cs`, `src/NoteFusion.Application/Common/TrialUsage.cs` (`CountBoughtAsync`, `BoughtSpent`), `src/NoteFusion.Application/Common/FreeTrial.cs` (`CountPassesUsedAsync` counts new-model passes too)
- Test: `tests/NoteFusion.Tests/Transcriptions/PayPerSongChargeTests.cs`

**Interfaces:**
- Consumes: Task 2's job members.
- Produces: `TrialUsage.CountSongCreditsAsync(db, userId, utcNow, ct) -> SongCredits(int Bought, int Spent)` with `Remaining`; bought = Σ `Plan.Songs` over the account's `TranscriptionPurchase` credits (joined through the payment to its plan), refunds replayed as today but taking back up to that purchase's songs while unspent; spent = legacy `PaidByCredit` spends (as today) + jobs with `CreditUnlockedAtUtc` that are not `Rough`.
- Rule in `ApplyAsync` for FreePart/Locked: `TooUnsure` and passes left → `WaiveLowAccuracy` (rough: whole notes, free, the month's take not used up); else FreePart → `ConsumeTrial` (the month's take used); Locked → nothing. Stand-in previews free as today. A rough job never counts a credit as spent, so a credit spent on one comes back by itself.

- [ ] **Step 1: Write the failing tests** — `Rough_free_part_does_not_use_the_month`, `Fourth_rough_take_is_charged_as_its_kind`, `Locked_take_settles_uncharged`, `Pack_of_five_gives_five_credits`, `Credit_spent_on_a_rough_job_comes_back`, `Refund_of_a_pack_takes_back_only_unspent_songs`, `Legacy_bought_transcriptions_carry_over_one_for_one`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter PayPerSongChargeTests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — same filter, then `--filter "FullyQualifiedName~OneSongPurchase|FullyQualifiedName~StandInCharge|FullyQualifiedName~FreeTrial"` — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: charging, rough takes and song credits"`

### Task 5: One gate for what an owner may see

**Files:**
- Create: `src/NoteFusion.Application/Transcriptions/SongView.cs` (not `SongGate`, which is Pro's song-credit gate)
- Modify: `src/NoteFusion.Application/Transcriptions/ProGate.cs` (delegates to `SongView`), `Dtos/TranscriptionDtos.cs` (`TranscriptionJobDto.Access`), `Library/Dtos/LibraryDtos.cs` (`SavedTranscriptionMapper.ToDto`/`ToShared`, `SavedTranscriptionDto.Access`), `Library/LibraryFiling.cs` (copy access and free part to the sheet), `Library/Commands/AutoSaveFinishedTranscriptionsCommand.cs`, `Assistant/Tools/SheetTools.cs` (`GetSheetAsync`, `GetJobAsync`, `JobJsonAsync`), `WhatsApp/FollowWhatsAppJobsCommand.cs`, `WhatsApp/WhatsAppPlayback.cs` (`PlaybackOpen`), the backing routes (job and library), every library command that writes notes, key, tempo, meter, lyrics, parts or transposes, `Library/NoteFixing.cs`
- Test: `tests/NoteFusion.Tests/Transcriptions/SongViewTests.cs`

**Interfaces:**
- Consumes: Tasks 2 and 4.
- Produces: `SongView.Of(TranscriptionJob job, bool isPro) -> SongAccessDto` and `SongView.Result(TranscriptionResultDto whole, TranscriptionJob job, bool isPro) -> TranscriptionResultDto`; `SongAccessDto(string State, double FreeSeconds, double HiddenSeconds, bool PlaybackOpen)` with State `"whole" | "freePart" | "locked" | "rough" | "legacy"`; the same for a sheet from `Transcription` (`SongView.OfSheet`).
- The cut, for a viewer who is not Pro and a job not unlocked: **freePart** → the result with `Notes`, `SolfaLines`, `MusicXml`, `Words`, `Chords` taken from `FreePartJson`, and `MidiBase64` "", `Parts` null, `PartsMusicXml` "", `KeyAlternatives` null, `HymnMatch` null, `HasBacking` false, `BeatTimesSec` cut to the free seconds; **locked** → the same with no notes, no solfa lines past the header, no staff, no words or chords; **rough** → `ProGate.ForFree` of the whole plus `KeyAlternatives`/`HymnMatch` kept, `HasBacking` false; **legacy** → `ProGate.For` exactly as today. `ProFeatures = Unlocked || isPro || PlaybackOpen` (so an old phone plays the free part an ad opened, and nothing more).
- A sheet whose state is freePart, locked or rough refuses every edit but title, folder, share and delete: `LibraryErrors.SongLocked` code `SONG_LOCKED` ("Unlock this song to change it."). `NoteFixing.MayWriteAsync` also allows an unlocked new-model sheet (`Transcription.Access == Whole` with its job `CreditUnlockedAtUtc` set).
- Notes' tools and WhatsApp read only `SongView.Result`; WhatsApp sends a locked job "This song is ready. Unlock it in the app: <url>/app?job=<id>" and no solfa or PDF.

- [ ] **Step 1: Write the failing tests** — the leak sweep (Review Focus 1): a FreePart job with 120 s of notes and a Locked job, each read through the job GET, the completion's DTO, the library GET and list, a share link, a folder share, the choir sheet, `get_sheet`, `get_job`, the WhatsApp follow-up and the backing routes, asserting no note starts past 30 s (none at all for Locked), no MIDI, parts, key alternatives, hymn match or backing; `Rough_shows_every_note_without_playback_or_parts`; `Legacy_job_reads_exactly_as_before` (snapshot of today's DTO); `Pro_reads_a_locked_job_whole_and_it_locks_again_after_the_membership_ends`; `Job_made_while_Pro_stays_whole_after`; `Old_client_fields_still_present` (`proFeatures`, `notes`, `solfaLines` arrays exist); `Locked_sheet_refuses_transpose_with_SONG_LOCKED`; `Unlocked_sheet_may_fix_notes_without_Pro`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter SongViewTests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — same filter, then `dotnet test NoteFusion.slnx` — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: one view of a song for its owner, cut on every route"`

### Task 6: Unlock this song, the pack, and checkout that unlocks

**Files:**
- Create: `src/NoteFusion.Application/Transcriptions/Commands/UnlockSongCommand.cs`
- Modify: `src/NoteFusion.Api/Controllers/TranscriptionsController.cs` (`POST jobs/{jobId}/unlock`), `src/NoteFusion.Application/Billing/Commands/InitiateCheckoutCommand.cs` (`string? UnlockJobId`, checked: the caller's own settled FreePart/Locked job), `src/NoteFusion.Api/Controllers/BillingController.cs`, `src/NoteFusion.Application/Billing/PaymentFulfillment.cs` (:71–77: after the credit, unlock `UnlockJobId` in the same unit of work), `src/NoteFusion.Infrastructure/Billing/BillingSeeder.cs` (new codes, `Songs`, retire `one_song_ngn_v2`), `Billing/Queries/GetPlansQuery.cs` (`plans/single` lists the one song and the pack; `PlanDto.Songs`), `Transcriptions/TrimWindow.cs` + `SubmitTranscriptionCommand.cs` (`TrimOfJobId`), `TranscriptionJob.TrimUsedAtUtc` (its own migration `SongTrimOnce`), the job and library backing queries
- Test: `tests/NoteFusion.Tests/Billing/UnlockSongTests.cs`

**Interfaces:**
- Consumes: Tasks 2, 4, 5.
- Produces: `UnlockSongCommand(string JobId) -> Result<TranscriptionJobDto>`; errors `BILLING_NO_SONG_CREDITS` (403, "Buy this song to unlock it."), `SONG_NOT_LOCKED` (an unlocked, whole, rough or legacy job: answers the job as it is, 200, nothing spent), `TRANS_JOB_NOT_FOUND` for another account's job; it runs under the account's quota lease (`user:{id}`), re-reads credits there, stamps `UnlockWithCredit` and unlocks the filed sheet.
- Produces: `PlanDto.Songs` (int); `InitiateCheckoutCommand(..., string? UnlockJobId)`; wire `unlockJobId`.
- Produces: Trim once for an unlocked song: `SubmitTranscriptionCommand` takes `TrimOfJobId` (wire `trimOfJobId`); a free account's trim is allowed when that job is its own and `CreditUnlockedAtUtc` is set and its new `TrimUsedAtUtc` is null; the new job is stamped `Whole`, the source's `TrimUsedAtUtc` set in the same save; otherwise `PRO_REQUIRED_TRIM` as today. The backing route serves an unlocked new-model job's backing (as it does Pro's).

- [ ] **Step 1: Write the failing tests** — `Unlock_spends_one_credit_and_shows_the_whole_sheet`, `Unlock_without_a_credit_is_refused`, `Double_unlock_spends_once` and `Checkout_fulfilment_and_tap_at_once_spend_once` (Review Focus 2: run both under `Task.WhenAll` against the in-process quota gate), `Paying_with_unlockJobId_unlocks_that_job`, `UnlockJobId_of_another_account_is_refused_at_checkout`, `Pack_buys_five_and_unlocks_the_named_job_with_one`, `Naira_one_song_is_1500_and_the_old_code_is_retired`, `Single_plans_list_one_song_and_the_pack_to_free_accounts_only`, `Unlocked_song_may_be_trimmed_once`, `Second_trim_is_Pro_only`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter UnlockSongTests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — same filter, then `--filter "FullyQualifiedName~Billing"` — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: unlock a song with a credit or at checkout; the five-song pack"`

### Task 7: Rewarded ads open the free part's playback only

**Files:**
- Modify: `src/NoteFusion.Application/Ads/RewardedAds.cs` (`UnlockAsync` :407)
- Test: `tests/NoteFusion.Tests/Billing/RewardedAdsTests.cs` (add cases)

**Interfaces:**
- Consumes: Task 2's `PlaybackOpen`.
- Rule: a `job:`/`sheet:` reward on a Legacy job is today's; on a FreePart or rough job it stamps `RewardUnlockedAtUtc` only (no `sheet.Unlock()`); on a Locked or whole job it grants nothing (the `RewardedAdGrant` row kept ungranted, not counted against the cap).

- [ ] **Step 1: Write the failing tests** — `Ad_on_free_part_opens_playback_not_the_sheet`, `Ad_on_locked_job_grants_nothing_and_spends_no_cap`, `Ad_on_legacy_job_unlocks_as_before`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter RewardedAdsTests` — Expected: the new cases FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — same filter — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: a rewarded ad opens the free part's playback"`

### Task 8: Visitors' takes are hidden until sign-in; WhatsApp asks to link

**Files:**
- Modify: `src/NoteFusion.Application/Preview/Commands/SubmitPreviewCommand.cs` (`Options` :84: read to 900 s, `free_part_seconds` 30, lane `preview`), the preview settle path (`SettlePreviewJobCommand`, and the completion webhook for previews) to bank `ResultJson`/`FreePartJson`, `Preview/Queries/GetPreviewJobQuery.cs` (:57: status, stage and place only; `result` null and `hidden: true` while the switch is on), `Preview/Commands/ClaimPreviewCommand.cs`, `Library/Commands/SaveTranscriptionCommand.cs` (:150–162), `src/NoteFusion.Core/Entities/TranscriptionJob.cs` (`FromPreview` factory), `WhatsApp/ProcessWhatsAppInboxCommand.cs` (`MediaJobAsync` :600, `LinkJobAsync` :668: unlinked → the link-your-account reply, no preview), `WhatsApp/WhatsAppRouter.cs` copy
- Test: `tests/NoteFusion.Tests/Transcriptions/PayPerSongPreviewTests.cs`, `tests/NoteFusion.Tests/WhatsApp/WhatsAppQuotaTests.cs` (add cases)

**Interfaces:**
- Consumes: Tasks 2, 3, 5.
- Produces: `TranscriptionJob.FromPreview(Guid userId, PreviewJob preview, SongAccess access, DateTime utcNow)` (settled, its `ResultJson`/`FreePartJson`, the preview's device fingerprint, `Kind` from the preview); `ClaimPreviewCommand` answers `ClaimedPreviewDto(string JobId)`: under the account's lease, the month's take free → FreePart, else Locked (the daily cap does not refuse a claim); a preview claimed twice answers its first job; the job is filed like any finished job. `PreviewJobDto.Hidden` (bool).

- [ ] **Step 1: Write the failing tests** — `Visitor_sees_progress_but_no_result`, `Claim_files_the_take_as_the_months_free_part`, `Claim_on_an_account_whose_month_is_used_is_locked` (Review Focus 4), `Claim_twice_answers_one_job`, `Failed_preview_claims_nothing`, `Unlinked_WhatsApp_number_is_asked_to_link_and_nothing_is_submitted`, `Linked_number_follows_the_accounts_rules`, `Switch_off_previews_read_as_today`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter "PayPerSongPreviewTests|WhatsAppQuotaTests"` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — same filter, then `--filter "FullyQualifiedName~Preview|FullyQualifiedName~WhatsApp"` — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: a visitor's take waits for sign-in; WhatsApp asks to link"`

### Task 9: What the clients are told

**Files:**
- Modify: `src/NoteFusion.Application/Billing/Dtos/BillingDtos.cs` (`SubscriptionDto`), `Billing/Queries/GetMySubscriptionQuery.cs` (:66, :118–197), `mobile/src/api/types.ts`
- Test: `tests/NoteFusion.Tests/Billing/PayPerSongSubscriptionTests.cs`

**Interfaces:**
- Produces on `SubscriptionDto` (all camelCase on the wire): `payPerSong` (bool, the switch), `freeTakeAvailable` (bool), `freeTakeResetsAtUtc` (DateTime), `freeTakeSeconds` (30), `songCredits` (int, remaining), `lockedTakesLeftToday` (int). While the switch is on the old fields answer so a shipped app reads sense: `freeTranscriptionsRemaining` = 1 when the free take is available else 0, `freeTranscriptionsPerWeek` = 1, `freeResetsAtUtc` = `freeTakeResetsAtUtc`, `boughtTranscriptionsRemaining`/`Total` = song credits, `freeTrialRemaining` = 0, `trialGenerations*` = free + credits.

- [ ] **Step 1: Write the failing tests** — `Fresh_account_has_its_free_take_and_no_credits`, `After_the_free_take_it_says_when_it_returns`, `Credits_and_locked_takes_left_are_counted`, `Old_fields_still_answer_sensibly`, `Switch_off_answers_as_today`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter PayPerSongSubscriptionTests` — Expected: FAIL.
- [ ] **Step 3: Implement** both the C# record and `types.ts` (`SubscriptionDto`, `TranscriptionJobDto.access`, `SavedTranscription.access`, `PlanDto.songs`, `PreviewJob.hidden`).
- [ ] **Step 4: Run** — same filter; `cd mobile && npm run lint` — Expected: PASS, no type errors.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: what the clients are told about the free take and credits"`

### Task 10: The web app

**Files:**
- Create: `web-site/assets/song-access.js` (pure: `state(job)`, `unlockLine(access)` → e.g. "1:52 more of this song, its playback and the parts", `freeTakeLine(sub, tz)`, `lockedLimitLine(sub, tz)`), `web-site/tests/song-access.test.mjs`
- Modify: `web-site/assets/app.js` (`readJob` :4467, `showResult` :4563, `syncActions` :6084, `TOOL_LOCKS` :5979, `allowanceLine` :3392, `freeNote` :3160, `loadPlans` :7540 one song + pack, `checkout` :7811 carries `unlockJobId`, the return lands and re-reads the job, a cut sheet's staff built with `NfMusicXml.build` from its notes when `musicXml` is empty, `boot`/`startGuest`/`keepClaimedPreview` :3238/:3343/:6294 for the hidden visitor result), `web-site/assets/preview.js` (no result screen; "Sign up to see your song"), `web-site/assets/freeweek.js` (the month), `web-site/app/index.html` (the unlock bar markup), the CSS that holds it, `?v=` bumps
- Test: `web-site/tests/song-access.test.mjs`

**Interfaces:**
- Consumes: Task 9's fields, Task 6's route and `unlockJobId`, Task 5's `access`.
- Behaviour: under a freePart sheet, after its last note, one bar: the line from `unlockLine`, **Unlock this song** (spends a credit when `songCredits > 0`, else opens the single plans with the one song first and the pack beside it, checkout carrying the job) and, for a free account, "or get Pro"; a locked sheet shows the bar alone with the take's title and length; a rough sheet keeps today's rough note. A visitor's take shows its progress, then "Your song is ready. Sign up free to see it." and the sign-up; on sign-in the claim opens `/app?job=<id>`. An unlocked song (`access.state == "whole"` from a credit) opens, for that sheet only, the rehearsal kit (`TOOL_LOCKS["kit-section"]`), Trim recording once (sending `trimOfJobId`) and Download › Backing track (`backingDownloadable`). Analytics: `nfTrack("Unlock: shown|tap|paid|credit")`.

- [ ] **Step 1: Write the failing tests** — `song-access.test.mjs`: states for each access, the line's minutes and seconds (`hiddenSeconds` 112 → "1:52"), the free take's line in a zone, the cap's line.
- [ ] **Step 2: Run** — `node --test web-site/tests/song-access.test.mjs` — Expected: FAIL.
- [ ] **Step 3: Implement** `song-access.js`, then wire `app.js`, `preview.js`, markup and CSS (phone width first).
- [ ] **Step 4: Run** — `node --test web-site/tests/*.test.mjs` — Expected: PASS; then check `/app` at 360 px with Playwright against a local API (a freePart, a locked and a visitor's take) and look at the screenshots.
- [ ] **Step 5: Commit** — `git commit -m "Web: Unlock this song, the free part and the hidden visitor take"`

### Task 11: The phone (JS only, an OTA)

**Files:**
- Create: `mobile/src/lib/songAccess.ts` (a copy of `song-access.js`), `mobile/src/lib/songAccess.test.ts` (the same cases), `mobile/src/components/result/UnlockBar.tsx`
- Modify: `mobile/src/screens/ResultScreen.tsx` (`locked` :368, the ad's re-read :405–417 reads `access.playbackOpen`, the bar after the sheet), `mobile/src/screens/UpgradeScreen.tsx` (`withSingle` :149, `beginCheckout` :405/:559 with `unlockJobId`, the pack), `mobile/src/lib/freeWeek.ts` (the month), `mobile/src/lib/playbackLock.ts`, `mobile/src/api/endpoints.ts` (`unlockSong(jobId)`), the guest preview path, `lib/proNudge.ts` words
- Test: `mobile/src/lib/songAccess.test.ts`

**Interfaces:**
- Consumes: Tasks 5, 6, 9; the web's `song-access.js` cases.
- Behaviour mirrors Task 10; the phone builds the staff from notes already (`components/ScoreView.tsx`), so a cut sheet needs nothing more there. An unlocked song opens Trim once (`openTrim` sending `trimOfJobId`) and Export › backing track for that sheet. Events `unlock_shown|unlock_tap|unlock_paid|unlock_credit`.

- [ ] **Step 1: Write the failing tests** — the cases of Task 10's file, ported.
- [ ] **Step 2: Run** — `cd mobile && npx tsx --test src/lib/songAccess.test.ts` (or the repo's test runner for `lib/*.test.ts`) — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** — the same, then `npm run lint` and the full lib tests — Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Phone: Unlock this song and the month's free take"`

### Task 12: Words, policies, settings and the record of it

**Files:**
- Modify: `BillingErrors.cs` (`FreeTierLimitReached` and friends say "this month's free take" under the switch), `App/Me/Tips/UserTips.cs` and `TipPushes.cs` (the `week:` tip becomes the month's), `Outreach/OutreachService.cs` + `Infrastructure/Email/BrandedEmailTemplate.Outreach.cs` (the trial-spent note names the one song and the pack), `Support/support-writer.md` and `Support/SupportDrafting.cs`, `Admin/Advisor/advisor-writer.md` (the facts it is told), `web-site/privacy/` and `web-site/terms/` (a visitor's take kept until sign-in or deleted with the preview row's retention; credits and unlocks; refunds as credits), `ops/env/api.map` (`Pricing__PayPerSong` ← variable `PRICING_PAY_PER_SONG`), `CLAUDE.md` (the free tier, trial, preview and ads paragraphs rewritten to the new rules), `docs/STORE_LISTING.md` if it names the free week
- Test: `tests/NoteFusion.Tests/Billing/EmailTemplateLibraryTests.cs` (existing: no dash, renders), `dotnet test NoteFusion.slnx`, `node --test web-site/tests/*.test.mjs`, `cd server && python -m pytest -q`, `cd mobile && npm run lint`

**Interfaces:**
- Consumes: everything above; changes words only, no behaviour.

- [ ] **Step 1: Write the failing test** — `Free_limit_message_names_the_month_when_the_switch_is_on` in `PayPerSongSubmitTests`.
- [ ] **Step 2: Run** — `dotnet test tests/NoteFusion.Tests --filter Free_limit_message_names_the_month` — Expected: FAIL.
- [ ] **Step 3: Implement** the words, the map line and the CLAUDE.md and policy edits.
- [ ] **Step 4: Run** — every suite listed above — Expected: all PASS.
- [ ] **Step 5: Commit** — `git commit -m "Pay per song: words, policies, settings and CLAUDE.md"`

## Turning it on (after merge, the owner's call)

Deploy (Railway builds the worker and API from main; the worker first, as an API sending `"locked"` to an old worker reads as `normal`), publish the phone OTA (`mobile-ota.yml`), deploy the web, then set the GitHub variable `PRICING_PAY_PER_SONG=true` and run the settings sync. Turning it off again is the same variable set to `false`: jobs already stamped keep their access.
