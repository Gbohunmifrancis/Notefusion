# Notes: admin controls against misuse — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Give admins control over Notes misuse: block one account's Notes, pause an account automatically when Claude
keeps declining its requests, cap messages a day whatever they cost, tell the admins, and let them read only the messages
Claude declined.

**Architecture:** One row per restricted account (`AssistantRestriction`) and rules in code (`AssistantAbuse`) read at send
time off the turn rows, as the credits are. Claude's refusal becomes its own code (`AI_DECLINED`) so a declined turn can be
counted. Admin routes behind the console's fresh unlock and the audit log; the console's Notes page lists who needs a look.

**Tech Stack:** .NET 10 (MediatR, EF Core, xUnit on SQLite), Next.js console, the static web app.

**Spec:** docs/superpowers/specs/2026-11-11-music-assistant-design.md (§10 Safety, privacy and limits). The owner's ask
(11 Nov): "Does the admin have the full control for each chats and user's and can sensor what they do if they are using it
for malicious intent, spamming or abuse." Decisions: build the block, the automatic pause, the message cap, the alerts and
reading flagged messages (the declined ones only); no credit adjustment.

## Global Constraints

- A block or pause stops **sending** only. A restricted member can still read and delete their own conversations.
- Reading is the narrowest that judges intent: only the text of turns Claude declined, never the rest of a conversation,
  never answers; behind the console's fresh unlock (`[FreshPhoneUnlock]`) and an audit row each time.
- Every admin change (block, unblock, clear a pause) is behind the fresh unlock and in the audit log with its reason.
- Codes and words (verbatim):
  - `ASSISTANT_BLOCKED` (403): "Notes is switched off on your account. If you think that's a mistake, chat with us."
  - `ASSISTANT_PAUSED` (403): "Notes is paused on your account for now. If you think that's a mistake, chat with us."
  - `AI_DECLINED` (`AiErrors.Declined`): "That request was declined." — only `ClaudeClient.ReadReply`'s refusal (the
    `ChatAsync` path); every other Claude caller keeps `AI_FAILED`.
- Numbers (settings, defaults, `Assistant__*`): `DeclinedPausesAt` 3 (declined turns in 24 h that pause an account),
  `MessagesPerDay` 60 (turns queued a UTC day per account, charged or not; refused with the existing
  `ASSISTANT_DAILY_LIMIT`).
- Admins are never paused automatically (they are trusted, and phase 1 is admins only); an admin can still be blocked.
- No secret in the repo; never stage `appsettings*.json`; commits as the repo identity with no AI trailers.

## Review Focus

1. A pause cleared by an admin must not come straight back from the same declined turns (`ClearedDeclinesAtUtc`).
2. A block must stop a send that is racing it (checked inside the send's lease, beside the credits).
3. Reading declined messages must never return a scrubbed (deleted-conversation) turn's text or any answer.
4. A declined turn is charged 0 and counts toward the pause; a turn failed for any other reason does not.
5. The daily message cap counts failed and declined turns, not only charged ones.

---

### Task 1: The rules, the restriction row and the admin API

**Files:**
- Create: `src/NoteFusion.Core/Entities/AssistantRestriction.cs` (UserId key, `Blocked`, `Reason`, `SetByUserId`,
  `SetAtUtc`, `ClearedDeclinesAtUtc`; `Block(reason, adminId, now)`, `Unblock(adminId, now)`, `ClearPause(adminId, now)`;
  FK to users with cascade delete), its EF configuration and a migration `AssistantRestrictions` (also an index on
  `assistant_turns (UserId, QueuedAtUtc)` if none serves "this account's turns since t" — check first).
- Create: `src/NoteFusion.Application/Assistant/AssistantAbuse.cs` — `StateAsync(db, userId, settings, now)` →
  `AssistantRestrictionState { Blocked, Paused, PausedUntilUtc?, DeclinedToday, MessagesToday, Reason? }` read off the
  restriction row and the turn rows (declined = `ErrorCode == "AI_DECLINED"`, counted after `ClearedDeclinesAtUtc`).
- Modify: `AiErrors` (`Declined`), `ClaudeClient.ReadReply` (refusal → `Declined`), `AssistantErrors` (`Blocked`,
  `Paused`), `AssistantSettings`/resolver (`DeclinedPausesAt`, `MessagesPerDay`), the send command (inside its lease,
  before the credits: blocked → `Blocked`; paused and not an admin → `Paused`; `MessagesToday >= MessagesPerDay` →
  `DailyLimit`), the home DTO (`restriction`: `{blocked, paused, pausedUntilUtc}` or null) and mobile `src/api/types.ts`.
- Modify: `SendAdminConsoleAlertsCommand` — an account that reaches `DeclinedPausesAt` declined turns in 24 h tells every
  admin's console and phone once a day per account (its own cooldown key), in the existing alert words' style:
  "Notes paused for {first name}" / "{n} requests declined today. Open Notes to look."
- Create: admin endpoints (a controller beside the other admin analytics, `api/admin/assistant`):
  - `GET flags` (no fresh unlock: names and counts only): accounts with a declined turn in 30 days or a restriction row —
    user id, name, email, declined 24 h / 30 d, last declined, paused, blocked, reason.
  - `GET flags/{userId}/declined` (`[FreshPhoneUnlock]`, audit `ReadNotesDeclined`): that account's declined turns of 30
    days, newest first, at most 50 — time, conversation title, the text; a scrubbed turn shows as removed.
  - `PUT users/{userId}/block {reason}` / `DELETE users/{userId}/block` / `POST users/{userId}/clear-pause`
    (`[FreshPhoneUnlock]`; audit `BlockNotes`, `UnblockNotes`, `ClearNotesPause`; reason 1–300 characters).
  - Every route answers an unknown account 404.
- Tests (`tests/NoteFusion.Tests/Assistant/AssistantAbuseTests.cs` and beside the send command's): a blocked send
  refused; a paused send refused, an admin's not; 3 declined in 24 h pause, the 4th day's count clears itself; clear-pause
  then the same 3 do not pause again; 60 turns a day refused at the 61st whatever their charge; a refusal reply stored as
  `AI_DECLINED` and charged 0; the declined read returns only declined turns' text, never an answer, a scrubbed one as
  removed; block/unblock/clear write audit rows; the alert fires once per account a day.

### Task 2: The console and the web app

**Files:**
- Modify: web-admin `src/app/(console)/notes/` — a "Needs a look" section above the numbers: the `flags` rows (name,
  declined today / 30 days, status chip Paused/Blocked), and per row: View declined messages (fresh unlock, then the list),
  Block (reason) / Unblock, Clear pause; `src/api/endpoints` + `types` mirror the DTOs.
- Modify: web-admin `src/app/(console)/users/[id]/UserDetailView.tsx` — a Notes row: status and Block/Unblock (fresh
  unlock), as Suspend is done there.
- Modify: web `assets/assistant-view.js` (+ `?v=` bump in `app/index.html`) — while `restriction` says blocked or paused,
  the composer is replaced by the matching sentence (paused: "… for now", with when it lifts in the member's time) and
  a "Chat with us" button that opens support (`window.NfSupport` or however support.js is opened); a send refused with
  either code shows its sentence. Reading and deleting conversations stay.
- Modify: `CLAUDE.md` (the Notes paragraph: the block, the pause, the message cap, the declined read, the alert) and the
  spec's §10 launch list (the privacy policy must say admins may read messages Claude declined, and may pause or block
  Notes on an account).
- Checks: `node --test web-site/tests/*.test.mjs` (a pure helper for the banner's words gets a test),
  `cd web-admin && npx tsc --noEmit -p . && npm run lint`, `cd mobile && npm run lint`.
