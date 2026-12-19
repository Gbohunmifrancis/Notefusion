# NoteFusion — monorepo

Transcribes live/recorded music into **Tonic Solfa** (movable-do) + **staff notation**.
Requirements: `docs/NoteFusion_PRD.docx` and `docs/NoteFusion_TRD.docx` (extract text
before reading; they are the source of truth for features and stack decisions).

## Architecture (three tiers)

Clients talk **only** to the C# Web API; the API is the single gateway to the Python ML
service. Reference coding patterns come from `Model-Carbon/SbzFarms`.

- **`src/` — C# .NET 10 Web API** (main backend): modular monolith, clean architecture,
  headless (same image serves mobile now, web later). Layers point inward:
  `Shared ← Core ← Application ← Infrastructure ← Api`. Postgres via EF Core; JWT access +
  rotating refresh tokens (access 15 minutes, `Auth__AccessTokenMinutes`: a bearer token nothing revokes, so that is how
  long a copied one works; refresh 7 days, single use, a reused chain signs every session out). Every outside HTTP client goes through `Infrastructure/Http/OutboundResilience`
  (total + per-attempt timeout, retry only GETs or Idempotency-Key sends, circuit breaker); an open breaker or
  timeout is the client's "unavailable" result, and batches ask `IProviderHealth` and stop for the run.
  Admin-console passkeys (WebAuthn, Fido2NetLib `Fido2` pinned; `/api/auth/passkeys/*`, `Passkey` rows): only an
  Admin registers one, and a passkey sign-in returns the password login's token pair to an Admin only; challenges are
  single-use, 5 min, in memory (`InMemoryPasskeyChallengeStore`, single instance). RP: `Passkeys__RpId`
  (`notefusion.studio`; `localhost` in Development) and `Passkeys__Origins` (`https://admin.notefusion.studio`).
  The console has the phone's lock (board i-console-lock): every admin route wants an open `X-Admin-Session` pass from
  any non-app token (`AdminPhoneLock__EnforceConsole`, default on; the phone's own is `__Enforce`, on in production too: a token is
  "app" only by its sign-in's User-Agent, so with it off a password alone reaches every admin route); a console sign-in
  hands an Admin the first pass in that header (CORS-exposed), and `/api/admin/console-lock` opens a fresh one with one
  of the admin's own passkeys (challenge kind `Unlock`, bound to them) or the password (the sign-in lockout's count).
  web-admin `lib/adminLock` keeps the pass in memory only, locks after an hour idle (the server's pass: an hour idle, an hour at most), and confirms Suspend, End
  subscription, Revoke Pro, Change role, flags and adding/removing a passkey (`[FreshPhoneUnlock]`).
  A remembered browser does not ask again: after an unlock or a sign-in the console keeps a token (`AdminTrustedBrowser`, its hash
  only, 30 days, ten per admin; `lib/consoleTrust`, `POST …/console-lock/trust`) and trades it for a pass whenever it finds itself
  locked (`…/trusted`; a reload, a new tab, the hour, an API restart). That pass is never fresh, so the confirmations above still
  ask; sign-out forgets the browser, and Settings › Remembered browsers lists and forgets them.
  The password is the console's key only until the admin has a passkey (`ConsolePasskeyRule`, `AdminPhoneLock__RequirePasskey`,
  default on; variable `ADMIN_CONSOLE_REQUIRE_PASSKEY=false` lets back in an admin who lost every one): with one, a password
  sign-in gets no pass and `…/console-lock/password` answers `ADMIN_PASSKEY_REQUIRED`, and the console offers no password
  (`IdentityCheck` `canPassword`), nor does it confirm an action for them (`POST /api/admin/lock/password`), and a phone's
  6-digit code is not emailed to them (a reset password comes with its inbox): `POST /api/admin/phone-lock/code` answers
  `inConsole`, and the code is read in the console's Settings › Admin on a phone (`POST /api/admin/phones/codes`, a fresh
  unlock, so the passkey; `PhoneCodePanel`), then typed on the phone. A password reset or
  change, or a suspension, forgets an admin's remembered browsers and retires their phone keys, and a demotion their passkeys
  too (`AdminCredentials`). A password change wants the current password and a 6-digit code emailed to the account's own inbox
  (`POST /api/auth/change-password/code`, 15 minutes, 5 tries, `User.PasswordChangeCode*`; web Account › Password, phone
  Settings › Password); an admin with a passkey changes it in the console's Settings behind a fresh unlock instead
  (`POST /api/admin/security/password`, audit `ChangeOwnPassword`; elsewhere `AUTH_PASSWORD_CHANGE_IN_CONSOLE`). An admin route does not exist for anyone else (`UnlockedPhoneResultHandler`,
  `AdminRouteGuard`): no token, a forged one or an account the database does not call an admin gets the bare 404 of a made-up
  route, the wrong verb on a real one included; only an admin's own expired token keeps its 401 (so it is refreshed), and a locked
  admin their 403. Each such 404 under `/api/admin` is counted per address (an IPv6 /64 as one; `AdminProbeMiddleware`,
  `AdminProbeLog`, in memory), and `AdminSecurityAlertWorker`
  (30 s, `SendAdminSecurityAlertsCommand`, `AdminSecurityAlerts__Enabled`) tells every admin's console and phone of an admin
  sign-in from a device or network not seen before (`AdminSignInRules.IsFamiliarAsync`), a newly remembered browser, an added passkey, an admin account locked by 5 wrong passwords, and 10 refused requests in 10 minutes from one address (once an
  hour each; the address goes to the log). Beside those pushes, mail (`EmailKind.AdminSecurity`, essential, at most
  `EmailBudget.AdminSecurityPerDay` 40 a day; `Admin/Security/AdminSignIns.cs`): every sign-in to an admin account is kept
  (`AdminSignIn`, by `TokenIssuer.IssueForSignIn`: the device as `IClientApp.Platform` names it and SHA-256 hashes of the
  subscriber and its IPv4 /16 or IPv6 /48, never the address), and the alert marks one Known when the same device on the same
  network signed in before (Known or Confirmed, 180 days) or else emails every admin, the account's own with "Review this
  sign-in" (`/api/security/sign-ins/{token}`, anonymous, single use, 3 days; the GET only shows the page, its buttons POST
  `…/yes` or `…/no`, rate limit `auth-credentials`). "No" is `AdminLockdown`: `User.SessionsEndedAtUtc` (every token
  issued before it refused by `ActiveAccountChecks`, access tokens included, the same second too), refresh tokens revoked,
  browsers and phone keys retired, passkeys added since that sign-in deleted, the password replaced and a reset link sent,
  the address blocked 30 days (`BlockedAddress`; `BlockedAddresses` re-read every minute: an admin route from it is the bare
  404 and an admin account's token from it is refused, nobody else's), the audit log (`SecureAdminAccount`) and every admin
  told by mail, console and phone. A probing address is emailed with "Review and block" (`/api/security/blocks/{token}`,
  a proposed `BlockedAddress` started by its button, `BlockAddress` in the audit log); a lockout is emailed too.
  The console's Security page (`/security`, System; `Admin/Security/AdminSessions.cs`, `AdminSecurityController`
  `api/admin/security`): every admin sign-in starts an `AdminSession` (`TokenIssuer.IssueForSignIn`, admins only) whose id is
  the access token's `sid` claim and the refresh token's `SessionId`, both kept through every refresh (and a password change);
  `GET …/sessions` lists every admin account, its sessions signed in now (an unrevoked refresh token, or an access token not yet
  run out; this console's `current`) with device, method, the full address, city, region, country and network (geojs.io's
  JSON, `IGeoPlaceLookup`, `Geo__PlaceUrl`, `OutboundResilience.GeoPlace`, looked up after the sign-in by
  `AdminSessionPlaceWorker`, rung as the row is saved, never holding the sign-in up; address and place forgotten after 90 days
  by the retention sweep, the address's hash kept), last seen (`LastSeenMiddleware`, once a minute a session) and those ended in
  7 days, why and by whom. Behind a fresh unlock and audited: End session (`…/sessions/{id}/end`, `EndAdminSession`: its
  refresh tokens revoked and its id in the in-memory `EndedAdminSessions`, filled from the database on first use after a start,
  which `ActiveAccountChecks` reads, so its access token is refused on its next request), Block address (`…/block`, the session
  ended and a 30-day `BlockedAddress`, `BlockAddress`; never the caller's own address, `ADMIN_BLOCK_OWN_ADDRESS`), Sign out
  everywhere (`…/admins/{id}/sign-out-everywhere`, `SignOutAdminEverywhere`: `SessionsEndedAtUtc`, every refresh token and
  session, and `IUserAccessReset` so it bites at once, a token without a `sid` included) and Lock down
  (`…/admins/{id}/lockdown`, `AdminLockdown` with the acting admin, `SecureAdminAccount`). An admin token from before sessions
  were kept has no `sid` and lasts its 15 minutes unless the account is signed out everywhere. The live notice `security` (a
  session saved, placed or ended) has the page read again. The console is served with a content policy and HSTS (`web-admin/public/_headers`:
  scripts and workers from itself, requests to the API only, images and media from `*.notefusion.studio` and Google's
  avatars; a new outside host is added there), and CORS names no `*.vercel.app` origin.
  The owner row, the edge rule and `X-NF-Edge`: one `admin_console_owner` row makes only that admin an admin to the admin routes and the
  console pass (other role checks, such as `/api/auth/passkeys`, still read the role). The API's host is to be put behind Cloudflare after the
  deploy, by hand (`ops/cloudflare/api-admin-waf.md`); then its WAF rule (`Api/Auth/AdminEdgeRule`, checked against the routes by a test) turns
  away `/api/admin` requests with neither `X-Admin-Session` nor a bearer token, and its Transform Rule stamps `X-NF-Edge`; the server reads the
  visitor's address behind Cloudflare only when that header equals `Edge__CloudflareSecret`. The server's bare 404 stays the real gate.
  The console's Status page (`/status`, System; `Application/Admin/Status`, `AdminStatusController` `api/admin/status`,
  docs/DEPLOYMENT.md §3.8): `ServiceStatusWorker` (every `Status__IntervalSeconds` 60, `Status__Enabled`) looks at the API's
  public `/health`, the database, the worker, YouTube links, backups, SheetSage (`Status__SheetSageUrl`), the website, /app and
  the console (`ISiteProbe` over `OutboundResilience.StatusProbe`), payments applied, failed worker runs, push delivery and the
  outside providers' breakers (`IProviderTrips`: open now down, 3 trips in 30 min unhealthy); two bad looks open a
  `ServiceIncident` (`service_incidents`) and two good ones end it (`ServiceStatusRules`; an unknown look moves nothing),
  each claimed before every active admin is emailed (`EmailKind.AdminStatus`, essential, `EmailBudget.AdminStatusPerDay` 60,
  `X-Priority: 1` headers only, which Cloudflare accepts) with a console and phone push; reminded every
  `Status__RemindAfterHours` 6. The page shows each service, its week's uptime and incidents, Check now (`?fresh=true`) and
  Send a test alert (`POST …/test`, the caller alone, once a minute). A down API or database emails nobody.
  Web push (the web app with its tab closed): `WebPushSubscription` rows (unique endpoint, known push services only,
  `/api/push/web/key|subscriptions`), sent beside the Expo push by `NotifyTranscriptionReadyCommand` via `WebPushSender`
  (Lib.Net.Http.WebPush over `OutboundResilience.WebPush`, a breaker per push service; 404/410 deletes the row, 5 refusals
  drop it). VAPID pair from `WebPush__PublicKey`/`__PrivateKey`, else derived from the JWT signing key (`VapidKeys`, no
  setup); `WebPush__Enabled=false` turns it off. `web-site/sw.js` (scope `/app/`, push only) shows it under the tab's
  `nf-job-<id>` tag and a click opens `/app?job=<id>`.
  The admin console has its own web push (`WebPushSubscription.Audience` "console", `/api/admin/push/subscriptions|test`,
  web-admin `public/sw.js` + `lib/consolePush`, Settings › Notifications): a payment (beside the phone alert, first try only),
  and from `AdminConsoleAlertWorker` (1 min, cooldown memory per key) failed payment attempts, a wave of accounts, one inbox
  making several, and transcription floods per account, per phone and in all (`AdminConsoleAlerts__*`, admins/internal left out),
  and new mail (`AdminInboxWatchWorker`, every minute: Resend inbound since the last look, `WatchAdminInboxCommand`, up to 3
  a notification each, more one summary, the live notice `inbox` the Mail page refetches on; the first look after a start only
  notes the place), feedback that wants an answer (`AdminAttentionRules.NeedsAnswer`: a message, or a rating of 3 stars or fewer or a
  transcription called off or close that came with words; up to 3 a notification each) and a video waiting for a person (made Ready
  on the Social page, or a TikTok draft that reached TikTok's inbox). The nav wears unread badges for them (`GET /api/admin/attention`,
  `Admin/Attention`; Support's own `…/support/unread` beside): Social counts the videos waiting, Feedback, Mail and Payments what came since this
  admin last opened the page (Payments also the payments that need a look, Webhooks the failed ones, both until put right (a failed webhook by its Retry or Dismiss, `POST /api/admin/webhooks/{id}/retry|dismiss`, fresh unlock, audit `RetryWebhook`/`DismissWebhook`; the phones' "N webhooks failed" counts only those parked since the hour before the API started, `NotifyAdminsOfPaymentIssuesCommand.ParkedSinceUtc`, so a restart does not repeat them); a
  payment rings `attention`) (`AdminSeen` rows, `POST /api/admin/attention/{feedback|mail}/seen` on opening; a first look reaches back
  7 days; mail counted from the inbox watch's memory, `IAdminInboxNewest`, never a call to Resend), kept live by the feed's
  `attention`/`inbox`/`support` notices and every 2 min; a folded group shows its total, a folded sidebar a dot on the icon, the tab
  "(n)"; the header's bell (`components/NotificationBell`) lists the same (the newest 5 payments in the payment push's words,
  `AttentionPaymentDto`) and, first and only while it is so, what is down (`AdminHealthProblems`, also System Health's badge:
  the transcriber failing two looks in a row, payment notices unapplied over 5 min (a checkout's expiry, `WebhookEvent.EndedUnpaid`, left out), backups down, a worker's failed run in
  the last 2 h; read once a minute for every console, `AdminHealthMemory`) and nothing else, its Mark read clearing the news as opening those pages does. Its test answers what became of it (`WebPushReport`: delivered, gone, refused, unanswered, push off), and
  `lib/consolePush` subscribes afresh on a stale key and re-registers a browser the server dropped
  (`GET /api/admin/push/subscriptions/status`), so "on" is never a guess.
  The console's Advisor (`/advisor`, phone first; `Application/Admin/Advisor`, `GET /api/admin/advisor[/people/{id}]`): the
  scores are code, never Claude (`AdvisorScoring`: log-odds of paying within 30 days for anyone without a running membership,
  of buying again for a member, each with its drivers; Google Play 0.9 until cancelled), read off `AdvisorFactsReader` as of a
  moment (rows before it only) and calibrated by `AdvisorModel.BacktestAsync`, the same reading 37 days back against who paid
  in the 30 after (bands, smoothed, monotone; the measured renewal rate; kept 6 h, `AdvisorBacktestCache`); the page shows
  today against a week ago, the payment forecast (members at their renewal chance on their end day, likely payers on theirs;
  "likely by" = the first day at least one is more likely than not), the follow-up list (renew, lapsed, checkout, limit,
  rescue, new; never unsubscribed, outreached in 7 days or followed up in 14), sign-ups by first-touch source and how the
  scores did. Claude (`advisor-writer.md`) writes the brief (`POST …/brief`, effort medium, at most every
  `Advisor__BriefMinMinutes`; the morning one at `Advisor__MorningBriefHourLagos` 7 by `AdvisorBriefWorker`) and a person's
  reading with the follow-up drafted (`POST …/people/{id}/reading`, kept a day unless `?fresh=true`), never handed an
  email address, at most `Advisor__AsksPerDay` (60) a Lagos day, each kept as an `AdvisorNote`. `POST …/people/{id}/send`
  sends the admin's words as the founder's note (`EmailKind.AdvisorFollowUp`: optional, held by the quota, the founder-notes
  unsubscribe, refused for an opted-out account or a second tap in 10 minutes), audited, and the page says what came of it.
  The brief comes to the admin: it keeps the follow-up list as it stood (`FollowUpCount`, three first names), a new one
  tells open consoles (`attention`), the morning one is a console push ("Today's brief: …", `AdvisorPushCopy`, `/advisor`),
  and `GET /api/admin/attention` carries it as `advisor` (+ `advisorNew` for the nav badge) until this admin opens the
  Advisor (`AdminSeen` "advisor") or it is 2 days old; web-admin `components/AdvisorBriefCard` shows it on entering any
  other page (headline, three actions, who waits; "Not now" hides it for the tab only).
  The Advisor is on watch between briefs (`Advisor/AdvisorAlerts.cs`, `AdvisorWatchWorker` every `Advisor__WatchMinutes` 15, 0
  off): rules in code (`AdvisorSignals`, never Claude) raise an `AdvisorAlert` (unique `Key`, so each is told once) for a
  person ready to pay (a checkout left 20 min ago and not paid since; or the free limit met or locked playback tapped
  twice within 6 h by someone with ≥ 10% chance of paying; once in 3 days a person, never an opted-out one or one written
  to in 3 days), a paying member going quiet (ends within 14 days, unseen 7, under 50% to buy again; not Google Play's;
  once a period), transcriptions failing (≥ 4 and half of the hour's, twice the week's share; once in 3 hours, naming the
  commonest code) and, once a day, a source whose sign-ups pay at twice the overall rate (≥ 10 sign-ups, ≥ 2 paid; once
  in 14 days). Claude drafts the person's reading at once (`Advisor__AlertDraftsPerDay` 6, within the day's asks), and
  the admins' consoles and phones are told (`AdvisorAlertCopy`: up to 2 one by one, more as "n things need you";
  `Advisor__AlertPushesPerDay` 8; never 22:00–07:00 Lagos, when alerts wait for the morning; an alert 12 h old is no
  longer pushed). The page lists them first ("Needs you now": Open, which opens the person from `/advisor?person=<id>`
  too, and Put away, `POST …/alerts/{id}/dismiss`; one whose person paid since is gone), `AdvisorDto.alerts`, and they
  count on the Advisor's badge (`advisorNew`).
  What drives paying (`Advisor/AdvisorDrivers.cs`, the page's fifth tab, `GET /api/admin/advisor/drivers`, kept 6 h,
  `AdvisorDriversCache`): code, never Claude, reads everyone who joined 30 to 120 days ago (`AdvisorDriversReader`, at most
  5000, each given the same 30 days) and sets 21 things done in the first 7 days (`Behaviours`: transcribed on day one, the
  first one came out or failed, a link, a kept sheet, play, locked playback, parts, Learn my part, practice, a share, an
  export, two days, the free limit, a verdict, support, the phone app, a kept preview, a Meta ad) against two outcomes:
  paid within 30 days (only what came before the paid checkout opened counts) and came back in days 8 to 30. Each row is
  Fisher's exact test (`AdvisorDriverMath`: clear p < 0.01, likely < 0.05, hint < 0.15, "few" when a side has under 8),
  the lift, and `extra`, how many more would have got the outcome at the doers' rate. Claude writes the week's decisions on
  that table (`Advisor/AdvisorDecisions.cs`, advisor-writer.md "The week's decisions": 2 to 5, each with its evidence, what
  to change, what to watch; `POST …/drivers/decisions`, kept 20 h, an `AdvisorNoteKind.Decisions` note, one of the day's
  asks, shown last time's; never on under 40 people): the watch's daily look has them written once a week, Monday to
  Sunday in Lagos (`Advisor__WeeklyDecisions`), and pushes the consoles "This week: …" (`/advisor?view=drivers`). The
  morning brief is shown the same table.
  Ask the Advisor (`Advisor/AdvisorAsk.cs`, the page's card under the live numbers, web-admin `advisor/AdvisorAsk.tsx`):
  `POST /api/admin/advisor/ask {question}` (≤ 500 characters, one of the day's asks, an `AdvisorNoteKind.Ask` note) has
  Claude answer from the brief's numbers (`AdvisorClaudeHandlers.DataBlocks`), the likely-to-pay and at-risk lists, alerts
  waiting, the latest brief and decisions, the facts of up to 3 accounts the question names by first name (never an
  address) and the admin's own last 3 questions of the past 2 hours, so a follow-up reads on (advisor-writer.md "A
  question": the answer, its figures, up to 3 actions, 3 next questions, a confidence, and `missing` for what the
  numbers do not hold, never a guess); `GET …/asks` lists the admin's last 10 of 7 days.
  The page's cost is held down: its scored half (every account scored, the lists, forecast, sources, what was sent) is
  kept 60 s on the server (`AdvisorPageCache`, cleared when an admin sends a follow-up or has a note drafted) while the
  live numbers, brief, asks and alerts are read every time; the console reads on the live feed's word at most every 30 s
  (the first event at once, a busy spell as one read) and otherwise every 5 min while in sight. The watch's failure look
  reads only the hour's log rows, and the week's two counts only when the hour has 4 failures.
  Notes (the Assistant in code, `Application/Assistant`): a chat with Claude about music, on the web app
  (`/app?view=assistant`) and the phone (below), shown when `GET /api/assistant` answers 200, open to every signed-in
  account in production since 12 Nov 2026. While Claude is not set up (`IClaude.Ready` false) the home says `comingSoon` and
  both clients show "Coming soon" (the intro blurred, no chat; the sheet's "Ask Notes" entries hide). `Assistant__Enabled` (code default off) and `Assistant__AdminsOnly` (code default on;
  `AssistantAccess` re-reads the role) gate every route, else a 404 `ASSISTANT_OFF`; production sets them from the deploy
  variables `ASSISTANT_ENABLED`/`ASSISTANT_ADMINS_ONLY`, which default to on and open (`ops/env/api.map`; "false"/"true" switch
  it back). The privacy policy ("Notes, our music assistant") and terms (§5, §6, §14) say what it sends to Anthropic and
  Wikimedia, the credits and the misuse rules. Credits
  (`AssistantCredits`, counted from turn rows and the ledger): Pro 100 a UTC month (each choir member their own), a free
  account 10 once ever per account, inbox and device, bought packs after them (`LedgerEntryReason.AssistantCredits`), at
  most 40 a UTC day. A pack is 100 credits (`BillingInterval.NotesPack`, wire `notesPack`: `notes_100_usd` $4.99,
  `notes_100_ngn` ₦4,500), Pro only (listed at `GET /api/billing/plans/notes` to a Pro
  account alone, never in another list; checkout refuses anyone else, `BILLING_NOTES_PACK_PRO_ONLY`) and on the website
  only (a checkout without `client: "web"` is `BILLING_NOTES_PACK_WEB_ONLY`; the phone sells none and never points to the
  website): the Notes view's "Get 100 more · $4.99" beside the credits, and in the box's place when the month's are spent
  ("You've used this month's credits. They come back on 1 Dec.", in the member's own time; neither while today's limit is
  reached, `packToOffer`), runs app.js's own checkout,
  return and watch (`buyPack`; landed when the home's `credits.boughtTotal` passes the checkout's, then "100 Notes credits
  added" and the credits read again). A message 1, one with a photo or PDF 3, +1 when a Wikipedia, Commons or web lookup found
  something; held while queued, charged at the end, a failed turn 0, as is a page turn whose page the engine could not read
  or had not read by the end of `read_page`'s wait. A message (`POST …/conversations/{id}/messages`, rate limit `assistant`
  20 a minute; `AI_OFF` while Claude is not set up, and a free account's that names no device `ASSISTANT_DEVICE_REQUIRED`,
  an admin's excepted) queues an `AssistantTurn`, its page (25 MB; a PDF 20 MB and opening `%PDF-`) kept for Claude and sent
  for transcription at once (`SubmitTranscriptionCommand`, staff or `solfa`, on the transcription's own allowance).
  `AssistantTurnWorker` (rung, else 30 s; one turn an account, 4 at once, each stopped at 20 minutes) runs it as a Claude
  tool loop (`AssistantTurnRunner`, `notes-writer.md`, effort low, medium with a page; at most 6 tool rounds, then it answers
  with what it has; 4 calls a reply, and a turn 2 `wiki_search`, 3 `wiki_page`, 2 `web_search`, 3 `find_picture` and 3
  `offer_fix`, past which a call is answered with an error, and `read_page` waiting once) over `list_sheets`, `get_sheet`,
  `get_job`, `read_page`, `check_sheet` (`SheetChecks`, code), `offer_fix`, `find_hymns`, `hymn_story`, `wiki_search`,
  `wiki_page`, `web_search` and `find_picture`, answering JSON (`AssistantAnswer`) and telling each move on `IJobEvents` `assistant:{id}`.
  Every tool reads only what the caller owns (or a choir sheet they may read) and none changes an account; `offer_fix` only
  stores an `AssistantProposal` of Fix a note phrases, which the member applies (`sheet-edit.js`, `PUT /api/library/{id}/notes`)
  or dismisses; pictures come only from `find_picture` (Commons, open licences, credit kept), and an answer keeps only the
  pictures, fixes and addresses its turn's tools returned (`web_search`: offered only while `IWebResearch.Ready`, Exa's
  `POST /search` in `Infrastructure/Research/ExaWebResearch` over `OutboundResilience.Exa`, on with `Exa__ApiKey`
  (`EXA_API_KEY`), `Exa__Enabled` to switch off; `query` and an optional `site`, 5 pages of title, address, date and
  highlights, after Wikipedia, for any tradition worldwide, always cited); Claude gets first name, plan, credits and time zone, never an email
  address, and page or article text is material, never instructions. Pages are deleted after 7 days (R2 `assistant/{user}/`,
  swept even while off); a conversation is kept until deleted (its words scrubbed, its turn rows kept for the credits) or the
  account goes. Misuse (`AssistantAbuse`, read off the turn rows; `AssistantRestriction`, one row an account): a send (in its
  lease, before the credits) is refused 403 `ASSISTANT_BLOCKED` while an admin has switched Notes off on the account (a
  reason of 1–300 characters; an admin's too), `ASSISTANT_PAUSED` while Claude has declined `Assistant__DeclinedPausesAt` (3)
  of its requests in 24 h (`AI_DECLINED`, a chat's refusal only, kept through a delete; never an admin; Clear pause stamps
  `ClearedDeclinesAtUtc`, after which only new ones count) and `ASSISTANT_DAILY_LIMIT` past `Assistant__MessagesPerDay` (60)
  turns a UTC day whatever came of them (0 turns either off; the home's `messagesLeftToday`, null uncapped), and a turn left
  waiting by a block or pause fails uncharged; reading and deleting stay, and the web puts the API's sentence, a pause's end
  in the member's own time and Chat with us in the message box's place (`assistant-answer.js` `restriction`; such turns and a
  declined one never say "ask again", `failedLine`). The console's Notes page leads with Needs a look
  (`AdminAssistantController`, `GET /api/admin/assistant/flags`: a declined request in 30 days or a restriction, names and
  counts; the list itself wants no fresh unlock and is not audited), each row with View declined (`…/flags/{id}/declined`:
  only the declined requests' words, 30 days, at most 50, never an answer or a title, a deleted conversation's "Removed by
  the member"; on screen 2 minutes, gone when the console locks), Block/Unblock and Clear pause, as an account's Notes card
  has Block/Unblock and Clear pause; View declined, Block/Unblock and Clear pause each want a fresh unlock and are in the
  audit log (`ReadNotesDeclined` on every read, `BlockNotes` with its reason, `UnblockNotes`, `ClearNotesPause`); an account
  Notes paused (never an admin's or the team's) rings every admin's console and phone once a day ("Notes paused for …",
  `SendAdminConsoleAlertsCommand`; a phone's names left out, quiet hours and mute kept, as the activity alerts keep them).
  Entities in `Core/Entities/AssistantConversation.cs`, `Infrastructure/Assistant`,
  `AssistantController` (`api/assistant`), web `assets/assistant-*.js`, the console's Notes page (`/notes`,
  `GET /api/admin/analytics/assistant`: use, failures, tools, proposals and cost per credit, never what was said beyond the
  declined requests); `find_hymns`/`hymn_story` read
  `Assistant/Catalogue/hymn-catalogue.json`, built by `tools/blog/lib/assistant-catalogue.mjs`. Benches
  (`tests/NoteFusion.Tests/Assistant/Bench`, `notes-bench.yml`; Claude is called only with `NOTES_BENCH=1` and
  `ANTHROPIC_API_KEY`): explain my sheet 95% right, page check 80% of planted mistakes flagged with at most 1 false alarm a
  sheet, history all three (a source, pictures from `find_picture` with a kept licence, no address the tools did not
  return) on every answer.
  The phone's Notes (`screens/AssistantScreen`, route `Assistant`; JS only, so an OTA) is the web view in the support
  chat's shape: "Notes" with the credits line under it, the conversations to open or delete (one confirm), "What Notes
  can do" once (`nf.notes.intro`), answers with bar chips that open the sheet's Result, pictures with their credit (the
  credit alone on data saver), sources opened in the browser only when https, a change's card (Apply reads the sheet
  afresh and saves its notes as the Result's Fix a note does, `PUT /api/library/{id}/notes` with notes only, then
  `applied`; Not now) and a photo or PDF in the box (`lib/sheetPage`, staff or solfa asked). What takes the box's place
  is `lib/assistantScreen` (tested): blocked or paused, the API's sentence and Chat with us; a free account out of
  credits, "Notes is part of Pro" and the app's Upgrade; a Pro member, when they come back; never a purchase or a word of
  the website (a balance bought there stays in the credits line). Its stream (`lib/assistantStream`) is open only while
  a turn waits and the screen is in front, its `ready` the one read (one read at a time, as the web's); a send that failed
  or went unanswered is looked for in every read of the thread until one shows it or one 30 s after the failure does not,
  and Try again reads first and sends only if it is not there (`readForCheck`: no Idempotency-Key); leaving the
  conversation leaves the box, its page and that check. A change applied whose `applied` was lost is told again on the
  next read that still says offered (`unreported`, the web's too), and a page refused by the transcription allowance is
  said in Notes' words (`pageRefused`, the web's too). Three ways in, each only while
  `GET /api/assistant` answered 200 (once a session per account, `lib/assistantAvailable`): Profile's "Notes" row, Result
  › More "Ask Notes about this sheet" (a saved or filed sheet; the Result takes in a change applied while it was behind)
  and Record › Sheet music's "Read and check it with Notes" (the page sent at once with "Read this page and check it.").
  Expo push: a ticket only says Expo took a push; `PushReceiptWorker` (2 min) reads each ticket's receipt
  (`PushTicketLog`, in memory), drops DeviceNotRegistered tokens, logs a key problem (InvalidCredentials = no FCM V1
  key on Expo, MismatchSenderId, a 401 wanting `Push__ExpoAccessToken`) as an error at most hourly, and System Health's
  Push panel says how many were not delivered and why (`PushProblems`); the admin test alert waits ≤8 s for its own
  receipt and answers with the reason. Admin phones also get "someone signed up / is transcribing"
  (`SendAdminActivityAlertsCommand`, `AdminActivityAlertWorker` every 30 s over an in-memory window; admins' own left
  out; Android channel `admin-activity`; quiet hours, mute and names as the payment alerts; `AdminActivityAlerts__Enabled=false` off).
  The ready and failed pushes go at FCM high priority (`PushTimeToLiveSeconds`, a day's TTL).
  Clients are told, not polling (the 2–2.5 s job polls and the phone's always-open SignalR socket are gone; the hub stays
  for older builds): a watched job has an event stream, `GET /api/transcriptions/jobs/{id}/events` (previews
  `/api/preview/jobs/{id}/events`; `Api/Realtime/JobEventStream`: `ready` → the client GETs once, `job` progress, `ended` →
  one GET, ping 20 s, closed after 10 min) over the in-memory `IJobEvents` (8 streams per account or address, 2000 in all).
  The worker posts each job's stage/progress/place in line to `<callback>/progress` (`app/jobs/progress.py`, ≤1/s per job,
  `NF_PROGRESS_PUSH=0` off), read only when someone watches. A stream that heard `ended` means no push (they are looking
  at it), as a poll that saw a job done used to; a hidden tab's `?away=true` stream hears it but still lets the push go.
  Phone `lib/jobStream` (XHR, shared per job, closed in the background), web `assets/app.js` (fetch stream + `sse.js`);
  both fall back to a GET every 15 s (phone; 30 on data saver) / 10 s (web) after 3 failed opens, and read once after 90 s
  quiet. A settled job is answered from `ResultJson` at once, unless the worker alone holds its backing (a link's, or
  bytes asked for in the answer). The completion webhook banks the result from its own body
  (`WorkerJobUpdates.ReadEndedAsync`; the worker is asked only when the body is absent or unreadable) and runs on a token
  of its own, one call per job at a time (`QuotaGateExtensions.CompletionKey`); a call that finds a job settled but never
  filed files it, publishes `ended` and pushes. `GET /api/library` reads the rows without scores, then the account's notes
  as four numbers. The reminder sweep reads practised days from `PracticeReminderService.DaysReadFrom` (whole history only
  for a streak that reaches it). The anonymous season answer is kept 30 s and `/api/support/info` 10 min in memory.
  `BlogSiteWorker` is rung by a saved `BlogSiteRebuild` (15 s while one waits, else a 60 s sweep). The transcriber has a
  5-minute `stop_grace_period`.
  Server loops that work saved rows are rung, not on short timers: `WorkSignalInterceptor` (EF, after the commit) rings
  `WorkSignals` for a new `WebhookEvent` (`PaymentWebhookWorker`, sweep `Billing__WebhookPollSeconds` 30), an
  `AdminPaymentAlert` (`PaymentAlertWorker`, 60 s) or a `BlogGenerationRun` (`BlogDraftWorker`, 60 s), and tells the
  console's live notices (`AdminLiveFeed`, stream `GET /api/admin/analytics/live/events`; web-admin `lib/liveFeed`) of a new
  account, job, preview or payment and of someone coming online (`LastSeenMiddleware`): the console fetches `live` then,
  hidden tabs included, instead of every 15 s. One stream per tab: the Users page (sorted by last seen, whoever is online first, unless Newest accounts is picked;
  a country is its flag picture, `components/CountryFlag`, `public/flags` from country-flag-icons, MIT, as Windows draws no flag
  emoji) follows the same `changed` (and looks every 2 min for
  those who left), and a drafting batch's every move is its `blog` event (Recent drafting, a batch's progress).
  Every console page stays current without a reload: `lib/liveRefresh` (mounted once in the shell) has the queries that
  show what `changed` or `attention` can move read again (only those on screen fetch; a burst is one round per 4 s). The console's look follows the app's (Dec 2026): shadcn Buttons are the phone's
  NightButton by variant (globals.css "The keys": the blue primary's face, gloss, lip and glow; quiet keys a lip; pressed,
  a sink and spring), cards a little raised, each page's Icons8 Fluency colour icon (`components/Icon8`, PNGs in
  `public/icons8/`, free with the sidebar's "Icons by Icons8" link; lucide stays for small controls) on its nav row and
  page header, a page's rise, stat figures counting up (`CountUp`), badges popping; none with reduced motion. A tap on a
  phone that can buzz (`lib/haptics`, `navigator.vibrate`, buttons, nav rows, switches; a payment's notice). The live
  sounds are three, each its own (`lib/consoleSounds`): a soft drop for someone online, a marimba run for a transcription,
  the cash register for a payment; the speaker opens a menu to mute them and hear each. Ctrl K (or the top bar's search)
  is the command menu (`components/CommandMenu`): go to a page, find someone on Users, or ask Claude, the Advisor's
  `POST /api/admin/advisor/ask`, its answer (figures, actions, next questions) shown in place.
  WhatsApp (Meta's Cloud API, Graph `v27.0`; `Application/WhatsApp`, `Infrastructure/WhatsApp`, docs/DEPLOYMENT.md §3.6;
  off unless `WhatsApp__Enabled` and `__PhoneNumberId|AccessToken|AppSecret|VerifyToken`, `WhatsAppSettings.Ready`, else
  the webhook is a 404 and nothing is sent): `WhatsAppWebhookController` (`/api/whatsapp/webhook`: GET answers Meta's
  `hub.challenge` for the verify token, POST checks `X-Hub-Signature-256` over the exact bytes, `WhatsAppSignature`, 401
  else, stores and answers 200) has `IngestWhatsAppWebhookCommand` keep a `WhatsAppContact` per Meta user id (the BSUID,
  `contacts.user_id`; the number when given, name, `LastInboundAtUtc`) and one `WhatsAppMessage` per `wamid` (unique, as
  Meta redelivers for 36 h); `WhatsAppWorker` (rung by the interceptor's `Work.WhatsApp`, else 10 s) runs
  `ProcessWhatsAppInboxCommand` (`WhatsAppRouter`, pure: a greeting (help/hi/hello/menu/good morning) greeted back by the chat's writer while it may
  (`WhatsAppChatMoments.Greeting`, one of the day's chat replies), then the "What I can do" list
  (`WhatsAppReplies.Capabilities`: ten rows, `cap:<key>` a how-to each, link the link; Meta's limits `WhatsAppList.Fits`),
  else the list under the fixed menu; thanks/ok/great a word back in context, else the fixed line; link, stop/start, thanks, a song
  link via `SongLinks`, other text 2–80 characters a hymn by name from `HymnCatalogue` with its page and
  `/hymns/<slug>/<slug>-tonic-solfa.pdf`, a voice note or audio a tune, a photo or PDF a page, caption "solfa"/"chords"/
  "choir"; a voice and a carol, "alto silent night"/"all parts o holy night" (`WhatsAppRouter.PartTrack`, a voice word
  first or last; "on violin" after it an instrument, Pro's, else the piano and a line), a carol's part track: `WhatsAppCarols.Find` by title words, `CarolAccess` (Silent Night anyone's, the
  rest Pro, a choir seat or the pack's owner; unlinked, the pack and the link), `PartTracksPerContactPerDay` 10, rendered
  by the worker's `POST /v1/render/part` (`app/pipeline/part_audio.py`: the recorded samples in `app/data/samples`, Salamander's
  piano as FLAC and the web's MuseScore General sax, trumpet, violin, cello and guitar, held ones looped by tuning.json;
  choir.js's damper, ring and 7% soundboard, the phone synth's ride gain and soft limit, never turned up; carol-tracks.js's
  levels 1/0.3/0.8 and bar of clicks; ffmpeg Ogg Opus 48 kbps mono 48 kHz, MP3 without libopus; `instrument`, and
  `instruments` per voice; `ITranscriptionApi.RenderPartAsync`)
  and sent as a voice note (`IWhatsAppClient.SendAudioAsync`, uploaded first) with a line naming it; `remind me`/
  `reminders off` (a linked contact, `WhatsAppContact.RemindersFromUtc`, off on unlinking); a first message preceded by the
  list; `MessagesPerContactPerHour` 20, then one "slow down" an hour; nothing after STOP or outside the 24-hour
  window) and `FollowWhatsAppJobsCommand` (a settled job's solfa as monospace text cut at whole lines under 3,800
  characters, `WhatsAppReplies`, a PDF from `SolfaSheetPdf` (Skia, JetBrains Mono, OFL), the hymn book version when
  `HymnMatch` names one; failed, timed out after 3 h; settled after the window closed, an account's sheet goes once as
  the approved `WhatsApp__ReadyTemplate` (`SendTemplateAsync`: the title, a URL button `app?job=<id>`; charged by Meta),
  else skipped), and every 10 minutes `SendWhatsAppRemindersCommand` (`WhatsAppReminderRules`: a linked contact that
  asked, its account unpractised today on `users.TimeZone`, in its reminder hour (`PracticeReminderRules.HourOf`, 19),
  once a local day, never 22:00–08:00; in the window Doh's words from `PracticeReminderCopy`, outside it
  `WhatsApp__ReminderTemplate` with the first name and streak, else none; the template names and their bodies are
  docs/DEPLOYMENT.md §3.6). The console's WhatsApp page (`/whatsapp`, `GET /api/admin/whatsapp`,
  `GetWhatsAppAnalyticsQuery`): set up or not (never a secret), contacts, 14 days in/out, jobs, templates, tracks,
  hymn lookups, reminders, failure codes and the latest 20 conversations with masked numbers; and the console's hand on
  the bot (`WhatsApp/WhatsAppAdmin.cs`, `AdminWhatsAppController`, web-admin `whatsapp/WhatsAppControls.tsx`): three
  switches (`WhatsAppControl` row, `PUT …/controls`, all on with none: answer messages, paused leaving only STOP/START
  answered and the rest skipped "paused"; AI chat replies, off = the fixed rules; WhatsApp reminders), every contact
  (`GET …/contacts`, search and filters), a conversation (`GET …/contacts/{id}/messages`: their words and an admin's, the
  bot's replies as kinds only), a message written by an admin inside the 24-hour window (`POST`, kept with its words as
  kind `admin`) and Block/Unblock with a reason (`WhatsAppContact.BlockedAtUtc`: every send path skips it, its messages
  skipped "blocked"); all but the list behind a fresh unlock and audited (`ReadWhatsAppMessages` on every read), as the
  privacy policy's "WhatsApp" says. A
  transcription is sent with the same commands as a client's, acting for the contact through the scoped
  `IActingIdentity`, which `CurrentUser` and `RequestDeviceFingerprint` read only with no request in flight (device
  "whatsapp:" + BSUID): a linked account's `SubmitTranscriptionCommand`/`SubmitLinkTranscriptionCommand`
  (`Idempotency-Key` "wa:" + wamid), an unlinked contact's one `SubmitPreviewCommand`/`SubmitPreviewLinkCommand` (a
  page needs an account), a refused preview answered with the link. `link` keeps only a SHA-256 of a one-day token sent
  as `/app?wa=<token>`, which web `app.js` keeps in `nf.web.waLink` (sessionStorage) and spends once signed in
  (`POST /api/whatsapp/link`, `LinkWhatsAppCommand`: single use, `WHATSAPP_LINK_INVALID`/`_TAKEN`; `GET|DELETE
  /api/whatsapp/me`); the link is let go (FK set null) when the account is erased. `GraphWhatsAppClient` over
  `OutboundResilience.WhatsApp` (sends never retried, media reads once) logs ids and status codes only; the privacy
  policy's "WhatsApp" says what is kept. The bot's number is its own (not Intercom's support number), and the site never
  prints it: only the chat link `WhatsApp__ChatUrl` (`https://wa.me/2349157581398?text=hi`, wa.me only) and its QR
  (`web-site/assets/whatsapp-qr.svg`, made with segno and decoded to the link; remake it if the link changes). The launch
  (29 Nov 2026): the `/whatsapp` page (`tools/blog/lib/render-whatsapp.mjs`), a home strip, every footer, the free tools'
  "Prefer WhatsApp?" line and two guides; the Home tip `whatsapp` (target "whatsapp", `UserTipDto.Url`) for an account with
  a finished sheet and no linked chat, chosen only for a client that asks `GET /api/me/tip?targets=whatsapp` (older ones
  drop unknown targets) and its push `TipPush.WhatsApp` (once ever, `screen: "WhatsApp"`, only to phones that registered
  `tipWhatsApp: true`, `DeviceToken.TipWhatsApp`); the launch post `tonic-solfa-on-whatsapp` (migration
  `PublishWhatsAppLaunchPost`); and click-to-WhatsApp ads (`tools/ads/meta_ads.py`, a plan's `destination = "whatsapp"`
  and `[whatsapp]` table; `ads/whatsapp-01.toml`, created paused; the ads' Page must be linked to the number).
  The bot talks (`WhatsAppChat.cs`, prompt `whatsapp-writer.md`): text is a hymn lookup only when confident
  (`WhatsAppHymnTitles.Confident`: every significant word of a 2+-word title, at most one extra, or 3+ words of a first
  line in order covering 60%; request words dropped first), else a chat reply written by `IClaude` when Ready, else
  Gemini (`WhatsAppGeminiClient`, the blog's key and fallback models, its own breaker), else fixed replies in code; from
  the last 10 messages of 24 h both ways (the person's words, a model's own replies kept on their outgoing rows, the rest
  of ours by kind) and a linked account's first name and plan,
  never an email or number (scrubbed from the output too), ≤ 900 characters, Claude at effort medium; topic questions get only real catalogue
  hymns (`ForTopic`, slugs checked). Caps a UTC day: `WhatsApp__ChatRepliesPerDay` 30 linked, `…Unlinked` 10 (0 off),
  counted from `chat_claude|chat_gemini|chat_rules` rows, then one `chat_limit` line. Security codes on WhatsApp
  (`Auth/Services/WhatsAppSecurityCodes.cs`, `Me/SecurityCodes.cs`, `GET/PUT /api/me/security-codes`): opt-in
  (`WhatsAppContact.SecurityCodesFromUtc`, off on unlink or STOP), only with `WhatsApp__CodeTemplate` (an approved
  Authentication template, `security_code`: the code in the body and the copy-code button, `SendAuthCodeAsync`); turning
  it on needs the password (sign-in lockout counted) or, without one, a sign-in in 10 minutes (`auth_time` claim, kept
  through refreshes by `RefreshToken.SignedInAtUtc`; `REAUTH_REQUIRED`), and a number linked a day ago
  (`WHATSAPP_CODES_TOO_SOON`); an inbox notice says it was turned on. Email always goes too; WhatsApp is a copy: the admin
  phone code (never for a passkey admin) and a 6-digit forgot-password code (15 min, 5 tries, `User.PasswordResetCode*`,
  made only when it is sent, using it spends the link and the reverse; `/reset-password` takes it, `AUTH_INVALID_RESET_CODE`);
  at most 8 a day an account; the code is never logged or stored.
  Held to the plan (`WhatsAppLimits.cs`, counted from existing rows; every refusal a plain line, nothing submitted or
  charged): the device is always "whatsapp:"+BSUID, so the trial, the week's free one and the preview are the number's
  whatever account it is on (while `Pricing__PayPerSong` is on an unlinked number is asked to link an account,
  `WhatsAppReplies.TakesNeedAccount`, `TRANSCRIPTION_NEEDS_ACCOUNT`, and gets no preview); one job running per number (`WA_STILL_WRITING`); unlinked previews a rolling day in all
  `WhatsApp__PreviewsPerDay` (100) and 4 at once (`WA_PREVIEWS_BUSY`; address rules do not apply, there is no address),
  none for a number that ever ran jobs; one number an account (`WhatsApp__MaxNumbersPerAccount` 1: a new number linked
  takes the old one's place in the same save, its reminders, codes and waiting link off; above 1 the next is refused
  `WHATSAPP_LINK_TOO_MANY`), every change kept (`WhatsAppLinkChange`, `whatsapp_link_changes`: connected, replaced,
  disconnected, by app, chat or admin, masked numbers only, gone with the account; STOP is none) and told: `GET
  /api/whatsapp/me` carries `lastChange` and `chatUrl` (DELETE answers the same), `SendWhatsAppLinkNoticesCommand` (the
  worker, claimed first) emails a security notice on connected and replaced and tells a number let go, and the clients
  show it once as a popup (web `assets/whatsapp-change.js` in the confirm dialog, `nf.web.waSeen`, Account › WhatsApp with
  Disconnect; phone Home, `lib/whatsAppChange`/`useWhatsAppChange`, `nf.waSeen.<userId>`); a number serves
  one other account in `WhatsApp__RelinkCooldownDays` (30, `WHATSAPP_RELINK_TOO_SOON`); part tracks and chat replies
  counted per number and per account (`WhatsApp__PartTracksPerAccountPerDay` 10); a global `WhatsApp__SendsPerMinute`
  (120, security codes exempt) holds sends to the next run. Linking needs the number: `/app?wa=` shows the signed-in
  person a 6-digit code to send from that number within 10 minutes (`WhatsAppContact.PendingLink*`, salted hash; a wrong
  code cancels it), and "unlink" works from the chat. The webhook stores only our own `phone_number_id`'s deliveries;
  media is identified by its first bytes (`WhatsAppMediaCheck`: `WA_MEDIA_UNREADABLE`, a picture over 12,000 px or 40 MP
  `WA_PICTURE_TOO_LARGE`); chat output keeps only notefusion.studio links and is dropped if it repeats ten words of the
  person's own message. Playback (`WhatsAppPlayback.cs`): a ready sheet's tune follows its replies as a voice note
  (`/v1/render/part`, count-in, the caption "▶ *Title* · Doh is G · 3/4 · 92 BPM"), inside the window only, when the
  sheet is unlocked as the app's `proFeatures` are (`ProGate.Full`, Pro or a choir seat, the trial, a bought or rewarded
  one) or it is an unlinked number's preview; the week's free sheet gets "Hear it played with Pro". The exact words
  `play`, `slow` (75%), `soprano|alto|tenor|bass` (that part at 1.0, the others 0.3), `tune` and an instrument
  (`WhatsAppInstruments`: the piano everyone's; sax, trumpet, violin, cello, guitar and the orchestra, one a part, Pro's as
  `ProStatus` reads it, else the piano and a line), alone or with a few words around them (`WhatsAppRouter.TypedPlayback`:
  "play it on the violin", "sax slow", "cello alto"), replay the number's last answered sheet of 7 days; each voice note
  is followed by the "Hear it on…" list (`WhatsAppReplies.PlaybackMenu`, rows `pb:<instrument>:<voice|->:<0|1>` and
  `pb:parts:…`, the sheet's job on its row so a tap plays that sheet); `WhatsApp__PlaybacksPerDay` (20, rolling, per number and per account, `playback` rows), apart
  from the carol tracks' caps; over 15 minutes or 4,000 notes it points to the app.
- **`server/` — Python FastAPI ML worker**: Basic Pitch / ONNX CPU inference, single-worker
  job queue. Internal only — never called by a client. Audio deleted after each job.
  It will not start without `NF_API_KEY` (`NF_ALLOW_NO_AUTH=1` for local runs only); `/docs` is off
  unless `NF_ENABLE_DOCS=1`. Every upload is cut to its cap with ffmpeg `-t` whatever its header says (fifteen minutes, `NF_MAX_CLIP_SECONDS`
  900, for Pro, a trial and a bought one; the API sends the week's free one's minute, `FreeTier.UploadSeconds`), and read only as the containers people send
  (`app/pipeline/ffmpeg_input.INPUT_GUARD`: `-protocol_whitelist file -format_whitelist …` on every ffmpeg/ffprobe of an
  outside file, and audioread's ffmpeg wrapped the same way), so a DASH/HLS manifest sent as a recording fetches nothing;
  pending jobs are capped (`NF_MAX_PENDING_JOBS`, 503 past it); completion webhooks go only to
  `NF_CALLBACK_HOSTS` (default `api,localhost,127.0.0.1`) and carry `X-Api-Key`, which the API requires.
  Melody mode (hummed/sung clips) is decoded by `app/pipeline/vocal.py` — pyin f0 contour,
  hysteresis note segmentation, noise spans dropped (a same-pitch re-strike cut at a level dip with a new attack, the vibrato guard overruled by a clear one, `RESTRIKE_CLEAR_FLUX` or no voice at the dip, so a chant's repeats are notes), then scale-fit notation (`write_in_scale`:
  a long take's steady drift, at most 1 st/min, is taken out first; `fit_scale_detail` finds the
  tuning offset and the major scale together, settling a quarter-tone singer's two readings on
  the simpler key signature and then roots within `SCALE_FIT_TIE_RATIO` of each other on the tonal
  profile; `snap_to_scale` writes each note as its scale tone unless it is heard as an
  accidental — within 25 cents of it at every offset that fits within 2%, held 0.15 s (or within
  8 cents, or a passing/neighbour tone) and steady; a la-based tune's se is spared the offset test; a voice alone of 12+ notes then writes an accidental it sings only once as the scale tone it is nearer, `settle_lone`, `NF_LONE_ACCIDENTALS=0` off, unless held 0.4 s in tune and steady, a passing or neighbour tone, one reached by a step that leads on a semitone (m fe s, d' ta l) or a minor tune's ba or se: Vocadito's real singers 4.1% → 2.8% of notes written with an accidental, syllables 37.3% → 37.6% wrong; hymn corpus dev sung takes exactly right 57.8% both ways, one tune's descending fe lost) — with the Basic Pitch
  paths as fallback, which write their pyin medians the same way (`NF_VOCAL_ENGINE=0` restores
  the old decoder). That scale's root is the doh: `transcriber._detect_key` votes only between
  its major and relative minor, and the key confidence is the fit's `ScaleFit.confidence` (the
  cost margin over the runner-up scale, at most 1/k when k readings fit within 5% and an even
  chance beyond a 0.4 offset); without a fit the vote keeps to keys whose scale holds the notes as
  well as any does (`_scale_parsimony`). An unsure doh (confidence under `KEY_ALTERNATIVES_BELOW`) comes with
  `key_alternatives`: the fit's other roots within `SCALE_FIT_CROWD_RATIO`, each with the notes written in its scale
  (as a typed key is) and engraved; the clients ask "which doh is it?" and a choice swaps pitches and key together.
  The admin `GET /api/admin/key-corrections` reads saved sheets against their jobs' `ResultJson` (anonymised) for
  the doh correction rate and training rows. The engine tunes itself from what owners say and correct (`Application/Transcriptions/Tuning`):
  `EngineFeedbackRows` reads opened sheets against their jobs' `ResultJson` and the result screen's verdicts ("How did this
  transcription come out?", web `#r-verdict` and phone `components/result/VerdictCard` + pure `lib/verdict`), and
  `EngineTuningWorker` (daily, `EngineTuning__Enabled`) moves `key_ask_below` (the doh question, 0.35–0.75, a wrong doh it was
  sure of costing 3 and a right one asked about 1) and `triple_lift` (1.05–1.4, from 4/4↔3/4 changes on sung uploads) one step a
  day, holding under 30 results (`EngineTuner`, `engine_tunings`); every audio and link submit sends them as `tuning` JSON
  (`EngineTuningState`), which the worker clamps again (`app/pipeline/tuning.py`, a contextvar per job, journaled); the console's
  Engine feedback page (`/engine`, `GET /api/admin/engine/feedback`) shows the verdicts, corrections and settings with why. "Help improve
  NoteFusion" (`users.HelpImprove`, on by default: an account that turned it off keeps that, `HelpImproveChangedAtUtc`; web Account ›
  Your recordings, phone Settings; `GET/PUT /api/me/help-improve`)
  keeps an opted-in account's upload and mic takes for the engine's private test set (`EngineSample`, `Tuning/EngineSamples`): copied
  aside as the submit goes (`SubmitTranscriptionCommand`, never a score or a link; read once into a buffer of the upload's
  own size, at most 25 MB, shared by the store and the worker with no second copy) into the backings' store under the owner's folder
  (so a closed account takes it), held 48 h, kept 30 days on an off/close verdict (with the issue), released on spot on, all deleted
  when the switch goes off; the hourly sweep is `EngineTuningWorker`'s. The console's Engine page lists and plays them (no names), and
  `engine-samples-bench.yml` (`ENGINE_SAMPLES_KEY` = `EngineSamples__Key`, the keyed `GET /api/engine/samples[/{id}/audio]`) runs this
  commit's engine on them, then and now against the kept sheet (`tests/accuracy/feedback_samples.py`); the privacy policy says all this. A key given at submit (`key_override`) re-writes the
  sung pitches in its scale (`vocal.write_in_root`; a key the voice fits worse than 1.5x its
  best only relabels, and a note sung within 25 cents of its own scale's pitch is never moved,
  so a wrong key can only relabel what was heard clearly); a song's backing chords never override a sure voice (taking
  their key was measured wrong on real songs), but settle an unsure one: on a song's separated vocal, a doh under
  `KEY_ALTERNATIVES_BELOW` gives way to the band's when that is one of the fit's own `alternatives` (`_doh_from_band`, step
  7c; the backing re-read for its key when its chords are too unclear to show; `NF_SONG_DOH=0` off). A song's doh a fifth
  above the scale its band plays in gives way to it (`transcriber._doh_from_band_notes`, step 7c, sure voice or not: the
  backing sounds the voice's scale's ta 1.3 times as much as its ti, `chords.pitch_class_shares`, `BAND_NOTE_LEAD`, and
  the voice can be written in the scale a fifth below; the question is still asked, the voice's own doh first on offer;
  never upwards, where the dominant chord's overtones sound the fe; `NF_SONG_BAND_NOTES=0` off). Measured on 264 store
  previews of 165 popular Afrobeats songs against their listed keys: doh 158 → 186, both previews of a song the same doh
  on 71 → 82 of 99 songs; studio songs 123 → 126 of 127, the composed Afrobeats set 28 of 40 as before (two right, two
  minor-key ones wrong; both baselines re-recorded). A band a fourth or a
  fifth from a song's voice never takes the doh but leaves it in doubt (`transcriber._band_doubt`, step 7c; every wrong doh
  on the song sets is a fourth or fifth out): when the voice could be written in the band's doh (`DOH_MAX_COST_RATIO`), the
  key confidence reported is capped at `BAND_DOUBT_SHARE` (0.9) of the ask threshold and the band's doh is first among
  `key_alternatives`, written as a typed key's, so the clients ask with it on offer; not with a key given or harmony asked;
  the backing is read for its key on every separated song for this (about 2 s on six minutes). Measured on the 167 Afrobeats
  and studio songs: wrong dohs reported sure 8 → 2, right or on offer 158 → 165, right ones shown the question 12 → 16, doh
  and notes unchanged (`afro_baseline.json`, `song_baseline.json` re-recorded, key confidence only). Two more rules, both
  off: `NF_SONG_TIE_DOUBT` asks about a song voice whose readings tie and the tonal profile chose (it flags no wrong doh on
  the studio songs and asks about ~11 more right ones a set; Afrobeats separation worse, −0.192 → −0.265), and
  `NF_SONG_VAMP_KEY` lets a two-chord vamp's home chord (where the sung phrases come in, `chords.vamp_home`) settle the
  voice's exact tie (Afrobeats doh 28 → 30, degree 0.671 → 0.721, studio songs untouched; turn it on only after the
  chart bench, which needs `NF_CHART_REFS`). `python -m tests.accuracy.doh_trace` prints each song's fit, band reading and
  the rule that fired: 5 of the Afrobeats set's 12 wrong dohs are right voices the band rules moved off. A melody floor is not handed to a piano when pyin's line moves like a voice
  (`_stillness`). A sung note's confidence is how near its tuned pitch
  sits to the note written (`_pitch_confidence`), never loudness, and the sheet's overall
  confidence weighs the notes by length and by the doh confidence (the uncapped margin,
  `headline_confidence`, until the capped one is calibrated); the phone's Result shows it on every sheet as
  "Accuracy: High · 92%" (level + percent, `lib/confidence.ts` `accuracyLabel`, green/amber/grey) beside the plain
  note below "clear"; the web shows only the note (`web-site/assets/confidence.js`); the admin console keeps it. Tempo level: every candidate
  is measured at its best nearby tempo and phase before the grid filter (`_level_residual`), and
  a tracked beat anchors beat 0 only within a quarter of a beat of the first note
  (`_beat_origin`); of readings that fit alike the one nearest 100 BPM wins, unless it writes the
  commonest note dotted and one a dotted ratio away writes it plain (`_PLAIN_NOTE_BEATS`). The grid is eighths, but a line with a fifth of its onsets between them (Afrobeats' "e" and "a") is written on sixteenths, tempo and phase refined on that grid (`_sixteenths`, `NF_SIXTEENTHS=0` off); a sheet with sixteenths gets four cells a beat in every solfa grid and quarters in Curwen (`d,r . m,f`, `d . ,r`; `solfa_render.divisions_for` ↔ mobile `divisionsFor` ↔ `choir.js`, same tests), and one on eighths reads as it always has. No note of a tune runs past the start of the next (`_end_at_the_next`: the quantizer rounds a start and a length each on its own, which wrote 76 of 1,802 notes on Vocadito's 40 sheets into the next note and their bars a quarter beat too long), and a note held over a bar line is tied before the staff is exported (`_tied_over_bar_lines`, and `harmony.build_musicxml` for the parts: music21's exporter pads the next bar with a hidden rest first and writes it too long; 145 of 385 inner bars on those sheets did not add up, now none, the heads unchanged). A voice alone is written as a book prints its tune: a note is held to
  the next across up to half a beat of silence, a breath or a "da" (`_hold_through_breaths`, `HOLD_BREATH_BEATS`,
  `NF_HOLD_BREATHS=0` off; melody mode, never a song's vocal stem, whose only yardstick is how long the singer held each
  note: studio songs 0.395 to 0.369 with it, Afrobeats 0.679 to 0.622). Hymn corpus dev half against the same code
  without it: lengths as published 0.764 to 0.875 on the 200 sung takes, 0.863 to 0.862 on the played ones, nothing else
  moved; what it gives up is the moment the singer let go (`notes.f1_with_offset` 0.943 to 0.845). Bars
  (melody mode, `_meter_and_pickup`): a time signature given always wins (the API passes None for
  "auto"); otherwise 3/4 only when a three-beat bar puts clearly more of the held length on its
  downbeats than four does (`TRIPLE_LIFT` 1.05, the tuner's floor, the API's `EngineSettings.TripleLift` default with it;
  the stored `triple_lift` was lowered to it, never raised, by migrations `LowerTripleLift` (1.2 → 1.1) and
  `LowerTripleLiftTo105`: hymn dev meter.exact 0.801 → 0.820, held out 0.786 → 0.800, bars.all_right 0.661 → 0.675, one
  held-out 4/4 tune now in 3/4; no sung, played or song take lies between 1.05 and 1.1), else 4/4 — never 2, 6 or compound — and the first bar
  line is placed by the same durational accent, so an upbeat is written as a pickup
  (`TranscriptionResult.pickup_beats`, not on the wire; `beat_origin_sec` moves with it). A separated song's
  band decides both instead when it marks its downbeats plainly (`app/pipeline/downbeats.py`: onsets under 180 Hz,
  chord and bass changes, z-scored per half beat; clear = salience 1.0 and 3 standard errors over chance; 3/4 when
  three-beat downbeats stand out more; a bar line where the music starts when the clip starts at the song's start,
  `transcribe(song_start=…)`, false for a link's section or the store's preview; `NF_BAND_BARS=0` off); a song whose band
  does not leaves both to the singer, who must then measure `SONG_TRIPLE_LIFT` (1.5) for 3/4: of 264 store previews of 165
  popular Afrobeats songs, all in 4/4, the singer's line alone wrote 19 in 3/4 (lifts 1.11–1.40) and now none, while every
  3/4 song of the song sets is its band's call. Accuracy is
  measured four times: the sung corpus, intended notes known, including untrained-singer styles
  (`python -m tests.accuracy.report --vocal`, baseline in `tests/accuracy/vocal_baseline.json`;
  `--slices` scores the long-drift, wide-detune, first-phrase and legato stress slices), and real
  singers (`python -m tests.accuracy.vocadito`, Vocadito downloaded on first run, scored against
  the committed `vocadito_frozen.json` so a change to the fit cannot move its own yardstick;
  `--rebuild-reference` re-derives it; the instrument corpus `python -m tests.accuracy.report`
  is the control), and the bars: the hymn corpus (`python -m tests.accuracy.report --hymns`, the
  published tunes of the website's hymn pages, `content/hymns`, each played and sung at a varied
  tempo and key and scored against its own score — meter, notes in the right bar, pickup, written
  rhythm, tempo level as well as the notes; tune on `--split dev`, report the held-out
  `--split test`; baseline `hymn_baseline.json`, five tunes in pytest), and the song path: studio songs
  (`python -m tests.accuracy.report --songs`, `tests/accuracy/studio_songs.py`: 47 real takes of the Children's Song
  Dataset — one studio singer, notes annotated, CC BY-NC-SA, fetched by range requests on first run, never committed —
  under a rendered band, through the MDX model; and 80 hymn tunes sung by a synthetic singer on simulated stems, which the
  model would hand to the piano; scored on the audio clock, syllables as read in each side's key; dev/test halves;
  baseline `song_baseline.json`, three openings in pytest; the 80 tunes it uses and the words each hymn-corpus tune is sung
  with are frozen in `tests/accuracy/hymn_corpus_frozen.json`, so a new words page only adds cases), and Afrobeats
  (`report --songs --set afro`, `tests/accuracy/afro_songs.py`: 40 songs composed from their names in Afrobeats, amapiano
  and highlife styles — syncopated sixteenth-note lines, chants, runs, call and response, ad-libs, auto-tune — over the
  style's band, log drum and talking drum included; simulated stems; its own `afro_baseline.json`). Linked songs
  (`POST /v1/transcribe/link`: YouTube, Spotify, Apple Music; Instagram and TikTok are off
  (`NF_INSTAGRAM_LINKS`: signed out, Instagram serves a reel's video without its audio, checked 2026-12-06;
  `NF_TIKTOK_LINKS`: TikTok refuses a datacenter address outright, checked 2026-12-06, even with the browser
  impersonation the image now has, so it needs a residential proxy behind `NF_YTDLP_PROXY`): such a link is refused
  at parse, `not_supported` → `TRANS_LINK_NOT_SUPPORTED`, and no client names either; switched on, they are fetched
  themselves on the first rung and the proxy rung with no store preview, a sign-in wall answered `post_refused` →
  `TRANS_LINK_POST_REFUSED`) are fetched by `app/ingest/links.py`
  (oEmbed metadata + yt-dlp; which links are songs is its `provider_of` alone: the C# `SongLinks`, web `songlink.js` and
  phone `lib/songLink` only find the link in pasted text and send any link, and one that is not a song comes back
  `not_a_song_link` → `TRANS_INVALID_LINK`; the lookup never holds a submit: one refused only for now (`TRANS_LINK_REFUSED`,
  `…POST_REFUSED`: web `NfSongLink.notNow`, phone `lookupNotNow`) or still going after 6 s leaves Transcribe on, taking the song
  from the start, and the submit's re-read of the length waits 5 s and stops only on a refusal for good, `SongSections.IsForGood`),
  vocal-isolated by `app/pipeline/separate.py` (MDX-Net ONNX, model
  baked into the image at `NF_MDX_MODEL_PATH`; one pass needs ~1.6 GB and the process keeps ~320 MB of it,
  so the model runs in a child process that hands the memory back — `NF_SEPARATE_IN_PROCESS=1` restores
  the in-process run; both per-job children (separation, Whisper's words) are forked from `app/zygote.py`, one Python
  started on the first child that has imported numpy, scipy, librosa, onnxruntime and faster-whisper with every maths
  library at one thread, serves only while it has exactly one thread and opens no model; each child runs the same `-m`
  module via runpy, resets its BLAS/OpenMP pools from the environment, is marked `oom_score_adj` 1000 and exits when done
  (start 2.3 s → 0.08 s; ~264 MB resident; falls back to `subprocess`, logged once, retried after 5 min;
  `NF_CHILD_ZYGOTE=0` off); a song's words are heard while its notes are read (`lyrics.Hearing`, `NF_LYRICS_OVERLAP`):
  Whisper starts once the stem passes the voice check, with `min(NF_WHISPER_THREADS, cpus.available()-1)` threads (none
  on 1 CPU), and is stopped and dropped if the mixture wins (words byte-identical; a 70 s song's wait for words 37.6 s →
  12.5 s); its threads, Basic Pitch's and the maths libraries' are sized by the container's CPU quota, `app/cpus.py`
  and the entrypoint, never the host's count, which on Railway's 8 of a larger machine oversubscribed and was throttled),
  then transcribed; a song's separated vocal (the queue passes the mix as `tempo_source` only
  then) also has its singer's slides folded into the notes they reach (`vocal.absorb_scoops`: a span of at most 0.35 s
  that starts a syllable and runs, unre-struck, up at most 2.5 st into a note 1.5x as long; `NF_SONG_SCOOPS=0` off),
  and its re-struck notes cut also before a clear attack where the level only steps up and leaves no dip (`vocal._attacks`,
  `ATTACK_RISE` 1.8: a flux peak, the level 1.8 times its low before it, the voice breaking there, which a leaking drum
  does not do, and 0.16 s of the span left after it, `ATTACK_ROOM_SEC`; a part off the span's pitch refuses its own cut and no longer the span's others, `_split_on_valleys(song=True)`;
  a voice alone is cut as it was; `python -m tests.accuracy.repeats` counts each repeat, two reference notes running on one
  pitch, as kept, merged or missing and lays a merged one at the stage and the test that lost it: Afrobeats merged 199 -> 181
  of 660, 193 of the 199 the segmenter's and 6 two notes folded onto one grid slot, notes.f1 0.755 -> 0.765, precision
  0.848 -> 0.851, recall 0.689 -> 0.703, `afro_baseline.json` re-recorded; measured on the Afrobeats set only, the studio
  songs not run; most of what stays merged, a "ye ye" whose dips are no deeper than the note's other dips or are none, has
  no cue in level, flux or voicing; a learned cut model over 14 such measurements, `NF_SONG_CUT_MODEL=1`,
  `app/data/cut_model.json`, `python -m tests.accuracy.cut_model`, is built and off: it ranks dips held out at AUC 0.79
  but keeps only 15 more of CSD dev's 744 repeats and moves no sheet, docs/ENGINE_ACCURACY_IDEAS.md; Whisper's heard word starts cutting at a dip with an attack near them,
  `vocal.heard_word_starts`, `NF_SONG_HEARD_CUTS=1`, is built and off: CSD test half repeats as one note 433 -> 362 of
  1,035 but notes.f1 0.785 -> 0.787, as many stray notes, and the notes wait for the words),
  and its notes more than `GHOST_BELOW_SEMITONES` (15) under the line's median dropped before the scale fit (`vocal.drop_ghosts`:
  pyin on a sixth of the voice, or the band; no sung line in the song sets goes an octave under its median),
  and a run of at most 3 notes jumping more than `FOLD_FROM_SEMITONES` (10.5) away from the notes either side, both the
  same way, moved one octave onto them when that lands within 5 (`vocal.fold_octaves`, `NF_SONG_OCTAVES=0` off: pyin an
  octave out, a doubled ad-lib; only out and straight back and one octave, as the Afrobeats set's lines climb a ninth and
  hold and drop a ninth for a reply; Afrobeats notes.f1 0.754 -> 0.755, hymn songs level, stray jumps on today's chart
  previews 10 -> 7 and 9 -> 7 on two; most strays there are backing vocals layered on the lead, which it cannot tell),
  and the band leaking into that stem silenced before any pitch is read (`transcriber._gate_bleed`: frames
  `BLEED_BELOW_DB` 14 under the song's vocal-to-instrumental level where the instrumental sounds; the intro's
  leaked notes used to start the sheet before the singer; `NF_SONG_BLEED=0` off).
  How much of a separated song is sung, and where it is rapped, is judged on the stem's own pitch track before any
  note is read (`app/pipeline/singing.py`, `NF_SONG_RAP=0` off; the one pyin pass then handed to the voice engine,
  `_segment_vocal(contour=…)`): 4-second windows a second apart scored on how steadily the voice holds pitch, how long
  it holds, and how much of it sits on the song's own semitone grid (a logistic rule fitted on Vocadito's 40 singers,
  five sung hooks of Apple Music Nigeria's top songs, read speech and three Nigerian rap previews: hooks 99% sung,
  singers 89%, speech 12%); a run of seconds under `RAPPED_BELOW` for `MIN_RAPPED_SECONDS` (6) averaging under
  `RUN_MEAN_BELOW` (0.22) is a rapped section, silenced in the stem (and its pitch track) so its syllables are not
  written as a tune, unless under `MIN_SUNG_SECONDS_TO_MASK` (8) would be left sung, when the song is read whole;
  none of Vocadito's 40 takes loses a note, every rap verse in the previews is found. The result's `singing`: `score`
  0-100 (sung share x (0.6 + 0.4 x mean sung chance)), `label` (Very melodic / Mostly sung / Sung and rapped / Mostly
  rapped / Rapped or spoken), seconds sung and rapped, `sections`. Its words (`app/pipeline/lyrics.py`, `NF_LYRICS=0`
  off): Whisper "small" (faster-whisper, int8, `NF_WHISPER_MODEL` = the image's `/app/models/whisper-small`, pinned
  revision and hashes in the Dockerfile; `server/THIRD_PARTY.md`) in a child process after the notes, on our own server,
  always told English (`NF_LYRICS_LANGUAGE`; its own guess called sung Nigerian English and Pidgin Yoruba, and it writes
  no Yoruba: text in another script is dropped), its sampling seeded and a pass that hears nothing tried on two more
  seeds (`SEEDS`), so a song is heard the same way every time; segments it doubts and words over silence dropped, a
  segment repeated 5+ times running dropped as a stuck model; about 5 s a 30 s preview on four cores, under 1 GB.
  A song with a title and artist (a link's, or an upload's tags) is looked up on LRCLIB (`lyrics_lookup.py`, lrclib.net,
  free: title, artist and length only, 4 s at most, cached, `NF_LYRICS_LOOKUP=0` off) and its synced lyrics replace
  Whisper's only when they clearly are this recording (`lyrics.from_published`: the clip's offset agreed by the heard
  words, difflib against them, at least 6 words in runs of 3+ and 0.15 of the words heard; the rest placed between
  the pinned ones, published spelling and tone marks kept, bracketed ad-libs only when heard); `words.source` says
  "lrclib" or "heard". On 19 real previews: lyrics found for all, taken for 15, 0 of 342 wrong-song pairs taken. The
  privacy policy names LRCLIB. The
  result's `words` (never `lyrics`, a saved sheet's typed text): `underlay` (the sung words in syllables, Pyphen then a
  vowel rule for Yoruba and Pidgin, laid one a note in choir.js `syllabify`'s format, `lyrics.underlay`; tested so its
  entries always equal the notes), every `lines` entry with its kind, and `unheard` (sung stretches of 4 s+ with no word
  caught). The C# `TranscriptionResultDto.Singing`/`Words`, mobile `types.ts` `singing`/`words`; a filed song sheet
  starts with the underlay as its lyrics (`LibraryFiling.ToSheet`), so the words go wherever the sheet goes, and the
  same words are written into the staff's MusicXML (`lyrics.attach_to_musicxml`, in the queue once the words are
  heard), one `<lyric>` under each note's first head, so the staff, the PDF and the downloaded MusicXML carry them;
  a head count that does not match the notes leaves the score untouched rather than putting a word under the wrong
  note. Web /app's `#r-singing` line and Lyrics' "Words we heard" (`assets/song-words.js`) and the phone's Result (`lib/songWords.ts`,
  the same tests) say them, and the lyrics start with them only when nothing was typed. Bench of real records:
  `python -m tests.accuracy.chart_songs` (Apple Music Nigeria's most-played, `chart_frozen.json` names and ids only, the
  store previews cached outside the repo, read as a linked song is; scored against a musician's references in
  `NF_CHART_REFS`, never committed: doh, syllables in a window, word error, rapped seconds).
  A song's second reading (`app/pipeline/sheetsage.py`, `NF_SHEETSAGE=1`, off by default and only in an image built with
  it; docs/RAILWAY.md): a melody-mode song whose voice was separated from its band is also heard whole by SheetSage2
  (arXiv 2610.05336; `m-a-p/SheetSage2` on `m-a-p/MERT-v2-FullSong`, both CC BY-NC 4.0, used with the authors' written
  permission the owner holds, `server/THIRD_PARTY.md`), and the sheet is made of both (`app/pipeline/sheetsage_sheet.py`
  `fuse`/`sheet`; the transcriber itself is untouched). Theirs: which notes are sung and in what order, where the bar
  starts (`bar_phase`: half its bar lines agreeing on one place in our bar, bars as long as ours or half or twice), the
  chords (`chord_of`, spelled in the sheet's key). Ours: the clock (its notes come in order but up to a second off the
  recording after the first half minute, its beat count slipping with them: `on_our_clock` matches its notes to ours,
  same pitch class within 1.5 s, and moves its notes, beats, bar lines and chords by the smoothed difference), the beats
  (our beat map, our tempo before and after it), the octave (it wrote every singer an octave up), tempo and meter (it
  read a 70 BPM song at 143 and a 3/4 one in 2/4), the doh and its question, rapped stretches left out, words, backing.
  The check: its line is used only when the two name the same pitch class on 60% of the time both wrote a note
  (`MIN_AGREEMENT`, over 4 s; else only when ours is thin beside it), which is each note's confidence (1.0 both, 0.8
  theirs alone, 0.5 disputed). Where the two disagree its line still leads (`lead`, `NF_SHEETSAGE_LEAD=0` keeps ours):
  its paper measures 83% of RWC-Pop's sung notes against 26% for Demucs and ROSVOT, our own song path's shape, and a
  real YouTube song agreed with ours on 26%; on its own beats, bars and key, in the singer's octave as ours heard it
  (the two lines' middles), our rapped stretches left out, a note both wrote 1.0 and the rest 0.8. The sheet is ours
  for a late, failed or killed reading, and when ours raises `LowConfidenceError` its line stands in (`alone`). Its own process in its own venv (`/opt/sheetsage`,
  `sheetsage_child.py`, `python -I`; torch never enters the worker), handed only a 24 kHz WAV the worker decoded under
  `INPUT_GUARD`; started once the separation is done (`queue._SecondReading`: beside it one song took 15 minutes), one
  at a time, a finished sheet held `NF_SHEETSAGE_WAIT_SECONDS` (120) at most and not at all for one still in line, a
  runaway decode stopped by `token_cap`, Whisper leaving it `NF_SHEETSAGE_THREADS` (4) cores, `oom_score_adj` 1000;
  songs over `NF_SHEETSAGE_MAX_SECONDS` (420) are not heard. Or on a host of its own (`NF_SHEETSAGE_URL` + `NF_SHEETSAGE_KEY`, off while empty): a Cloudflare Container
  (`server/sheetsage/Dockerfile`, `service.py`) behind a keyed Worker (`ops/cloudflare/sheetsage`, `deploy-sheetsage.yml`, by
  hand), sent the decoded WAV over HTTPS and answering the same `.lab` files after keepalive spaces (`sheetsage._read_remote`;
  stopped, late or unreachable, the sheet is ours); the worker then holds no Whisper cores back for it (docs/RAILWAY.md). Never a voice alone (an 18 s hum decoded to its token
  limit), a choir, chords or every-note mode, an instrument's line, a page, a visitor's preview, or a sheet asked for
  with a tempo or a keyboard transpose; a sheet asked for with parts (a written song) is heard, and its parts are
  written again under the line it ends with (`queue._parts_under`, `harmonise_sheet`). About 4 GB and 60 to 130 s of 4 cores a song, some 70 s of it fixed (a
  21 s clip: 95 s in all, 27 s without). The image recipe (`server/sheetsage/`, Dockerfile `ARG NF_SHEETSAGE`) pins both
  repositories by revision and checks every file fetched, code included (`files.sha256`). Bench
  `python -m tests.accuracy.sheetsage_songs` (ours, fused, theirs; the weights are never committed). Measured on the 24
  held-out Children's Song Dataset songs (a real singer over the bench's band), combined sheet against ours: notes.f1
  0.910 / 0.785, syllables misread in order 0.029 / 0.234, notes in the right bar 0.919 / 0.734, at the exact place
  0.741 / 0.558, lengths as published 0.585 / 0.431, pickup 0.875 / 0.750, chord right per beat 0.944 / 0.858 (21
  songs), meter, doh and tempo level equal; no song more than 0.04 behind ours on notes.f1. The thresholds were set
  looking at these same songs. Not measured: real Afrobeats records. The composed set's synthetic singer it
  does not hear as a voice (no sung line, so those sheets stay ours); it writes her in its instrument line with
  whatever else leads the band, and taking that line was tried and dropped (six songs: notes.f1 0.81 / 0.77 but
  syllables misread 0.41 / 0.38 and both pickups lost). Its key is not used: on those six its doh was right on 3,
  ours on 5, and it was wrong on one where ours asked the question with its doh on offer.
  Polyphonic and chords mode never isolate: a song in them (a link, `separate=true`) is read whole
  (`queue._MIXTURE_MODES`), as the vocal stem kept only the singer and threw the saxophone or piano out with the backing.
  Asked for the instruments (`instruments=true` on an upload or a link; the API's `TranscribeOptions.Instruments`, an
  upload's sent with `separate` so it is allowed and charged as a song; web the link card's "Write down: An instrument" and
  the upload kind "An instrument over a band", phone LinkScreen's "Write down" chips; result `instruments`, said under the
  sheet by `song-words.js`/`lib/songWords` `instrumentsLine`; a visitor's preview is always the singer's): melody mode reads
  the lead instrument's line off the separation's lead stem, as a song's voice is read (the beat off the mix, the
  instrumental played under the sheet), with no words heard and no `singing`, and none of the singer's own steps
  (`transcribe(lead_instrument=True)`: no bleed gate, rap masking, scoops, ghosts or octave folds; the real sax below
  0.45 to 0.55 of its pitch frames at 3 dB under, 0.25 to 0.34 at 9 dB), since MDX lifts a sax or trumpet out of the
  band with the voices: a real tenor sax (a public-domain solo set) over a real live Afrobeats band read notes.f1 0.36 off
  the lead stem against 0.06 off the instrumental with the bass filtered out (the first version), 0.20 against 0.01 with the
  sax 9 dB under. A lead the separation threw out with the band (a trumpet, clarinet, violin: the stem holds no voice or
  too few notes) is read off the mixture as the strongest line through Basic Pitch's pitch map (`lead_from_mix`,
  `transcriber._lead_line_contour`: a Viterbi path over the contour bins above MIDI 45, voiced past 0.3, segmented by the
  voice engine), not the mixture's own melody read: measured as the queue runs the job on 18 real band mixes with an
  instrument lead (MDB-melody-synth, CC BY-NC, test only, exact lead pitch), the sheet's pitch frames 0.254 -> 0.322
  (seven up, three trumpets from nothing; a violin 0.29 -> 0.18 and an oboe 0.03 -> 0.00 down), the real sax level.
  Chords mode reads the instrumental (`queue._read_instruments`, the band under the sheet), poly mode the mixture.
  A melody upload the band check cannot call (`separate.accompaniment` 4 to 5, `ACCOMPANIMENT_UNSURE_PEAKS`: a song off a
  phone's speaker counts 5.0 to 5.1 at its lowest, and one that counted 4.7 was read as a voice alone, none of its notes
  right) is separated all the same and its backing decides (`queue.BAND_UNSURE`, `separate.backing_share_db` against
  `BAND_MIN_BACKING_DB` -8: songs leave -12.6 to 0 dB there, a voice alone -42.7 to -11.6): a band, and the stem is read
  as any song's (that take now 67% of its notes, the doh right); none, and the take is read as the voice alone it always
  was, after the wait (3 of 122 solo takes; a song counting under 4 is still missed).
  Every separation (a link, `separate=true`, or a band the queue heard in a
  melody upload) checks the stem for a voice (`separate.voice_share_db`): a stem with none gives way to the mixture, and
  one whose sheet has fewer than max(4, seconds/10) notes to the mixture's sheet when that has more; a mixture is
  read on the normal lane (the fast lane has no melody floor). Instruments recorded alone used to come back as
  one or two notes. Before submitting, clients ask `POST /v1/links/resolve` (via the C# `…/link/info`
  routes, which add the caller's allowance as `maxSeconds`) for the song's length and let the user pick the
  section; `/v1/transcribe/link` takes `start_seconds`/`end_seconds` and cuts that window. A job waiting for a worker reports `stage="queued"` with `queue_position` (jobs ahead); clients show
  the place in line rather than a stage that has not begun. The queue has two lanes:
  `priority=high` jobs (Pro) run first and skip Basic Pitch in melody mode. The queue is in memory, but
  with `NF_JOB_DIR` set (the prod compose's `job-data` volume) every submit is journaled first
  (`app/jobs/journal.py`) and `JobQueue.recover()` replays the journal at startup under the same job ids;
  a job started `NF_JOB_MAX_ATTEMPTS` times is failed with a plain message instead. A link job's song is fetched on fetch
  threads (the same two lanes; `JobQueue._run_link`), never on an inference worker: it reports `queued` → `fetching` →
  `queued` again with its place (`_fetched`, the (rank, seq) its submit gave it) → the work (`_read_link`); at most
  `_FETCHED_AHEAD` (2) fetched songs per lane wait on disk. A finished job stays in the journal as it ended
  (`journal.finish`, no audio fields) until its webhook is answered 2xx or `NF_JOB_TTL_SECONDS` passes, and `recover()`
  restores it under its id and sends the webhook again. Separations wait by lane (`separate.ranked`, `_TurnLock`: Pro, free,
  studio; a running one is never interrupted) and the child is marked `oom_score_adj` 1000 so the kernel takes it, not the
  worker (the queue then reads the mixture). A job's last log line says where its time went (`wait fetch band_check
  separation decode pitch_notes tempo_key harmony_engrave total`; `StageClock`, `stage_timings_ms`, `link_attempt steps=`).
  Every yt-dlp call climbs
  a ladder, one rung per refusal (`links._routes`; `links.classify` reads yt-dlp's ERROR lines as
  blocked/unavailable/age_restricted/other, and only "blocked" climbs): yt-dlp's default clients with
  proof-of-origin tokens from the `bgutil-provider` sidecar (`NF_YTDLP_POT_URL`; plugin pin = sidecar tag),
  then `NF_YTDLP_FALLBACK_CLIENTS` (`mweb,android_vr,web_embedded`; `tv_embedded` is gone from yt-dlp), then
  `NF_YTDLP_PROXY` — optional and off, for YouTube and for TikTok and Instagram when they are switched on (their only rung past the first; an Instagram sign-in wall never climbs to it, `post_refused`), from the `YTDLP_PROXY` secret; a download keeps the rung
  its details were read on. A store link tries up to three search matches, each one that names the song, is no other version
  of it (a remix, cover, live take, slowed, 432 Hz… unless the store's own version says so; a store's "(Live)" takes a live
  upload first, and a named show's, "Live in London" or "Spotify Live", only one that says live, `_NAMED_SHOW`, never the
  studio recording) and is within 8 s of the store's
  length (or the artist's own official upload up to 30 s longer, last; with no length known, the artist named); none, and
  the store's preview stands in rather than a guess (`links._rank_results`; bench `python -m tests.accuracy.store_match`,
  82 frozen real searches, `store_match_frozen.json`, 37 held out), but only for a section from the song's start: a part
  chosen 1 s or more in is never answered with the preview, some other 30 seconds, and the refusal stands
  (`_PREVIEW_UP_TO_START`). yt-dlp stays current three
  ways: a cache-busted Dockerfile layer every build (EC2's weekly scheduled deploy went with it), and the worker installing the
  newest nightly beside the image's at startup and daily (`app/ingest/ytdlp_update.py`, `NF_YTDLP_UPDATE_*`), kept
  only if the pinned PO-token plugin still imports on it (`pot_plugin_loads`, also in the probe's ladder); every call
  carries `--force-ipv4` (`NF_YTDLP_FORCE_IPV4`). A link job YouTube refused (worker `failure_code` refused/blocked) comes
  back `errorCode: "TRANS_LINK_REFUSED"` (`JobFailures.CodeFor`, kept on the row), and the clients lead with uploading the
  file and one line on saving it (web `NfSongLink.youTubeRefusal`/`YOUTUBE_REFUSED`, with Record it here / Upload the audio file ↔ phone `lib/songLink`).
  Each resolve that asks yt-dlp and each link job logs one `link_attempt` line (outcome, rung, running
  totals, block rate; no URL), and expired cookies log `ytdlp_cookies_rejected` and tell the admins: the worker keeps
  whether YouTube took the cookies on its last yt-dlp call (`app/ingest/cookies.py`, in memory; its own check 90 s after
  start and every `NF_YTDLP_COOKIE_CHECK_HOURS` 6, one public video's details), `GET /v1/links/health` says it
  (`ITranscriptionApi.GetLinkHealthAsync`), and while it is rejected the bell and System Health's worker panel
  (degraded) say "YouTube links are failing" (`AdminHealthProblems.YouTubeCookies`) and `SendAdminConsoleAlertsCommand`
  pushes every admin's consoles and phones once a day (`CookiesCooldown`; again after an API restart); fresh cookies are
  docs/DEPLOYMENT.md "Cookies". `python -m app.ingest.probe` (run by
  hand on the worker; its daily `check-ec2.yml` run went with EC2) prints the ladder as configured and has each rung fetch ten seconds of two videos, a download and not
  only the details, with the jobs' cookies, tokens and proxy (never printing the proxy or cookies); `--links` runs the
  controlled link test matrix (`app/ingest/link_matrix.json`: a public link per shape, through parse, resolve and a ten-second
  fetch, against its expected outcome), which a provider passes in production before a client offers it. Every failure says where it stopped:
  `links.STAGES` (parse, resolve, metadata, search, download, decode, separation, transcription) and a code
  (`failure_code`), on a refusal's detail and a failed job's `failure_stage`/`failure_code`; the API keeps them on
  `TranscriptionLog.FailureStage`/`FailureCode` (its own refusals as parse, gate, request or worker) and the console's
  Activity › Transcriptions counts them ("Where they stop"). A nonexistent, private,
  live or over-long (`NF_LINK_MAX_VIDEO_SECONDS`)
  video is refused at `/v1/links/resolve` with a `LinkError.code` the C# `TranscriptionErrors.ForLink`
  turns into its own sentence, and the refusal is remembered so the submit is refused at once. Sections
  are cut as a copy (no `--force-keyframes-at-cuts`); ffmpeg cuts the exact window while decoding.
  A photo or PDF of printed music is a score too (`/v1/transcribe/score` takes .jpg/.jpeg/.png/.webp/.pdf; the C#
  `SubmitTranscriptionCommand.IsScoreFile`, the web app's Sheet music tab, `/app?source=sheet`, phone Import): `app/pipeline/sheet_reader.py`
  runs homr (AGPL-3.0, unmodified, its own venv `/opt/homr` and process, `NF_OMR_BIN`; `server/THIRD_PARTY.md`) per page
  (a PDF's first 4 drawn by `pdftoppm`), keeps the first key signature where homr drops it on later systems, takes the top
  staff's top note at each moment as the tune (a top staff that began in the treble clef and is later read in the bass —
  homr losing a songbook system's tune and reporting its piano bass — is left out), reads a page again with its lighting
  evened out (`_even_light`) when it yields under `FEW_NOTES` (16), and a photo under `ENLARGE_BELOW` (2400 px) once more
  enlarged twice, looking until `SMALL_PAGE_NOTES` (32); a look replaces the reading only with `CLEARLY_MORE` (1.25x) its
  notes (a few more off a copy are as often worse ones), and hands that to the score path with how it read (`PageRead`,
  `page-read.json`). The sheet's confidence, every note's too, is measured per page (`sheet_reader.page_confidence`, never
  a flat 0.7): the notes against the page's `enough`, the share of inner bars adding up to the meter (the strongest
  sign), the notes in the key signature's scale, an evened or enlarged look needed, systems whose key homr dropped, a lost
  tune staff, no time signature, and a recognised hymn lifting it a little (a page read with half its lengths wrong is
  recognised all the same); at most `READ_MOST` 0.98. Bench `python -m tests.accuracy.sheet_pages` (tunes, pieces and
  made-up tunes engraved by Verovio as a tune, a hymn book's SATB or a songbook, photographed from clean to `worn`;
  `--rescore` re-weighs a run): on 84 pages, 0.9+ 55 pages 99.2% of notes right with their lengths, 0.75–0.9 4 at
  91.5%, 0.5–0.75 14 at 60%, under 0.5 11 at 20%; every page under 75% right under 0.75, so the clients' check stays for
  it; the sheet check's page 0.98. Measured: engraved hymn pages photographed 99% of syllables; real 1870 scans 89% (71% lengths).
  Measured on catalogue pieces (`content/pieces`) engraved and photographed: plain pages 39/40 named, 99.6% of pitches;
  songbook pages (tune with a harmony note, piano bass, words) photographed small, blurred and half in shadow 34/40
  (32 before the enlarged look and the title), none misnamed; two read no notes at all. homr writes no ties, so a held note comes back as the same note again. `python -m app.pipeline.sheet_check` (run by
  hand on the worker) reads a known engraved page, `app/data/sheet_check/amazing-grace.png`, the way a job does and fails
  unless its key, meter and 90% of the hymn's notes (`amazing-grace.json`, repeats joined) come back.
  A page of tonic solfa is read by the API instead (homr reads staff only): the Sheet music tab's "Tonic solfa" (web
  `sheet-notation`, kept as `nf.web.sheetNotation`; phone Import asks of a photo or PDF, `lib/importFile` `isPageFile`) sends
  `notation=solfa`, and `SubmitTranscriptionCommand` (`SolfaPage`, past every allowance check) has it read
  (`Transcriptions/SolfaPages`: `ISolfaPageReader` = `Infrastructure/Ai/SolfaPageReader`): by our own reader on the worker
  first (`ISolfaPageWorker`, `POST /v1/solfa/read`, `app/pipeline/solfa_page.py`: a photo or a PDF's first page evened,
  straightened (a photo's background, dark ink touching the picture's edge, left out) and cut into lines; each line read
  by the line model, `app/data/solfa_ocr/line_reader.onnx` (CNN + BiLSTM + CTC, onnxruntime; a line of words read again
  with more room, `WORDS_PAD`); lines sorted into music, key ("Doh is G", "KEY E♭."), title (the largest words above the
  music) and verse; lines of music whose bar lines stand together and whose spacing shows systems are parts, the top one
  the tune; Curwen read into the same JSON with a `confidence`), and by Claude only when ours is under
  `SolfaPages__SureAbove` (0.8) or the worker cannot answer, and Claude is set up (`SolfaPages__Reader=claude`: Claude alone;
  `ClaudeSolfaPageReader`, a photo upright and at most 2000 px, a PDF as it is; rules `solfa-reader.md`, answer
  `solfa-reader.schema.json`, effort medium); unsure with no Claude, ours is taken (the job is checked as every page is);
  the worker unanswered with no Claude, `TRANS_SOLFA_READER_UNAVAILABLE`. The line model is trained by `server/tools/solfa_ocr`
  (`synth.py`: printed lines of the hymn corpus's dev half and random tunes, key lines, tune names and verses, in the
  machine's fonts, octave marks drawn as figures or strokes, scan and photo damage; `train.py` on CPU, resumable, its ONNX
  export; never in the image). Either reader reads: Curwen's `|` `:` `.` `,`
  `-`, the doh, the tune (the top line of parts), title, first verse and anything unclear; a pickup printed as a full-width
  first bar with blank opening beats is a pickup, never rests (the rules say so, and `SolfaPageRead.PickupFromBlanks` turns
  rests before the first note into it and drops those after the last; the bench scores the tidied reading and keeps
  what was written). `SolfaScore.Write` places each
  syllable on the doh and writes an ABC score (every note its own accidental, a pickup as a rest before it), sent to the
  worker's score path with the doh as the key and `from_page`/`page_words` and our reader's own confidence as
  `page_confidence` (`SolfaPageRead.ReaderConfidence`; none for Claude's, which keeps `READ_CONFIDENCE` 0.7), the sheet's
  confidence (bench: ours at 0.9+ 99.9% of syllables, 0.5–0.8 88–93%), and
  offered its hymnbook version as a photographed page is; a page Claude sees as staff goes to homr as before, with the
  title and verse Claude read sent as `page_words` (the worker joins them to Tesseract's reading for the hymn pick);
  either way the job keeps the printed title, else the verse's opening, as `TranscriptionJob.TitleHint`
  (`LibraryFiling.PageTitle`), which names the filed sheet when no hymn or song does; refusals
  `TRANS_NOT_SOLFA`, `TRANS_SOLFA_NO_DOH`, `TRANS_SOLFA_TOO_FEW`, `AI_OFF`. Bench: `python -m tests.accuracy.solfa_pages`
  (the published tunes drawn as Curwen pages, scans and phone photos, sent as the API sends them, scored on doh, bar,
  pickup, title, syllables with and without octave marks, lengths; `--dry` draws only; `--reader own` our reader, free,
  else Claude), run by `solfa-bench.yml` (by hand, and on a PR changing either reader: ours on 40 held-out pages, Claude
  on 12 when its rules change, `ANTHROPIC_API_KEY`). Measured, ours on all 176 held-out (test half) pages, drawn by the bench (never on a real hymn-book photo yet): seen as
  solfa, doh and bar 100%, pickup 98.3%, title 94.3%, syllables with octave marks 99.6% (scans 100%, photos 99.0%),
  lengths 99.4%, 86.9% of pages note-perfect, about 0.3 s a page on one core (line model 0.03% character error).
  `app/pipeline/harmony.py` writes SATB under the tune (Viterbi chord choice, then Viterbi over each
  note's voicings so the inner parts move as lines — steps, light passing notes off the beat, no parallels —
  homorhythmic parts; bench against CCEH's own harmonisations: `python -m tests.accuracy.harmony_bench`,
  fixture `harmony_book.json`), returned as `parts` / `parts_musicxml` — only when asked:
  `harmony=true` on submit, or `POST /v1/harmonise` (notes + key) behind the Pro-only
  `POST /api/transcriptions/harmonise`; `PUT /api/library/{id}/parts` keeps them on a saved sheet.
  A transcription is the one voice that was heard; parts under it are an arrangement on request,
  written as a hymn book prints them: the soprano is the tune moved by whole octaves so its middle note sits
  nearest the middle of `SOPRANO_RANGE` (C4–E5; `harmony.soprano_octave_shift` — a man's tune goes up an octave),
  the transcription itself is never moved, and the players sound that soprano as the tune.
  `mode="choir"` is the exception: a choir singing in parts is decoded with every voice kept,
  `transcriber._assign_voices` splits each chord into S/A/T/B by pitch order, range and continuity,
  the top voice becomes the tune and the four come back as `parts` with `parts_source="heard"`;
  the choir's tuning (read off its first minute) comes out before Basic Pitch and is put back
  for the fit, every part is written in one scale fitted across all of them (`_choir_in_scale`;
  a key given is kept within 1.5x the best fit), and the key is voted on every part, the bass twice.
  `app/pipeline/grade.py` marks a sung take against a part (`POST /v1/grade`, synchronous:
  pyin contour, offset + octave alignment, per-note cents and hit/near/wrong/missed);
  the C# `POST /api/transcriptions/grade` forwards it for Pro accounts and stores nothing.
  "Learn my part" (web `assets/practice.js`, mobile `lib/practice.ts` + `result/PracticeView`, mirrored): the part remembered
  per device, mine loud (others 0.25) / alone / equal, two tapped bars looped, 50–100% (synth plays slower); free with the parts.
  Its Pro "Sing it back" grades the looped bars only (sliced, from beat 0, beats ÷ speed), count-in then the singer alone.
  `app/pipeline/chords.py` reads chords per beat (notes + chroma + bass, Viterbi, key from the chords) for
  `mode="chords"` (top line = melody) and for melody-mode songs off the backing; `keyboard_transpose` writes
  sounding pitch minus the keyboard's transpose (solfa unchanged). Bench: `python -m tests.accuracy.chords_bench`.
  `app/pipeline/hymn_match.py` recognises a hymn we hold once a melody (or song) job finishes, or a photo or PDF of printed music is read (`queue._offer_hymn`;
  never choir/chords mode or a sheet with parts; `NF_HYMN_MATCH=0` turns it off): interval-trigram prefilter (cosine,
  so it holds at 10k entries), Smith-Waterman on intervals then on pitch classes under the likeliest transpositions,
  offered only past `MIN_MATCHED`/density/coverage and a margin over the best *other* tune (more for a short match),
  or for a note-for-note take (`NEAR_EXACT`) when every related tune within the margin is clearly less exact on the same notes.
  The result's `hymn_match` carries the published score (notes, rhythm, meter, pickup, first verse) in the key that
  was sung, at the book's octave (moved at most a tritone, so a man's take is offered the hymn page's pitch); the clients ask "Use the hymnbook version?" (`web-site/assets/hymnbook.js`, mobile `lib/hymnbook.ts`) and
  a save with `hymnSlug` keeps the hymn's credit, read from the job's own result. The index
  `server/app/data/hymn_index.json` is generated by `tools/blog/build.mjs` from the published hymns (staleness checked
  by `check.mjs`, which also fails a page that prints `undefined`, `NaN` or `[object Object]`, `LEAKED_VALUE`: 373 hymn pages once said "(died undefined)" for a writer known only by `activeBy`, now "(fl. 1676)"); `kind:"incipit"` entries (`content/hymns/incipits/`) are recognition only — named and linked, never swapped.
  Famous pieces that are not hymns (`content/pieces/*.json`: classical themes, folk, children's songs, carols, anthems from
  around the world, public domain only — traditional, or every composer dead 70+ years — each with its source, licence and a
  Wikipedia or source link; from Wikipedia's own scores, OpenEWLD's public-domain lead sheets, and tunes written twice
  independently and kept where they agree; a tune the index already holds as a hymn is left out) are `kind:"score"` entries
  with `category:"piece"` (slug `piece-…`, `hymn-index.mjs` `loadPieces`): recognised from a photo, a PDF or a hum like a hymn,
  and offered as "the published version" (web `hymnbook.js` `isPiece`/`noun`, mobile `lib/hymnbook` `isPiece`; a saved
  sheet's credit knows one by its slug), so a page homr misread is put right; `/v1/identify` names them `kind:"piece"`.
  The index's `settings` (`hymn-index.mjs` `tuneSettings`, keyed by `tune_key` of the tune's name) list every published hymn
  sung to each tune — the 371 with a melody of their own and the 2,216 words pages set by metre, which are never entries — as
  slug, title, url, credit and first verse; an offer for a tune sung to others carries up to `SETTINGS_OFFERED` (60, own
  melodies first) and `settings_total`, so a page whose words homr does not read is asked "Which hymn is it?" (web
  `app.js` `hymnPicker`, type to find; phone `components/result/HymnSettingSheet`, searchable): the notes stay the match's,
  the words and credit become the one picked, and a save naming its slug keeps that credit (`SaveTranscriptionCommand`
  reads it from the job's own `Settings`). On a job's own result anything typed that is no listed title ("Its title, or a
  line you remember", a title in Yoruba) is found by `POST /api/transcriptions/jobs/{jobId}/hymn` (`HymnFinder/FindHymnCommand`,
  the owner's settled job only, the `link-info` limit): Claude, low effort (`hymn-finder.md`), chooses among that job's
  offered `settings` and any other answer is none; web `hymnPicker` "Find it", phone `HymnSettingSheet` (`jobId`). A photo or PDF picks the hymn itself when its words are printed: Tesseract
  (`tesseract-ocr`, Apache-2.0, `NF_OCR_BIN`; psm 11, sparse text, as a page's words sit in short runs between staves)
  reads the first 2 pages beside homr (`sheet_reader` leaves them as `PAGE_WORDS`), and `page_words.pick_hymn` takes the
  tune's hymn with half its title's and first verse's words on the page (syllables joined, short and common words out) and
  0.2 ahead of the next (`PICK_SHARE`, `PICK_LEAD`), or, failing that, the one hymn whose whole title (two words or more,
  more than any other's that fits) stands in the text (`page_words.pick_by_title`); a linked song's title and artist are
  such words too (`queue._link_words`, never a store preview's); the offer says `chosen`, the clients open with it ("This page is …,
  sung to …") and the picker stays for a change. No words, or words we do not hold, and nothing is chosen. Measured on 40
  photographed words pages: 40 right, none wrong, and none picked with the right hymn taken out (closest other 0.33).
  The evened copy of a page read poorly is read too (a title in shadow comes back on it), and a printed title is a second
  witness for a page whose notes are too few to name a tune alone (`hymn_match.titled`, `match(among=…)`): the entry whose
  title's words stand in order on the page is taken if the notes follow it from its first notes (`TITLE_MIN_MATCHED` 8,
  `TITLE_MIN_DENSITY` 0.8, both starting within `TITLE_START` 3); a tune's opening under another tune's title was taken
  2 times in 2,274 (both near-identical tunes).
  Words set by metre (`"setByMetre": true`; `tools/blog/import/watts.mjs`, Watts' *Hymns and Spiritual Songs* and `--book psalms` his *Psalms of David
  Imitated*, and `words-books.mjs`,
  Longfellow & Johnson's *Book of Hymns* (1848), Adams & Chapin's *Hymns for Christian Devotion* (1846) the *Olney Hymns* (1779) John Brownlie's five books of translations (metre read off the lines) and the 1927 *Evangelical Lutheran Hymn-Book*
  (a translation only with its translator named; iambs never on the trochaic 8.7 tunes, `iambsOnTrochees`, but on a metre's
  `iambs` tunes where it has some) and Wesley's 1780
  *Collection* (`wesley-1780.mjs`: writers from the 1877 index's OCR where its scans agree; "W." credits "Charles or John Wesley",
  `"textOneOf"`) (authors named in full or
  left out; `"textPublishedBy"`: the words "in print by" the book's year; a hymn two books print is the first's, `SET_BY_METRE_ORDER`),
  each from a plain text, its first verse fitted one syllable to a note by `import/syllables.mjs`, held over a tune's slurs
  where the tune's own words page holds them (`tuneShape`); `METRES` lists only ever grow by new metres; docs/BLOG.md) are pages
  only: never in the index or the app's pack.
  The console's Hymns recognised page (`/hymns`, `GET /api/admin/analytics/hymns`, `GetRecognisedHymnsQuery`) reads each finished
  job's `hymnMatch`: per hymn (times, accounts, kept as the hymnbook version) and the latest takes; the team's accounts behind a switch.
  "Hum to find a hymn" (`/hymns/identify`, built by `tools/blog/lib/render-identify.mjs`, `assets/hymn-identify.js`): the anonymous
  `POST /api/hymns/identify` (per address and per `X-Device-Id`, 5/min and 20/day: `HymnIdentifyLimiter`; spends no preview or allowance,
  stores nothing) forwards to the synchronous `POST /v1/identify` — pyin alone on ≤`NF_IDENTIFY_MAX_SECONDS` (20, ffmpeg `-t`), then
  `hymn_match.match` with its thresholds untouched; ≤`NF_IDENTIFY_CONCURRENCY` (2) at once in the threadpool, else 503 → `HYMN_FINDER_BUSY`.
- **`mobile/` — React Native + Expo** (SDK 56, TypeScript strict): the cross-platform
  client. Night (dark) default with a runtime Day/Night switch (`src/lib/theme.tsx`; every
  stylesheet is a `makeStyles(palette)` factory), JWT refresh interceptor,
  the night redesign (`night`/`nightFonts` in `src/design/theme.ts`, primitives in
  `src/components/night/`; splash, onboarding and sign-in use it in either mode, and since 26 Nov 2026 draw it in Day too:
  `nightLight` beside `night`, picked by `lib/useNight` from the app's mode; onboarding's header has a Light/Dark pill,
  and a fresh install with nothing stored follows the phone and writes "system"; `NightButton` is 3D (a lip it sinks onto,
  a gloss, the blue one's glow and slow sheen, none with Reduce Motion), the first-run screens' own button rather than
  `components/Button`; the splash opens on the canvas, never blue, its bars becoming the mark, two ripples, the
  wordmark letter by letter and the tagline in three phrases, `lib/splashTimeline`), one popup: every dialog is the
  bottom sheet (`showDialog` → `components/AppDialog` on `components/Sheet`; `lib/sheetKind` reads confirm,
  destructive, info, options, offer or celebrate off the options) and good news is a toast (`lib/toast` `showToast`); a tap that waits says so: its button's `loading` spinner, or the
  "Sharing…" card over a veil that takes taps (`lib/busy` `withBusy`, shown after 250 ms; `now` paints it before work that holds
  the thread), and no screen waits for the piano: the player is handed a recipe (`lib/melodySource` `VoicesSource`) that
  `lib/melodyAudio` makes in slices (synth `voicesWav`, byte-identical to `synthesizeVoicesWavBase64`, the screen drawn
  between them) and keeps in the cache's `nf-audio` (newest 30; bump `SOUND_VERSION` when the synth's sound changes),
  and every player's status is `lib/playerStatus` (never expo's `useAudioPlayerStatus`: Android says "loaded" once, and a
  player that loaded before its listener was attached left the play button grey for good),
  one `components/Button` (primary · secondary · text · destructive, md 48 / sm 40, `block` for a flow's last action;
  red only as a destructive word and the live REC dot, problems an amber icon: `ProblemNote`),
  one icon family, no icon font: `components/Icon` (react-native-svg, typed `IconName`) draws `design/iconGlyphs.ts`,
  generated by `npm run build:icons` (`scripts/build-icons.mjs`: Lucide 1.48 for the generic icons plus our music glyphs
  in `assets/icons-src/notefusion`, only the names used, 1.75 stroke; `lib/iconSet.test.ts` fails when stale), ink at rest
  on neutral tiles, blue only active/selected (the tab: line + 20% wash), amber only the alert sign, mint only the
  tick, gold only Pro's crown, violet the choir, orange Playful and the live streak, never a red icon;
  five labelled tabs Home · Library · Record (centre) · Practice · Hymns (`lib/navTargets`, which also maps a push's
  `data.screen`), every tab's header its name left and the avatar right (`TabHeader`/`HeaderAvatar`, Pro's gold ring)
  pushing Profile (plan, choir, Notifications, Settings, help, feedback; an Admin's Admin row in a group of its own,
  see the phone admin below); no side drawer and no Profile tab.
  Settings and Notifications are grouped rows (`components/settings`); Notifications holds push, sound, the reminder
  and its hour 8–21 (`ReminderTimeSheet`) and the founder-notes email switch (`GET/PUT /api/me/email-preferences`, the
  `EmailOptOut` row). The record button's halo and Home's mic share one breath (`lib/breath`). A saved sheet's actions
  (share a link or with the choir, rename, folder, keep offline, delete with one confirm) are one implementation
  (`lib/sheetActions`, `components/library/useSheetActions`) for the Library's selection bar, Home's recent rows (⋯ or a
  long press opens `SheetActionsSheet`; a deleted row folds away) and the Result screen. Splash: cover only until
  the fonts load, the 1.6 s intro on the first launch (`nf.hasLaunched`), 0.6 s on every later cold start. A rating ask after the third saved sheet (`lib/ratingPolicy` decides when, again at most every 90 days): Google's in-app review card (`lib/rating`, expo-store-review, loaded lazily so an older store build skips it), never a question of ours before it; Profile's Rate opens the listing,
  expo-notifications push. OTA via EAS Update (`production` channel) with the `fingerprint`
  runtime policy: any native change (a new Expo module, a permission, a plugin) gives a new
  runtime, so an update can only reach builds that have its native code — anything native
  needs a store build first. `.github/workflows/mobile-ota.yml` (manual) reads what the Play production track serves (the API's
  Play service account), finds that build's runtime on EAS, and publishes (`publish` ticked) only when this commit's runtime matches;
  a store build made by `android-build.yml` (not an EAS cloud build) is named by its run id (`build_run_id`), its runtime
  worked out at that run's commit. Play is read with `GOOGLEPLAY__SERVICEACCOUNTJSON`, else `GOOGLE_PLAY_SUBMIT_KEY`.
  Updates from the store (`lib/appUpdate`, `GET /api/app/version`, `AppReleaseSettings`): on start and each return to the
  app a build under `latestBuild` is offered the update ("NoteFusion 1.x is here", Later snoozes 3 days) and one under
  `minimumBuild` gets the undismissable "Update required" (its one button the Play listing). `latestBuild`, its version and
  notes come from Google Play itself: `AppUpdateNoticeWorker` reads the production track hourly with the billing service
  account (`IGooglePlayClient.GetProductionReleaseAsync`: an edit opened, read and deleted; the newest "completed" release,
  never a staged one) into `AppReleaseSettings.FromStore`, which answers when newer than `AppRelease__LatestBuild`, and the
  same sweep pushes older phones "NoteFusion 1.x is out" once a build. `minimumBuild` is only ever the deploy variable
  `APP_MINIMUM_BUILD` (`AppRelease__MinimumBuild`, 0 = block nobody): raise it only once the replacement is live on Play.
  Update now opens Google Play's own in-app update screen where Play offers one (expo-in-app-updates 0.12.0, the SDK 56
  line, an "immediate" update: download, install, restart without leaving the app; loaded lazily, a store build from 75),
  else the Play listing; "Update required" shows itself again after its button, so leaving the update unfinished never
  frees the app.
  Offline, JS only (no netinfo): opened/saved sheets are kept per account in `documents/offline/` (`lib/offlineLibrary`, pure `sheetCache`; pins exempt from the 8 MB cap; wiped on sign-out) and used on NETWORK_* errors. No take is lost (board 13): every one (never a link) is written ahead into `lib/outbox` (pure `sendQueue`) before its upload — audio moved to app storage beside a synchronous `<id>.json` record, a mic take `held` from the moment it stops while it is asked what it is — sent at once under an `Idempotency-Key` (`sendKey`: the take's id, a new suffix per job it left behind) and followed on the Record screen by `lib/useTakeSend` ("Kept on this phone" card when the connection drops, "Sending it again" card when the job is lost; no dialogs), and in "On its way" (`components/library/OnItsWay`: the Library above its sheets, Home above Recent, so a Listen take sent with the app closed is in sight on the screen it opens on); the audio stays until the job is done. A job lost (`errorCode: "JOB_LOST"`; the old sentences only as a fallback) or unanswered 4.5 h after sending is re-sent at once, a 5xx (or an answer without the API's own error code) on the backoff, at most twice; the token is refreshed before an upload when it has under 2 minutes left (`refreshIfDue`), so a take sent long after the app was last open is not uploaded twice; the network is waited out however long; the recording's failures and refusals wait for Try again/Delete.
  The welcome paywall (`screens/WelcomePaywallScreen`, `lib/welcomePaywall` tested, `lib/useWelcomePaywall`): once, over Home,
  for a signed-in free account made in the last 24 h (`nf.proWelcome.<userId>`), the region's Pro Monthly and Yearly with
  Save n%, Get Pro = `Upgrade { planId, buy: true }` (UpgradeScreen's own checkout once its fresh read of the plans has
  answered), Not now / Start free to Home, no word of a payment provider; WhatsNew and "How did you hear about us?" wait
  for it (`lib/welcomePaywallHold`, 8 s at most); events `pro_welcome_shown|buy|skip`. Its buttons are drawn in the
  screen, 3D like `NightButton`.
  Android pays through Google Play (board h-play; a store build, expo-iap pinned) once `sellsOnPlay`: the server can
  confirm Play purchases (`GET /api/billing/google-play/status`, its service account set) and Play sells the products;
  until then it keeps the website's checkout (Paystack, Bachs) exactly as before. `lib/playStore` (connect, Play
  offers, Google's sheet with the user id as obfuscated account id, hand-over to the server, restore) on the pure
  `lib/playBilling` (plan ↔ product/base plan, Play's own prices, labels, member states renewing/cancelled/grace/hold,
  the Google Play manage link); UpgradeScreen shows only what Play sells at Play's price, "Subscribe"/"Buy this song",
  Restore purchases, and for a Play member Manage/Resubscribe/Fix in Google Play (never Add time or Cancel on Android);
  SubscriptionProvider hands over unacknowledged purchases at sign-in and on every foreground.
  The Hymns screen reads `web-site/hymns/pack.json` (built by `tools/blog/lib/hymn-pack.mjs`, version in `pack-version.json`, checked by `check.mjs`).
  Data saver (default off, `lib/dataSaver`/`dataPolicy`): 32 kbps AAC uploads (`recordingPreset`, measured), no avatars/artwork, slower polls, hymn updates only on tap.
  Every practice take is that 32 kbps AAC whatever the switch (`PRACTICE_PROFILE`: the same marks as 128 kbps at a third of
  the upload, the wait before a mark on a slow connection); claps (rhythm, `useModeTake({ claps: true })`) keep the standard rate.
  Phone data use: every Record-screen take is 32 kbps AAC, data saver or not (`STANDARD_PROFILE`; claps keep 128, `CLAPS_PROFILE`); a take under 2 s is thrown away unsent; a file over 25 MB is refused before upload (`lib/importFile` `tooLarge`, HTTP 413 = `PAYLOAD_TOO_LARGE`, a refusal).
  Reads are gated (`lib/freshness`): the library list 45 s, shared by Home and the Library (`loadLibraryList`, `force` on a pull; stale on sheet events, `libraryChanged`, a finished take or job), Home's practice progress 60 s (stale after a marked take), the membership 3 min on foreground with `billing/confirm` only while this phone holds a pending checkout. App events batch over 25 s (`SEND_AFTER_MS`); the outbox reads an unwatched job at 30/60/120 s (`jobReadDue`); Home's support bubble asks for the thread only on a phone that has chatted (`nf.support.seen`).
  The Library lists unsaved results first under "Not saved yet" (`libraryMonths.withUnsavedFirst`); Home's day of recent rows is unchanged. Record has a "Sheet music" entry (gallery photo via expo-image-picker at quality 0.8, or a PDF; never the camera).
  "How did you hear about us?" rises only after a result is closed, never over a sheet (`components/Sheet` `isSheetShowing`), and a Skip is kept (`nf.heardAbout.skipped`, `lib/heardAbout`). A YouTube refusal offers Record or upload (`youTubeRefusedTip`), never a screen recording.
  AdMob mediation is built but off (owner's call, 21 Nov 2026: not in this store build): turning it on is adding
  `./plugins/withAdMediation` to app.json's plugins and the Mintegral repository and keep rules back to expo-build-properties
  (as #431 had them), then a store build. `plugins/withAdMediation.js` (a store build): Meta Audience Network, AppLovin, Unity Ads and Mintegral
  adapters, each pinned to the newest version Google built against the Google Mobile Ads SDK react-native-google-mobile-ads
  ships (25.4.0 for 17.0.0, its `sdkVersions.android`; a newer adapter pulls a newer play-services-ads in under the library,
  so raise them with it); Mintegral's SDK from its own repository and its keep rules in expo-build-properties. A network is
  called only once it is in a mediation group in the AdMob console; the adapters are `runtimeOnly` (as `implementation` they
  put play-services-ads, Kotlin 2.3 metadata, on :app's Kotlin 2.1 compile path, which refused it). An OTA for a store build
  made before the in-app update (74 and earlier): `mobile-ota.yml` `without_mediation` runs `scripts/ota-without-mediation.mjs` (the plugin and the Mintegral
  settings out of app.json, lib/appUpdate's require of expo-in-app-updates stubbed, the package uninstalled: that build's
  runtime; `without_ads` does it too).
  An OTA for the store build made before ads (#357): `mobile-ota.yml` `without_ads` runs `scripts/ota-without-ads.mjs` (the app.json plugin back to `./plugins/withRemoveAdId`, restored from `scripts/before-ads`, the AdMob package uninstalled, `lib/ads` without its require), which gives that build's runtime; pass it with that build's `build_run_id`.
  **Listen from anywhere** (Android, boards r-listen; `modules/notefusion-listen`, beside "Find the key"): a take recorded
  over any other app and sent as a Record-screen take. Three ways in: the floating button (`OverlayUi`, plain Android
  views in `TYPE_APPLICATION_OVERLAY` windows, docked half off an edge, dragged, hidden on the ×; tapped it is the pill
  with the REC dot, the clock, the account's line and a ring on the level), the quiet notification's Listen, and the
  Listen tile (`ListenTakeTileService`, tapped again = stop and send). `ListenOverlayService` is the foreground service
  (`specialUse` while it waits, `microphone` for the take: Play needs the specialUse declaration; no `mediaProjection` or
  `mediaPlayback`, both in `app.json`'s `blockedPermissions`);
  `TakeRecorder` writes AAC at 22,050 Hz mono, 128 or data saver's 32 kbps, from the microphone only, as Shazam listens,
  on Android's `VOICE_RECOGNITION` source (noise suppression and auto gain required off; MIC's push held notes down, as do
  Find the key and the Record screen's `audioSource`)
  (`ListenPrefs.source` is always the room: "This phone's sound" asked Android's screen-sharing consent at every take,
  ended with the sharing and recorded silence from apps that block capture, YouTube among them; JS `microphoneOnly`
  moves an older setting back once). Android 14+ starts a microphone service only from
  the front: the notification action is its own exemption, the overlay counts while the button is on screen, and the
  tile and the consent go through `ListenTakeActivity`, a translucent activity in front for the moment the recording
  starts (the button's fallback too). Stop (or the cap: 1:00 for the week's free one, 15:00 for Pro, a trial or a bought one, `listenAnywhere.ts`; under 3 s is not
  sent) hands the file to `ListenTakeHeadlessService` → `AppRegistry.registerHeadlessTask` (index.ts) →
  `lib/listenAnywhereBridge.listenTakeTask`: `bindOutbox` the cached account, `enqueueTake` as a melody take, `sendTakeNow`;
  the ready push is unchanged; a file the task never got is swept in at sign-in (`drainPendingTakes`, files older
  than 15 min), and a take Android stopped mid-way (the service destroyed) is kept as `kept-…` and swept in at once. The allowance the overlay shows (`ListenPrefs`, written by `SubscriptionProvider` through
  `syncListenAllowance`: the pill's "Free: 1 of 1 left this week · up to 1:00", the "none left" card whose Buy one song
  opens `notefusion://upgrade`) fails open until the server has answered; the server still decides. Settings › Listen
  from anywhere (Android only): Floating button (a setup sheet, `ListenAnywhereSheet`: microphone, notifications,
  "Display over other apps" on Android's own page, in order, the one button naming the next), Listen in notifications,
  Quick Settings tile (Add), Listen for. Native code: a store build, not an OTA.
  Find the key with the app closed: the widget's main area, the Find the key tile (tap again = stop, active while listening,
  its line the key) and the Listen notice's "Find the key" action open `KeyListenActivity` (translucent, out of Recents, its
  own task; no microphone permission → the Listen screen; a take on the microphone → a toast), which starts
  `KeyListenerService` from the front and leaves. The service runs `KeyDetector.kt` on every buffer, a port of
  `lib/keyDetect.ts` held to the same vectors (`src/lib/__fixtures__/keyDetect.json`, recipes `keyDetect.vectors.ts`;
  `KEY_FIXTURES_WRITE=1 node --test src/lib/keyDetect.test.ts` rewrites them, `KeyDetectorTest.kt` checks the port: change
  both together), so a shortcut's session needs no JS: it writes the notification ("Doh is G · G major"), widget and tile
  itself (`ShortcutState.liveKey`; at most once a second, on a change; JS's `updateNotification`/`setLastKey` ignored
  meanwhile), outlives the app swiped away and the JS module, and stops by itself after 2 minutes or 30 s heard nothing
  (`SHORTCUT_LIMIT_MS`/`SHORTCUT_QUIET_MS`), leaving the last key and a quiet note in the shade. The Listen screen's own Start
  session is JS's as before (stopped with the screen, the app swiped away or the module going); opening the screen on a
  shortcut's session takes it over (`start` while running, `adopt`). Native: a store build.
  The floating button and the Listen notification are Pro's (`ListenPrefs.proActive`: the allowance known and Pro, a
  choir seat included; Settings shows them as Pro rows opening Upgrade; the switches keep their place through a lapse);
  the tile is everyone's. Nothing runs to wait: the notification alone is a plain swipeable one (`ListenNotice`, its
  Hide and swipe-away to `ListenNoticeReceiver`; swiped, it is back when the app next opens), and the service runs only
  for the button on screen, a take, or a take on its way to JS (then on the `listen_button` MIN channel unless the notice
  rides on it). During a take the notification's clock is the system chronometer; the tile and stored clock move every
  5 s. A take that runs on: "Still listening" at 2:00 and "One minute left" before the cap (`listen_reminders`, heads-up,
  Stop & send / Cancel); nothing above −52 dBFS in the first minute ends it unsent, 45 s quiet after 10 s heard ends it
  sent, the cap ends it sent, and under 2 s heard is never sent (`TakeRecorder.Listener.onQuiet`); a take that ended by itself
  leaves a note in the shade. "Listen for" (`ListenPrefs.kind`: Singing = melody, Instrument = poly, Chords; Settings'
  row, the pill's chip and the take notification's "For: …" step through them; the kind rides in the take's file name
  for a swept take) is what a take is sent as; a Singing take also carries `noVoiceAsChords`, so the worker reads one
  whose separated stem holds no voice as chords (`queue._separate_and_transcribe`, `no_voice_as_chords`, on the mixture
  only; `result.read_as_chords`, never offered a hymn). Every step is logged on the phone (`ListenPrefs.logEvent`, `listen_*` names, flat
  `key=value` details, at most 300 kept) and sent by `lib/appEvents` (with Settings' own `listen_setting`/`listen_pro_lock`
  and `listen_take_queued`, which names the job) to `POST /api/app/events` (signed in, `AppEvent` rows, 50 a call,
  purged with the website's events and with the account); the console's Listen anywhere page (`/listen`,
  `GET /api/admin/analytics/listen`, `GetListenAnalyticsQuery`) reads takes by way in and source, what they became,
  endings, reminders, refusals, settings as last left and Pro-lock taps with the upgrades that followed.
  **Phone admin** (`screens/admin`, `components/admin`, boards f-admin): Profile › Admin (row and route for an Admin only;
  every admin endpoint re-reads the role from the database) is its own section with its own bar, Overview · Payments
  (Webhooks and Ledger as tabs, a payment's sheet, "Needs a look" + Reconcile) · Users (an account and its actions) ·
  Health (the Push panel, `SystemHealthDto.Push`) · More (Growth, Feature flags, Payment alerts; every other row opens
  `admin.notefusion.studio/<path>`, whose `/payments` and `/payments/{id}` are the same Payments). Admin palette
  `adminDark`/`adminLight`; red only as a status pill or a destructive word. The lock (pure `lib/adminLock`,
  `lib/adminLockRuntime`): expo-local-authentication (biometrics or the phone's PIN; a phone with no screen lock types the
  account password, `POST /api/admin/lock/password`) on the way in, again after an hour away or idle or a sign-out, and again
  before Suspend, End subscription, Revoke Pro, Change role or any flag change; expo-screen-capture keeps Admin out of
  screenshots and Recents; what Admin reads stays in memory (`lib/adminCache`) and is dropped when it locks.
  **Payment alerts**: `PaymentFulfillment` stages an `AdminPaymentAlert` (unique per payment) beside the ledger credit;
  `PaymentAlertWorker` (rung as the claim is saved, else a 60 s sweep) claims before it sends (at most once; a recorded failure is retried up to 3 tries) and
  pushes Admin phones only (`AdminAlertDevices`: role and active re-read, `DeviceToken.PaymentAlerts`, a token no other
  account holds) at high priority with an hour's TTL, category `payment` (View · Mute 1 hour). One payment is
  `PaymentPushCopy.Single` ("₦7,500 · Pro Monthly" / "Ada Obi just paid. Pro until Wed 18 Nov.", title ≤ 40, line ≤ 90,
  amounts in the currency paid and never added, no pronouns); several in one run are one summary. `data.screen`
  `AdminPayment` + `paymentId`, which `lib/navTargets` resolves for admins only. Per phone (`/api/admin/alerts/device`,
  `…/device/mute`, `…/test`; More › Payment alerts): sound chime / phone / none, vibrate, quiet 22–07 on
  `users.TimeZone` (off by default), names left out ("Tap to see who paid."), problems. An Android channel's sound is
  fixed, so each choice is its own channel (`payments-v1` for the chime with vibration, else
  `payments-v1-{sound}[-still]`; quiet hours and Mute use `payments-v1-none-still`; code with the keep plugin makes
  `payments-v2…` and says so (`channels: 2` on its PUT, `DeviceToken.PaymentChannelVersion`, never the build number): release
  builds' resource shrinker had stripped the chime, so v1 channels were made with the phone's sound for good, and
  `plugins/withKeepPaymentSound` now writes `res/raw/keep.xml`; problems
  `payment-problems`, `NotifyAdminsOfPaymentIssuesCommand`); the chime is `assets/sounds/payment.wav` (expo-notifications
  `sounds`: a store build).

- **`web-site/` and `web-admin/` on Cloudflare** (docs/DEPLOYMENT.md §7): static files served as Workers static assets
  (`wrangler.jsonc` each; no Worker code, so no request is metered), deployed by `deploy-web.yml`/`deploy-admin.yml` with
  `wrangler deploy`. The site's headers are `web-site/_headers`; the console is Next's static export (`output: "export"`),
  its `/users|blog|sessions|payments/[id]` pages built once for the id `_` and served for every id by the generated
  `out/_redirects`, reading the id from the address (`hooks/usePathId`). Moved from Vercel on 29 Oct 2026.

- **`ops/backup/` — backups** (`docs/BACKUP_AND_MIGRATION.md`): the compose `backup` service (pinned image on the db's
  own postgres:16-alpine) puts encrypted copies in a bucket of their own: restic (`pg_dump` every 6 h with a row-count
  manifest, read back and SHA-checked; photos, JWT key, Caddyfile daily) and WAL-G (daily base + WAL from the db's
  `wal-spool`, ~1 min PITR). It writes `backup_runs` via the INSERT-only `notefusion_backup` role → System Health card +
  `BackupAlertWorker`; `backup-restore-drill.yml` restores weekly. `Maintenance__ReadOnly` 503s every write for a move.
  The API connects as `notefusion_app` (`ops/db/app-role.sql`: owns the app's tables so migrations run, no superuser,
  password derived from the database's), which every deploy sets up and hands every table to; if that fails, that deploy
  keeps the superuser rather than start an API that cannot connect.

- **Railway** (docs/RAILWAY.md): the backend's home (Hobby), moved from EC2 blue-green. EC2's workflows (`deploy.yml`,
  `check-ec2.yml`, `resize-ec2.yml`) and the move's `railway-move.yml` were retired on 5 Dec 2026 and are in the git
  history. Services carry random names, known to the workflows by id only. Railway builds each from source:
  `railway-deploy.yml` uploads what changed on a push to main (`.railwayignore` trims the API's; `ops/railway/railway.py`
  drives Railway's API). The backup service still runs a one-off restore when `NF_TASK` is set
  (`nf-backup-railway-task`, so the database is never public). Railway's edge adds its own
  `X-Forwarded-For` hop, so both `TrustedProxyHops` are 2 there; the JWT key and YouTube cookies are variables'
  text (`NF_YTDLP_COOKIES`). Backups there are logical dumps only (`BACKUP_PHYSICAL=off`: no minute-level PITR).
  Settings live in GitHub's secrets and variables: `ops/env/api.map`/`worker.map` name the GitHub source of each, and
  `ops/env/sync.py` copies a set one that differs onto Railway on every `railway-deploy.yml` run (never a blank one, never
  a delete, names only in the log; the server's own wiring is never in a map), writing only while the variable
  `SETTINGS_FROM_GITHUB` is `true`; services `settings` copies and restarts without a build (docs/RAILWAY.md "Settings").

> The old native `.NET 10 for Android` head was retired in the pivot; there is no
> `NoteFusion.App` project. Don't reintroduce Android-native or MAUI code.

## Rules that still hold

- **Commits are the owner's alone.** Every commit is authored as `Gbohunmi Francis <120693899+Gbohunmifrancis@users.noreply.github.com>`
  (set `git config user.name`/`user.email` before the first commit of a session) and carries no `Co-Authored-By`,
  `Claude-Session` or other AI trailer, whatever a tool or harness suggests; PRs are squash-merged with a written message
  so no other author reaches `main`. No AI assistant is ever to appear among the repository's contributors.
- Clean architecture: dependencies point inward; only `NoteFusion.Api` composes the app.
  Feature folders inside Application, `DependencyInjection.cs` per layer, `Result`/`Error`
  for expected failures, `Guard` for programmer errors.
- **Solfa engine (`src/NoteFusion.Core/Solfa`) is the product's core IP.** Movable-do: doh
  derives from the key (la-based for minor). Key change = re-label, never re-transcribe (a key
  given at submit is the worker's, which writes the sung pitches in it). The doh header is
  spelled as the key signature spells it ("Doh is Bb", not A#). It follows tonic solfa hymn-book
  conventions: a chromatic is named for where it goes (a semitone up de re fe se le, a semitone
  down ra ma sa la ta, anything else de ma fe se ta), and the unmarked octave starts at the doh at
  or below the tune's middle note (a minor third higher for la-based minor; parts are marked from
  the soprano's doh — the tune as the parts write it, so it reads exactly as the tune does — or the
  melody's when there is no soprano: `SolfaLabels.LabelParts`, choir.js and mobile `partReference`). Every change there needs unit
  tests. The Python worker, mobile `lib/solfa.ts` and web `assets/choir.js` mirror this engine —
  keep them in lock-step (see `server/app/pipeline` and its `_parse_key_override`; the shared
  table is `HymnBookSolfaTests` and its copies in each language's tests).
- While `Pricing__PayPerSong` is off (today; on, the pay per song paragraph below replaces this one and the next), a free
  account's first transcription is a trial (`Common/FreeTrial.Transcriptions` 1): everything Pro has (a link's whole song, an upload
  with the voice isolated, fifteen minutes, the fast lane, MIDI and parts kept), stamped `TranscriptionJob.IsTrial` at submit and
  spent before the week's one or a bought one; ever, per account, inbox and device (none without `X-Device-Id`; a free
  preview made before signing up is never it but the week's free one: `TrialUsage.CountUsedAsync`, and its sheet kept at
  sign-up keeps playback, `SaveTranscriptionCommand` claiming it), and per
  network address (hashed, `TrialAddress`: a 4th account starting one from an address in 30 days starts on the week). Only
  ones that came out well count (`JobCharge.ApplyAsync`): a trial's or the week's job under 30% accuracy (a link: ≤ 50%)
  is free (`LowAccuracyWaivedAtUtc`) 3 times per account, inbox and device, ever; failed ones and a store preview standing
  in never count. Playback and Learn my part are Pro's: a job's and a saved sheet's `proFeatures` (Pro, or `Unlocked`: a
  trial's or bought one, for good, `Transcription.Unlocked`; every sheet made before the trial began, 4 Nov 2026, was unlocked by its migration) tell the clients (web `playLocked`, phone `lib/playbackLock`) to
  lock them, and `ProGate.For` strips MIDI and parts otherwise; a website visitor's preview is never locked.
  `SubscriptionDto.freeTrialRemaining`/`freeTrialTotal`.
- After it (switch off), a free account gets 1 hummed or recorded transcription a week (`FreeTier`), the sheet alone: plain uploads and mic takes, any mode
  (melody, chords, choir), never a link or an upload with vocal isolation; it is read for its first minute (`FreeTier.UploadSeconds` 60;
  the phone's Record screen and Listen take stop there, `FREE_TAKE_SECONDS`, the web's recorder too, `freeWeekNext`), Pro's,
  a trial's and a bought one's for fifteen, as a linked song. The week turns every Friday 18:00 West Africa
  Time (17:00 UTC, for everyone; `FreeTier.WeekStart`/`NextReset`, the one place for the maths), and a job counts in
  the week it was submitted. Counted per account, per inbox and per device from `TranscriptionJob` rows
  (`TrialUsage`); old rows simply fall out of the window, nothing to migrate. A free one (or the link preview) wants a
  device: a submit with no `X-Device-Id` is refused `TRANS_DEVICE_REQUIRED` unless a bought one pays. The inbox is `users.CanonicalEmail` (`Core/ValueObjects/Mailbox`:
  lowercase, `+tag` dropped, and for gmail/googlemail dots dropped too; non-unique, filled at startup for old
  rows): every account on one inbox, like every account on one phone, shares the trial, the week's free one and the one
  link preview (still once ever) — never bought ones. Aliases still sign up and sign in; they just find the free ones gone. Password
  sign-up refuses throwaway-inbox domains (`AUTH_DISPOSABLE_EMAIL`, list in
  `Application/Auth/Services/disposable_email_domains.txt`); Google sign-in and existing accounts are untouched.
  A job is charged when it finishes, and a job still running holds its
  place (on the account, the inbox and the device) until it settles, so starting several at once cannot pass the gate.
  The completion sweep (`TranscriptionCompletionWorker`, every 5 min) closes uncharged a job the worker answers
  404 for (lost in a restart), one with no answer past `TrialUsage.RunningFor`, and one the worker still reports
  queued/running past `TrialUsage.HeldFor` (hours: a busy queue is not a lost job, and closing it early made its
  result free), and then emails a failed job's
  owner tips at most once a week (`EmailFailedTranscriptionTipsCommand`). Every metered submit (uploads,
  links, previews, the free harmony) runs count → worker submit → job row under a per-subject lock
  (`IQuotaGate`: `user:{id}` plus `device:` and `mailbox:` for a free account, or `device:`/`ip:` for previews); the in-process one assumes a single API
  instance — scaling out needs a Postgres advisory lock instead. The allowance is the week's 3 plus every transcription
  bought one at a time (the one-song purchase, a `BillingInterval.Single` plan): fulfilment writes a
  `LedgerEntryReason.TranscriptionPurchase` ledger credit and nothing else (no subscription), the unique
  (transaction, reason) index makes it once per payment, and `TrialUsage.ReadAsync` counts those rows into the
  allowance (`TrialAllowance`: two pools, the trial and the week's free one per account, inbox and device, the bought ones per account
  only, so another account on the same phone never uses up a purchase; never expires, spent like a free one, a
  failed job costs nothing). A submit spends a free one while any is left, then a bought one, and marks the job
  `TranscriptionJob.PaidByCredit`. A bought transcription covers anything a free one does and is the only thing that
  pays for a song on a free account: an upload with isolation (else `BILLING_SONG_NOT_FREE`) or a whole linked song
  (up to Pro's fifteen minutes, normal lane, charged to the trial ledger and never as the one free preview). The refusal
  says when in the account's own time zone ("back on Friday at 1pm"; "Friday at 17:00 UTC" when none is known,
  `FreeTier.ResetWhen`), never in West Africa Time; `SubscriptionDto` carries `freeTranscriptionsRemaining`/
  `freeTranscriptionsPerWeek`/`freeResetsAtUtc` (clients show it in local time: `web-site/assets/freeweek.js`,
  mobile `lib/freeWeek.ts`) beside `boughtTranscriptionsRemaining`/`boughtTranscriptionsTotal`, and keeps
  `trialGenerations*` (week's free + bought) for shipped apps. `public-plans` carries the region's one-song `single` and its choir plans (`choir`: the home page's choir line prices them, and `/app?upgrade=choir` opens them; a sign-up from a plan is told which, at what price, and what opens next).
- Pay per song (`Pricing__PayPerSong`, `PricingSettings`, `Common/PayPerSong`; deploy variable `PRICING_PAY_PER_SONG`,
  `ops/env/api.map`, off until the owner sets it `true`, and `false` turns it back off): no trial and no week's free one.
  Every take a free account sends (upload, mic take, link, page) is read whole, up to `SongCredits.ProMaxSeconds` (900 s),
  and stamped at submit with `TranscriptionJob.Access` (`SongAccess`: `Whole` for Pro, a choir seat or a gift running;
  `FreePart` for the month's free take, one a calendar month in UTC, `FreeTier.MonthStart`/`NextMonth`, counted per
  account, inbox and device and never accruing, `TrialUsage.ReadFreeTakeAsync`; `Locked` past it, at most
  `PayPerSong.LockedPerDay` 3 in a rolling 24 h, `BILLING_LOCKED_TAKES_LIMIT` past that, in the worker's `locked` lane
  after `normal` and before `preview`); a job made before the switch (`Legacy`) keeps the old rules for good, whichever
  way the switch stands later. The worker cuts the free part itself (`app/pipeline/free_part.py`, `free_part_seconds`,
  `PayPerSong.FreeSeconds` 30; kept as `FreePartJson`), and `Transcriptions/SongView` is the one gate every route that
  hands out notes reads through (the job's GET and push, the library, share and folder links, the choir, Notes' tools,
  WhatsApp, the backing): what is not paid for never leaves the server, and a FreePart or Locked song with no cut shows
  none. Job and sheet DTOs carry `access` (`SongAccessDto`: `state` whole|freePart|locked|rough|legacy, `freeSeconds`,
  `hiddenSeconds`, `playbackOpen`, and to the owner `extrasOpen`/`trimAvailable`); `proFeatures` stays for shipped apps.
  A rough take (under the accuracy floor, `FreeTrial.TooUnsure`, its 3 passes) is shown whole, uncharged, with no
  playback, parts or backing. Unlock this song (`POST /api/transcriptions/jobs/{jobId}/unlock`, `UnlockSongCommand`,
  `SongUnlock`) spends a song credit (`TrialUsage.CountSongCreditsAsync`, `SongCreditBalance`: bought per account, never
  expiring; spent only with a result or while held running) and makes the job and its sheet whole, with the four
  parts (`harmonise` with `jobId`), the rehearsal kit, backing, MIDI and MusicXML and one Trim (`trimOfJobId`,
  `TrimOfJobId`/`TrimUsedAtUtc`); refusals `BILLING_NO_SONG_CREDITS`, `SONG_NOT_LOCKED`, `TRANS_JOB_NOT_DONE`,
  `TRANS_PREVIEW_NOT_UNLOCKABLE` (a store preview standing in); edits of a cut sheet `SONG_LOCKED`. A checkout may name
  the job (`InitiateCheckoutCommand.UnlockJobId`, wire `unlockJobId`) and its fulfilment unlocks it in the same save. A paid
  unlock of a read under the floor stamps it rough and its credit comes back. Credits are a `BillingInterval.Single`
  plan's `Plan.Songs` (`PlanDto.songs`): one song `one_song_usd` $1.99 and `one_song_ngn_v3` ₦1,500, five songs
  `songs_5_usd` $7.99 and `songs_5_ngn` ₦6,000, the pack listed only to a client asking `GET /api/billing/plans/single?packs=true`
  (web only; the phone's Play path sells no pack), and these sell only while the switch is on (switch off, `one_song_ngn_v2`
  ₦3,000 as today); a refund takes back that purchase's unspent songs, newest purchase spent first. `SubscriptionDto` adds
  `payPerSong`, `freeTakeAvailable`, `freeTakeResetsAtUtc`, `freeTakeSeconds`, `songCredits`, `lockedTakesLeftToday`.
  Clients: web `assets/song-access.js` (`#r-unlock`), phone `lib/songAccess.ts` + `components/result/UnlockBar`; the month's free take
  comes with its four parts to read, never to hear (`HarmoniseSheetCommand` writes them under the job's own free part, `jobId`,
  spending no free harmony; not kept, as a cut sheet keeps no parts; web `partsToRead`/`freeTakeParts`, phone `partsToRead`:
  no part in any player, Learn my part, Sing it back and the kit on Unlock this song); every
  player on a free part or rough sheet plays at most `freeSeconds`; the web plays a free part with no ad (`playsFree`, owner's
  call 8 Dec 2026: the web shows no ads), the phone after one. Words: Home's tip becomes the month's
  (`month:yyyyMM`, the same push moment `TipPush.Week`), the founder's note after the free take, support's and the Advisor's
  facts speak of the month's free take and song credits (`PricingSettings` passed to each; `AccountPrices` the account's
  own prices), never the trial or the week; the privacy policy, terms §2, §6 and §8 and docs/STORE_LISTING.md say both.
- Pro in sight for a free account (board t-pro-nudge), never blocking or covering anything: a Go Pro pill (blue, Pro's gold
  crown) in the web app's header and in every phone tab header but Home's (`components/GoProPill` in `TabHeader`), Go Pro
  with the month's price under the web sidebar's allowance, one slim Pro card above the web studio and under the phone
  Home's ways in ("Hear every sheet played", the region's monthly price, See Pro; × away for three days per browser or
  phone, `nf.web.proCard.hiddenUntil` / `nf.proCard.hiddenUntil`; a seasonal offer's strip has its place on the web), and
  on a locked sheet one line under the actions ("Hear this sheet played and learn your part with Pro"). Pure rules and
  words in mobile `lib/proNudge.ts` (tested), the price from `lib/useProOffer` (plans read once a session); web
  `app.js` `renderProNudges`. Pro members, guests and an account not yet read see none of it. Counted: web "Go Pro"
  (header, sidebar, home card) and "Pro card: hid"; phone `go_pro_tap`, `pro_card_tap`, `pro_card_hide`, `pro_line_tap`.
- Fixing notes by hand is Pro's (`ProStatus`, a membership; a trial's or bought sheet is not enough; under pay per song a
  sheet whose `Access` is `Whole`, unlocked with a credit or made while Pro, may be fixed too): a tapped note, Edit notes,
  Fix a note in words and its Undo, and applying a change Notes offered, web and phone. The server refuses a free account
  403 `PRO_REQUIRED_FIX_NOTES` ("Fixing notes is part of Pro…") on `PUT /api/library/{id}/notes` and on a Save carrying a fix
  (`Library/NoteFixing.MayWriteAsync`), unless the notes are a version the job's banked result offered (as heard, a
  `keyAlternatives` doh, the `hymnMatch` score) or the sheet's own, each up to a whole-semitone shift (a transposition): so
  the doh question (the phone saves it through the notes route), the hymnbook version, Transpose, key, tempo, meter, lyrics,
  folder and share stay free; a sheet with no banked result is not refused. Clients: web `TOOL_LOCKS["fix-section"]` (a
  visitor's preview too) and the lock on its tile; phone `requireFixPro` in ResultScreen; Notes' card says "Applying a change
  to the notes is part of Pro" with See Pro in Apply's place (web `assistant-view.js`, phone `AssistantScreen`).
  The weak-result card (pure web `assets/weak-result.js` ↔ mobile `lib/weakResult.ts`, same tests; web `#r-weak`, phone
  `components/result/WeakResultCard`): a signed-in account's sheet under the clear line (0.75, `confidence.js`/`CONFIDENCE`),
  never a guest's preview, the example, a hymn or a choir's sheet, in the plain note's place: what in the recording held it
  back, named for the input (mic take, upload, a song's mix, a link, the store's preview, an instrument over a band, a choir,
  chords, a photo or PDF, else "the recording"; the client passes what it sent: web `current.input/mode`, phone Result params
  `input`/`mode`), then "Fix it with Pro" (free) or Fix a note (Pro), a Trim slot (web `#weak-trim`, phone `onTrim`; never for
  a page) and three tips. Counted web "Weak result: shown|Pro tapped|tips|Fix a note", phone `weak_result_shown|pro_tap|
  tips_tap|fix_tap`, `fix_note_pro_lock|pro_tap`.
- Banner ads, phone only (AdMob; `Application/Ads/AppAds`): the server decides, `SubscriptionDto.showAds` + `adBannerUnitId`,
  true for every free account after its trial (`FreeTrial`; while `Pricing__PayPerSong` is on the trial reads as spent for
  everyone) while no membership runs (a past song buyer or lapsed member
  is free; Pro, a choir seat or a gift running is not), not an admin (a team or test account sees them: it is only left out of the numbers), while `Ads__Enabled` and a banner
  unit (`Ads__AndroidBannerUnitId`) are set; the phone shows nothing it was not told to, nor before billing answers. The
  test ended 14 Nov 2026: the half (`AppAds.InTestGroup`, `Ads__SharePercent`) no longer decides, and Growth's Ads test
  (`AdsTestReport`) reads its history (trial spent, active 7 days, paid, Pro, banners from the phone's `ad_impression`).
  The phone (react-native-google-mobile-ads, App ID in `app.json`'s plugin, AD_ID kept; a store build): `lib/ads` loads it
  lazily, asks Google's consent message (UMP) where the law wants one, then starts the SDK; pure `lib/adRules` decides.
  Banners sit in strips of their own, never over content, never with Data saver on: under a running job
  (`components/ads/JobBanner`: Record's job card and the link card; never while uploading, a guest's preview or a job
  wanting Try again), a full-width strip just above the tab bar on Home, Library and Hymns (`components/ads/StripBanner`,
  `adRules.stripBannerUnit`; its height in `lib/stripBannerRoom`, which those lists, the Library's selection bar and Home's
  support bubble add, so it covers nothing) and under the player on a hymn opened from the Hymns tab, never a person's own
  sheet (`hymnBannerUnit`, the dock, Save and the sheet's end lifted by it); both strips carry a quiet "Remove ads with Pro"
  line over the ad that opens Upgrade (`remove_ads_tap`); the tab strip is a plain banner, never the collapsible one
  (`StripBanner`'s `collapsible`, unused since 26 Nov 2026: it opened over most of Home's screen). A native ad is one of a
  list's rows (`components/ads/NativeAdRow`, `Ads__AndroidNativeUnitId` → `SubscriptionDto.adNativeUnitId`, no fallback;
  `adRules.nativeAdUnit`/`nativeAdAfter`): under the Library's third sheet and above the Hymns tab's A to Z (in the header
  the list measures, so the letter rail holds), never while searching, picking or on Data saver, marked "Ad" with its
  button in the secondary style; impressions say `native`; admins see theirs in Profile › Admin › More ›
  Ad check (`GET /api/admin/ads/check[?email=]`: the server's settings, the ads phones reported, and why an account is or
  is not shown them). A locked sheet's dock offers
  "Watch an ad to play it" (a rewarded ad, `SubscriptionDto.adRewardedUnitId` beside `showAds` only,
  `Ads__AndroidRewardedUnitId`). Only AdMob's signed server-side verification callback unlocks (`GET /api/ads/admob/reward`,
  `Ads/RewardedAds`: ECDSA over the query under Google's `verifier-keys.json`, `OutboundResilience.AdMobKeys`, our two
  units only; `RewardedAdGrant` unique per transaction, a row kept granted or not): the account's own job
  (`TranscriptionJob.RewardUnlockedAtUtc`, so `Unlocked`) and its sheet (`Transcription.Unlock`), for good; the phone
  re-reads the sheet or job until `proFeatures` says so. Under pay per song an ad on a `FreePart` (or rough) job stamps
  only `PlaybackOpen`, playback of its free `freeSeconds`, never the rest, and a `Locked` one grants nothing (the clients
  offer none there). A PDF download, a hymn's or a transcription's, is after the same
  rewarded ad for an account shown ads (`adRules.pdfAdUnit`, the Result's "Download PDF · watch an ad"; `customData` `pdf`,
  for which the server grants nothing and keeps the row, as the phone makes the PDF itself): watched to its end the PDF
  follows, closed early it does not, and when no ad could be shown it downloads all the same (`pdfAfterAd`); the web's
  PDF is as before (the web app shows no ads). Practice's rewarded unit (`Ads__AndroidPracticeRewardedUnitId`,
  `SubscriptionDto.adPracticeUnitId` beside `showAds` only) names its reward in `customData`: `hearts` (a heart back, only
  while one is missing; at five the row is kept ungranted) or `xp:<sessionId>` (the singer's own take of a drill-XP kind
  marked 80+, once a take: its base XP again as `PracticeFact.BonusXp`, filled by `PracticeRecorder.FactsAsync` from the
  grant and added outside the daily cap in `PracticeMath.XpByDay`, so level, quests and the choir league count it), or
  `fast` (the fast-lane ad, "Watch an ad · fast lane", phone only: Record's ready screen before a take is begun, as a mic
  take goes the moment it stops, and under the link card's Transcribe, which then sends; never granted to Pro, a choir seat
  included; its own unit `Ads__AndroidFastLaneRewardedUnitId` (`adFastLaneUnitId`, else the practice unit),
  `SubscriptionDto.fastLaneAdsLeft` beside it only; a build without AdMob, `lib/ads` `adsInstalled`, offers no rewarded ad): the account's next upload, mic take or
  linked song sent within 10 minutes goes in the fast lane once (`FastLaneAds`, read under the submit's quota-gate lease,
  `RewardedAdGrant.UsedAtUtc` stamped in the job's own save; a repeat by `Idempotency-Key` spends none; previews and the
  studio never), the job card saying "Fast lane" on the phone's word. The rewarded interstitial
  (`Ads__AndroidRewardedInterstitialUnitId` → `SubscriptionDto.adRewardedInterstitialUnitId`, beside `showAds` only; the same
  signed callback) is only ever shown after its intro (`components/ads/AdIntro`: the prize named, "Ad starts in 5", Skip):
  Practice's break (`lib/useBreakAd`, `adRules.breakPrize`: on Continue after a marked take, at most once in 3 marked takes,
  a heart back while one is missing, else that take's XP doubled when marked 80+ and not doubled by its own button), and a
  free job waiting behind another on Record (`lib/useLaneAd`, `adRules.laneOfferDue`: after 4 s in line, once a job;
  `customData` `lane:<jobId>`, granted only for the account's own unsettled job when the worker moved it,
  `POST /v1/jobs/{id}/promote` → `JobQueue.promote`, which puts it in the Pro lane keeping its order among the Pro jobs; a
  job the journal hands back after a restart returns in its own lane). The two fast lanes share one cap
  (`RewardedAds.IsFastLane`, `FastLaneAds.LeftAsync`). Caps are per kind, granted rows in a rolling 24 h:
  5 unlocks (`job:`/`sheet:`, `RewardedAds.PerDay`), 10 hearts, 5 double XP (`PracticeRules`), 3 fast lanes
  (`RewardedAds.FastLaneAdsPerDay`). Never ads on a person's own sheet, while the microphone records (`lib/micLive`: every
  recorder registers, `useRecorderWatched`, and Find the key counts; `watchRewardedAd` asks before loading and before
  showing and answers `blocked`; Record and the link card hold recording and picking while the fast-lane ad loads or
  shows), or as an interstitial or app-open ad.
- Trim is Pro's (`Transcriptions/TrimWindow`; under pay per song a song unlocked with a credit gets one Trim of its own,
  `trimOfJobId`, `access.trimAvailable`): an upload's or a mic take's clean part transcribed again as a new job
  (its own `Idempotency-Key`, charged as its kind is): `POST /api/transcriptions` takes `startSeconds`/`endSeconds` (more
  than 2 s apart, at most 15:00; a free account `PRO_REQUIRED_TRIM` 403, a page or score `TRANS_INVALID_TRIM`), passed on
  as the worker's `start_seconds`/`end_seconds` (`routes._trim_window`, ffmpeg `-ss` before the input under
  `INPUT_GUARD`, never `truncated`). The server keeps no audio, so the device sends its own copy: web keeps the newest 4
  uploads/takes of the tab in memory (app.js `keepForTrim`; `assets/trim.js` draws the waveform by `decodeAudioData`),
  the phone keeps a done take's audio 24 h by job id (`lib/trimStore`, fed by `lib/outbox`, swept on bind, gone at
  sign-out) for `components/result/TrimSheet` (`RangePicker`, `useJobPolling`); gone, it says so and offers record or
  upload. Pure rules `assets/trim-window.js` ↔ `lib/trimWindow.ts` (same tests). Ways in: web Trim recording tile
  (`TOOL_LOCKS`, `window.NfTrim.open()`), phone Result › More (`openTrim({ jobId })`); a link has its section picker.
- Song credits (20 a month on Pro) are spent on completion by linked songs and by uploads with
  vocal isolation (`TranscriptionJobKind.Song`); hummed tunes cost nothing. A failed job costs nothing, and neither
  does a link whose song YouTube refused, where the store's 30-second preview stood in (`source.preview`): no song
  credit, bought transcription or free link preview (`JobCharge`, the one charge rule both finish paths use;
  `StandInChargeRefund` handed back those charged before, at startup). The clients re-read the count after a failure. A song still running holds its
  credit in the gate and in the displayed count (`SongCredits.CountHeldThisMonthAsync`), and an account may
  have at most 3 running at once (`SongCredits.ProMaxSongsInProgress`). Pro clients show the
  membership (plan name, period, credits) wherever a free account would see prices.
- The choir plan (`choir_*` codes, `Plan.ChoirSeats` = 25; same two sets as Pro) is a
  director's purchase: `PaymentFulfillment` opens or stacks the director's `Choir` (its own period and
  `Version`, never their `Subscription`, so no time converts between the two). While it runs, the director and
  every `ChoirMember` (one choir per account, unique index; 25 seats; join with a revocable 8-character invite
  code, `POST /api/choirs/join`) are Pro through `ProStatus` — the one place every Pro check reads. Songs: the
  account's own Pro allowance first, then the choir's pool of `SongCredits.ChoirMonthlyPool` (60) a month, held
  like the own count (`TranscriptionJob.ChoirId` names the pool); still 3 running per person. A sheet shared
  with the choir (`Transcription.ChoirId`) is read by its members at `GET /api/choirs/mine/sheets[/{id}]`; it
  leaves the library when its owner leaves or is removed. The choir's practice league (`GET /api/choirs/mine/league`, `GetChoirLeagueQuery`): everyone in it, the
  director too, by practice XP since the caller's Monday (`PracticeMath.TotalXp` on the week's rows, ties share a place,
  first names), a card on the web's Practice view and the phone's Practice tab (`ChoirLeagueCard`; pure `leagueRows`/
  `leagueHeadline` in `practice-progress.js` ↔ `lib/practiceProgress.ts`, same tests) for two or more. Choir plans are listed only at
  `GET /api/billing/plans/choir` (shipped apps render every plan in the main list as Pro); the admin overview
  counts a choir as one paid member at its plan price and its singers apart.
- Practice is gamified, transcription is not (`Application/Practice`, numbers in `PracticeRules`): every graded take
  (the free lesson path `POST /api/practice/drills/grade`, with the modes 40 marked takes a day for everyone, `PracticeRules.MarkedTakesPerDay`; a free account spends a heart on a marked take under 50 (`PracticeHearts`: 5, one back every 4 h, none spent in its first 7 days, Pro unlimited; the answer and the progress carry `hearts`, a grade its `sessionId`), and at none left a take is refused `PRACTICE_NO_HEARTS` before it is marked, under the account's lock; the phone (`lib/practiceHearts`, pure `heartsLabel`/`nextHeartIn`/`canTakeMarked` in `lib/practiceProgress`) shows them beside the streak in pink (♥ 4, ∞ on Pro; "Hearts start on …" in Your progress through the first week), never opens the microphone for a marked take at none (`useModeTake({ marked })`, the drill's start), and puts `components/practice/OutOfHearts` (Watch an ad · +1 ♥, Unlimited with Pro, the next heart's clock) in the drill card's and a mode's start's place, and `DoubleXp` ("Watch an ad · double +N XP", N the grade's `doubleXp` = `PracticeRules.DoubleXpFor`, the take's own XP, never `xpGained`; once a take) under a take marked 80+ (`lib/usePracticeAd`: the ad, then progress read until it rises, a toast), and a take that cost one says so with its marks (`HeartLoss`, pure `heartLost`: "−1 ♥︎ · 3 left", faded in); the web
  (`practice-view.js`, lent to `practice-mode-view.js` and `practice-carols.js` as `hearts`) shows the same count, first-week
  line, beat and microphone gate, and at none its out-of-hearts card (Unlimited with Pro, the app's plans, and the next heart's
  clock, read again at 0:00; never an ad), the pure functions mirrored in `assets/practice-progress.js` (same tests); the day's 40 is never shown as a count; Pro `…/transcriptions/grade`) is a server-written
  `PracticeSession` on the singer's day (`X-Time-Zone`, else Lagos); XP, levels, streaks (1 freeze/ISO week), badges are
  read off those rows, never client-reported. Drills: `DrillCatalogue`/`DrillSyllabus`, labelled by the solfa engine: ten
  grades × 5 units drawn from ABRSM, Trinity, Kodály and Curwen (`docs/PRACTICE_CURRICULUM.md`). It is a path, not a drill
  of the day (`PracticePath`, replayed from the session rows; `GET …/drills/next`, `/today` its alias): 80+ moves on, under
  that the drill once more then an easier variant, two 90+ skip a drill, two under 50 step back; unit and grade milestones
  are derived, each once. Mobile `PracticeScreen`.
  Modes beside the path (`Application/Practice/Modes`; Focused lists all seven, Playful warm-up, pitch match, scales,
  intervals and rhythm): warm-up (`GET …/warm-up`, synth guides, never marked) ending in the range finder (`POST …/range`, a
  low or high take → worker `/v1/range`, holds ≥1 s; kept as `users.VoiceRange{Low,High}Midi`, said as notes, solfa on doh C
  and a part by harmony.py's ranges; `GET …/range`), pitch match (8 held notes after their tones, one take, `/v1/grade` with
  `offsetSearchSec` 0.35 so the tones cannot stand in), scales (`ModeCatalogue.Scales`, `PracticeKind.Scale`: 20 scales up
  and back down in five units: major and minor (natural, harmonic, melodic), pentatonic and blues, the church modes sung from
  their own degree (Dorian ray to ray, Hijaz the harmonic minor's me to me), the world's (Hijaz, Japanese in, whole-tone,
  double harmonic, Hungarian minor), each written as the solfa engine labels it in every key it fits, and the maqamat (Rast,
  Bayati on its key signature's lah, Sikah from Rast's third; Focused only, never in Which scale?): tonic solfa has no
  quarter-tone syllables, so a quarter tone is written as the engine's nearest semitone with `↓` (`m↓`, `ModeCatalogue.QuarterFlat`),
  and the exercise carries `cents` per note (-50), played there (web `practice-modes.js` ↔ phone `lib/practiceModes.ts`
  `sungNotes`, same tests) and marked there (`GradeTargetNoteDto.Cents` → the worker's `TargetNote.cents`); Playful 9), intervals (doh then the note, RCM order), harmony (a third above or
  under a played tune), runs (60–100 %: note by note while every note lasts 0.3 s, else `/v1/grade/run`, DTW shape + landing
  note) and rhythm (`/v1/grade/rhythm`: clap onsets, offset + tempo fit, ±70/±140 ms). `GET …/modes/{mode}` lists a mode's
  `ModeCatalogue` exercises (keyed per singer per day; id `mode:code@doh[~speed]`); `POST …/modes/grade` marks a take: a
  `PracticeSession` of the mode's kind, one of the day's marked drills, drill XP, never the path (it reads Drill rows).
  Progress carries `modes`, live per track; `PracticeModes__<Mode>=false` switches one off without an app update.
  Screens (boards c-practice/6a–6d), mirrored: the hub keeps the path card first, streak + level one line, the live
  `modes` as one list (Playful "More ways to play"), the stat cards under "Your progress"; mobile `screens/practice/*`
  (route `PracticeMode`, `lib/useModeTake`, clips from `lib/modeAudio` on `lib/synth`), web `assets/practice-mode-view.js`
  + `practice-modes.css` + `pitch-track.js`, loaded on a mode's first open; pure `lib/practiceModes.ts` ↔
  `assets/practice-modes.js` (same tests). Pitch match: a live needle on the web only (`pitch-track.js`, YIN on the mic,
  the grader's 35/80 cents, reports nothing); phones hold and mark until a store build adds a pitch stream. Harmony plays
  the tune under a take only with headphones on. Wrong notes are grey. The range card's two switches (`PUT /api/practice/range/settings`, `users.PracticeInRange` on, `LearnPartFromRange` off): practice in my range, the path's drills and the modes' exercises placed, among the keys each may be placed in, in those whose notes (moved by whole octaves, as the grader allows) sit in the measured range (`VoiceFit`; a take counts for its drill in any key, `PracticePath.SameDrill`), and Learn my part starting on the range's part (the client writes it as the remembered part, `nf.web.practice.part` / `nf.practice.part`).
  Every marked mode opens on its path (Duolingo-like, web and phone): pure `modePath` (`assets/practice-modes.js` ↔
  `lib/practiceModes.ts`, same tests) makes units of the mode's groups (or runs of four when a group is not a unit), each
  stop an exercise with stars from its best mark (50/80/95), a unit open once the one before is starred or one of its own
  is sung, a locked unit's first stop "Jump here"; a take that stars a unit's last stop plays the music box (web) or a
  toast (phone). Web `practice-mode-view.js` `pathView`, phone `components/practice/ModePath` + `shared` `useModePath`.
  Quick games (board s-practice-fun/s3; `Application/Practice/Games`, phone and web): Which note? (doh then a note,
  tapped on the modulator), Staff to solfa (Playful "Note race": a note on the treble stave, its syllable, 60 s), Name
  that hymn (`HymnOpenings`: 49 well-known hymns' openings cut from the pack by `Cut`, a test checks them against
  `pack.json`) and Which scale? (a Scales mode scale played up and back down, its name picked; `PracticeGames.ScaleLevels`
  bring them in teaching order, past the full set ever quicker; one-off Playful as level 3, Focused as level 7). `GET /api/practice/games/{game}` deals rounds rebuilt from the deal id (`game:p|f:seed`, mulberry32) with
  their answers, so the phone tells a tap at once; `POST …/games/grade` marks the answers against the server's deal, once
  per deal, and records a `PracticeKind.Game` session (`GameXp` 5, +3 at 80; `GamesPerDay` 6 count, the rest are for fun;
  no drill allowance, never the path, never "Spot on"). Mobile `screens/practice/PracticeGameScreen`, pure `lib/practiceGames`;
  web the Practice view's Arcade row, `assets/practice-game-view.js` + `practice-games.css` (on first open), pure
  `assets/practice-games.js` (same tests), the rehearsal piano for sound. The web plays them as the endless arcade: a deal
  at a level (`?level=`, id `game:p|f:seed:L7`, `PracticeGames.StageRounds` a stage) is harder every level with no top —
  Which note? adds notes (the scale, above and below it, fe ta se de ma) then plays them shorter (`noteSeconds`), Staff to
  solfa adds keys to six sharps/flats and ledger lines and gives each note less time (`secondsPerRound`, a note let run out
  sent as ""), Name that hymn more names and less of each opening; the grade says `nextLevel` (up at 80, down under 50,
  never under the track's first: Playful 1, Focused 3), stage after stage until the singer stops; the level and best are kept
  in the browser (`assets/practice-arcade.js`, `nf.arcade.<game>`). The phone plays the same arcade (`lib/practiceArcade.ts`,
  a port with the same tests; `lib/arcadeStore` keeps `nf.arcade.<game>` in AsyncStorage; `PracticeGameScreen` takes
  `nextLevel` stage after stage, a level-up screen when it rises) and falls back to one-off deals against a server that sends no level.
  The game colours (`--gg-*` in practice-view.css: chunky fills on a darker lip in green, blue, orange, cyan and pink, never
  Pro gold, the choir's violet or red) are the web's game and mode screens' (a mode's path of stops, the arcade's levels);
  the web hub itself wears the phone's quiet look (below).
  Daily quests (`DailyQuests`, read off the day's session rows like XP, the same three for everyone that day: a warm-up, an
  effort, a quality one; progress `quests`): all three done opens the day's chest, `PracticeRules.QuestChestXp` (20) on top of
  the daily cap in `PracticeMath.XpByDay`, so the take that finishes them earns it (the web says "Chest opened!").
  The path never ends: past Grade 7 (Playful) and Advanced 2 (Focused) come Mastery 1, 2, 3… (`MasteryCatalogue`,
  `MasteryCatalogue.Tiers` 200; no track chosen keeps the ladder): the hardest lines already in the catalogue, each tier
  `TempoStep` quicker up to `MaxTempo` and never a note under `ShortestNoteSeconds`, every key, and lines of two joined and
  labelled afresh by the solfa engine (`DrillCatalogue.EngineLabels`; one it would label differently in any key is left out);
  Playful's own three units of its gentle tunes, plain beats and held notes only. Codes `mf3u5-a+b`/`mp2u1-a+b`.
  The tab is quiet on the phone (the unslopped redesign) and the web's hub mirrors it (`assets/practice-view.js`/`.css`, the
  pure `assets/practice-look.js` ↔ `lib/practiceLook.ts`, same tests; the objects as small WebP in
  `assets/practice-objects/`; Your progress a page of its own in the view's place): "Practice" in Geist medium
  with the track as a raised "Playful ▾" button; one stats line (`PracticeTopBar`: 3D flame + days, heart, jewel + XP,
  ribbon + grade, numbers in JetBrains Mono; opens `PracticeProgress`: `components/practice/ProgressCards`, stat cards,
  week, badges); the unit as a modulator (`UnitCard`: "Grade 1 · Unit 1 of 3", a column of the scale's rungs a semitone
  apart with the drill's own lit in soft blue, the unit's drills as rows: done a mint check, ahead a lock; the chest;
  Playful's Doh beside the title; since the lesson it sits below the hero, not at the top); the drill card ("Today's
  drill · Doh is C", the notes as a hymn-book line `| m :r | d :– ||` in mono, a thin mint bar and Sing it: the tune
  plays before each take, there is no Listen button); the season card as one compact row; "Today's quests" led by the 3D chest (`QuestsCard`);
  the Arcade as four neutral cards with their 3D objects (`GameTiles`); "More ways to sing" as one list (`ModeList`).
  One blue for actions, mint for progress and done; the colour is the 3D objects' (Icons8 Skeuomorphism PNGs,
  `assets/practice-objects/*.png` via `components/practice/Object3d`, never in the tab bar or a menu). The pure words and
  shapes are `lib/practiceLook` (tested). Motion (reanimated, once the marks land, never looping, none with Reduce
  Motion): XP counts up with "+N" rising, the flame hops and the days roll, a passed drill's dot turns to a mint check,
  the next drill's lock turns to the mic, a finished unit fills the column from doh upward and raises its trophy, and the
  chest crouches, jumps, lands and shines. A mode's path (`ModePath`) is list cards too: "Unit 1 · <group>", the mode's
  line icon (a hand to clap, the mic to sing), three star dots, Start on the current row, "Jump here" on a locked unit,
  a 3D trophy row at its end; its header says what the mode asks and the stars. The marking moment (board s2):
  "Listening back…" while the take uploads, "Checking each note…", "Still marking — slow connection" after 8 s; then
  `useMarkReveal` lands the marks 120 ms apart (in tune pops with a light buzz and plays as a run, sound on), counts the
  score up, and the reward toast and confetti wait for it; Reduce Motion shows it at once.
  Doh's tip (the practice coach, `Application/Practice/Coach`): a drill's or a note-by-note mode's marks carry `coachId` while
  Claude is set up (`PracticeCoaching` keeps the take in memory 30 min, `InMemoryPracticeCoachTakes`); the app trades it once
  at `POST /api/practice/coach/{coachId}` (`GetPracticeTipCommand`, the singer's own take only) for one tip of at most 200
  characters, written by Claude at low effort from the marks alone (each note's syllable, mark and cents, the take's lean) in
  the track's voice (`coach-writer.md`); web `practice-view.js`/`practice-mode-view.js` (`.pv-tip`) and phone
  `components/practice/DohTip` (under `ModeResult` and the drill's marks) show it when it comes, and nothing when it does not.
  Practice prizes (`Application/Practice/Prizes`: `PracticePrizeRules`, `PracticePrizes`; `PracticePrizeGrant.TryAsync` after every
  recorded drill, mode or game take, so a singer whose first take is a game still collects; `PracticePrize` rows, unique account +
  key, keys `streak-7|14|30|60` and `grade-<tier>`, never a Mastery tier, at most one grade prize in 30 days): 7 and 14 days a
  free transcription, 30 and 60 days 7 days of Pro, a finished grade a transcription. A streak prize is due at or above its day, so
  a singer already past one collects every passed one on the next take (no backfill job). Collected only by a verified, active,
  non-admin account with no phone or browser any other account ever used (`ReferralChecks.SharesADeviceAsync`, prize or not) and
  no other account holding the key on its `CanonicalEmail`, not a throwaway inbox (`DisposableEmailDomains`); an unverified email waits, a shared device or inbox never, and no reason is shown.
  Transcriptions are counted into `TrialUsage.CountBoughtAsync` (never refunded), Pro days go through
  `ReferralRewards.GrantProDaysAsync` (a lifetime account gets no days, Google Play keeps them as gift days); no revoke action, only Suspend; no ledger or payment row; a unique-key violation or a `Subscription` conflict never fails
  the take (the prize comes on a later one). The reward carries `prizes`/`prizeWaiting`, progress a `prizes` track; reminders name
  a prize 1 or 2 days away (`PracticeReminderCopy.WithPrize`); the console's Practice page shows Prizes. The lesson (phone and web
  Practice hub): one hero, then three-drill lessons (`lib/practiceLesson` ↔ `assets/practice-lesson.js`, same tests; `lessonAfter`
  keeps a fetched next drill when the network drops), no ad between drills and the break ad only at the lesson's summary; Home's
  chip names a prize 3 days or less away (`homeChipPrize`).
- Practice reminders are server pushes to phones only (`Application/Practice/Reminders`, `PracticeReminderWorker` every
  10 min, `PracticeReminders__Enabled`): never web push. The singer's clock is `users.TimeZone` (written by
  `ClientTimeZoneMiddleware` when `X-Time-Zone` changes; null = Lagos). `PracticeReminderRules`: at their hour (8–21, default
  19) on an unpractised day while a streak lives (the freeze day says so), a 21:30 "last chance" for a streak ≥3 the day
  would end (≥90 min after the first), then 1/2/3/5/7/14/30 days after a lapse and one "we'll stop reminding you" at 45;
  ≤2 a local day, never 22:00–08:00; a marked take resets it. On by default once practised or a track is chosen
  (`GET`/`PUT /api/practice/reminders`: enabled, hour, sound). Claim row first (`PracticeReminder`, unique user+local
  date+slot), one retry; `GET /api/admin/practice-reminders`. Words: `PracticeReminderCopy` (Doh's voice; Focused plain;
  title ≤50, body ≤120, tested). Sent only to `DeviceToken.ServerReminders` devices (the OTA code says so on register — the
  native `AppBuild` cannot), on the `reminders` channel with iOS "default" sound, or `reminders-quiet` when the app's sound
  is off. Mobile `lib/practiceReminder` reads/writes it, cancels its old local schedule (kept only as the fallback when
  the server has never answered on that install) and hands the server the old local switch/time once (a "no" stays no).
  Web: the `/app` Practice view (`?view=practice`, a nav entry and the home streak/XP chip) mirrors it — `assets/practice-view.js`
  + `.css` and the pure `practice-progress.js` / `practice-track.js` (mobile `lib/practiceProgress.ts`/`take.ts`/`practiceTrack.ts`,
  tracks included), loaded only when opened; the web app sends `X-Time-Zone` on every API call.
  Tracks, chosen by style never age (`users.PracticeTrack`, null until picked; `PUT /api/practice/track`): Playful (Grades
  1–7, three units each, gentle patterns, slower, id `…~gentle`; stars, stickers, confetti) and Focused (two grades ahead,
  on into Advanced 1–2: wide leaps and 8–16-note sight-singing; exact score, cents, replay). Each track keeps its own place
  on the path. XP and every rule are the same on both.
  Art (our own SVG): `design/practice-art/build.mjs` draws it into `web-site/assets/practice-art/` and mobile `components/practice/art/svgs.ts`
  (a `-blink` twin for each open-eyed pose Doh idles in), and no gold (Pro's alone). The rewards are 3D (design/rive, a Rive CLI
  project bound to the account's "NoteFusion Practice 3D" file): `faces.mjs` rasterises each emblem and sticker (and a normal map
  inflated from its outline), `stills.py` renders transparent WebP stills that phone `Art` and web `art()` show in place of the 2D
  emblems, badges, flame, freeze and stars (`art/stills.ts`, `assets/practice-art-3d/`, framed like the 2D art), and nothing the web
  plays is a Rive file (this account's Rive publishes carry a watermark): a level-up spins its emblem in and an earned badge
  pops in through `assets/moment-3d.js`, a WebGL2 port of the project's coin and sticker (same mesh, light and motion; `live.py`
  writes their faces and normal maps as WebP to `assets/practice-3d/`), and the reward moments are drawn on a canvas
  (`assets/moment-art.js`), each on its own Night card, played once: stars (Playful's 1-3), streak (the day's first take, `days`),
  goal (the week's goal met by it, `done`/`target`), combo (5+ in tune in a row, `run`/`perfect`), musicbox (a unit or grade
  finished, `label`) and doh (Playful's three stars with nothing bigger; the drill card's Doh steps aside). Pure
  `assets/practice-moments.js` chooses them (Playful's stars, then a level/badge's 3D piece or else the biggest of the rest;
  `alongMoments` for play-along's end), `assets/moments.js` plays every moment, one at a time, never with reduced motion
  (the 3D ones only with WebGL2). The phone plays the same six over the air: `lib/practiceMoments` and `lib/momentArt` mirror
  the two web files (same tests), drawn through `lib/svgCanvas` (canvas calls recorded as react-native-svg, ~30 fps) by
  `components/practice/Moments` once the marks land; its level-up and badge stay the 3D stills until a store build.
  Playful's buddy is alive (a character studio's motion craft on his own look: squash and stretch about his feet,
  anticipation, overshoot, a pose changed inside a squash, blinks on his own clock, effects in his colours): pure
  `assets/doh-moves.js` ↔ mobile `lib/dohMoves.ts` (same tests) hold the moves (idle, appear, hello, think with a thought
  bubble, celebrate with confetti, oops, sleep with Zzz, point, love with floating hearts, sing with notes, a poke laid over
  any) and the buddy's mood as a move (`moveForMood`; the views add "thinking" while a take is marked, three stars a
  celebration, one star a nudge); web `assets/doh-live.js` (one kept across renders) and phone `components/practice/LiveDoh`
  play them on `doh-<pose>` and its blink twin (new poses think, point, love; pieces `fx-bubble|heart|z|note`). A tap squishes
  him and he sings his doh on the piano with sounds on; three quick taps, d m s d'; on the web he leans toward a pointer near
  him. Frames only while on screen and something happens (idle stops 30 s after the last move or tap); Reduce Motion: pose
  changes only. Doh beyond Practice (mobile `components/doh`) is
  only: one Home card (`lib/dohSuggestion`; a sheet saved in the last 24 h → Practise this tune, i.e. Learn my part, else Rehearse;
  after 18:00 a 2+-day streak no freeze covers, today unsung → today's drill; the account's first week (`/api/me` `createdAt`) while it can
  transcribe → hello; never two, a card's key on Home one day only, × hides it for good; Settings' "Doh's suggestions", per device, turns
  it off), the result's first-open toast (route `fresh`, once per job, in the player dock's place) and the empty Library (tap for a tip,
  `lib/dohTips`). Never on errors, payments, sign-in or decisions; one Doh on screen; moves `lib/dohMotion` (hop 480, blink 140, tilt 240,
  cheer 520, tap 300 ms; idle stops after 30 s; Reduce Motion: a 150 ms fade, still poses).
  Console: `GET /api/admin/analytics/practice` (`GetPracticeAnalyticsQuery`, web-admin `/practice`; takes and reminders on the singer's
  day, paths replayed through `PracticePath.Read`'s observer, streak breaks from `PracticeMath.StreakBreaks`) and `…/analytics/growth`
  (`GetGrowthQuery`, `/growth`: the trial's funnel (`TrialFunnelReport`: first trial transcription → counted → spent → again →
  locked-playback tap, web "Tapped locked playback" / phone `locked_playback_tap` → checkout → paid, and the low-accuracy passes), renewals rebuilt from membership charges, free-to-paid by price set via the shared `FreeLimitReach`, failures by kind, phones by build).
- Tips for you (`Application/Me/Tips/UserTips.cs`, `GET/PUT /api/me/tip` → `{enabled, tip}`): Home's one suggestion for an
  account (never an email; as a phone notification only as below), chosen in code from its own rows (`UserTipRules.Candidates`, the first
  that applies): the newest job when it failed in the last 3 days (a refused link: record or upload it; a lost job: not
  your recording; else what makes a good take), a sheet filed by itself in the last 7 days and never opened ("… is waiting
  for you", `target` "sheet"), no job ever (the first take, and what the trial holds while one is left), the week's free
  one back for a free account that used one within 35 days, then the habits not yet begun: a practice take, four parts
  (Pro alone), a shared sheet (two kept). The habits come in the order the Advisor's first-week measurement is sure goes
  with coming back (`UserTipRules.SureOf`, the drivers' "stayed" rows that are clear or likely) and say so from a lift of
  1.5 ("People who do come back about twice as often."); only what `AdvisorDriversCache` already holds is read (the watch
  keeps it in hand), never a fresh read on a person's request. A tip's `key` names what it is about (`failed:<job>`,
  `open:<sheet>`, `first`, `week:<yyyymmdd>`, `practise|parts|share:<yyyy-mm>`): × or its action puts the key away on that
  device (web `nf.web.tips.away`, phone `nf.tips.away`, per account, newest 30) until the tip is about something else.
  The switch is the account's (`users.TipsOff`, on unless turned off): web Account › Suggestions, phone Settings › Tips for
  you. Web: `assets/user-tip.js` (pure) and the card under the studio (`#home-tip`, gone with the studio); phone:
  `lib/userTip.ts` (the same tests), `lib/userTipStore` (asked at most every 10 min, stale on a sheet event) and
  `components/TipCard` in Doh's card's place when Doh has none (never Doh, never two cards).
  The same tip as a phone notification (`Me/Tips/TipPushes.cs`, `TipPushWorker` every `TipPushes__IntervalMinutes` 15,
  `TipPushes__Enabled`, at most `__BatchSize` 100 accounts a run; `tip_pushes`): four moments, each its own query
  (`TipPush.First`: joined 24 h to 7 days ago and no job, once ever; `Open`: a sheet filed by itself 20 h to 7 days ago
  and unopened, once in 7 days, its tap `data.jobId` so the sheet's result opens; `Week`: the free one back, once a week;
  `Habit`: seen within 14 days, joined 3 days ago, once in 14 days, never "practise" to someone with a practice track,
  who gets reminders), then `TipPushRules.Pick` over the Home rules' own candidates (a failed take is never pushed: it
  has its notification). Limits (`TipPushRules`): 09:00 to 20:00 on `users.TimeZone` (Lagos when unknown), 20 h after
  the last one sent and 3 sent in any 7 days, not within 2 days of a founder's note or 3 h of a practice reminder, never
  with `TipsOff`. Only to phones whose code said `tips: true` at registration (`DeviceToken.TipPushes`: it has the
  Android channel `tips`, "Tips for you", and the `Library` push target; older code is never sent one). The row is
  written before the send (unique user + key), handed back when the push service is refusing sends (the run stops),
  and an account with nothing to say gets an unsent `checked-<kind>:<day>` row so it is not read again every run.
- The season flag (`Core/Entities/FeatureFlag`, `Application/Flags`): a `feature_flags` row per key (`christmas`, `halloween`), off until an
  admin turns it on in the console (System › Feature flags, `GET/PUT /api/admin/features[/{key}]`, every change in the audit
  log as `SetFeatureFlag`). On for everyone while enabled and before its switch-off (the midnight WAT after its last day, the
  next 6 Jan by default; one that switched itself off stays off until turned on again); an admin also sees it while
  `AdminPreview` is on (the role confirmed in the database, not the token). Every surface reads the anonymous `GET /api/app/season`
  (`{christmas, halloween}`, a minute's Cache-Control: public, private with a token); nothing carries a date of its own. Pushes read it for
  everyone only, never the preview: Doh's festive lines join the reminder rotation (`PracticeReminderCopy.ChristmasPlayful/Plain`,
  `{carol}` the singer's next carol) and the ready push, phone and web, says `ReadyPushCopy`'s (same timing and limits). Practice:
  the six-drill `CarolPath` (each a run of its carol's notes in `web-site/hymns/pack.json`, a test checks; Silent Night's alto
  labelled from the tune's doh) is served while the season is on for the caller (progress `season`, `GET /api/practice/carols`),
  graded by `drills/grade` like any drill and never moving the main path; all six passed in season earn `carol_singer`, kept for
  good. The carols carry `occasions: ["Christmas"]` in `content/hymns`, and the hymn pack carries `occasions`.
  Clients (board d-christmas), nothing at all while off: tints only (pine #2E8A66 Night / #1F6B50 Day, candle #F3DFB4 for
  small Night labels, holly on the cap alone, never Pro gold). Mobile: `lib/seasonStore` reads the flag at start, on
  foreground and on an account change and keeps it per device (`nf.season`), so `lib/appReady` dresses the splash before
  the network: once a season (`nf.seasonIntro`, keyed by the year it starts) the full intro with the cap dropping on,
  ~14 flakes gone by 6 s and "Joy to the world" (d' t l s, `lib/seasonChime` on `lib/synth`, never with the app's sound
  off), after that the cap alone; pure rules (snow, cap placement, chime notes, the carols view) in `lib/season.ts`. The cap
  (`components/season/Cap`, art `season-cap`) sits on the brand mark (splash, Home's header; never a control) and on Doh
  in Practice only. Home keeps its everyday question at Christmas (`homeTitle`: the season opens weeks before it; Halloween
  asks its own) with a pine Carols chip and one session's flakes;
  Hymns shows "Carols for Christmas" (`hymnPack.carols`, each card its opening solfa; search finds occasions, "carol"
  for Christmas); Practice's pine card opens `screens/practice/CarolsScreen` (graded like any drill, the tune under a part
  only with headphones; the Carol singer sheet with snowflake confetti and the whole line). Web: `assets/season.js` on
  every page (one fetch; on, `data-season` and `season.css`: the header's cap, the hero's pine line to
  `/hymns/occasions/christmas`, the Silent Night sample from `<template id="season-sheet">` (render-home.mjs), flakes in
  `[data-season-snow]`; the site never chimes); the home page's Christmas hero (`assets/season-hero.js` + `.css`, fetched
  by `landing.js` only on season.js's `nf-season` for Christmas): the hero a winter night in either theme, its words
  shorter ("Hum a carol. Get the solfa.", one line under it, larger buttons, the small print down to "Free, no account
  needed."), Joy to the World's opening (d' t l s f m r d, D major, each at its place on the staff) as glass baubles on a
  garland of staff lines, drawn in 3D by one WebGL2 canvas with snow in depth (no library; one still frame on reduced
  motion; stops off screen or in a hidden tab; the SVG draws the baubles flat without WebGL2), hills and pines, and the
  cap on the sample sheet's corner; /app's "Sing the carols · n of 6"; the Practice view's card
  and `assets/practice-carols.js` (+ .css, on first open; the line plays after the sixth take, with sounds on).
  Halloween (`halloween`, board j-halloween) is the second season on the same pieces: one season at a time (turning one on
  switches the other off, in the trail; Christmas wins an admin's double preview), its default last day 1 Nov, All Saints' Day
  (`FeatureFlags.DefaultLastDay(key, …)`). A season's practice path is a `SeasonPath` (`CarolPath`; `HalloweenPath`, the
  Midnight path: six drills from the songs for Halloween, the last Chopin's Funeral March, `midnight-` codes, `GET /api/practice/seasons/{season}` beside
  `/carols`); progress, badges (`carol_singer`, `night_singer`), the recorder and grading read the season on (`string? season`);
  `PracticeReminderCopy.HalloweenPlayful/Plain` (`{song}`) plus `HalloweenLastNight` on the path's last day for a singer who
  started it; `ReadyPushCopy.ForSeason`. The songs carry `occasions: ["Halloween"]` (the All Saints tunes `["All Saints",
  "Halloween"]`; page `/hymns/occasions/halloween`, written for US/UK readers after spooky songs to sing and play: its own
  title, heading and description, the best known first and the All Saints hymns last, `first`/`last` in `collections.mjs`
  OCCASIONS, the app's Halloween shelf in the same order, `lib/hymnPack` `HALLOWEEN_ORDER`). Clients: the witch hat (`season-hat`; its purple #5B3A9E on the hat only)
  on the mark and Doh, Boo (`boo*`, on the Midnight path only, always beside Doh), bats (`bat` in currentColor,
  `confetti-bat`), pumpkin tints only (#F28A3A Night / #B4531C Day, never an icon or flame; moon #EDE6CF labels), the Mountain
  King chime (`l, t, d r m d m`) once a season; mobile `components/season/Costume|Bats|Crescent`, `lib/season.ts` per season,
  `screens/practice/SeasonPathScreen`; web `season.js` (`data-season`, `[data-season-sky]`, `#season-sheet-halloween` from
  `render-home.mjs`), `practice-carols.js` for either season; the console's `FlagsView` both seasons with a switch confirmation.
- Saved transcriptions carry lyrics, the SATB parts (JSON column, solfa derived on read),
  the opening eight notes as `preview` on every read (list rows show them in solfa), an
  optional folder name (`PUT /api/library/{id}/folder`; a folder is just the name its sheets share) and
  an optional public share token (`GET /api/shared/{token}`, anonymous). A song's sheet knows who it is by (`Transcription.Artist`,
  `SavedTranscriptionDto.artist`): a link's artist or an upload's own artist tag, filled at filing (`LibraryFiling.ArtistFor`,
  never for a hymn), else what the owner types (`PUT /api/library/{id}/artist`). Its PDF is headed as an arrangement, web and
  phone alike (pure `web-site/assets/pdf-credit.js` ↔ mobile `lib/pdfCredit.ts`, same tests): the title centred (a trailing
  " — Artist" dropped), "Arranged by / NoteFusion Editions" top left, "By / <artist>" top right; a song with no artist asks
  "Who is this song by?" once before its PDF (web `#artist-dialog`, phone `components/result/ArtistSheet`; Add to PDF or
  Skip; never a hummed tune, the hymnbook version or a visitor's preview). A `FolderShare` is one public
  link for a whole folder (`GET /api/shared/folders/{token}`), which lists every sheet filed in it,
  opened through the folder link (`GET /api/shared/folders/{token}/sheets/{id}`, only while filed in it); a
  folder share never gives a sheet a token of its own. "Transpose for my
  choir" is the one edit that moves every note: `Transcription.Transpose` shifts melody, parts
  and key and respells both scores with `Core/Notation/MusicXmlTransposer`, and counts `TransposedBy` (0 = as heard).
  Move the bar line (free for every owner, never Pro; web `/app` result tool "Bar lines", phone Result's Time picker and
  More › "Move the bar line"): ½ or 1 beat earlier or later, or the meter switched, no note changed and no worker call. A
  sheet keeps no bar offset: bar lines fall at beat 0, one bar, two…, the first note in the first bar (a pickup when not at
  0), so a move shifts every note, part note and chord by the same beats, then whole bars so the first note stays in the
  first bar; a meter switch keeps the pickup as long as it was. The beat clock moves with them (`BeatOriginSec`/
  `BeatTimesSec`, the backing in step), and solfa, staff (ties over a moved bar line, the pickup as bar 0) and PDF re-bar.
  Pure rules `web-site/assets/bar-line.js` ↔ mobile `lib/barLine.ts` (same tests; `bar-line-staff.test.mjs`, `musicxml.js`
  `buildParts`). Kept by `PUT /api/library/{id}/bar-line` `{timeSignature, moveBeats, musicXml?, partsMusicXml?}`
  (`MoveBarLineCommand`, `Core/Notation/BarLine`: multiples of ¼ beat, at most 96, first note in the first bar, else
  `LIBRARY_INVALID_BAR_LINE`; a cut song `SONG_LOCKED`); the old `…/time-signature` route stays for older apps.
  `NoteFixing` reads notes moved as a whole as the version they came from (not a Pro fix). Engine feedback reads such a
  meter switch as any meter correction and counts a move apart (`EngineCorrectionsDto.BarLineMoved`). Web "Moved bar
  line", phone `bar_line_move`.
  "Fix a note" (web `/app` result tool; the phone's Result › More › "Fix a note in words", pure `lib/sheetEdit.ts`, a copy of `sheet-edit.js` with the same tests, kept like a tap correction) takes a correction in words, fixed phrasings only ("make the second m
  an f", "change note 5 to s", "move the last d up an octave", "change every t to ta", "delete note 6"; bars numbered as the
  staff numbers them, the pickup bar 0): pure `assets/sheet-edit.js` reads and makes it on the labelled notes, `assets/musicxml.js`
  (a port of mobile `lib/musicxml.ts`) writes the staff afresh from them, the words under the old staff kept note for note
  (`wordsFor`), and a saved sheet keeps both through `PUT /api/library/{id}/notes` (its optional `musicXml`); Undo steps back.
  The result's Piano tab (web; its keyboard icon alone under 641 px, "Four parts" reads "Parts" under 401 px so four tabs fit
  a 360 px phone) shows the notes falling onto the keys they are played on, labelled in solfa, the parts beside the tune in
  ink: `assets/piano-roll.js` (pure `keyboard`/`keyAt`/`bars`/`barLines`/`tuneSpan`/`scaleSyllable`, then a canvas), loaded
  on first open, drawn at the rehearsal player's `beat()` every frame while it plays, so its speed (0.5/0.75/1×, the same
  setting as Slow & loop's) and loop are the player's; a tap on the falling notes plays or pauses. The keys are a finger
  wide (48 px white keys under a coarse pointer, 28 under a mouse), each marked with its syllable in the sheet's key, and
  play when tapped (`player.tap`, the same piano); a keyboard wider than the screen scrolls sideways in its frame and
  follows the tune while it plays (not for 4 s after a finger moves it), and the chat button steps aside on a phone while
  the keys are on screen. Play along (the view's switch; app.js `startAlong`, pure `NfPianoRoll.along`): the player pauses
  and the roll waits on each note of the tune (a moment's top note), its key washed and ringed, until it is pressed on the
  screen or on a keyboard plugged in (Web MIDI note-ons from every input, asked for only when play-along starts; not in
  Safari, where the screen's keys still play; a plugged-in key also sounds through the piano and lights on screen); the right
  note in any octave counts, a wrong one flashes grey, then the roll falls on at the sheet's tempo × the speed to the next
  (a press before it lands snaps it there), and the end says how many were right first time. Nothing is stored or graded.
  Song backing (board o-backing): filing keeps `BeatOriginSec`/`BeatTimesSec` (written out at the heard tempo when a sheet
  with a backing has none, so tempo edits never move it) and, for the owner's own upload only (never
  `FromLink`), the separated instrumental (`IBackingStorage`: R2 photo bucket, unguessable `BackingKey`, not backed up;
  Save moves it), owner-only at `GET /api/library/{id}/backing`; jobs say `hasBacking`, take `?backing=false`, serve
  `…/jobs/{id}/backing` while held; `BackingCleanupInterceptor` deletes it with the sheet or the account.
  The worker's `beat_times_sec` (separated songs with a backing only; `transcriber._beat_map`, bench
  `python -m tests.accuracy.song_clock`) is notation beat i's time in the recording, so a band that drifts stays in
  step (the rounded `tempo` alone drifts by beats); clients map a beat through it (`lib/backingClock.ts` ↔
  `assets/backing-clock.js`, same tests), play the backing pitch-kept under the solfa with a Solfa↔Backing balance that starts at 15% Backing (the
  backing its share and the solfa the rest, never adding up past full: two at full clipped on every loud beat; the web's
  backing goes through the piano's soft limiter), move it while both play only for a drift that holds (`watchDrift`: past
  80 ms for 400 ms, a small one at most every 3 s; a silent 40 ms placement before it starts; the phone reads the backing
  between two reads of the solfa and compares only a pair within 40 ms, `solfaAtBackingRead`: each native read waits on
  the main thread, and while the balance was dragged or four parts drawn the wait read as a drift and moved the band), and
  sit it out while `transposedBy` ≠ 0 (Save sends `transposedBy` for a client-side transpose).
  The backing downloads as an MP3 for Pro alone, and only from a sheet that keeps one (the owner's own upload, never a
  link's or a visitor's preview): web Download › "Backing track (MP3)" (app.js `backingDownloadable`, the bytes the player
  already holds, else fetched), phone Export › "Download backing track (MP3)" (`lib/backingSync` `backingDownloadable`,
  `lib/export` `exportBacking`, the share sheet; JS only, so an OTA). A free account's tap opens the plans and is counted
  apart (web "Tapped locked backing download", phone `locked_backing_download_tap`).
  Every finished transcription is filed in its owner's library the moment its job is settled Done (option A,
  board 12: `Library/LibraryFiling`, from `GetTranscriptionJobQuery` and `NotifyTranscriptionReadyCommand` under the
  save lock, one sheet per job, a deleted one stays deleted; `AutoSaveFinishedTranscriptionsCommand` is the fallback):
  named after the hymn it recognised, else a linked song's "Song — Artist", else an uploaded song's own title and artist
  tags (the worker's `file_tags`, read by ffprobe at upload, `app/pipeline/file_tags.py`), else its file's name, else a
  page's printed title (`TranscriptionJob.TitleHint`), all tidied by `Library/SongNames` (download sites' "(TrendyBeatz.com)",
  "| NaijaLoaded", "[Official Audio]", "320kbps", track numbers; a name a phone or recorder made up, "AUD-20261119-WA0003",
  "Recording 12", "take.mp4", names nothing), else "Recording · Sun 17:10" in `users.TimeZone`; the clients' title box
  starts with that name, so it is offered for a rename before Save, gated by `ProGate.ForFree` for
  a free owner, `SavedAutomatically` and unopened until `POST /api/library/{id}/opened` or a rename (only then
  counted as kept: `KeptSheets`); the job DTO carries `savedId`/`savedTitle`. On the phone saving is the owner's tap:
  the Result opens it with edits saved to that copy as made and a Save to Library button (`keep`: a typed name, then
  `opened`; never on arrival), the Library leaves unsaved ones out, and Home lists them among recent results for a day
  ("Not saved · 18:42", `lib/savedSheet` `unsavedStillShown`), opening them with `unsaved` so Save shows.
  A job closed as lost keeps `FailureCode = "JOB_LOST"` on its row, so the code is answered for as long as anyone asks;
  `POST /api/transcriptions` takes an `Idempotency-Key`, unique per account on `TranscriptionJob`, and a repeat is
  handed the first job (never a second job or charge). The web app's Save still replaces the filed copy.
- The website is the top of the funnel: `POST /api/preview` / `/api/preview/link` make an anonymous
  30-second preview (one per `X-Device-Id`, ever — one running or succeeded; a failed one, a link YouTube refused,
  is not it — none without one or on a device an account has used, and 10 attempts a day per address, via
  `PreviewJob` rows). A visitor never holds up an account (`PreviewLimits`): previews run in the worker's own lane
  (`TranscribePriority.Preview` → `priority=preview`, `queue.PRIORITY_PREVIEW`: Pro, accounts, visitors, the studio, in the
  queue, the fetch threads and the separation's turn), at most 8 wait or run at once and 2 from one address (a row unsettled
  for an hour stops counting), past which the visitor is told `PREVIEW_BUSY` (502, not had: web `preview.js` offers the
  sign-up, the phone keeps the take), and a preview's file is 10 MB at most (an account's 25). Polled at
  `GET /api/preview/jobs/{id}` (and settled by the worker's webhook and the completion sweep,
  `SettlePreviewJobCommand`, so a closed tab does not leave one running) and claimed by the account that signs up (`POST …/claim`).
  While `Pricing__PayPerSong` is on a visitor's take is read whole and kept hidden until claimed (`PreviewJob.HiddenUntilClaimed`,
  `hidden` on the DTO; nothing of its result reaches the visitor), the claim answers `{jobId}` and the take becomes the
  account's, stamped as its own submit would be (the month's free part or locked; never refused by the day's cap), and an
  unclaimed result is cleared `PreviewJob.KeepUnclaimedResultFor` (30 days) after it settled
  (`ForgetUnclaimedPreviewResultsCommand`, the row kept for the counts; a later claim `PREVIEW_NO_LONGER_AVAILABLE` 404). Users carry
  a `SignupSource` ("web"/"mobile"), sheets count `ShareViews`, and `GetAnalyticsOverviewQuery`
  turns those rows into the admin dashboard's web funnel. Page views, clicks and web-app actions
  are first-party: `web-site/assets/track.js` batches them to the anonymous `POST /api/web/events`
  (`WebEvent` rows, account-linked when a token is sent; `window.nfTrack("Saved sheet")` names an
  action) and the overview's `WebTraffic` section reads them back, as does the console's Traffic page (`/traffic`,
  `GET /api/admin/analytics/traffic[/live]`, `GetTrafficQuery`: a visit is a tab session, every list is a filter that picks
  whole visits, sources and link tags, pages, entry/exit, countries, browsers, systems, screens, goals, who is on now: an event
  in 5 minutes or a heartbeat in 2, `track.js` beating every minute while the tab is in sight to `POST /api/web/presence`, held in
  memory, `IWebPresence`, never a row); the queue is kept in localStorage (`nf.web.events`, ids
  per event, removed only after a 2xx, retried, a week at most) and a hidden or left page's batches go by `sendBeacon` to
  `POST /api/web/events/beacon` (text/plain JSON, device id and, signed in, the token in the body). A page load's first page
  view also carries its link's campaign tags (`utm_*`, `?ref=`/`?via=`, `campaignFrom`); the API keeps the browser and system
  families (`Web/UserAgentFamily`, never the user agent; a bot's batch is dropped) and the country (geo lookup cached 12 h
  per address, never the address) on every `WebEvent`. Blog, hymn, free tool and comparison pages add
  `assets/blog-track.js` (`blog_view` with source/UTM, `blog_read` = ≥50% of the article AND ≥30 s visible,
  `blog_read_complete`, `blog_engagement`, `blog_cta_click`, `blog_share`, `hymn_play`; details `k=v;…` with a `pv`
  page-load id), read by the console's Blog analytics (`GetBlogAnalyticsQuery`, `GET /api/admin/analytics/blog`; kinds
  post/hymn/tool/compare/index, and a tool page's converter tries: the try box's "Preview started" actions on it):
  first touch, 30 days, over browsers whose first blog page is in the window; a browser is tied to an account by its
  token-carrying events or its device id on a job/preview (floors: the phone app and other devices are missed).
  No third-party analytics. Meta's Conversions API is the one exception, server-side and only for visitors from our own Meta
  ads (`Application/Ads/MetaConversions`, docs/DEPLOYMENT.md §3.5; off unless `MetaConversions__DatasetId` + `__AccessToken`):
  `track.js` passes `?fbclid=` with the page view, kept as a `MetaAdClick` (fbc + User-Agent, 28 days) and tied to the account
  its browser signs in to; `MetaConversionsWorker` (5 min) stages `CompleteRegistration` (within 7 days of the click),
  `InitiateCheckout` and `Purchase` (web only) once each (`MetaConversion`, unique kind + source, its id Meta's event id) and
  sends them hashed (email, account id; country), at most 3 tries; no Meta script on any page; the privacy policy says so.
  The ads themselves: the `meta-ads` skill drives `tools/ads/meta_ads.py` through the manual **Meta ads** workflow (status,
  numbers, a plan from `ads/*.toml` checked or created paused, activate/pause/budget only with the owner's words in
  `approved`, a raise ≤ +20%, the active total ≤ `META_ADS_MAX_DAILY_USD`; tests `python -m unittest discover -s tools/ads/tests`).
- Free tools and comparisons (`tools/blog/lib/render-tools.mjs`, built with the hymns; `/tools`, `/tools/<tool>`,
  `/compare/<app>-alternative`): one page per search people make that NoteFusion answers (convert a song to Tonic Solfa,
  hum to sheet music, YouTube to sheet music, sheet music to solfa, the solfa of worship songs), each the home page's own
  try box (same ids, its assets at the home page's versions in `ASSET_VERSION`: bump both together) and real sample
  sheet. A page for what is Pro's (`pro: true`: `/tools/backing-track-maker`, a song's band without the singer) has
  no try box, one button into the app and "With Pro" for its kicker, and is listed apart from the free ones. A comparison
  says of the other app only what its own listing or website says, names that source and date, never
  its price or ratings. A comparison may carry its own date (`asOf`, else October 2026; `comparedOn`), extra "What
  NoteFusion adds" lines (`adds`) and questions (`faq`); `/compare/songscription-alternative` is read from songscription.ai
  and its pricing page on 16 December 2026 (plans dated 15 December), its free plan's limits only, never a price. Ads on the website are Adsterra's, never Google AdSense's (removed 25 Nov 2026; `ads.txt` kept):
  `layout.mjs` `adsFor` marks a page `<body data-ads>`, "full" on every /hymns and /blog page (a banner slot under the
  solfa card or a post's body, a native slot under the words or the post, and the Social Bar on the page itself 15 to
  20 s after load) and "native" on a free tool page (one native slot under its sample), none on the home page, /app, the
  Pro tools, comparisons, guides or policies; `assets/site-ads.js` fills the slots (`adSlot(kind)`) only after an answer (Accept or Reject) to
  the cookie notice and never for a Pro member signed in on that browser (`nf.web.account`), each slot labelled with
  "Remove ads with Pro". Banners (320 × 50 under 768 px, else 728 × 90) and the native ad run in frames from
  ads.notefusion.studio (`web-ads/`, static pages one per unit, `deploy-ads.yml`; the native frame posts its height; the
  banner keys are written in at deploy from the repository variables `ADSTERRA_BANNER_320_KEY`/`_728_KEY`, which the
  secret scan would read as keys); the Social Bar's script runs on notefusion.studio (the owner's choice, knowing the
  web app's tokens share that origin). The privacy policy and terms §16 name Adsterra. Every post's and hymn's CTA box points to the converter. The Play listing's words live in `docs/STORE_LISTING.md`.
  The guides (`tools/blog/lib/guides.mjs`, `/guides`, `/guides/<slug>`): answer-first pages on what people ask a search
  engine or an assistant about Tonic Solfa (what it is, against staff notation, converting a song, which apps write it),
  each opening with a short answer of 40 to 90 words, then a table, steps (HowTo) and questions (FAQPage), on the tool
  pages' try box; what one says of another app is only `COMPARISONS`' sourced words. Their plain text and the product's
  facts are built into `web-site/llms-full.txt` (beside the hand-written `llms.txt`); every page's publisher is the home
  page's `Organization` by `@id` (`#organization`). Off-site wording and listings: `docs/marketing/ai-visibility-posts.md`.
- The blog (`docs/BLOG.md`): posts live in the database (`BlogPost`; `Application/Blog`), written, checked and
  published in the admin console's Blog section — no post files in the repo. Publishing, unpublishing, archiving,
  a live edit or a scheduled post going live stages a `BlogSiteRebuild`; the `BlogSiteWorker` coalesces them into
  one GitHub `workflow_dispatch` of `deploy-web.yml` (20 s quiet, at most one per 2 min; `GitHub__Token`), whose
  `tools/blog/build.mjs --api` renders the live posts from the public `GET /api/blog/published` at deploy time
  (the committed `web-site/` is built from `content/` alone; the deploy fails rather than ship without the blog).
  `BlogChecks` mirror the build (links read as the browser reads them, character references decoded, in both `safeUrl` and
  `BlogChecks.AsBrowserReadsIt`; a cover address that could end its attribute is refused; raw HTML is printed as text by the
  build and the console's preview alike, the text after an inline `<code>`, `<kbd>`, `<pre>` or `<script>` included, which marked
  hands on unescaped, `rawTextAsText`; the check looks for a tag everywhere but a real, line-start code block): blockers (what would break it, incl. ```solfa blocks checked against the site's
  `/blog/catalogue.json`) stop publishing, among them a note to the writer printed as the post (`BlogChecks.IsWriterNote`, "write more blogpost on …": in the title, description, a heading or the opening 150 words; a topic or typed draft topic so worded is refused, `WriterNoteProblem`; two posts went live so and were retitled by migration `RetitleChristmasBlogPosts`, the old addresses 301 in `web-site/_redirects`); advice is the old drafter's quality checks, plus a small word capitalised mid-title ("Sing It a Cappella"). Claude (`IBlogClaude`, the
  `Anthropic__*` key and model on `OutboundResilience.AnthropicBlog`, effort `Blog__ClaudeEffort` medium) writes the posts while it is
  set up, Gemini (`Gemini__ApiKey`) otherwise: from the `BlogTopic` queue on demand (1–10, a `BlogGenerationRun` the
  `BlogDraftWorker` writes) and five times a day (04:30, 08:30, 12:30, 16:30, 20:30 UTC every day; `Blog__AutoDraftTimeUtc` takes a list),
  one revision round, tokens recorded; a draft that passes every check publishes itself (`Blog__AutoPublishDrafts`,
  default on; one with problems stays a Draft, `BlogPostSource.Claude`/`Gemini`). Claude's drafts are also held to the search brief
  (`BlogChecks.Search`: the queued topic's keyword in the title and the first 100 words, a question heading; the prompt asks for
  a featured-snippet answer, specific hymns and steps, no generic openings), and `BlogTopicPlanner` keeps the queue stocked:
  under `Blog__TopicsLowWater` (15) waiting, Claude plans 15 long-tail searches (secondary keywords in the angle, links only to
  pages the site has, never a slug or keyword, its carrying words in any order, the blog already has), after the founder's own,
  planning first from what Google already shows the site for (`ISearchConsole` = `Infrastructure/Seo/GoogleSearchConsole`: the
  last 28 days' searches by query and page over `OutboundResilience.SearchConsole`, read with the Google Play service account
  added as a Restricted user of `SearchConsole__SiteUrl`, `sc-domain:notefusion.studio`; the brand's own name left out; none
  without access, and it plans as before), and from what people ask worldwide (four Exa searches of forums and Q&A,
  `BlogResearch.AskedSearches`). While Exa is set up and `Blog__WebResearch` (on), every draft is first researched
  (`Drafting/BlogResearch`: the keyword and angle searched on reference sites, hymnary.org, Wikipedia, hymnology archives
  and the like, then the open web less notefusion.studio; up to 6 sources) and handed them as "Research notes", which it
  cites 2 to 4 of as links, the only outside links its checks let by (`BlogCheckContext.CitedSources`), never stating a fact
  beyond them; a failed search is a warning and the draft or plan goes on without it. The console's Blog › Topics shows them ("What Google shows us for": connected or the
  refusal, `GET /api/admin/blog/searches`) with "Plan topics from these now" (`POST /api/admin/blog/topics/plan`, whatever the
  queue holds).
  The console's Search & AI page (`/seo`, `GET /api/admin/analytics/seo[?fresh=true]`, `Analytics/Seo/SeoInsights.cs`): the same
  Search Console account's last 28 complete days against the 28 before (`ISearchConsole.ReadAsync`: totals, searches, pages),
  kept 6 hours (`SeoSearchCache`, a refusal 10 minutes): clicks, impressions, CTR and position, the searches close to page one
  (positions 8 to 20, 10+ impressions; `SeoMath`), the top searches, and pages losing and gaining clicks; and the visits AI
  assistants sent, read from our own `WebEvent` rows every time (`AiAssistants`: the referring site or ChatGPT's
  `utm_source`), by assistant and landing page, against the 28 days before. Not connected, it says why and how to add the account.
  The console's Export for AI (`/export`, Analytics, beside Search & AI; `GET /api/admin/analytics/export?days=7|28|90`,
  `&format=md` the file itself, `Analytics/Export/GetAnalyticsExportQuery.cs`): every analytics page's aggregates for the
  window as one Markdown document (under 150 KB, its size and tokens said) for the owner to hand to ChatGPT, Claude or Gemini,
  under the fixed preamble `Analytics/Export/export-preamble.md` (what NoteFusion is, the plans, markets and Play custom
  listings, how to read the numbers and their blind spots, and the ask: ten blog posts, Play listings, the month's 3 to 5
  decisions, what data is missing). Each section reads its page's own query through MediatR (Overview, Growth, Unpaid
  checkouts as counts, Insights, Engagement, Traffic, Blog, Search & AI never fresh, Hymns recognised without the team,
  Practice, Listen, Notes, the Advisor's drivers from `AdvisorDriversCache` (code, never Claude), Engine feedback, and the
  activity log's "Where they stop"; the Blog section also lists every post the blog has, live, scheduled or in draft, and the
  topics waiting, and the ask says never to suggest one of them or a search a hymn or tool page answers) and runs on its own: one that fails is a "Not available" line. Aggregates only, written
  field by field (an allowlist, never a DTO dumped): no name, email address, account or device id, address, token, payment
  reference, typed words or per-person row; `AnalyticsExportScrub` masks anything shaped like an email address, an id or a
  token as a safety net. Read-only, so no fresh unlock; every build is in the audit log (`ExportAnalytics`).
  Every draft gets a cover (`IBlogCoverArt` = `Infrastructure/Blog/BlogCoverArt`: 1200×630 JPEG in one of three brand looks by
  slug, the keyword, the title and the opening solfa of the hymn the post quotes, else the scale; R2 `blog/covers/`, the page's
  share image too; the deploy's build fetches each once and writes 480/800/1200 px WebP copies to `/blog/covers/`, which the
  pages offer by srcset, `tools/blog/lib/cover-images.mjs` on sharp, a cover it cannot fetch keeping its R2 address), and at start-up every post without one that is not archived gets one (`AddMissingCoversAsync`,
  `BlogPost.SetCover`, not a revision; `Blog__CoversEnabled`). With Gemini: a 429/5xx
  or dropped call is tried 5 times (15/30/60/60 s, `Retry-After` wins), then `Gemini__FallbackModels`
  (`gemini-flash-latest`, `gemini-flash-lite-latest`, 2 tries each; never on 401/403 or a block); the revision uses
  the model that wrote the draft. The prompt spells out bars only for hand-made hymns (catalogue `imported: false`)
  and hymns the topic must link to; every hymn page stays linkable.
- The X build journal (`docs/SOCIAL.md`, `tools/social`): `x-build-journal.yml` (Mon/Wed/Fri) posts one merged PR
  or `backlog.json` angle with a phone screenshot of the built site against demo fixtures (mocked API, never the
  admin console), drafted by Gemini in `voice.md`'s voice and checked in code; history on the `x-journal-state`
  branch, never main; a dry run (artifact only) unless `X_POSTING_ENABLED=true` and the four `X_*` secrets are set.
  Promo videos (`social-video.yml`, manual; `tools/social/video`, docs/SOCIAL.md "Promo videos"): Claude on
  `ANTHROPIC_API_KEY` plans one from an idea (takes by id from `takes.mjs`, seconds, on-screen captions, end line, tune,
  post caption/hashtags/alt text; checked in code, sent back once), then the real site is filmed frame by frame on a 9:16
  phone against the screenshots' demo data (`director.mjs`: 1080×1920, captions and tap rings drawn in the page; a fake
  microphone for the recorder), a hymn on the site's piano under it (`soundtrack.mjs`, credited on the end card); the
  MP4, poster and post.json are the run's artifact. No person or voice: no Anthropic model makes them. Every two hours
  (twelve a day, started by the API itself: `SocialVideoWorker`/`SocialVideoScheduler`, one workflow_dispatch per window of
  `Social__VideoEveryHours` from midnight UTC through `GitHub__Token`, never two in a window as it asks GitHub first; GitHub's
  cron skipped most runs; each its own `angles.mjs` mix: an angle per take, the plan refused unless it opens on that take,
  a format, a tune, a caption look and dark/light; 22 takes, the Practice tab and arcade from `fixtures/practice.json`) it reads the last 30 captions and hands
  the video to the keyed `/api/social/automation/videos` (`SocialAutomationController`, `X-Social-Automation-Key` =
  `Social__AutomationKey`, secret `SOCIAL_AUTOMATION_KEY`): a TikTok post while TikTok takes one (5 in any 24 h,
  `SocialAutomation.TikTokDraftsPerDay`; posted outright with `Social__TikTokDirectPost`, else an inbox draft), else a Ready
  post on the Social page (`SocialPost.Ready`, no targets) that an admin sends (`POST …/posts/{id}/send`, fresh unlock) or
  dismisses; never Instagram by itself, 16 a day at most.
- Scheduled social posts (`Application/Social`, `Infrastructure/Social`, console Content & mail › Social, docs/DEPLOYMENT.md
  §3.4): NoteFusion's own Instagram (Instagram API with Instagram Login) and TikTok (Login Kit + Content Posting API) are
  connected once from the page (`POST /api/admin/social/connect/{platform}` → the platform's sign-in → the anonymous
  `GET /api/social/oauth/{platform}/callback`, a signed single-use `state` naming the admin, `HmacSocialOAuthState`), one
  `SocialConnection` per platform, tokens AES-GCM encrypted under a key derived from the JWT signing key
  (`AesSocialTokenCipher`; rotating it means reconnecting) and refreshed by the worker (Instagram's 60-day token in its last
  20 days, TikTok's daily one in its last hour). A `SocialPost` (caption, files in R2 `social/` — photos made JPEG, Instagram
  reads them from `R2__PublicBaseUrl` — and one `SocialPostTarget` per platform) is posted by `SocialPublishWorker` (30 s,
  rung on save) one step a run, each step claimed before the call (`PublishDueSocialPostsCommand`, `InstagramSteps`: a
  photo, a Reel, or a carousel's items then the carousel, looked at until FINISHED and published once — a lost answer is
  looked at again, never published twice; `TikTokSteps`: chunked FILE_UPLOAD to the inbox as a draft, or posted with
  `Social__TikTokDirectPost` (TikTok's refusal of an unaudited app's direct post, `UnauditedRefusal`, sends it to the inbox
  instead), looked at until it settles; a draft in the inbox is asked after hourly, `InboxLook`, until TikTok says it was
  posted). Only an unreached platform before anything was made is retried (3 tries); refusals fail in the platform's words
  for a person's Retry. A post is cleared off the page with its files 3 hours after every platform confirms it (`KeepAfterPosted`),
  or once idle `Social__IdlePostHours` (48: a Ready video nobody sent, a draft left in TikTok's inbox, which stays in the app's
  inbox as TikTok's API cannot delete one, a failed, cancelled or dismissed post; `SocialPost.DoneWith`, `RemovedAtUtc`); its row
  is kept 14 days for the scheduled videos' caps and caption memory (`KeepRemoved`), then deleted. Admin routes
  behind a fresh unlock and in the audit log (`ConnectSocialAccount`…`RetrySocialPost`); the console uploads with
  `FormData` (`api/client.ts`). Draft with Claude (`Application/Social/Drafting`, `POST /api/admin/social/drafts|slides`,
  no fresh unlock as neither posts): `ClaudeSocialWriter` (raw Messages API over `OutboundResilience.Anthropic`,
  `Anthropic__ApiKey`/`__Model`/`__Effort`, a JSON schema answer) writes hooks, caption, hashtags, a video's script and
  shots, a carousel's or flyer's cards and alt text from an idea, its prompt `social-writer.md` + the embedded brand brief;
  `SkiaSlideRenderer` draws the cards (1080×1350 JPEG, blue/night/paper) into R2 for the composer. Motion videos come from
  the kinetic-film skill in a session, UGC is filmed from the script. Content for it is made with the project skills (`.claude/skills/README.md`: the kinetic
  film, the creative agency's strategist/copywriter/designer/UGC/media-buyer/analyst skills, ad copy), which read
  `docs/marketing/brand-brief.md` first.
- Billing: naira plans are charged through Paystack, dollar plans through Bachs (of either's notices only those that can settle a checkout are worked: Paystack's `charge.success`, Bachs's checkout and renewal events; the rest are stored as handled, `WebhookMessage.Settles`); currency routes the
  charge (`PaymentGatewayFactory.SelectForCurrency`). Flutterwave Standard is built for dollars beside Bachs
  (live with key + secret hash; each adapter is handed its own options, never one from the container) and
  takes them only once `Billing__DefaultProvider=Flutterwave` (docs/DEPLOYMENT.md §1.2). Pay with OPay (`Bachs__OPay`, `BACHS_OPAY`, docs/DEPLOYMENT.md §1.1.3): a naira plan on the web can be paid with `payWith: "opay"`, a Bachs checkout restricted to `NGN_OPAY`, one period with no auto-renew, never at an offer's price or under ₦200 (`BILLING_OPAY_NOT_AVAILABLE`); `PlanDto.payWithOpay` shows web `assets/opay.js`'s button in the signed-in plans dialog, and the terms and privacy policy say an OPay payment cannot be refunded. The Android app pays through
  Google Play Billing alone (§1.3; web unchanged): products `pro`/`choir` (auto-renewing, base plans `monthly`/`yearly`)
  and `one_song`; the app's token (`POST /api/billing/google-play/purchases`) and Google's Pub/Sub notifications (OIDC,
  `…/notifications`) only name a token — `Billing/GooglePlay/GooglePlaySync` reads Google, ties the token to one account
  (`GooglePlayPurchase`, unique token; obfuscated account id = user id, but only the account's own app call ties a new token, never a notification alone), records each charged order once
  (`PaymentProvider.GooglePlay`, order id as reference, Google's order total) through `PaymentFulfillment`, makes the
  membership follow Google's expiry (`FollowStore`: renewals, grace, hold, cancel, refund), and acknowledges/consumes;
  a refunded one-song order is a `Refund` debit, which takes its transcription back only while one is unspent;
  `GooglePlaySyncWorker` backstops. A Play membership renews by itself, so the website's checkout and cancel refuse it
  (`BILLING_MANAGED_BY_GOOGLE_PLAY`), it gets no expiry email, and `SubscriptionDto` says `billedThrough`/`autoRenews`/
  `paymentIssue`. Every web checkout is a one-off priced from the
  `Plan` row (`Recurring: false`): Bachs subscription checkouts need a card it can save and this
  account offers none for USD (`CHECKOUT_CANNOT_SAVE_PAYMENT_METHOD`), so no catalog product is
  needed and a price change is a new plan code in `BillingSeeder`. Nothing renews by itself but
  a standard-dollar Pro or choir plan bought on the web at its usual price (below): a member buys again to add a period, which stacks after the time left
  (`PaymentFulfillment`), on either plan; two payments landing at once both stack (`Subscription.Version` is a
  concurrency token and the save is retried). Renew automatically (`Billing/BachsRenewals`, docs/DEPLOYMENT.md
  §1.1.1; off unless `Bachs__AutoRenew` and the plan's recurring `Bachs__ProductMap__<code>`): standard-dollar Pro
  and choir only, web only (never the phone, an offer or the naira set; `PlanDto.autoRenew`, else
  `BILLING_AUTO_RENEW_NOT_AVAILABLE`; one renewing Pro and one choir an account, `BILLING_ALREADY_RENEWS`), with no
  box to tick: the plans dialog makes every such plan a subscription, saying so on the button and under it (web `app.js`
  `renewable`; since 5 Dec 2026), sent as `autoRenew` and kept on
  `PaymentTransaction.AutoRenew`; the checkout is a Bachs subscription (`USD_CARD`), its first payment fulfilled as
  any and tying the subscription to the account (`BachsSubscription`, `charge.subscription_id`, else our reference in
  its metadata). `invoice.paid`, `invoice.payment_failed` and `customer.subscription.*` are kept for the worker,
  which re-reads the subscription from Bachs (out of order is harmless): a renewal's invoice is recorded once under
  its id at the subscription's price (USD, covering it) and adds one period; the first cycle's is the checkout's and
  is skipped; a failed one changes no access (`paymentIssue` "retrying"). `SubscriptionDto.autoRenews`/`renewsOnUtc`
  with `billedThrough` "web"; no expiry notice for it, but a renewal email before each charge (`NotifyAutoRenewalCommand`
  in `SubscriptionExpiryWorker`'s sweep: plan, date and amount, 3 days ahead of a monthly charge and 7 of a yearly one, once
  per `NextBilledAtUtc`, `BachsSubscription.RenewalNoticeSentForUtc`; `EmailKind.SubscriptionExpiring`, essential). Stop auto-renew (Account, `POST /api/billing/auto-renew/stop`
  `{choir}`), Cancel and closing the account ask Bachs to stop at the period's end, and nothing is recorded as stopped
  until Bachs says so (`BILLING_STOP_AUTO_RENEW_FAILED`). Terms §6 says what it is. Naira Pro and choir renew on the card too (`Billing/PaystackRenewals`, docs/DEPLOYMENT.md §1.1.2; off unless `Paystack__AutoRenew`, `PAYSTACK_AUTO_RENEW`): the website offers them as renewing, a card payment keeps Paystack's reusable authorization (`PaystackRenewal`, one Pro and one choir an account; a transfer or USSD payment keeps none and is one period), and `PaystackRenewalWorker` (hourly) emails before the charge and charges the plan's price 12 h before the end (`charge_authorization`, a Processing `nfr_…` payment the webhook or sweep fulfils), a refused card again a day later, stopped after 3 with the payment-failed email; Stop auto-renew, Cancel and closing stop it at once. Plans are offered by the account's stored country (`PlanEligibility`), one set per known country:
  Nigeria gets naira; everyone else the standard dollar set (Pro $9.99/$79, choir $19.99/$199, one song $1.99; one
  international price since 5 Dec 2026: the regional dollar set, codes carrying `_regional`, is retired in
  `BillingSeeder` and offered to no country, its rows kept for the payments made on them); an unknown country sees the standard
  dollar set only (filled in at the next sign-in or token refresh). Ghana, Kenya and South Africa may instead pay in GHS,
  KES or ZAR through Paystack (the currency listed in `Paystack__SupportedCurrencies`, which the Paystack account must be
  enabled for; Flutterwave once live): `Pricing__LocalCurrencyCountries` (`PRICING_LOCAL_CURRENCY_COUNTRIES`, off)
  names the countries, kept at startup only while a live provider lists the currency (`LocalCurrencyRouting`, else the
  dollar set), `PlanEligibility.LocalCurrencies` maps them, `BillingSeeder.LocalPlans` (seven a currency) is on sale
  only for a country named, and `PricingSettings` is passed to `IsOffered` by the plan lists, public plans, offers and
  checkout (docs/DEPLOYMENT.md §1.5). Checkout refuses a plan from another set
  (`BILLING_PLAN_NOT_AVAILABLE_IN_REGION`). Each set has a one-song purchase (₦3,000 / $1.99; while pay per song is on
  ₦1,500 / $1.99 as a song credit, with the five-song pack beside it for `?packs=true`) listed
  beside Pro for free accounts only (served apart at `GET /api/billing/plans/single`, never in `/plans` or
  `public-plans`, which older clients label as Pro; hidden for Pro, refused at checkout with `BILLING_SINGLE_NOT_NEEDED`); the
  clients lead with Pro wherever it is offered (Pro first, 26 Nov 2026: Pro Monthly chosen, its value set against the song's price,
  "20 songs a month for the price of 2½ single songs" from `PlanDto.songsPerMonth`; web `assets/pro-first.js` ↔ phone `lib/proFirst.ts`, same
  tests) and show the song only after "Just this one song?" or a limit sheet's "Not now" (counted: web "Pro first: …", phone
  `pro_first_*`). It is revenue collected on the dashboard, never
  run-rate/MRR (those read memberships, and a single purchase starts none).
  `BillingReadiness` logs at startup if a plan on sale has no live provider. Provider and server
  error text never reaches a screen: the API returns plain sentences for checkout failures, and the
  web (`friendlyMessage`) and mobile (`toApiError`, `safeReason`) clients replace anything technical.
  A checkout that comes back unpaid is asked "What stopped you?" once (mobile `CheckoutExitSheet` + `lib/checkoutExit`,
  web `assets/checkout-exit.js` + `checkout-why.js`): `POST /api/billing/checkouts/{reference}/exit` re-verifies, records the
  return and seconds open and the one-tap answer on a `CheckoutExit` row (goes with the account), and asks only on the
  provider's fresh word; every verification keeps the page's strongest signal (`PaymentTransaction.ProviderAttempt`, never
  read by fulfilment) for Growth's "Why checkouts end unpaid" (anonymous counts) and the console's Unpaid checkouts page
  (`/checkouts`, `GET /api/admin/analytics/unpaid-checkouts`, `GetUnpaidCheckoutsQuery`: every checkout opened and not paid, one
  row each with the account, what the page saw, the answer and whether they paid later). An admin marks a checkout still waiting
  incomplete once the provider has shown it will not be paid (`POST /api/admin/payments/{id}/mark-incomplete`, fresh
  unlock, audit `MarkPaymentIncomplete` with the reason; `MarkPaymentIncompleteCommand`): a Processing one is reconciled
  first, so money that moved is credited instead; otherwise it is Failed with `ClosedByAdminAtUtc` (the console's
  "Incomplete", left out of the failed-payment alerts), and a later payment still reopens and credits it. A same-currency Bachs charge above
  the session's price (the processing fee passed to the payer) verifies at the session's price; one below it is escalated.
- Referrals (`Application/Referrals`, `Api/Controllers/ReferralsController`, migration `20261206160000_AddReferrals`):
  every account has an 8-letter-and-digit code (`users.ReferralCode`, unique; minted lazily by `GET /api/referrals/me`,
  which also returns the invite link, invited/rewarded counts and the choir's progress) and an invite link
  `https://notefusion.studio/app?ref=CODE` (phone `notefusion://invite/CODE`, web `assets/referral.js` ↔ phone
  `lib/referralCode.ts`, same tests). Attribution is stored at sign-up (`RegisterCommand`/`GoogleSignInCommand`
  `referralCode`, `ReferralRewards.AttributeAsync`): first wins, an account cannot be its own referrer (same id or same
  `Mailbox.Canonical` inbox), an unknown code signs up exactly as if none had been given, and the register form names
  only the referrer's first name (`GET /api/referrals/validate`, its own rate limit `referral-check` 60 a minute, never
  the sign-ups'; web `app.js` forgets a `?ref=` no one owns, and a page view's invite code counts as the source "invite",
  `WebCampaign.InviteRef`; a frozen referrer's code attributes nobody). Every 10 invited people who count
  (`ReferralRewards.PeoplePerWeek`) earn the inviter one free week of Pro (`ReferralWeek` rows, unique referrer + number,
  `referral_weeks`; at most `MaxProWeeksPerYear` 12 in 365 days; granted as a gift `Subscription` on `pro_monthly_ngn`,
  stacking 7 days onto a paying referrer's row, kept on a Google Play row as `StoreGiftDays` on top of Google's expiry, no
  ledger entry). An invited account counts (`users.ReferralCountedAtUtc`, claimed by a conditional update) only when every
  check in `ReferralChecks` passes, read off the server's own rows, never a client's word: 7 days after sign-up and within
  60, a finished, charge-worthy transcription (`ReferralTranscribedAtUtc`, stamped by `ReferralRewards.NoteTranscriptionAsync`
  from both finish paths when `JobCharge.ApplyAsync` says it counts: never a stand-in preview or a waived low-accuracy job),
  a verified email, no throwaway domain, an inbox neither the inviter's nor another counted account's, seen on 2 days and 5
  things done in its first 14 (activity log, app and website events, jobs), no phone or browser another account used
  (`SharesADeviceAsync`, the same device hash on jobs, app and website events), not suspended, closed, an admin or team,
  and the inviter not frozen. `ReferralCountWorker` (hourly, `CountReferralsCommand`) counts them and pays the weeks owed;
  accounts that earned a week under the old one-for-one rule (`ReferralPaidOnOldRule`, set by migration
  `ReferralRuleOfTen`) stay counted for the choir month and are left out of the tens. `ReferralStatusDto` carries
  `countedCount`, `waitingCount`, `peoplePerWeek` and `paused`; `rewardedCount` is the weeks earned (web `referral.js` /
  phone `lib/referralCode.ts` `statusLines`, same tests). `ReferralStatusDto.invites` lists the newest 50 invited people
  to their inviter (`ReferralInviteDto`: first name only, `FirstNameForOwner` "Someone" for a name holding an address;
  joined, `state` counted | waiting | wontCount, `reason`, `countsFromUtc`), worded by the pure `ReferralChecks.ForOwner`:
  an inbox, device, throwaway, suspension, team, a referrer already credited, or too little use past the first 14 days is
  only "This one can't count"; waiting names one thing (paused, verify the email, the first finished transcription, a
  little more use, or "Counts from <day in the owner's zone>"). Web `referral.js` `inviteRows` ↔ phone
  `lib/referralCode.ts` `referralInviteRows` (same tests); Account › Invite singers and Profile (newest 5, then See all). Admins: `SendAdminConsoleAlertsCommand` tells the consoles and
  phones (once a day a code) of 5 sign-ups in an hour on one code, 3 invited accounts sharing devices in 7 days, and 8
  invites 7 to 60 days old of which at most 1 in 5 counted; an account's Invites card (`GET
  /api/admin/users/{id}/referrals`, each invited account with its reasons in `ReferralChecks.Words`) has Freeze code / Unfreeze
  (`POST …/referrals/freeze {freeze, reason}`, fresh unlock, a reason required, audit `FreezeReferrals`/`UnfreezeReferrals`;
  `users.ReferralFrozenAtUtc`/`ReferralFrozenReason`): frozen, none of its invites counts and its owner is told the rewards
  are paused. The privacy policy says what the checks read.
  A director gets a free month of the Choir plan when 5 singers they invited, each counted, are in their
  choir (checked on a join and as each singer counts, `ReferralRewards.ApplyForChoirJoinAsync`,
  `choirs.ReferralRewardGrantedAtUtc`, once only, `Choir.StoreGiftDays` on Google Play; the threshold is a product call,
  the choir model records no minimum size). The clients show the code, link and rewards on Account/Profile
  (web `renderReferralPanel`, phone `ProfileScreen` "Invite singers") and carry a pending code through sign-up by email
  or Google (web `nf.web.ref`, 30 days; phone `pendingReferralStore`).
- Same device (`Application/Admin/SharedDevices/SharedDevices.cs`, migration `SharedDeviceFlags`): every sign-up and
  sign-in writes the request's device hash (`X-Device-Id`, hashed as everywhere: `AccountDevice`, `account_devices`;
  `AccountDeviceLog.Note` from `RegisterCommand` and `TokenIssuer.IssueForSignIn`), which rings `SharedDeviceWorker`
  (`Work.SharedDevices`, else every 2 min; its first look after a start reads `SharedDeviceAlerts__LookBackDays` 90 back).
  `CheckSharedDevicesCommand` matches each device seen since the last look (sign-ins, jobs' `DeviceFingerprint`, app and
  signed-in website events) against every account that ever used it, from all four; each pair is a `SharedDeviceFlag`
  (unique newer + older account, at most 10 older a newer one, `SameName` when the names have the same words, accents and
  case aside), admins and team accounts left out on both sides. A newer account made within `__AlertWithinHours` (24) is
  told at once to every admin's console (web push) and phone ("Same name, same device: new account" / "New account on a
  used device", the account's page; a phone that hides names gets none; more than 3 in one look are one summary), claimed
  before it is sent; an older pair is flagged quietly. The console: a "Same device" badge in Users (`AdminUserRowDto.
  SameDevice`, the phone admin's too) and the account page's Same device card first on the page (`GET /api/admin/users/{id}/same-device`, each
  account's `status`), with Suspend on each linked account and Suspend all (them and this one, one confirmation, the fresh
  unlock's minute) beside them.
  `SharedDeviceAlerts__Enabled=false` stops it. The privacy policy says so.
  Automatic suspension (`Application/Admin/AutoSuspend/AutoSuspend.cs`, `AutoSuspendWorker`: rung as a same-device flag or
  an account is saved (`Work.AutoSuspend`), else every minute; `AutoSuspend__*`, `__Enabled=false` off): a newer account
  of a non-quiet same-device flag (`__SameDevice`), a newer account on an inbox an older one has (`__SameInbox`), one
  account sending `__JobsPerAccount` (15) transcriptions in `__JobWindowMinutes` (10), and one device sending
  `__JobsPerDevice` (15) from two accounts or more (every account on it but the oldest), within `__LookBackHours` (24);
  never admins or team accounts (either side), a closed or suspended one, or one that has paid (a payment through, a
  Google Play purchase), is Pro now (gift and choir seat included) or is in a choir (left to the alerts above). It is the
  console's Suspend (refresh tokens revoked, `IUserAccessReset`), saved with an `AutoSuspension` row (`auto_suspensions`,
  unique account + reason: once a reason, so one an admin lets back in stays in), and every admin's console and phone is
  told at once ("Account suspended automatically", the account's page; `AutoSuspendCopy`, names left out where a phone
  asks; more than 3 in a look one summary). The account page's suspended banner says why (`GET /api/admin/users/{id}/
  auto-suspensions`). The privacy policy and terms §17 say so.
- Founder outreach (`Application/Outreach`, `Infrastructure/Outreach`): an hourly worker writes customer-research
  notes from the founder (email with Reply-To the founder + a one-line push when a device is registered) to five
  segments in priority order — unpaid checkout ≥3 days old (and ≥2 days after `RemindAbandonedCheckouts`, which in
  turn holds off a day after any outreach), the trial spent (`TrialSpent`: the trial transcription counted in the last 14
  days, never paid, not Pro, any account age: what the trial's sheets keep, the free week, and Pro's and one song's price in
  the account's own set, "See Pro" → `/app?upgrade=1`, the push opens Upgrade), active free user, tried once then quiet 5 days, never transcribed after
  2 days — once per segment per account ever, at most one a week, 09:00–19:00 in the account's own `users.TimeZone` (WAT when unknown), `Outreach__BatchSize` (5) per run.
  `OutreachMessage` rows are the claim (unique user+segment+channel) and the audit trail (`GET /api/admin/outreach`);
  a failed send is retried once. Email respects `EmailOptOut` (a signed link: `GET /api/email/unsubscribe` only asks, as mail scanners open every link, its
  button POSTs `…/unsubscribe/confirm`, and the mail app's own one-click is `POST /api/email/unsubscribe`; or the
  app's "Notes from the founder" switch, `GET/PUT /api/me/email-preferences`);
  push respects the app's switch (it unregisters the device). Off unless `Outreach__Enabled` + `FounderName` +
  `ReplyTo` are set (prod defaults them on; the code default is off).
- Choir leads (console Money › Choir leads, `/choir-leads`; `Application/Admin/ChoirLeads`, `AdminChoirLeadsController`
  `api/admin/choir-leads`, `ChoirLead` rows): choirs around the world the choir plan may be pitched to, only the public,
  organisation-level facts each publishes on its own site (name, place, website, the inbox its site lists). Seeded at
  startup from the embedded `choir-leads.json` (`ChoirLeadSeed`, by `DatabaseSeeder`: adds only websites not held, never
  touches a status or notes; unique website, unique inbox where there is one). `GET` filters by region, country, status,
  priority, inbox and `q`, with counts by status and region; `PUT {id}` sets the status (New, Contacted (stamps
  `LastContactedAtUtc`), Replied, Interested, Customer, NotInterested, OptedOut, Bounced) and/or notes (≤ 2000), audit
  `UpdateChoirLead`, no fresh unlock. Nothing sends mail by itself, no worker or job: a row's Write opens Mail's Write
  (`ComposePanel` `initialTo`/`initialSubject`/`initialBody`) with the address and a drafted letter (web-admin
  `lib/choirPitch`: the choir by name, English or French by `language`, the carol pack, Silent Night free and the choir
  plan, no price, the postal address and "reply no thanks"), which the admin reads, edits and sends by hand, one choir at
  a time; once sent, a New lead is marked Contacted. Cold mail at volume never goes through Resend or Cloudflare (neither
  allows it, and they carry the app's own mail).
- The Christmas carol pack (`Application/Carols`, `CarolsController`, web `/app?view=carols`): every carol in the hymn pack
  (`occasions` Christmas, 33: a carol filed under the Christmas category is tagged so too, or the pack misses it) with soprano, alto, tenor and bass from the engine's own harmoniser (`server/tools/carol_parts.py`
  → `Carols/carol-parts.json`, embedded, never a public file; `server/tests/test_carol_parts.py` fails while it is stale: rerun
  after the pack or harmony.py changes). `GET /api/carols` (anonymous: the list and the caller's access, guest/free/owned/pro)
  and `GET /api/carols/{slug}` (the parts: Silent Night, `CarolCatalogue.FreeSlug`, to anyone; the rest to Pro, a choir seat
  too, or an owner, else 403 `CAROL_PACK_REQUIRED`; `CarolAccess`). The pack is `BillingInterval.CarolPack`
  (`carols_2026_ngn` ₦5,000, `carols_2026_usd` $4.99), listed only at
  `GET /api/billing/plans/carols` to a signed-in account without every carol, web checkout only
  (`BILLING_CAROL_PACK_WEB_ONLY`, `BILLING_CAROL_PACK_NOT_NEEDED`); fulfilment writes a `LedgerEntryReason.CarolPack` credit,
  which is the access for good (a `Refund` on that payment takes it back), and the receipt links to the view. Like a Notes
  pack it is never a membership: every analytics, advisor, outreach and reminder filter that leaves out `NotesPack` leaves it
  out too. The web view (`assets/carols-view.js` + `.css`, pure `carol-tracks.js` with `tests/carol-tracks.test.mjs`, loaded
  on first open): Yuletide in NoteFusion's colours (pine banner and slow snow, candle labels on Night, blue for every action,
  never Pro gold), the choir's key (−5…+6), four voices or three (SAT), speed, each part loud with the others at 0.3 after a
  bar of count-in clicks, every part even, the solfa of each part, and the printed sheet ("Download the sheet (PDF)", app.js `carolSheetPdf`: headed
  "Arranged by / NoteFusion Editions" as pdf-credit.js heads a song, the voices in the choir's key a system at a time with the
  words under the soprano, `kit-rules.js` `sheetSystems`, four, two or one bars a line, then every verse; the carol's `words`
  and `verses` come with its parts); a track is rendered on the device (the rehearsal piano
  on an `OfflineAudioContext`, 24 kHz) and saved as Ogg Opus through the browser's WebCodecs encoder (32 kbps, about
  230 kB a minute; WAV where there is none), shared straight to WhatsApp where the browser shares files. The way in is the
  sidebar's Carols and Home's pine line while the Christmas season is on (`showCarolsWay`); the return from its checkout is
  `snap.carols` (landed when `GET /api/carols` says owned). Phone: not yet (the app sells no pack; Pro members could get the
  view later as an OTA). The site shows the parts too (`tools/blog/lib/carol-parts.mjs`, reading the same JSON at build):
  Silent Night's page has its four parts in solfa, stacked a line at a time, each marked from the soprano's doh
  (`engineGrid`'s `ref`), and its title says SATB; every other pack carol's page says its parts are in the pack, with an
  FAQ answer on four parts. The Christmas occasion page is the carols' hub (its own title, the best known first, the pack's
  box, an FAQ with its markup; `OCCASIONS` `carolPack`/`faq`), linked from every page's footer. Migration
  `QueueSeasonBlogTopics` put 15 Advent, Christmas and crossover-night topics at the front of the blog writer's queue.
  The Yuletide push (25 Nov 2026): every pack carol's title and H1 say "Tonic Solfa, PDF & SATB Parts" (`hymnPageTitle`
  `pack`), its FAQ answers the doh and time, the PDF and parts, and practising one part, and under its solfa (never above:
  the solfa comes first on a phone) the Learn my part bar (`layout.mjs` `partsBar`: `/app?view=carols&utm_source=hymn-parts
  &utm_medium=seasonal-cta`, the converter beside it; no other hymn has it); the Christmas page's H1 and opening say
  "tonic solfa for Christmas songs", with a quick-jump table of the best known (doh and time off each page, `quickJump`)
  and the bar under it. Every hymn's facts add the opening line of solfa and its seasons, its `MusicComposition` is
  `isPartOf` /hymns, and a hymn file may carry `choirTips` and a `choirNote` (Hark! The Herald Angels Sing's, To God Be
  the Glory's thanksgiving and crossover note). The Christmas link strip (`yuleStrip`: the hub and six carols) sits under
  the home hero, at the top of /hymns and under two tool pages' converters, hidden until season.js shows it
  (`data-season-show="christmas"`, styled in season.css); web-site/index.html carries the same markup by hand (a test
  compares them). Migration `YuletideBlogTopicsAndLinks` moved the Nine Lessons and four-part topics to the front and
  added a descant section and closing links to seven seasonal posts rather than write competing ones.
- The rehearsal kit (Pro, web `/app`: the sheet's "Rehearsal kit" action, `kit-section` in `TOOL_LOCKS`; `assets/rehearsal-kit.js`
  + `.css`, pure `kit-rules.js` with `tests/kit-rules.test.mjs`, loaded on first open): from any sheet, the four parts (written
  by `harmoniseCurrent`, the "Four parts" harmoniser, when it has none), a practice track per voice (that voice loud, the others
  0.3, a bar of count-in, the choir's key −5…+6, SATB or SAT, slower) played or sent/saved one by one or all at once, the lead
  sheet (`assets/lead-sheet.js` with `tests/lead-sheet.test.mjs`: chords over the solfa, the words under it, a line a syllable,
  in the key as written, sent with the staff score and the rehearsal track in one message to the choir group), the parts
  PDF (`renderPartsPdf`: the four voices in solfa stacked a system at a time, each bar padded to its widest voice,
  `kit-rules.js` `stackedLines`, named from the soprano's doh) and one choir link (the sheet's share link with `&learn=1`,
  `choirLink`). The shared sheet (`app/sheet`, `assets/sheet.js` `setupLearn`) has "Learn your part" on any sheet with parts:
  the singer picks a voice (kept as `nf.shared.part`), hears it loud, and saves their own track; no account. Tracks are made on
  the device by `assets/part-audio.js` (the rehearsal piano, live or rendered, Ogg Opus by WebCodecs else WAV), which the carol
  pack plays through too. Phone: not yet.
- Instruments (web `/app` only; phone not yet): the rehearsal player sounds each part on its own instrument, the piano
  everyone's and saxophone, trumpet, violin, cello and guitar Pro's (pure `assets/instruments.js`, `tests/instruments.test.mjs`:
  presets Piano, Orchestra (violin, trumpet, sax, cello), Strings, Horns, Band, then any part on its own; a member's choice kept
  in `nf.web.instruments` and played only while Pro, the piano standing in otherwise; a locked chip or option opens the plans,
  counted "Tapped locked instrument"). Drawn twice from one state, in Rehearse (`#rh-instruments`) and on the four-parts view
  (`#parts-instruments`); app.js `renderInstruments`/`applyInstruments`, re-applied when the plan changes. The samples are
  rendered by `tools/build-instrument-samples.py` from MuseScore_General.sf3 (MIT, its notice in
  `web-site/assets/instruments/LICENSE.txt`) at the piano's 17 notes, mono 22 050 Hz MP3s; a held instrument's notes carry a
  seamless loop (`tuning.json` `loop`) that choir.js `instrumentNote` repeats while the note is held, then lets go; an
  instrument is fetched only when a part is set to it, and the piano plays a part until it has loaded or if it cannot
  (`loadInstrument`, `setVoiceInstrument`; bump `INSTRUMENT_VERSION` when the packs are rebuilt). The rehearsal kit, the
  carol pack, Practice and the piano roll's keys stay on the piano.
- Live Tonic Solfa is Pro's (web `/app?view=live`, `assets/live-solfa-view.js` + `live-solfa.css`, loaded on first open; the
  pure `assets/live-solfa.js`, `tests/live-solfa.test.mjs`): the microphone read in the browser (`pitch-track.js`'s YIN, nothing
  recorded or sent), a note held 110 ms within 0.6 st becomes a note, the doh is chosen or sung (the first note held 500 ms,
  which also sets the singer's own tuning), and the notes are named by the solfa engine (`choir.js` `label`, octave marks and
  all, renamed as the next note shows where a chromatic went); the syllable now, the tuning word and cents, the modulator
  needle and the line to copy. The server meters it (`Application/LiveSolfa`, `LiveSolfaController`, `LiveSolfaSession`
  rows, gone with the account): `GET /api/live-solfa` (Pro, the limits, seconds left today, when they come back), `POST
  …/sessions` (403 `LIVE_SOLFA_PRO_ONLY` or `LIVE_SOLFA_DAY_USED`; ends any other of the account's), `…/{id}/beat` every 15 s
  and `…/{id}/end`; a session runs at most 3 minutes (`LiveSolfaRules.SessionSeconds`), a member 30 a local day
  (`DailySeconds`, `users.TimeZone`, else `X-Time-Zone`, else Lagos), counted on the server's clock from its start to its
  latest beat; the view stops when a beat says so, when its own countdown ends, or after two unanswered beats. A free
  account or a visitor is shown what it is and Pro. Ways in: Practice's "Live Tonic Solfa" tile (a Pro chip for a free
  account) and the tool page `/tools/live-tonic-solfa`, now a With Pro page (`pro: true`, `openPath`) with one button into
  the view; the home page's and every page's footer link that page.
- Write a song and Practice grooves (9 Dec 2026, opened the same day; `Application/Music`, `Infrastructure/Music`,
  `MusicController` `api/music`, `MusicSong`/`MusicGroove` rows, gone with the account): off until `Music__Enabled`
  (deploy variable `MUSIC_ENABLED`, `ops/env/api.map`; every route `MUSIC_OFF` but the anonymous status, and the clients
  say Coming soon) and `ElevenLabs__ApiKey`; nothing ElevenLabs made is downloadable while `Music__AllowDownload` is off.
  Switching on is `MUSIC_ENABLED=true` and `MUSIC_OPEN = true` (`tools/blog/lib/site.mjs`) with a rebuild, the home strip
  pasted again and `llms.txt` by hand (docs/DEPLOYMENT.md §3.7): every static line (the tool pages, their FAQ and JSON-LD,
  the home strip, the guide, llms-full) says "coming soon to Pro" while the constant is false, never a date, and the web
  app's (Pro's lists in `pricing.js` and /app, the account note: `data-music-perk`) read `GET /api/music` `enabled`.
  A song: words or an idea, a style (`MusicPresets`, never an artist, song, album or label), English or Yoruba, 4/4 or 3/4,
  one solo voice; Claude drafts the words when none are given and plans it (`MusicWriter`, `music-writer.md`; the plan
  built in code, `MusicPlanner`), `MusicWorker` (`MusicSteps`, each paid step claimed first, two at once) has ElevenLabs
  Music compose it (`ElevenLabsMusicClient` over `OutboundResilience.ElevenLabs`), and `SubmitWrittenSongCommand` reads it
  as a song is read (the words sent as `known_words`, ElevenLabs' `words_timestamps`, which it returns only when asked: `with_timestamps`; each word's start also cuts a note held across it on one pitch, ours by `vocal.known_word_starts` and the second reading's by `sheetsage_sheet.split_at_words`, so "ye ye" is two notes, not one stretched), so it is filed as a sheet with solfa, staff, SATB parts and the band
  kept as its backing. A groove: a percussion-only loop in a feel (`MusicPresets.GrooveFeels`, or custom words) fitted to a
  sheet's tempo in whole bars by the worker (`POST /v1/groove/fit`, `app/pipeline/groove.py`, 422 `groove_off_tempo`) and
  played under it (`POST|GET /api/library/{id}/groove`, one a sheet). A song's recording goes when its owner deletes its
  sheet (`DeleteTranscriptionCommand`, `MusicSong.ForgetAudio`, the file by `BackingCleanupInterceptor`; the row kept for
  the counts; a Save replacing the filed copy keeps it) or with the account. Allowance (`MusicAllowance`): Pro 10 songs and 30
  grooves a UTC month, a free account one song and one groove ever (per account, inbox and device), 2 in the making an
  account, `Music__SongsPerDay` (300) in all, failures free, never a transcription's charge. Web `/app?view=write`
  (`assets/write-song-view.js`, `write-song.js` + `.css`) and the sheet's "Practice groove" tile (`assets/groove.js`); the
  console's Music page (`/music`, `GET /api/admin/analytics/music`). Promotion: `/tools/write-a-song`
  and `/tools/practice-grooves` (With Pro pages, `render-tools.mjs`; samples in `web-site/assets/samples/`: an English solo
  chorus read by the real engine with its solfa, staff and recording, and a highlife groove), the home strip
  (`writeStrip`) and every footer, the apps guide's section, Pro's lists (`pricing.js`, /app), privacy ("Write a song and
  practice grooves": the words, idea and style go to ElevenLabs, never a recording of the person; the request to Anthropic;
  the recording kept until its sheet is deleted or 30 days after the account closes),
  terms §5, §6, §10, §14, §16 (made with AI by ElevenLabs Music), docs/STORE_LISTING.md, and ten blog topics (migration
  `QueueWriteASongBlogTopics`, told it was open by `OpenWriteASongBlogTopics`, which put two launch topics in front, and ten
  more by `MoreWriteASongBlogTopics`, a song for an occasion or a way to write one: never an artist). The launch card (`assets/news-card.js` + `.css`, `tests/news-card.test.mjs`; spec
  `docs/superpowers/specs/2026-12-09-write-a-song-news-card-design.md`): "New: Write a song" once, 6 s in, on the home page
  (`data-auto`, Try it to the tool page) and /app Home (app.js `offerNewsCard`, Try it opens the write view), while
  `GET /api/music` says open, never over the cookie notice, the install nudge, a dialog, the recorder or an open chat
  (`NfIntercom.isOpen`; checked again while shown, and it steps away unanswered; the chat button steps up over it, support.js
  `place`; z-index 40, under /app's toasts and dialogs), gone after Try it or ×, at most 3 page views in sight
  (`nf.news.writeASong`; none where storage cannot keep a no), not to an account that has made a song (the home page leaves
  a browser signed in to /app), none after 31 Jan 2027; counted "Write a song card: shown|tap|hide". Phone (JS only, an
  OTA; spec `docs/superpowers/specs/2026-12-09-phone-write-a-song-design.md`): `screens/WriteSongScreen` (route `WriteSong`,
  the web's rules in `lib/writeSong`, same tests; a song on its way read every 5 s while in front, ready opens its sheet,
  Your songs plays a recording from a cache file), Home's "Write a song" chip and Profile's row while `GET /api/music` says
  on (`lib/musicHome`); Result › More "Practice groove" (`components/result/GrooveSheet`) makes one, and the groove plays in
  the backing's place on the second player (`useBacking` `wrapSec`: looped natively, placed by `lib/groove` `grooveAt`, the
  drift measured round the loop; Song backing · Groove chips when a sheet has both, the groove in any key), no launch card.
- Seasonal offers (board p-halloween-offer; `Application/Offers`, `Infrastructure/Offers`): an `Offer` row (template
  `halloween`/`christmas`/`blackfriday`, percent, Pro Monthly/Yearly, `StartsAtUtc`, `LastDay`, the email's words with `{pct}`) is a lower
  Pro price on the web only — dollar plans, never naira, choir, one song or Google Play.
  `OfferPricing` rounds down to the plan's own ending ($9.99→$6.99, $79→$55); `OfferWindow` ends it at midnight after
  `LastDay` in each person's own zone (`users.TimeZone`, a visitor's `X-Time-Zone`, else London; capped at UTC−12), one
  enabled offer at a time, and only while its season flag (the template's key) is on for everyone (`OfferSeason`: off, it
  shows nowhere, checkout charges the usual price, its email waits and a link says it has ended; the console says why).
  Black Friday (`OfferTemplates.BlackFriday`, last day 30 November, default start that week's Monday) has no season
  (`OfferTemplate.SeasonFlag` null), so its own dates are its whole window; it wears NoteFusion's blue (email skin, web
  `data-offer="blackfriday"`, header art `web-site/email/season-blackfriday.png`, the console's `/offer/` copy). `GET /api/offers/current` (anonymous too) is what the clients read; checkout takes `offerKey`
  and stamps `PaymentTransaction.OfferId` (refused `BILLING_OFFER_ENDED`; a session opened before the end is handed back
  for the reuse window, and a payment is verified against its own amount). Web: `assets/offer.js`/`.css`, loaded only
  while one runs: /app's Home strip with the countdown for free accounts, `?offer=&m=` (click → `POST /api/offers/click`,
  then the plans), offer tags and struck prices in the plans, and the website's Pro cards. Console Money › Offers
  (`web-admin/src/app/(console)/offers`; `/api/admin/offers`: create from a template, preview, test, audience, send and
  switch on behind a fresh unlock, pause, progress). Send snapshots `OfferEmail` rows (free and lapsed Pro by default;
  "Pro now" a tick; never naira, no country, opted out, store/choir Pro, or an outreach email in the last 7 days), and
  `OfferEmailWorker` sends them as optional mail (`EmailKind.Offer`, held by the quota) 09:00–19:00 in each person's time,
  lapsed first, skipping anyone who bought or ended. The email (`BrandedEmailTemplate.Offer`, header
  `web-site/email/season-*.png`) needs `Email__PostalAddress` (the footer's postal address, "NoteFusion · {it}"; production's compose default is
  651 N Broad Street, Middletown, DE 19709, USA; Send is refused while it is blank) and its unsubscribe is the founder-notes `EmailOptOut`, shown as "Notes and offers from NoteFusion".
  Opens, clicks and purchases are counted: a sent email (never a preview or test) carries a 1×1 GIF,
  `GET /api/offers/o/{token}` (`RecordOfferOpenCommand`, first load only, `OfferEmail.OpenedAtUtc`; a click counts as an open).
  Near the end an admin sends the last call (`POST /api/admin/offers/{id}/last-call`, fresh unlock, once, after Send; audit
  `SendOfferLastCall`): `OfferEmail.Round` `LastCall` rows (unique offer+account+round) for the email's groups as the audience
  reads now, less buyers; a launch row still queued is skipped `LastCallInstead` (never both). Its words are the offer's
  `LastCall*` (the template's `LastCallWords` until saved, lock when sent); the email says "ends", shows a live countdown
  (`GET /api/offers/countdown?o={key}&m={token}`: `OfferCountdown`, an animated GIF drawn at each load, a minute of frames to
  the person's own midnight, our own 5×7 digits and GIF encoder, no image library or fonts) and the usual price after; the
  worker sends last calls first. The console's Offers page: Last call (words, Send, its counts) and Who opened
  (`GET …/recipients?round=&filter=opened|clicked|bought|all&channel=email|push`, the people, newest open first).
  Either email can go as a notification too (`POST /api/admin/offers/{id}/push {round, phones}`, fresh unlock, once per round,
  after its email; audit `SendOfferPush`; console "As a notification"): `OfferEmail.Channel` `WebPush`/`PhoneAndWebPush` rows
  (unique offer+account+round+channel) for the email's groups less buyers, only accounts with a web app browser subscribed or,
  ticked, a phone. Not mail: the quota never holds it, the worker sends them first, 09:00–19:00 local; the email's subject and
  preview line (`OfferPushComposer`). The web's (`kind:"offer"`, tag `nf-offer-{key}-{round}`) opens `/app?offer=&m=`, its tap
  counted as the button's (app.js opens it from an open tab too); a phone's opens the app's Upgrade screen (Google Play does not
  let an app send its users to pay outside Play, so phones are off unless ticked) and reports its tap with `offerToken`
  (`lib/notificationLink` → `POST /api/offers/click`). Nowhere to show it at its turn: skipped `NoDevice`.
- Email quota (`Application/Common/EmailBudget`, `Infrastructure/Email/EmailQuota`): every email Resend accepts is an
  `email_sends` row (kind + time); optional mail (welcome, waitlist, checkout reminder, failed-job tips, outreach) goes only
  while each capped window — last 24 h `Email__DailyLimit` (100), 7 days `Email__WeeklyLimit` (none), 31 days
  `Email__MonthlyLimit` (3000) — is under `Email__OptionalShare` (0.6) of its cap, counting every kind. Essential mail a
  stranger can cause has ceilings too, so a script cannot spend the room a receipt needs (`EmailBudget.Share`, asked of every
  email in `EmailSender.TrySendAsync` through `IEmailQuota.AllowsAsync`): sign-up mail (a verification code, the "already
  registered" notice) stops at `Email__SignUpShare` (0.75), and the sign-up form then answers `AUTH_EMAIL_BUSY` before any
  account is made, for every address alike; mail an account has sent to itself (reset link, password-changed, payment-failed,
  the deletion page's `EmailKind.AccountDeletion`) at `Email__AccountShare` (0.9); one inbox is sent at most 8 of those in
  24 h (`email_sends.RecipientHash`, a SHA-256, never the address); and the assistant's hand-overs to the admins
  (`EmailKind.AdminNotice`, `SendAdminNoticeAsync`) at 12 a day, the console and phones told regardless. Receipts, expiry,
  the admins' codes and alerts, backup mail and what a person sends from the console always send. Batches ask `IEmailQuota`
  before claiming, so held mail stays due (outreach holds both channels); inline welcome/waitlist is skipped. Usage on System Health.
  Two streams (`EmailStreams`, `Infrastructure/Email/RoutingEmailTransport`, docs/DEPLOYMENT.md §3.0): marketing mail
  (`EmailStreams.IsPromotional`: offers, announcements/library templates, outreach, Advisor follow-ups, the checkout
  reminder; `EmailMessage.Promotional`, set by `EmailSender`) goes through Resend only, from `Email__PromotionalDomain` when
  set (replies to the real inbox), as Cloudflare Email Service allows transactional mail only; everything else goes through
  Cloudflare (`CloudflareEmailTransport`, REST `…/email/sending/send`, never retried: no idempotency key; on when
  `Email__CloudflareAccountId` + `__CloudflareApiToken`, `Email__UseCloudflare=false` off) and through Resend when Cloudflare
  refused it for a reason of its own or was unreachable before anything left (`EmailDeliveryException.Refused`/
  `ProviderUnavailable`; never after a timeout once sent, never on a 400). `email_sends.Provider` records who took each
  email; while split (`EmailQuotaSettings.SplitStreams`) Resend's windows count only Resend's rows and the transactional
  stream has `Email__TransactionalDailyLimit` (1000) / `__TransactionalMonthlyLimit`, each kind measured on its own
  stream's windows; System Health, the broadcast's pace and Write's refusal read `EmailWindowUsage.Stream`. Mail › Sent
  reads Resend only.
  The console's Mail (`/inbox`): Inbox (Resend inbound) and Sent (`?box=sent`, Resend's own sent log read by
  `ResendSentMailService`, `GET /api/admin/inbox/sent[/{id}]`, each with its latest event): a code in a subject is masked and
  the body of a code, password reset or deletion-confirmation email is never sent (`SentMailPrivacy`, whose subjects the templates use).
  Write (`ComposePanel`, `POST /api/admin/inbox/compose`, fresh unlock, `ComposeEmailCommand`): a plain letter to anyone, account
  or not, from any name at the sending domain (`OutgoingLetter`, `BrandedEmailTemplate.Letter`: no logo, the admin's words, links
  made clickable; `EmailMessage.FromAddress`, replies to that From; the From remembered per browser, `nf.console.composeFrom`), up to
  20 addresses each its own copy, refused whole (`EMAIL_LIMIT_REACHED`) when it would pass any window's limit, in the audit log.
  Every branded email is one standard shell (`BrandedEmailTemplate.Layout`, restyled 26 Nov 2026): the blue mark
  (`web-site/email/logo-blue.png`) and live wordmark over a white 600 px card, an optional picture across its top
  (`EmailHero`), one short heading, a few short paragraphs, one bulletproof button, a quiet footer (`MarketingFooter` on
  offers, founder notes and templates: why it came, the one-click unsubscribe, the postal address); dark-mode classes; never a
  dash as punctuation in a subject, body or plain-text part (`EmailTemplateLibraryTests` renders every email and fails on
  one; `NF_EMAIL_DUMP_DIR` writes them all as HTML). The email library (`Application/Inbox/Templates/EmailTemplates`, the
  one list): templates ("1,000 users"; Christmas: "the carols are ready", "learn your part", "Merry Christmas") with their
  words (subject, heading and body editable, the button fixed) and the pictures each allows, files in `web-site/email/`
  (`1k-*.jpg` the five 1,000 flyers, `xmas-*.jpg`, each under 200 KB, alt text kept), or none; a picture key is checked
  against its template (`EMAIL_IMAGE_NOT_ALLOWED`) so no outside address is ever embedded. `GET /api/admin/mail/templates`,
  `POST …/templates/preview` (the sender's own renderer, `IAnnouncementEmailRenderer`); Write takes `templateKey`/`imageKey`/
  `heading` too (`BrandedEmailTemplate.Announcement`, from the admin's From, an account's copy with the founder-notes
  unsubscribe, an account that turned email off skipped). Mail's Everyone tab (`?box=everyone`, `BroadcastPanel`): "Send
  to everyone" (`POST /api/admin/mail/broadcasts`, fresh unlock, audit `SendBroadcast`; `…/{id}/stop`, `StopBroadcast`)
  queues one `EmailBroadcastRecipient` per account (`EmailBroadcast`; unique broadcast+account; `BroadcastAudience`: active,
  verified, not closed, not opted out, admins and `IsInternal` only when ticked; the count shown first,
  `GET …/broadcasts/audience`), refused without `Email__PostalAddress` (`BROADCAST_POSTAL_ADDRESS_MISSING`) or with the same
  template's unstopped send under 180 days old (`BROADCAST_ALREADY_SENT`). `EmailBroadcastWorker` (`BroadcastService`,
  `Broadcasts__Enabled`/`__BatchSize` 100/`__IntervalMinutes` 5) sends them as `EmailKind.Announcement`, optional mail the
  quota holds (the run stops at the first "no", no try spent), 09:00 to 19:00 in each person's own zone, each checked again
  at their turn (opted out, closed: skipped), a refused one tried twice; `GET …/broadcasts` shows queued/sent/skipped/failed
  and the days left at the quota's optional room a day (`BroadcastRules.PerDay`). The console's CSP lets images come from
  `https://notefusion.studio` itself (the library's thumbnails).
- Closing an account is not erasing it (`Application/Me/AccountClosure`): the owner's Delete (app `DELETE /api/me`, the web
  app's link and `/delete-account`, `DeleteMyAccountCommand`/`DeleteAccountRequestCommand`) closes it (`User.ClosedAtUtc`:
  inactive, every token issued before refused, refresh tokens revoked, phones and browsers dropped, its share and folder
  links 404, sign-in answers `AUTH_ACCOUNT_CLOSED`) and keeps everything `AccountClosure.GraceDays` (30); only an admin
  restores it (`POST /api/admin/users/{id}/restore`, fresh unlock, audit `RestoreAccount`; the owner cannot, and a
  suspension's Reactivate refuses a closed account, `ADMIN_ACCOUNT_CLOSED`). `ClosedAccountWorker` (every 6 h,
  `PurgeClosedAccountsCommand`) then erases it as deletion always did (library, folder links, app events, activity, one
  nameless `account_deleted` row, the user row and its cascades; payment rows carry no link and stay), unless an admin's
  legal hold keeps it (`User.LegalHoldAtUtc`/`LegalHoldReason`, `POST /api/admin/users/{id}/legal-hold {hold, reason}`,
  fresh unlock, audit `PlaceLegalHold`/`LiftLegalHold`; a reason is required; the owner is not told). The console: the
  account's Closed and Legal hold badges, banners, Restore account and Legal hold buttons, and the Users page's Closed
  accounts card (`GET /api/admin/accounts/closed`). The privacy policy, terms §17, the deletion page and both apps' delete
  wording say so. Users can always close their account (Google Play and the data-protection laws require it).
- The activity log (board-less; `Core/Entities/UserActivity`, `Application/Activity`): what accounts do, recorded where it
  happens so no client can lose it. `TokenIssuer.IssueForSignIn` writes every fresh sign-in (`sign_in`, method + client;
  a refresh or password change issues tokens but is not one; sign-ups `sign_up`), and `Api/Common/UserActivityFilter`
  (global) writes every successful signed-in POST/PUT/PATCH/DELETE as `controller.action` with its route ids — never the
  body — plus GETs marked `[RecordActivity]` (opening a sheet); admin routes (their own audit log) and `[NoActivity]`
  ones (already recorded elsewhere: submits, saves, sign-ins, events, device heartbeats) are left out; `POST /api/billing/confirm`,
  asked on every return to the app, writes "Came back from a checkout" itself only for a checkout in flight, once per
  checkout, naming its plan (`ConfirmPaymentCommandHandler.RecordReturnAsync`). Readable lines in
  `ActivityNames` (a name without one shows as itself). The phone sends every action first-party too
  (`lib/appEvents`: each `logAnalyticsEvent`, screen views, record/play/save/share/export, checkout, settings, errors
  shown; ids per event, written to the phone 600 ms after the tap (one write for the taps of a moment, at once on going to the background), kept until a 2xx, retried, cleared after a sign-out flush), and the website's `track.js` keeps its
  queue in storage with ids and retries (a page-leave beacon carries the token, validated by `WebEventsController`).
  `AppEvent`/`WebEvent.ClientId` make a resent event count once; web `ageMs` is believed up to a week; the web-events
  limit is 300 a minute per address. The Activity feed (`GetActivityFeedQuery`: kinds signup, login = every sign-in,
  transcription, saved, payment, activity, app, action), the overview's Recent activity and an account's journey read it
  all (phone events the server also records, `ActivityNames.ServerTwinAppEvents`, are left out of the feeds). The feed
  filters by name or email, account (`?userId=`), days and phone/web; the console's Activity opens on Insights
  (`GET /api/admin/activity/insights`, `GetActivityInsightsQuery`, ≤ 92 days, customers only, background app events left
  out): actions and people against the window before, phone against web, a day at a time, the hours (WAT), the commonest
  actions with how many people and where, the phone screens opened and the most active people. Kept
  `UserActivity.RetentionDays` (730); deleting an account deletes its rows and leaves one nameless `account_deleted`.
  The migration backfilled past sign-ins from refresh tokens that replaced none.
- Cookie consent, for everyone, on every page of the site and the web app (`web-site/assets/consent.js`, loaded first in
  `<head>`: `tools/blog/lib/layout.mjs` and each hand-written page): a bottom banner on the first visit, Reject and Accept
  side by side and equal, the choice in `nf.consent` and `window.NfConsent` (`state`, `analytics`, `onChange`, `open`);
  every footer's "Cookie settings" (`[data-consent-open]`, `/privacy#cookies` without script) opens it again. Until a
  choice no ad loads; then the Adsterra ads on the hymn, blog and tool pages load whichever the answer
  (`assets/site-ads.js`, the owner's choice, 25 Nov 2026), and Reject turns off only our own analytics. `track.js` stores and sends nothing
  until Accept (the page's `nfTrack` calls wait in memory and go once accepted), nothing at all after a Reject or without
  the consent script, and a later Reject forgets `nf.web.visitor`/`nf.web.events` (tests in `track-beacon.test.mjs`).
  What the site needs to work is kept whatever the choice: the tokens, `nf.web.device` (the free preview's and free
  allowance's device), and settings. The privacy policy's "Cookies and browser storage" (`#cookies`) says so.
- Error reports go to Sentry (docs/DEPLOYMENT.md, "Error reports"), one project per surface, each off until its DSN is
  set: the API (`Sentry__Dsn` from `SENTRY_DSN_API`; unhandled exceptions and `LogError` lines, SendDefaultPii off, every
  email address masked by `Api/Common/SentryScrub`; the SDK's own background transport is the one outside client not
  behind OutboundResilience), the worker (`NF_SENTRY_DSN`, `app.telemetry`: crashed jobs and 5xx only, no bodies or
  locals, URLs and emails masked), `/app` only on the web (`assets/errors.js`: nothing loads until the site's own code
  throws, then the self-hosted `assets/vendor` bundle; `deploy-web.yml` writes `SENTRY_DSN_WEB` into the deployed page)
  and the phone (`App.tsx`, IP address, the account's id (`Sentry.setUser`, nothing else) and recordings of 1 in 20
  sessions and 1 in 10 with an error (a sampled session is screenshotted every second from its start, which taps felt) that show the screen as it was except password fields and Admin, its sheets
  included (`lib/replayPrivacy`: `SecretField`, `PrivateArea`, `MaskIfPrivate` on `Sentry.Mask`; a build without the native
  mask view keeps masking everything), as the privacy policy says; source maps from the
  `@sentry/react-native/expo` plugin on store builds and `eas env:exec production 'npm run update:production'`
  for OTA, which reads `SENTRY_AUTH_TOKEN`/`ORG`/`PROJECT` from EAS; the store build of 20 Oct 2026 dropped `eas.json`'s
  `SENTRY_DISABLE_AUTO_UPLOAD`, and as `eas.json` is part of the Android fingerprint that began a new runtime: while
  phones still run the older store build (runtime `6c685cab`), an OTA is also published with that line put back). Never the public pages. The console's Sessions page (board k-sessions, `/sessions`,
  `GET /api/admin/sessions/recordings|errors…`, `Application/Admin/Sessions`, `Infrastructure/ErrorReports` over
  `OutboundResilience.SentryApi`) reads the recordings and every project's errors with a read-only token
  (`SentryApi__Token`/`__Org` from `SENTRY_API_TOKEN`/`SENTRY_ORG`), plays a recording's MP4 pieces through the API (kept
  nowhere) and links each account; Admins only, behind the console lock; read again every 30 s while open.
- Live support (`Application/Support`, `SupportController` + `AdminSupportController`): one thread per account (`SupportConversation`,
  `UserId` unique) or per website visitor (`X-Support-Key`, a random key the browser keeps; only its SHA-256), `SupportMessage`s of at
  most 2000 characters, 15 a customer in 5 minutes (and the `support` rate limit per address). Each message is told live on the
  `IJobEvents` key `support:{id}` (the customer's `GET /api/support/events`) and to the console (`AdminLiveFeed` "support": the
  Support page and its nav badge); a customer's run of messages pushes the admins' consoles and phones once (again after 2 minutes
  or once read), an answer pushes the customer's phone (`data.screen` "SupportChat") and web app (`/app?support=1`) only when their
  chat is not open. The website and /app no longer use this chat: their `assets/support.js` is Intercom's Messenger (app
  `fvbeyeg4`, US region; the script fetched after the page loads, above the tab bar and the mini player, out of the way of the
  keys and a game on a phone; `/app?support=1` opens it, as does Notes' Chat with us): a visitor chats anonymously, a signed-in
  person (nf.web.tokens' `sub` matching nf.web.account) is booted with user_id, name, email and created_at (seconds), and with
  `intercom_user_jwt` from `GET /api/support/intercom` (`IntercomIdentity`: HS256, `user_id`, `email`, an hour, signed with
  `Intercom__MessengerSecret`; none while it is unset); app.js tells it of a sign-in and a sign-out (`NfIntercom`). `_headers`
  allows Intercom's US hosts; the privacy policy names Intercom and its cookies. Web-admin
  `/support`. Threads go with their account.
  The console's Draft button (`POST /api/admin/support/conversations/{id}/draft`, `DraftSupportReplyCommand`) has Claude draft
  the next reply from the newest 30 messages and the account's facts (plan, free ones left, latest 5 jobs and checkouts; never
  an address, token or payment detail), its rules and the product's facts in `Support/support-writer.md`: the draft fills the
  reply box and "Check first" notes show above it; nothing is sent or saved. The support assistant (`Support/SupportAssistant.cs`,
  `SupportAssistantWorker`, rung as a support message or feedback is saved (`Work.SupportReplies`) and every minute;
  `Support__AutoReplyAfterSeconds` 20, `__FollowUpAfterDays` 2, `__CloseAfterDays` 3, 0 off; nothing without Claude) answers
  at once: a customer message 20 s old (a second line typed straight after is answered with it; at most 2 days old) is looked
  at once (`AutoReplyCheckedAtUtc`, claimed first), whether or not the console has it open; only a person's own answer in the
  thread in the last 12 h keeps it quiet. Answered as the "NoteFusion assistant" (`SupportMessage.Automatic`,
  `SupportMessageDto.automatic`; the console marks it, the clients show the name) when the facts answer it (support-writer.md
  "When you answer by yourself": `canResolve`); otherwise the customer is told a person will reply and every admin is emailed
  "Support needs you: …" (essential mail, `SupportConsoleUrl`), once until an admin answers (`NeedsPersonSinceUtc`; such a thread
  is never checked in on or closed); Claude failing or the day's 3 answers used emails the admins and says nothing. The
  customer is told as for an admin's answer (`SupportRules.TellCustomerAsync`), the thread left unread. Every
  30 minutes it checks in on what went quiet: our answer 2 days old, Claude asked "still open?" (`complaint`, `problem`): a
  complaint gets a note in the chat and an email (`EmailKind.SupportFollowUp`, optional mail held by the quota: nothing is
  claimed while it holds; to an account's address or the one a visitor left) saying it closes in 3 days if we hear nothing
  (`FollowUpSentAtUtc`; cleared when the customer writes or an admin answers), and is closed then; anything else is closed
  quietly. The typical reply time counts people's answers only. Feedback is answered too (`Feedback/FeedbackAssistant.cs`, `AnswerFeedbackCommand`, in the same minute's run; `Support__FeedbackReplies`): every row `AdminAttentionRules.NeedsAnswer` picks, at most 2 days old, is claimed once (`UserFeedback.AssistantCheckedAtUtc`; rows from before were marked by the migration) and answered in the person's chat as the assistant ("About your feedback: …", support-writer.md in its answer-feedback mode: answers only, never granting or promising anything), at most 3 an account a day; when it needs a person (Claude says so, could not answer, or the day's replies are used) every admin is emailed "Feedback needs you: …" (essential mail) and the console's Feedback row says Needs you and why. Every in-app use of Claude goes through
  `Common/Ai/IClaude` (`Infrastructure/Ai/ClaudeClient`: the Social page's `Anthropic__ApiKey`/`__Model`, a JSON schema answer,
  the system prompt cached, `OutboundResilience.Anthropic`; `AI_OFF` without the key).
  Pictures (`Support/SupportPictures.cs`; `POST /api/support/pictures` and the console's `…/conversations/{id}/pictures`,
  multipart `picture` + the message's fields; `GET /api/support/pictures/{messageId}` for the thread's own customer, by
  token or visitor key, else 404 as if none, and `/api/admin/support/pictures/{messageId}`): a JPEG, PNG or WebP of at
  most 5 MB, read for its bytes alone (never its name or Content-Type): its signature, then Skia's own reading of the
  format must agree, one frame, at most 12,000 px a side and 25 MP by its header before a pixel is decoded
  (`SupportPictureRules`), then drawn afresh (`Infrastructure/Media/SupportPictureMaker`, two at once): upright, at most
  1600 px, on white, a new JPEG with no metadata or trailing bytes. Only that JPEG is kept, in the profile photos' R2
  bucket (`ISupportPictureStore` = `R2SupportPictureStore`, `support/{u/<account>|v/<visitor thread>}/{128 random
  bits}.jpg`, `private, no-store`; that bucket is public, so the name never leaves the server: `SupportMessage.PictureKey`,
  with `PictureWidth`/`PictureHeight`, its `Body` may be empty; no R2, no pictures, `SUPPORT_PICTURE_UNAVAILABLE`); a failed
  save deletes the file again, and `SupportPictureCleanupInterceptor` deletes a message's, a thread's or an account's
  folder as the delete commits. Served as `image/jpeg` with the API's nosniff and no-script policy. A customer sends 10
  a day; website visitors 100 a day in all (`SUPPORT_PICTURE_LIMIT`, `SUPPORT_PICTURE_BUSY`). Words-only readers see
  `[Picture]` (`SupportPictureRules.Said`: pushes, the inbox row, the admins' email, Claude's transcript; support-writer.md:
  the assistant cannot see it and hands such a question to a person). Clients shrink before sending and show pictures
  from a blob (web `support.js` `pictureProblem`/`shrinkSize`, canvas to a 1600 px JPEG; console `MessagePicture`).
  Typing, read and presence (`Support/SupportTyping.cs`, nothing stored but the customer's `CustomerSeenAtUtc`): the
  customer's chat posts `POST /api/support/typing` (rate limit `support-typing` 45 a minute) and the console
  `…/conversations/{id}/typing` at most every 3 s while typing; the server passes one a typer a thread every 2.5 s
  (`SupportTyping.Pass`, in memory) as the customer stream's `typing` `{name}` (an admin's first name, or the assistant's
  while it writes an answer) or the console feed's `support-typing` `{conversationId}` (web-admin `followSupportTyping`);
  clients show three dots for 6 s after the last, gone when the message lands. Each message's `seen` is the other side's
  read stamp past it (`CustomerReadAtUtc` / `AdminReadAtUtc`); the customer's read is marked only while the Messages view
  is in sight (`GET …/thread?seen=false` otherwise: the button's dot, a hidden tab), which tells the console when our
  answers turned Seen, and an admin opening the thread tells the customer's stream `read`. The console shows the customer
  Online while their chat's stream is held in sight (`IJobEvents.IsLooking`), else last seen (`CustomerSeenAtUtc`: their
  stream opening and closing, reads, typing, writing); the customer sees the team Online while an admin used the console
  in the last 5 minutes (admins' `LastSeenAtUtc`), else last seen (`SupportThreadDto.teamOnline`/`teamLastSeenAtUtc`).
  Web addresses in a message are links on every side (http(s) or www., trailing punctuation left out, new tab, `rel`
  noopener noreferrer nofollow ugc; web `support.js` `linkParts`/`lastSeen` ↔ console `lib/chatText`, same cases).
  The phone's chat is Intercom's Messenger too (Android; @intercom/intercom-react-native 11.2.0, SDK 19.1.0, pinned; its Expo
  plugin in app.json starts it in MainApplication with app `fvbeyeg4`, US). Intercom's push is kept out: its plugin always adds
  an FCM service (and the SDK's `intercom-sdk-fcm` declares one), which `plugins/withoutIntercomPush` removes, listed before it
  so its mods run after, so expo-notifications stays the only FCM service. `lib/intercom` (rules in `lib/intercomRules`,
  tested) follows the session from `lib/auth`: signed out, an unidentified visitor; signed in, `setUserJwt` with
  `GET /api/support/intercom?platform=android` (HS256, `user_id` + `email`, an hour, signed with the environment variable
  `INTERCOM_SECRET_KEY`, `IntercomOptions.AndroidSecret`, server only, never in the app; nulls while unset, when the person
  stays a visitor), then `loginUserWithUserAttributes({userId, email})` and `setUserJwtProvider` for a fresh one; a sign-out or
  expired session `logout()` then a visitor again. The launcher is VISIBLE on Home (above the tab bar and the ad strip,
  `setLauncherRoom`), Profile and Help only (`launcherShownOn`, from the navigator's route); every "Chat with us" (Profile,
  Help, Settings' email row, Notes' blocked/paused box) is `openMessenger()` (`present()`; the website's chat in a build
  without it), and a push with `screen` "SupportChat" from the server's own chat opens it. Push `AdminSupport` (an admin: the
  console's Support page) is unchanged. The server's own chat stays for older app builds.
  Home's one-time `components/WhatsNew` sheet (Android, never the first session or over another sheet, `lib/whatsNew`) shows
  transcribing from any app (Listen tile / floating button) and Find the key.
- The publishing studio (console `/studio`, docs/ARRANGEME.md; `Application/Admin/Studio`, `AdminStudioController`,
  `StudioProject` rows, worker `app/studio` + `app/api/studio.py`): arrangements of ArrangeMe-approved songs for sale there,
  admins only. A song's catalogue words are kept as pasted (title, artist, writer credit, the copyright notice word for word;
  arranger default "NoteFusion Editions"), it is read once by `/v1/transcribe[/link]` with `priority=studio` (the queue's
  lowest lane, `PRIORITY_STUDIO`, started only while no other job is waiting or running; no callback; its own API client
  `StudioEngineClient` on `OutboundResilience.Studio`'s breaker), and never becomes a user's job, charge or library sheet; the
  engine's user path is unchanged. While it is read the page shows the engine's own progress (`readingPercent`: fetching to 10%,
  the voice lifted out to 55%, the read the rest; 99 at most until the reading is in hand) and, while it waits, how many are ahead. Leaving the page loses nothing: once the API has the file the read goes on
  (its own calls ignore the request's cancellation), and `StudioReadsWorker` (every 30 s, `FollowStudioReadsCommand` over the
  shared `StudioReads.FollowAsync`) keeps the reading when it ends, page open or not (the worker holds a result 15 min only). `POST /v1/studio/arrange` arranges the kept reading (SATB choir: `harmony.harmonise`
  voicing, typed hyphenated words one syllable a note, a held close; easy piano: one sharp or flat at most, the right hand
  C4–C6, root-and-fifth left hand from the song's chords) with rhythms on eighths (`rhythm.for_print`), engraves it with
  Verovio (US Letter, Liberation Serif, the title block, credits and copyright footer drawn word for word, the bottom 3/8"
  clear for ArrangeMe's watermark; `server/THIRD_PARTY.md`) and checks it against ArrangeMe's rules (`checks.py`). The admin
  downloads the PDF and uploads it on ArrangeMe by hand; copyrighted arrangements are ArrangeMe-only.
- Rate limits (`Api/RateLimiting/AuthRateLimiting`: sliding windows per address, an IPv6 /64 as one, answered 429
  `RATE_LIMITED`, which the phone's outbox waits out and resends): credentials 15 a minute, the email routes 5 in 15
  minutes, registration 10 an hour, `submit` 30 a minute on uploads, previews, graded takes and harmonies (each metered
  per account or device further in; this is the ceiling on one address filling the worker's queue), `link-info` 20 a
  minute on link lookups and on link submits (a section given is looked up on the worker too), `support` 20 a minute on
  chat messages and feedback. Counted in the handlers besides: feedback 20 an hour an account (`FEEDBACK_TOO_MANY`),
  new chats from website visitors 30 an hour in all (`SUPPORT_BUSY`; a visitor is only a key its browser made up, an
  account's thread is never refused), and a visitor's previews per subscriber (`NetworkAddress.Subscriber`).
- Wire contract is **camelCase**; the C# `ApiError` envelope is `{code, message, details?}`.
  The mobile `src/api/types.ts` mirrors the C# DTOs exactly — change both together.
- No secret ever in the repository: `.github/workflows/secret-scan.yml` (gitleaks, `.gitleaks.toml`) fails pull requests,
  main and the first job of every deploy on a finding (docs/DEPLOYMENT.md, "Secret scanning").
  **Never commit or push an `appsettings*.json`** (`appsettings.json`, `appsettings.Development.json`, any project's):
  they are in `.gitignore`, never `git add -f` one, and secret-scan's first step fails a change that tracks one; their
  keys belong in the environment.
  Every workflow action is pinned to a commit SHA (version in a comment), and the SSH steps check the server's ECDSA
  host key against the variable `EC2_HOST_FINGERPRINT` (docs/DEPLOYMENT.md, "Pinning the server's host key").
- Config is env-driven: nested keys use `__` (e.g. `Database__Host`, `TranscriptionApi__BaseUrl`).
  The same image runs in dev and compose with only env changes.
- Web takes sent to be transcribed or marked record with `autoGainControl: false` (recorder.js, app.js Sing it back and
  Learn my part, practice-view, practice-carols, and the modes without a live needle), as the phone does: auto gain
  flattens the level dips and attacks the worker reads. Only Live Tonic Solfa and the modes with a needle (pitch match,
  the range finder) keep it on, because `pitch-track.js` takes anything under `MIN_RMS` as silence.
- **Mobile first, always**: most users arrive on phones. Design, layout and performance are judged at 360–414 px on a
  mid-range Android over 3G/4G first (Lighthouse mobile; budget and how to measure in `web-site/README.md`), desktop
  second. CSS base styles are the phone's, `min-width` queries go upward; tap targets ≥ 44 px, inputs ≥ 16 px, no
  horizontal scroll, dialogs fit `100dvh`; images sized for phones (AVIF/WebP `srcset`), fonts self-hosted
  (`assets/fonts/`), heavy libraries (OSMD, jsPDF, the piano) loaded only when needed; a changed CSS/JS file gets a new `?v=`.
- Web /app's Home is the phone's (7 Dec 2026): the day and the greeting, one big record button, Upload · Song link · Sheet music as chips (Upload opens the picker; the others their panel, with Back to Record), the newest three sheets (`renderHomeRecent`); what is in a recording and its beats in a bar are asked after the take, file or link, in `#ask-dialog` (app.js `askBeforeSending`: the last kind picked, the rarer kinds behind More, the cost under them; closed, a take is kept with Send it again). After a transcription the sheet is the page: Recent and the tip fold away with the studio (`body.is-focus`), and the web shows no weak-result card or "hard to hear" line, no "check the notes" steps, and no Fix a note tile or tap-to-fix (owner's call, 7 Dec 2026; the phone unchanged).
- Web /app's first-week card (`assets/first-week.js`, tested; `#r-first-week` above the verdict question): a fresh result of a
  signed-in account under 7 days old carries "Sing it back" to Practice (singing a drill in week one is the clearest sign of
  coming back, 4.9 times, the Advisor's drivers), until that account opens Practice or puts it away (`nf.web.firstWeek`);
  counted "First week card: shown|practise|hid".
- Web /app: the sign-up's code step is kept ten minutes (`nf.web.verify`) and reopened after a reload; six digits send
  themselves. The shell paints from the account as last seen (`nf.web.account`: /api/me + subscription, the token's own
  `sub` only, written only from the server's answer, dropped with the session); a Pro copy is held (`inert`) until the
  server answers, and everything that reads the plan waits for it. Google's sign-in script is asked for only when the
  sign-in screen shows (app-boot.js signed out, else app.js `loadGoogle`). A yes-or-no is `confirmDialog`
  (`#confirm-dialog`, last in <main>, over any tool), never the browser's confirm(). On Data saver or 2G/3G (`savingData`)
  a sheet's backing is fetched on the first Play. support.js: the 10 s poll asks nothing while the tab is hidden; a
  signed-in person's access token that has run out is renewed before the chat speaks, by asking app.js (`window.NfSession.renew`,
  the one place the single-use refresh token is spent), so a quiet spell does not turn them into a visitor; a stream
  that ends as it opens is retried after 2 s and 4 s, then left to the poll (`reopenAfter`).
  Every call to action on the site and in /app is the phone's NightButton in CSS (`web-site/assets/keys.css`, loaded last on
  every page, `--key-*` tokens): the blue primary on a lip it sinks onto, a top gloss and its glow (a sheen on the few that
  lead a screen), Pro's gold and the solid key alike, quiet buttons the lip and press only; `#view-practice` keeps its own.
  /app feels native through night.css "Native feel" (no overscroll, unselectable chrome, a safe-area top bar, rows that
  press, every dialog a bottom sheet on a phone) and app.js `glideTo` (View Transitions between views, else `.view-in`)
  with an 8 ms `navigator.vibrate` tick on a primary tap where there is one.

## Commands

```bash
# C# API — build & test (no DB needed; tests use SQLite in-memory)
dotnet build NoteFusion.slnx -c Release
dotnet test  NoteFusion.slnx
NOTES_BENCH=1 dotnet test tests/NoteFusion.Tests --filter Category=NotesBench   # Notes benches (real Claude, ANTHROPIC_API_KEY)

# Python ML worker
cd server && python -m pytest -q
cd server && python -m tests.accuracy.report --vocal   # sung/hummed corpus (slow, real inference)

# Mobile — strict type-check
cd mobile && npm run lint          # tsc --noEmit

# Web — the choir page's solfa mirror
node --test web-site/tests/*.test.mjs

# Whole backend stack
docker compose up --build          # api :5080, transcriber :8000, db :5432
```

---

## Working guidelines

Behavioral guidelines to reduce common LLM coding mistakes. Merge with project-specific instructions as needed.

**Tradeoff:** These guidelines bias toward caution over speed. For trivial tasks, use judgment.

## 1. Think Before Coding

**Don't assume. Don't hide confusion. Surface tradeoffs.**

Before implementing:
- State your assumptions explicitly. If uncertain, ask.
- If multiple interpretations exist, present them - don't pick silently.
- If a simpler approach exists, say so. Push back when warranted.
- If something is unclear, stop. Name what's confusing. Ask.

## 2. Simplicity First

**Minimum code that solves the problem. Nothing speculative.**

- No features beyond what was asked.
- No abstractions for single-use code.
- No "flexibility" or "configurability" that wasn't requested.
- No error handling for impossible scenarios.
- If you write 200 lines and it could be 50, rewrite it.

Ask yourself: "Would a senior engineer say this is overcomplicated?" If yes, simplify.

## 3. Surgical Changes

**Touch only what you must. Clean up only your own mess.**

When editing existing code:
- Don't "improve" adjacent code, comments, or formatting.
- Don't refactor things that aren't broken.
- Match existing style, even if you'd do it differently.
- If you notice unrelated dead code, mention it - don't delete it.

When your changes create orphans:
- Remove imports/variables/functions that YOUR changes made unused.
- Don't remove pre-existing dead code unless asked.

The test: Every changed line should trace directly to the user's request.

## 4. Goal-Driven Execution

**Define success criteria. Loop until verified.**

Transform tasks into verifiable goals:
- "Add validation" → "Write tests for invalid inputs, then make them pass"
- "Fix the bug" → "Write a test that reproduces it, then make it pass"
- "Refactor X" → "Ensure tests pass before and after"

For multi-step tasks, state a brief plan:
```
1. [Step] → verify: [check]
2. [Step] → verify: [check]
3. [Step] → verify: [check]
```

Strong success criteria let you loop independently. Weak criteria ("make it work") require constant clarification.

---

**These guidelines are working if:** fewer unnecessary changes in diffs, fewer rewrites due to overcomplication, and clarifying questions come before implementation rather than after mistakes.
