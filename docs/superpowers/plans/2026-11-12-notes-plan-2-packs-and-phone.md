# Notes, Plan 2: credit packs and the phone screen — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Pro members can buy 100 more Notes credits on the website, and every member can use Notes from the phone app.

**Architecture:** A pack is a new kind of one-off plan (`BillingInterval.NotesPack`), sold through the website's existing
checkout and fulfilled as the `LedgerEntryReason.AssistantCredits` ledger credit that `AssistantCredits` already counts.
The phone gets one Notes screen on the existing API (`api/assistant`), built from a pure helper module that mirrors the
web's `assistant-answer.js` with the same tests; it ships by OTA (no native change).

**Tech Stack:** .NET 10 (MediatR, EF Core, xUnit on SQLite), the static web app, React Native + Expo SDK 56 (TypeScript).

**Spec:** docs/superpowers/specs/2026-11-11-music-assistant-design.md (§6 Credits, §8 Where members meet it, §12 Rollout).

## Owner's decisions (12 November 2026)

- **Pack:** 100 credits for $4.99 (standard dollar set), $2.99 (regional dollar set), ₦4,500 (naira). This replaces the
  spec's "about the price of one song", which would sell below the ~3 cents a credit the design estimates.
- **Where packs are sold:** the website only for now. The phone app sells none and, under Google Play's payments
  policy, never points to buying them elsewhere: when a Pro member's credits run out on the phone it says when they come
  back, nothing more.

## Global Constraints

- Plan codes (new rows in `BillingSeeder`; a later price change is a new code): `notes_100_usd` 499 USD,
  `notes_100_usd_regional` 299 USD, `notes_100_ngn` 450_000 NGN; name "100 Notes credits"; interval
  `BillingInterval.NotesPack` (= 5). One pack row = `AssistantSettings.PackCredits` (100) credits, as `AssistantCredits`
  already counts.
- Packs are **Pro only** (a running Pro membership or choir seat, `ProStatus`): listed only to Pro accounts, refused at
  checkout otherwise with `BILLING_NOTES_PACK_PRO_ONLY` (403): "Notes credit packs are for Pro members."
- A pack plan never appears in `/api/billing/plans`, `/plans/single`, `/plans/choir` or `public-plans` (shipped apps
  label every plan in the main list as Pro), never counts as a membership (no `Subscription`, no MRR/run-rate), and is
  revenue collected like the one song.
- Phone: no purchase of any kind on the Notes screen, and no words about buying outside the app. A free account whose 10
  are spent sees "Notes is part of Pro" with the app's existing Upgrade (Pro through the app's own billing).
- Mobile `src/api/types.ts` mirrors every C# DTO changed (`camelCase`); the phone's pure helpers mirror the web's with
  the same test cases.
- No secret in the repo; never stage `appsettings*.json`; commits as the repo identity with no AI trailers.

## Review Focus

1. A pack bought then refunded takes back only its unspent credits (`AssistantCredits.BoughtAsync` already does this);
   a refund of a pack must never touch the one-song or membership counts, and vice versa.
2. A pack payment that lands while the member's Pro has lapsed still credits the account (money was taken); the credits
   stay usable (bought credits are spent after any allowance, free or Pro).
3. Every place that treats `BillingInterval.Single` specially either treats `NotesPack` correctly or is shown not to
   need to (reminders, outreach, analytics, payment alerts, receipts, `BillingPeriod.Advance`).
4. The phone screen survives the app going to the background mid-turn (the stream closes, one read on return).
5. A proposal applied on the phone saves the sheet exactly as Fix a note on the Result screen does, and only then
   reports `applied`.

---

### Task 1: The pack on the server

**Files:**
- Modify: `src/NoteFusion.Core/Enums/BillingInterval.cs` (`NotesPack = 5`), `src/NoteFusion.Infrastructure/Billing/BillingSeeder.cs`
  (the three codes), `src/NoteFusion.Application/Billing/Queries/GetPlansQuery.cs` (exclude `NotesPack` from every
  existing list; a `Notes` flag listing the region's pack to Pro accounts only), `GetPublicPricingQuery.cs` (never a
  pack), `BillingController.cs` (`[HttpGet("plans/notes")]`), `InitiateCheckoutCommand.cs` (Pro only), `BillingErrors.cs`
  (`NotesPackProOnly`), `PaymentFulfillment.cs` (a `NotesPack` plan writes an `AssistantCredits` ledger credit, no
  subscription; a receipt that says "100 Notes credits"), every other `BillingInterval.Single` site the grep finds
  (`RemindAbandonedCheckoutsCommand`, `OutreachService`, the analytics queries, `SendPaymentAlertsCommand`,
  `PaymentPushCopy`): decide each, and say what you decided in the report.
- Modify: `AssistantDtos.cs` `AssistantCreditsDto` gains `int BoughtTotal` (packs bought less refunded × `PackCredits`,
  so a client can tell a pack has landed); mobile `src/api/types.ts` `AssistantCredits.boughtTotal`.
- Test: `tests/NoteFusion.Tests/Billing/` beside the one-song tests, and `tests/NoteFusion.Tests/Assistant/AssistantCreditsTests.cs`.

- [ ] **Step 1: Tests first** — `Plans_notes_lists_the_regions_pack_to_pro_only` (Pro gets the right tier's pack; free
  and lapsed get none); `Main_single_choir_and_public_lists_never_carry_a_pack`;
  `Checkout_refuses_a_pack_for_a_free_account` (`BILLING_NOTES_PACK_PRO_ONLY`); `A_paid_pack_adds_100_credits` (fulfilment
  writes one `AssistantCredits` credit, `AssistantCredits.ReadAsync` shows `boughtLeft` +100 and `boughtTotal` 100, no
  `Subscription` row changes); `A_pack_paid_after_pro_lapsed_still_credits`; `A_refunded_pack_takes_back_only_unspent`
  (spend 30, refund → `boughtLeft` 0, `boughtTotal` 0, one-song count untouched); a test for each `Single` site whose
  behaviour you change.
- [ ] **Step 2:** Implement until green; run the Billing and Assistant filters, then the whole suite
  `--filter "Category!=NotesBench"`.
- [ ] **Step 3:** Commit ("Notes: a 100-credit pack, sold to Pro members on the website").

### Task 2: Buying a pack on the website, and the words for it

**Files:**
- Modify: `web-site/assets/assistant-view.js` / `assistant-answer.js` (+ tests, `?v=` bumps where loaded): for a Pro
  member, the credits line carries "Get 100 more · {price}" (the pack from `/api/billing/plans/notes`, price in the
  plan's currency as the plans sheet prints it), and when credits run out the message box gives way to "You've used this
  month's credits. They come back on {date}." with the same button; tapping it starts the website's checkout the way
  the one song does (app.js's checkout start, return and watch — expose the smallest hook from app.js the view needs,
  e.g. `window.NfBilling.buy(plan)`, rather than copying the flow). The return is "landed" when `credits.boughtTotal`
  passed the snapshot's; then a toast "100 Notes credits added" and the home re-read.
- Modify: `web-site/terms/index.html` §6 Notes paragraph ("Pro members can buy 100 more credits at a time on the
  website for $4.99 ($2.99 in the regional price set, ₦4,500 in Nigeria); bought credits never expire and are used after
  the month's"), and the "Last updated" date; `CLAUDE.md` Notes paragraph (packs on sale, codes, Pro only, website only).
- Checks: `node --test web-site/tests/*.test.mjs`, `cd tools/blog && node check.mjs`; a headless run of `/app` at
  375 px against a mocked API showing the button, the checkout start and the landed toast.
- [ ] Commit ("Notes on the web: buy 100 more credits").

### Task 3: The phone's Notes data layer

**Files:**
- Create: `mobile/src/lib/assistantAnswer.ts` — a port of `web-site/assets/assistant-answer.js` (`segments`,
  `creditsLine`, `backOn`, `proposalPreview` over `lib/sheetEdit`, `asChange`, `pictureCredit`, `https`/`source`,
  `waiting`, `stageLine`, `failedLine`, `restriction`, `dayDone`) with `assistantAnswer.test.ts` holding the same cases
  as `web-site/tests/assistant-answer.test.mjs` (run by `npm test`, node's test runner).
- Modify: `mobile/src/api/endpoints.ts` — `assistantApi`: `home()`, `start(sheetId?)`, `thread(id)`, `send(id, text,
  page?, notation?)` (multipart as `transcriptionsApi.submit` does, `refreshIfDue` first, 300 s timeout), `remove(id)`,
  `decide(proposalId, applied)`; `mobile/src/lib/assistantStream.ts` — `watchConversation(id, onTurn)` on the
  `SupportChatScreen` pattern (XHR + `SseParser`, `turn` events, reopened on a clean close, closed in the background, a
  15 s read fallback after a failed open, one read on return).
- Checks: `cd mobile && npm run lint && npm test`.
- [ ] Commit ("Notes on the phone: the answers' helpers and the API").

### Task 4: The phone's Notes screen and its ways in

**Files:**
- Create: `mobile/src/screens/AssistantScreen.tsx`, route `Assistant: { sheetId?: string; conversationId?: string;
  page?: { uri: string; name: string; size: number | null; notation: "staff" | "solfa" } } | undefined` in
  `navigation/types.ts`, registered in `RootNavigator.tsx` (slide from right) — the `SupportChatScreen` shape: its own
  header ("Notes", the credits line under it), past conversations as a list to open or delete (one confirm), the thread
  (answers as text with bar chips that open the sheet's Result, pictures with their credit line, sources opened in the
  browser only when https, proposal cards with the before/after from `proposalPreview` and Apply / Not now), the
  message box with a photo/PDF button (`pickSheetPhoto` / `DocumentPicker`, then `askPageNotation`), and the turn's stage
  while it runs. Apply saves the sheet's notes the way Result's Fix a note does, then reports `applied`.
- States: the first visit shows "What Notes can do" once (AsyncStorage `nf.notes.intro`); a free account with no credits
  sees "Notes is part of Pro" and Upgrade; a Pro member out of credits sees when they come back (no buying); blocked or
  paused shows the API's sentence and Chat with us (`SupportChat`); the day's limit says so.
- Ways in, shown only while `GET /api/assistant` answers 200 (asked once a session, kept in memory): a Profile row
  "Notes" (an existing `IconName`, not "chat", which is support's); Result › More "Ask Notes about this sheet" (with
  `savedId`, opening a conversation on that sheet); Record › Sheet music a third choice "Read and check it with Notes"
  (pick, ask staff or solfa, then open Notes with `page`, which sends it with "Read this page and check it.").
- Checks: `cd mobile && npm run lint && npm test`; the screen opened in Expo web at 375 px against a mocked API, with
  screenshots of the empty, answered, proposal and out-of-credits states.
- Docs: `CLAUDE.md` (Notes on the phone: the screen, its ways in, OTA, no purchases).
- [ ] Commit ("Notes on the phone: the screen, from Profile, a result and Sheet music").

## Rollout

1. Merge: packs go on sale on the website at once (`notes_100_*` seeded at start-up).
2. Publish the phone screen by OTA (`mobile-ota.yml`, which checks the Play build's runtime first).
3. Watch the console's Notes page (cost per credit, packs bought) for two weeks before changing any number.
