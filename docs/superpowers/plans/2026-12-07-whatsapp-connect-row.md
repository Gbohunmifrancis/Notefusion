# WhatsApp row — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Connect, see and disconnect WhatsApp from the app's Settings and the web app's Account, starting from the signed-in account.

**Architecture:** The account mints a 6-digit code (`POST /api/whatsapp/link/start`), kept hashed on `users`; the bot links a
number that sends "link <code>" through the existing `WhatsAppLinks.LinkAsync`. Both clients draw one WhatsApp group from
`GET /api/whatsapp/me` (`available`, `linked`, `number`) and the start answer (`confirmCode`, `confirmUrl`, `confirmByUtc`,
`replaces`, the existing `WhatsAppLinkDto` fields).

**Tech Stack:** .NET 10 / EF Core / xUnit; React Native (Expo, TS strict); plain JS web app.

**Spec:** `docs/superpowers/specs/2026-12-07-whatsapp-connect-row-design.md`

## Global Constraints

- Code: 6 digits, live 10 minutes (`WhatsAppContact.PendingLinkLifetime`), hash only (`WhatsAppReplier.HashToken("start:" + code)`).
- At most 10 codes an hour per account; a number with 5 wrong "link <code>" tries in 24 h is answered without a lookup.
- Only the "link 123456" form is matched to an account's code, never six bare digits.
- The website path (a contact's own pending link) is checked first and is unchanged.
- `mobile/src/api/types.ts` and `web` read the same camelCase DTO; commits authored as the owner, no AI trailers.

## Review Focus

- A code sent from a number already linked to that same account: answered "already connected", nothing changed.
- A code sent from a number linked to another account: refused, as the website path refuses (`WhatsAppLimits`).
- Two accounts minting at once must never hold the same live code (re-mint on a clash).
- An account suspended between minting and sending: not linked.
- The app/web row while WhatsApp is off (`available` false): no row, no Connect.

---

### Task 1: Server — start code, bot match, `available`

**Files:**
- Modify: `src/NoteFusion.Core/Entities/User.cs` (`WhatsAppStartCodeHash`, `WhatsAppStartCodeExpiresAtUtc`, `WhatsAppStartCodesFromUtc`, `WhatsAppStartCodesThisHour`; `StartWhatsAppLink(hash, now)`, `ClearWhatsAppStartCode()`)
- Modify: `src/NoteFusion.Application/WhatsApp/WhatsAppAccountLink.cs` (`StartWhatsAppLinkCommand` + handler; `WhatsAppLinkDto.Available`; `WhatsAppLinkCode.StartHash(code)`)
- Modify: `src/NoteFusion.Application/WhatsApp/ProcessWhatsAppInboxCommand.cs` (`ConfirmLinkAsync`: no own pending link and `Named` → account code)
- Modify: `src/NoteFusion.Application/WhatsApp/WhatsAppReplies.cs` (`LinkCodeUnknown`, `AlreadyConnected`)
- Modify: `src/NoteFusion.Application/Common/Errors/WhatsAppErrors.cs` (`StartTooMany`)
- Modify: `src/NoteFusion.Api/Controllers/WhatsAppController.cs` (`POST link/start`, rate limit `Credentials`)
- Create: migration `WhatsAppStartCode` (EF, generated)
- Test: `tests/NoteFusion.Tests/WhatsApp/WhatsAppConnectFromAccountTests.cs`

**Interfaces — Produces:** `POST /api/whatsapp/link/start` → `WhatsAppLinkDto` with `linked=false`, `confirmCode`,
`confirmUrl` (`WhatsAppLinkCode.ChatWith`), `confirmByUtc`, `replaces`; `GET /api/whatsapp/me` gains `available: bool`.

- [ ] Tests: `A_code_from_the_account_links_the_number_that_sends_it` (linked, change row By=App, code spent so a second send says unknown);
  `A_wrong_or_late_code_links_nothing`; `Six_bare_digits_are_not_an_account_code`; `Five_wrong_tries_a_day_and_the_number_is_not_looked_up`;
  `A_number_linked_elsewhere_or_a_suspended_account_is_not_linked`; `The_same_account_is_told_it_is_already_connected`;
  `Eleven_codes_in_an_hour_is_refused`; `A_new_code_replaces_the_old`; `Me_says_whether_WhatsApp_is_available`.
- [ ] Run them, see them fail; implement; run the WhatsApp tests (`--filter FullyQualifiedName~WhatsApp`), all pass.
- [ ] Generate the migration; build with `-m:1`; commit.

### Task 2: App — the WhatsApp group in Settings

**Files:**
- Modify: `mobile/src/api/types.ts` (`WhatsAppLink.available: boolean`), `mobile/src/api/endpoints.ts` (`startWhatsApp`, `unlinkWhatsApp`)
- Create: `mobile/src/components/settings/WhatsAppConnectSheet.tsx` (code, Open WhatsApp, "Replaces …", reads `whatsApp()` every 5 s while open and in front; closes on linked)
- Modify: `mobile/src/screens/SettingsScreen.tsx` (group "WhatsApp" above Security: Connect row, or number + Disconnect with one confirm)

- [ ] `npm run lint` passes; commit.

### Task 3: Web — Account › WhatsApp always shown while available

**Files:**
- Modify: `web-site/app/index.html` (the group's Connect button and code note), `web-site/assets/app.js` (`renderWhatsApp`, a Connect handler calling `POST /api/whatsapp/link/start`, open `confirmUrl` in a new tab, show the code, `watchWhatsAppLink(confirmByUtc)`), bump `?v=` of app.js.

- [ ] `node --test web-site/tests/*.test.mjs` passes; commit.

### Task 4: Docs and branch

- [ ] CLAUDE.md's WhatsApp paragraph: the new way in. Full `dotnet test` once (MaxCpuCount=1). Push, PR.
