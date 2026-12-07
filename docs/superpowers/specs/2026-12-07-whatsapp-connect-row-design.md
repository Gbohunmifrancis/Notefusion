# A WhatsApp row in the app and on the web — short design

Date: 7 Dec 2026 · Status: draft for approval

**Why.** Connecting WhatsApp starts in the chat today ("link" → a website link → sign in on the website → a code sent
back), and the app has no WhatsApp row at all, so the owner could not find it on an iPhone. People should be able to
connect, see and disconnect their number from inside the app and the web app, without a detour through a browser
sign-in.

**Goals.** One WhatsApp row, always there while WhatsApp is set up: in the app's Settings (iPhone and Android) and on
the web app's Account page. Not connected: **Connect WhatsApp**. Connected: the number (masked, as today) and
**Disconnect**. "Security codes on WhatsApp too" stays under it, shown while a number is connected.
**Non-goals.** The admin console; changing the bot's other replies; more than one number an account.
**Anti-goals.** Someone guessing their way into linking their number to another person's account; a second path that
skips the limits the current one keeps (one number an account, the 30-day relink cooldown, the notices and emails).

**Approaches.** A: the row opens the chat with "link" and the rest stays as today, through the website (no server
change, but app users still hit a browser sign-in). **B (chosen by the owner):** the signed-in account asks for a
code, and sending "link 482913" from the number connects it in one step. C (rejected): the app handling the website's
`/app?wa=` link itself, which needs universal links and a store build.

**The design (B).**
- `POST /api/whatsapp/link/start` (signed in): mints a 6-digit code for the account, valid 10 minutes, kept only as a
  hash on the account (`users.WhatsAppStartCodeHash`/`…ExpiresAtUtc`); a new one replaces the old. The code is unique
  among live ones (minted again on a clash). Answers `{ code, chatUrl, expiresAtUtc, replaces }` (`chatUrl` = the chat
  with "link 482913" typed in, `replaces` the masked number it would take the place of). Refused while WhatsApp is not
  set up, and per account at most 10 an hour.
- The bot: a message "link 482913" from a number that has no website link waiting (the website's path is unchanged and
  checked first) is matched against live account codes. A match, the account active and the number free to move
  (`WhatsAppLimits.LinkRefusalAsync`): linked through `WhatsAppLinks.LinkAsync`, so the replace rule, the change row,
  the security email and the clients' "WhatsApp connected" popup all happen as they do now, and the code is spent. No
  match: "That code doesn't match or has run out…". Guessing: a number whose last 5 such codes in 24 h were wrong is
  answered without looking any up; only the "link" form counts, never six bare digits.
- `GET /api/whatsapp/me` adds `available` (WhatsApp set up), so the row shows only when connecting can work.
- App (`SettingsScreen`, a WhatsApp group above Security; JS only, an OTA): Connect → start → a sheet with the code and
  "Open WhatsApp" (opens `chatUrl`), "Replaces +234 •••• 1234" when it would; reads `GET /api/whatsapp/me` every 5 s
  while the sheet is open and the app in front, until connected (then the existing popup) or the code runs out.
  Disconnect: one confirm, `DELETE /api/whatsapp/me`. `types.ts` mirrors the DTOs.
- Web (`app.js` / Account): the existing WhatsApp section, now shown whenever `available`; Connect does the same,
  opening the chat in a new tab and following with the existing `watchWhatsAppLink`.
- Tests: the start command, the bot's match/wrong/expired/limits/guessing cases, the DTO; web and app type checks.
  CLAUDE.md's WhatsApp paragraph says the new way in.

**Calls made.** 10 minutes and 6 digits as today's website code; 10 codes an hour per account; 5 wrong tries a day per
number; the code lives on the account row rather than a new table.
