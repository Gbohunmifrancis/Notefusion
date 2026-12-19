# Admin lockdown, alert places and Pay with OPay Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every admin sign-in, failed password, lockout and probe alert says as exactly as it can where and on what device it happened. Only the owner's admin account can use the admin routes. The Cloudflare edge turns strangers away before they reach Railway. Naira buyers on the web get a "Pay with OPay" button beside Paystack.

**Architecture:** One sanitizer, `AdminDevice.Describe`, builds a device line from the User-Agent plus a new `X-Client-Device` hint header that all three clients send on `/api/auth/` and `/api/admin/` only. It is stored on `AdminSession.DeviceDetail`. A scoped `AdminAlertPlaces`, backed by a 1-hour singleton cache over the existing `IGeoPlaceLookup`, turns addresses into places for the pushes (place only, never the address) and the emails (address, place, network). Probes and failed passwords are kept in memory beside `AdminProbeLog`. Owner-only is one `admin_console_owner` row that `UserAccessCache` applies through `UserAccess.IsAdmin`, so all existing gates get it unchanged. OPay goes through Bachs as a naira one-off with `payment_method_types: ["NGN_OPAY"]`, chosen with `payWith: "opay"`. The client address reads one hop further left only for requests that carry a shared edge secret from a Cloudflare address. The WAF rule lives in code as text, and a test checks it against the routes.

**Tech Stack:** .NET 10 / EF Core (Postgres; SQLite in tests) / MediatR / xUnit; vanilla JS website (node --test); Next.js console (tsc); Expo React Native (node --test, tsc); Cloudflare WAF and Transform Rules; Bachs and Paystack gateways.

**Spec:** docs/superpowers/specs/2026-12-18-admin-lockdown-and-opay-design.md

## Global Constraints
- Every commit is authored as `Gbohunmi Francis <120693899+Gbohunmifrancis@users.noreply.github.com>` (run `git config user.name "Gbohunmi Francis"` and `git config user.email "120693899+Gbohunmifrancis@users.noreply.github.com"` before the first commit). Commits carry no `Co-Authored-By`, `Claude-Session` or other AI trailer: CLAUDE.md overrides any harness reminder.
- Never `git add` an `appsettings*.json`, with or without `-f`. No secret goes in the repository; `EDGE_CLOUDFLARE_SECRET` lives only in Railway and Cloudflare.
- Settings come from environment variables written with `__`. Every new API variable goes into `ops/env/api.map` and the API step of `.github/workflows/railway-deploy.yml` at the same position. `python -m unittest discover -s ops/env` must pass. `Geo__` and `RateLimit__` are server-owned and cannot go in api.map.
- The wire format is camelCase. `mobile/src/api/types.ts` and `web-admin/src/api/types.ts` change in the same commit as the C# DTO they mirror.
- A changed website JS or CSS file gets a new `?v=` in `web-site/app/index.html`.
- A push never carries an IP address. Only emails to the account's own admin carry addresses. No new outside service is called: places use the existing geojs lookup.
- The User-Agent, `X-Client-Device` and the request path are attacker-controlled. They are cleaned by `AdminDevice.Clean` when read and HTML-encoded (`AdminSecurityNotices.Enc`) in every email.
- Anyone who is not a known admin keeps getting today's bare 404 from admin routes. No new response or header shows that the console exists.
- New constructor parameters on existing handlers and services are optional trailing parameters (`= null`), so existing tests compile unchanged.
- Create migrations with `~/.dotnet/tools/dotnet-ef migrations add <Name> -p src/NoteFusion.Infrastructure -s src/NoteFusion.Api` and commit the generated files and snapshot without editing them by hand.
- Before each commit, run the full suite `dotnet test tests/NoteFusion.Tests` and see it green.
- Before touching web-admin code, read the guide for the API you use under `web-admin/node_modules/next/dist/docs/` (web-admin/AGENTS.md).
- The live Cloudflare change (proxy the `api` DNS record, transform rule, WAF rule) and setting `BACHS_OPAY` / `ADMIN_OWNER_ONLY` / `EDGE_CLOUDFLARE_SECRET` in Railway are done by the controller after deploy. Tasks ship code, rule text and docs only.

## Review Focus
1. **Spoofed address through Cloudflare egress.** A request sent straight to Railway from a Cloudflare Worker or WARP comes from a Cloudflare address. If the server stepped left on the address range alone, that sender would choose its own address for rate limits, blocks and billing country. Task 9 test `A_cloudflare_hop_without_the_edge_secret_is_not_stepped_past` covers this.
2. **The edge rule blocking the owner.** After a reload, the console's first admin call has a bearer token but no `X-Admin-Session` yet and depends on the server's JSON `403 ADMIN_LOCKED`. The phone's background admin calls are the same. A rule that only tests for the pass would show the owner a Cloudflare HTML page. Task 10 test `The_edge_rule_lets_a_bearer_token_through_and_exempts_exactly_the_locked_phone_routes` covers this.
3. **Owner row locking every admin out.** If the owner row points at an admin who was demoted, suspended or deleted, nobody would be an admin. Task 6 test `An_owner_who_is_no_longer_an_active_admin_is_ignored` covers this.
4. **Injection in email HTML.** Device lines, hint values and probe paths go into email HTML: `<script>`, control characters and bidi overrides such as U+202E. Task 1 test `Describe_strips_control_bidi_and_zero_width_characters_and_clips` and Task 3 test `The_probe_email_encodes_the_paths_and_device` cover this.
5. **Checkout reused across providers.** A pending Paystack checkout must not be handed back for an OPay click, and an OPay checkout must not be handed back for a Paystack click. The in-flight lookup today ignores the provider. Task 7 test `An_opay_checkout_never_reuses_a_pending_paystack_link_and_back` covers this.

---

### Task 1: Device line from the User-Agent and `X-Client-Device` (Part 4a)

**Files:**
- Create: `src/NoteFusion.Application/Admin/Security/AdminDevice.cs`, `tests/NoteFusion.Tests/Admin/AdminDeviceTests.cs`
- Modify: `src/NoteFusion.Application/Common/Interfaces/IClientApp.cs`, `src/NoteFusion.Api/Common/RequestClientApp.cs`, `src/NoteFusion.Core/Entities/AdminSession.cs`, `src/NoteFusion.Infrastructure/Persistence/Configurations/AdminSessionConfiguration.cs`, `src/NoteFusion.Application/Admin/Security/AdminSessions.cs` (recorder, `AdminSessionDto`, list Select), `tests/NoteFusion.Tests/Support/StubClientApp.cs`, `web-admin/src/api/types.ts`, `web-admin/src/app/(console)/security/SecurityView.tsx`
- Test: `tests/NoteFusion.Tests/Admin/AdminDeviceTests.cs`, `tests/NoteFusion.Tests/Admin/AdminSessionTests.cs`

**Interfaces:**
- Produces:
  - `public static class AdminDevice { public const string Header = "X-Client-Device"; public const int MaxLength = 160; public static string? Describe(string? userAgent, string? clientDevice); public static string? Clean(string? value, int max); internal static IReadOnlyDictionary<string,string> Hints(string? header); }`
  - `IClientApp.DeviceDetail { get; }`, which defaults to `=> null`
  - `AdminSession.DeviceDetail` (`string?`) with `DeviceDetailMaxLength = 160`
  - `AdminSession.Start(..., DateTime utcNow, string? deviceDetail = null)`
  - `AdminSessionDto(..., string? EndedBy, string? DeviceDetail = null)`
  - TypeScript: `deviceDetail?: string | null` on `AdminSession`
- Consumes: `UserAgentFamily.Read` (browser and OS families)

- [ ] **Step 1: Write the failing tests.** In `AdminDeviceTests`, add `[Theory] Describe_names_the_device_as_exactly_as_it_can` with `(ua, hints, expected)` rows:
  - `Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36` with `browser=Google Chrome; browserVersion=131.0.6778.86; platform=Windows; platformVersion=15.0.0` gives `Chrome 131.0.6778.86 on Windows 11`. The same UA with null hints gives `Chrome 131 on Windows 10 or 11`. With `platformVersion=0.10.0` it gives `Chrome 131.0.6778.86 on Windows 10` (hint major 1–12 → 10, ≥13 → 11).
  - `Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36` with `model=Pixel 8; platformVersion=14.0.0; browserVersion=131.0.6778.81` gives `Chrome 131.0.6778.81 on Android 14 (Pixel 8)`. With null hints it gives `Chrome 131 on Android`: the model "K" means the UA is frozen, so its version is not trusted either.
  - `Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.4 Mobile/15E148 Safari/604.1` with null hints gives `Safari 17 on iOS 17.4 (iPhone)`.
  - `Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/25.0 Chrome/121.0.0.0 Mobile Safari/537.36` gives `Samsung Internet 25 on Android 14 (SM-S918B)`.
  - `Mozilla/5.0 (Macintosh; Intel Mac OS X 10.15; rv:133.0) Gecko/20100101 Firefox/133.0` gives `Firefox 133 on macOS`.
  - `okhttp/4.12.0` with `app=1.9.2 (412); os=Android; osVersion=14; maker=Google; model=Pixel 8` gives `NoteFusion app 1.9.2 (412) on Android 14 (Google Pixel 8)`. With null hints it gives `Android app`.
  - `NoteFusion/412 CFNetwork/1494.0.7 Darwin/23.4.0` with `app=1.9.2 (412); os=iOS; osVersion=17.4; model=iPhone 15 Pro` gives `NoteFusion app 1.9.2 (412) on iOS 17.4 (iPhone 15 Pro)`. With null hints it gives `iOS app`.
  - `curl/8.4.0` gives `curl/8.4.0`. `python-requests/2.31.0 extra` gives `python-requests/2.31.0`. `Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)` gives `Googlebot/2.1`.
  - A null or `""` UA with null hints gives `null`.

  Add three `[Fact]`s:
  - `Describe_strips_control_bidi_and_zero_width_characters_and_clips`: `curl/8.4.0\u202Egnp.exe` gives `curl/8.4.0gnp.exe`. The hint `model=Pixel\r\n8\u200B` gives the model `Pixel 8`. A 400-character UA gives a result of length ≤ 160 that ends in `…`.
  - `Unknown_hint_keys_are_ignored`: `evil=1; model=Pixel 8` gives the same result as `model=Pixel 8`.
  - In `AdminSessionTests`, `An_admin_sign_in_keeps_the_device_line`: set `H.ClientApp.DeviceDetail = "Chrome 131.0.6778.86 on Windows 11"`, sign in with the file's existing admin sign-in helper, and check that the stored `AdminSession.DeviceDetail` equals that line and `Device` is unchanged.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~AdminDeviceTests|FullyQualifiedName~AdminSessionTests"`. Expected: FAIL to compile (`AdminDevice` and `DeviceDetail` do not exist).
- [ ] **Step 3: Implement.**
  - `Clean` removes `char.IsControl` characters plus U+200B–U+200F, U+202A–U+202E and U+2066–U+2069. It collapses whitespace runs to one space, trims, and clips to `max` with a trailing `…`. It returns null when the result is empty.
  - `Hints` splits on `;`, then on the first `=`, keeps only the keys `model, platform, platformVersion, browser, browserVersion, maker, os, osVersion, app` (ordinal, case-insensitive), and passes each value through `Clean(v, 60)`.
  - Order in `Describe`:
    1. An app is a non-`Mozilla/` UA containing `okhttp/` (Android), `CFNetwork` or `Darwin` (iOS), or hints that carry `app`. It reads `NoteFusion app {app} on {os} {osVersion} ({maker} {model})`, dropping any missing part. With no hints it falls back to `RequestClientApp.Label`'s `Android app` / `iOS app`.
    2. Any other non-Mozilla UA gives its first whitespace token.
    3. A Mozilla bot (any `UserAgentFamily` bot word) gives the first match of `\b[\w.-]*bot[\w.-]*/[\d.]+` (case-insensitive), or else `Web`.
    4. A browser gives the family name from `UserAgentFamily`. The version is the hint `browserVersion`, else the UA's major version. The OS comes from the rules in Step 1. The model is the hint `model`, else the UA model unless it is `K`, and goes in parentheses.
    5. The final result goes through `Clean(result, MaxLength)`.
  - `RequestClientApp.DeviceDetail => AdminDevice.Describe(UA, Request.Headers[AdminDevice.Header])`.
  - `AdminSessionRecorder.Start` passes `app.DeviceDetail`.
  - The configuration maps `HasMaxLength(AdminSession.DeviceDetailMaxLength)` and allows null.
  - Run `~/.dotnet/tools/dotnet-ef migrations add AdminSessionDeviceDetail -p src/NoteFusion.Infrastructure -s src/NoteFusion.Api`.
  - The list query fills `DeviceDetail`. `SecurityView.tsx` shows `s.deviceDetail ?? s.device` wherever it shows `s.device`.
- [ ] **Step 4: Run the tests.** The Step 2 filter, then `dotnet test tests/NoteFusion.Tests` and `cd web-admin && npm run lint`. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src/NoteFusion.Application/Admin/Security/AdminDevice.cs src/NoteFusion.Application/Common/Interfaces/IClientApp.cs src/NoteFusion.Api/Common/RequestClientApp.cs src/NoteFusion.Core/Entities/AdminSession.cs src/NoteFusion.Infrastructure/Persistence/Configurations/AdminSessionConfiguration.cs src/NoteFusion.Infrastructure/Persistence/Migrations src/NoteFusion.Application/Admin/Security/AdminSessions.cs tests/NoteFusion.Tests/Admin/AdminDeviceTests.cs tests/NoteFusion.Tests/Admin/AdminSessionTests.cs tests/NoteFusion.Tests/Support/StubClientApp.cs web-admin/src/api/types.ts "web-admin/src/app/(console)/security/SecurityView.tsx"`, then `git commit -m "Admin sessions keep an exact device line from the user agent and client hints"`.

### Task 2: Places in the sign-in push and the new-device email (Part 4b)

**Files:**
- Create: `src/NoteFusion.Application/Admin/Security/AdminAlertPlaces.cs`, `tests/NoteFusion.Tests/Support/FixedGeoPlaceLookup.cs`, `tests/NoteFusion.Tests/Admin/AdminAlertPlaceTests.cs`
- Modify: `src/NoteFusion.Application/Admin/Security/SendAdminSecurityAlertsCommand.cs`, `src/NoteFusion.Application/Admin/Security/AdminSignIns.cs` (`AdminSecurityNotices`), `src/NoteFusion.Application/DependencyInjection.cs`, `tests/NoteFusion.Tests/Admin/AdminRouteHardeningTests.cs`, `tests/NoteFusion.Tests/Admin/AdminSignInSecurityTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class AdminPlaceCache { public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1); public const int MaxAddresses = 1000; public bool TryGet(string address, DateTime utcNow, out GeoPlace place); public void Put(string address, GeoPlace place, DateTime utcNow); }`. This is a singleton. Misses are never cached. When it is full, it drops the oldest entry.
  - `public sealed class AdminAlertPlaces(IGeoPlaceLookup lookup, AdminPlaceCache cache, IDateTimeProvider clock) { Task<GeoPlace?> ForAddressAsync(string? address, CancellationToken ct); Task<GeoPlace?> ForSessionAsync(AdminSession session, CancellationToken ct); static string? Short(GeoPlace? p); static string? Long(GeoPlace? p); }`. This is scoped. `ForSessionAsync` returns the stored place when `PlaceLookedUpAtUtc` is set. Otherwise it looks the place up and calls `session.SetPlace(...)`; the caller saves.
  - `AdminSecurityAlertCopy.SignIn(string? fullName, string method, string? client, string? place = null, string? device = null)`. `method` is accepted with or without the `method=` prefix.
  - The `AdminSecurityNotices` constructor gains a trailing `AdminAlertPlaces? places = null`. The `SendAdminSecurityAlertsCommandHandler` constructor gains a trailing `AdminAlertPlaces? places = null`.
- Consumes: `AdminSession.DeviceDetail` (Task 1), `IGeoPlaceLookup.PlaceForAsync`.

- [ ] **Step 1: Write the failing tests.** `FixedGeoPlaceLookup : IGeoPlaceLookup` holds a `Dictionary<string, GeoPlace>` and an `int Calls`.

  In `AdminAlertPlaceTests`:
  - `Short_and_long_places_read_naturally`: `Short(new("Ikeja","Lagos","Nigeria","MTN NIGERIA"))` is `"Ikeja, Nigeria"`. `Long(same)` is `"Ikeja, Lagos, Nigeria · MTN NIGERIA"`. `Long(new("Lagos","Lagos","Nigeria",null))` is `"Lagos, Nigeria"` (equal neighbours collapse). `Short(new(null,null,null,"X"))` is `null`.
  - `A_place_is_looked_up_once_an_hour_per_address`: two `ForAddressAsync("102.89.34.17")` calls give `Calls == 1`. After the clock moves 61 min, the next call gives `Calls == 2`.
  - `The_sign_in_push_names_the_place_and_device`: `SignIn("Francis Gbohunmi","password","web","Ikeja, Nigeria","Chrome 131 on Windows 11")` is `"Francis signed in with the password from Ikeja, Nigeria, Chrome 131 on Windows 11."`. `SignIn("Francis Gbohunmi","password","web","Ikeja, Nigeria")` is `"Francis signed in with the password from Ikeja, Nigeria. Not you? Change the password."`. With neither place nor device, the body is exactly today's text.

  In `AdminRouteHardeningTests`, change the sign-in push test to seed an `AdminSession` (Office address, DeviceDetail `Chrome 131 on Windows 11`, place Ikeja/Lagos/Nigeria already looked up) instead of a `UserActivity`. Expect the push body `"Francis signed in with the password from Ikeja, Nigeria, Chrome 131 on Windows 11."` and check that it does not contain `102.89.34.17`.

  In `AdminSignInSecurityTests`, the new-device email must contain `102.89.34.17` and `Ikeja, Lagos, Nigeria` and `MTN NIGERIA` and `Chrome &lt;b&gt;131&lt;/b&gt; on Windows 11` when `DeviceDetail` is `Chrome <b>131</b> on Windows 11`. Flip the old `Assert.DoesNotContain(Office, mine.BodyHtml)` to `Assert.Contains`.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~AdminAlertPlaceTests|FullyQualifiedName~AdminRouteHardeningTests|FullyQualifiedName~AdminSignInSecurityTests"`. Expected: FAIL (types missing, bodies differ).
- [ ] **Step 3: Implement.**
  - The handler reads sign-ins from `AdminSessions` with `StartedAtUtc > after && StartedAtUtc <= until`, joined to Users with `Role == Admin`, tracked, `Take(5)`. It uses `AdminSession.Method`, `Client`, and `DeviceDetail ?? Device`. The place comes from `Short(await places.ForSessionAsync(s, ct))`. Call `SaveChangesAsync` once after the batch.
  - Copy rule: with a place or device, the body is `"{First} signed in with {how}" + (place is null ? "" : $" from {place}") + (device is null ? "" : $", {device}") + "."`. Append `" Not you? Change the password."` only if the total is ≤ `BodyMax` (90), else `Clip`. `how` keeps today's method words.
  - `NewDeviceAsync` finds the `AdminSession` whose `SignInId == signIn.Id`. Its facts block is one `<p>` per row: Device, Address, Place (`Long`), Time (`When`). Every value goes through `Enc`.
  - Register `AdminPlaceCache` as a singleton and `AdminAlertPlaces` as scoped in `Application/DependencyInjection.cs`.
- [ ] **Step 4: Run the tests.** The Step 2 filter, then the full suite. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src/NoteFusion.Application/Admin/Security src/NoteFusion.Application/DependencyInjection.cs tests/NoteFusion.Tests/Support/FixedGeoPlaceLookup.cs tests/NoteFusion.Tests/Admin`, then `git commit -m "Admin sign-in alerts say where and on what device"`.

### Task 3: Probe alerts carry the address, place, device and paths (Part 4c)

**Files:**
- Modify: `src/NoteFusion.Application/Admin/Security/AdminProbeLog.cs`, `src/NoteFusion.Api/Auth/AdminRouteGuard.cs` (`AdminProbeMiddleware`), `src/NoteFusion.Application/Admin/Security/SendAdminSecurityAlertsCommand.cs`, `src/NoteFusion.Application/Admin/Security/AdminSignIns.cs` (`ProbedAsync`)
- Test: `tests/NoteFusion.Tests/Admin/AdminRouteHardeningTests.cs`, `tests/NoteFusion.Tests/Admin/AdminSignInSecurityTests.cs`

**Interfaces:**
- Produces:
  - `AdminProbeLog.Record(string? address, DateTime utcNow, string? device = null, string? path = null)`
  - `record AdminProbe(string Address, int Requests, string? LastDevice = null, IReadOnlyList<string>? Paths = null)`. `Paths` holds at most `MaxPaths = 5` distinct paths in first-seen order, each `AdminDevice.Clean(path, 100)`, with no query string.
  - `AdminSecurityAlertCopy.Probed(int requests, int addresses, string? place = null)`
  - `AdminSecurityNotices.ProbedAsync(AdminProbe probe, GeoPlace? place, string token, CancellationToken ct)`
- Consumes: `AdminDevice.Describe` (Task 1), `AdminAlertPlaces` (Task 2)

- [ ] **Step 1: Write the failing tests.**
  - `The_probe_log_keeps_the_last_device_and_five_paths`: 11 records from `185.220.101.4` over paths `/api/admin/users`×4, `/api/admin/a`, `/api/admin/b`, `/api/admin/c`, `/api/admin/d`, `/api/admin/e`, `/api/admin/users?x=1`. `Drain` gives `Requests == 11` and `Paths` equal to `["/api/admin/users","/api/admin/a","/api/admin/b","/api/admin/c","/api/admin/d"]`.
  - Middleware test: a request with UA `curl/8.4.0` gives `LastDevice == "curl/8.4.0"`.
  - Push: `Probed(12, 1, "Ikeja, Nigeria")` is `"12 refused requests in 10 minutes from Ikeja, Nigeria. Nothing got in."`. `Probed(12, 3, null)` is today's text.
  - `The_probe_email_encodes_the_paths_and_device`: a probe with `LastDevice = "curl/8.4.0"` and path `/api/admin/<script>` gives an email containing `185.220.101.4`, `curl/8.4.0` and `/api/admin/&lt;script&gt;`, and not containing `<script>`. Flip the old `DoesNotContain(Elsewhere)` assertion in `AdminSignInSecurityTests` to `Contains`.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~AdminRouteHardeningTests|FullyQualifiedName~AdminSignInSecurityTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - The middleware passes `AdminDevice.Describe(Request.Headers.UserAgent, Request.Headers[AdminDevice.Header])` and `Request.Path.Value`.
  - The handler's push, when there is one address, uses `Short(await places.ForAddressAsync(probe.Address, ct))`.
  - The email lists the address, place (`Long`), device, and paths as `<li>` items, each through `Enc`. It keeps the subject "Someone is trying the NoteFusion admin routes" and the CTA "Review and block".
- [ ] **Step 4: Run the tests.** The Step 2 filter, then the full suite. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src/NoteFusion.Application/Admin/Security src/NoteFusion.Api/Auth/AdminRouteGuard.cs tests/NoteFusion.Tests/Admin`, then `git commit -m "Probe alerts name the address, place, device and paths tried"`.

### Task 4: Lockout alerts list the failed attempts (Part 4d)

**Files:**
- Create: `src/NoteFusion.Application/Admin/Security/AdminFailedSignIns.cs`, `tests/NoteFusion.Tests/Admin/AdminFailedSignInTests.cs`
- Modify: `src/NoteFusion.Application/Auth/Commands/LoginCommand.cs`, `src/NoteFusion.Application/Admin/PhoneLock/AdminPhoneLockRules.cs` (`AdminPassword.CheckAsync`), `src/NoteFusion.Application/Admin/PhoneLock/ConfirmAdminPasswordCommand.cs`, `src/NoteFusion.Application/Admin/PhoneLock/AdminPhoneLockCommands.cs`, `src/NoteFusion.Application/Admin/PhoneLock/AdminConsoleLockCommands.cs`, `src/NoteFusion.Application/Me/SecurityCodes.cs`, `src/NoteFusion.Application/Auth/Commands/ChangePasswordCommand.cs`, `src/NoteFusion.Application/Auth/Commands/DeleteAccountRequestCommand.cs`, `src/NoteFusion.Application/Admin/Security/SendAdminSecurityAlertsCommand.cs`, `src/NoteFusion.Application/Admin/Security/AdminSignIns.cs` (`LockedOutAsync`), `src/NoteFusion.Application/DependencyInjection.cs`
- Test: `tests/NoteFusion.Tests/Admin/AdminFailedSignInTests.cs`, `tests/NoteFusion.Tests/Admin/AdminRouteHardeningTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record AdminFailedAttempt(string? Address, string? Device, string Where, DateTime AtUtc)`
  - `public sealed class AdminFailedSignIns { public const int Keep = 5; public void Record(User user, string where, string? address, string? device, DateTime utcNow); public IReadOnlyList<AdminFailedAttempt> Recent(Guid userId); }`. This is a singleton. It records admins only, keeps the newest first, and holds at most 200 users.
  - `public sealed class AdminFailedSignInRecorder(AdminFailedSignIns log, IClientIpAddress address, IClientApp app) { public void Note(User user, string where, DateTime utcNow); }`. This is scoped.
  - `AdminPassword.CheckAsync(..., IQuotaGate? gate = null, AdminFailedSignInRecorder? failures = null, string where = "confirming an action")`
  - `AdminSecurityAlertCopy.LockedOut(string? fullName, string? last = null)`
  - `AdminSecurityNotices.LockedOutAsync(string fullName, IReadOnlyList<(AdminFailedAttempt Attempt, GeoPlace? Place)> attempts, CancellationToken ct)`
- Where labels: LoginCommand `"sign-in"`, the console-lock password `"console unlock"`, RequestAdminCode `"phone code"`, ConfirmAdminPassword `"confirming an action"`, ChangePassword `"password change"`, SecurityCodes `"WhatsApp codes"`, DeleteAccountRequest `"account deletion"`.

- [ ] **Step 1: Write the failing tests.**
  - `Only_an_admin_s_wrong_passwords_are_kept_newest_first_five_at_most`: 7 `Record` calls for the admin give `Recent(admin.Id).Count == 5` with `[0].Where == "sign-in"` (the last call). A member's record gives an empty `Recent`.
  - `A_wrong_login_password_notes_the_address_and_device`: through `LoginCommand` with `H.ClientIp` `185.220.101.4` and `H.ClientApp.DeviceDetail` `curl/8.4.0`, the first attempt is `("185.220.101.4","curl/8.4.0","sign-in")`.
  - Push: `LockedOut("Francis Gbohunmi","Ikeja, Nigeria, curl/8.4.0")` is `"5 wrong passwords: Francis’s sign-in is locked for 30 minutes. Last: Ikeja, Nigeria, curl/8.4.0."` (clipped to 90 with `…` when longer). With `last == null` the body is unchanged.
  - The lockout email contains `185.220.101.4`, `console unlock`, and the encoded device for each attempt.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~AdminFailedSignInTests|FullyQualifiedName~AdminRouteHardeningTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - Each caller of `RecordFailedLogin` gets a trailing optional `AdminFailedSignInRecorder? failures = null` constructor parameter and calls `failures?.Note(user, "<label>", now)` right after `RecordFailedLogin`.
  - The lockout query selects `Id` and `FullName`. Each attempt's place comes from `ForAddressAsync`.
  - Register `AdminFailedSignIns` as a singleton and `AdminFailedSignInRecorder` as scoped.
- [ ] **Step 4: Run the tests.** The Step 2 filter, then the full suite. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src/NoteFusion.Application tests/NoteFusion.Tests/Admin`, then `git commit -m "Lockout alerts list where the wrong passwords came from"`.

### Task 5: The clients send `X-Client-Device` (Part 4e)

**Files:**
- Create: `web-site/assets/client-device.js`, `web-site/tests/client-device.test.mjs`, `web-admin/src/lib/clientDevice.ts`, `web-admin/src/lib/clientDevice.test.ts`, `mobile/src/lib/clientDevice.ts`, `mobile/src/lib/clientDevice.test.ts`
- Modify: `web-site/assets/app.js` (`request`), `web-site/app/index.html` (add `<script src="/assets/client-device.js?v=1" defer></script>` before app.js; app.js `?v=176` → `?v=177`), `web-admin/src/api/client.ts` (`send`), `web-admin/tsconfig.json` (`"exclude": ["node_modules", "src/**/*.test.ts"]`), `mobile/src/api/client.ts` (interceptor)

**Interfaces:**
- Produces:
  - Website: `window.NfClientDevice = { start(nav), header() }`. `start` reads `nav.userAgentData.getHighEntropyValues(["model","platformVersion","fullVersionList"])` once. `header()` returns null until that resolves, and null when `userAgentData` is absent (Firefox, Safari).
  - Web-admin: `export function hintsHeader(h: { fullVersionList?: {brand:string;version:string}[]; platform?: string; platformVersion?: string; model?: string }): string | null` and `export function clientDeviceHeader(): string | null`.
  - Mobile: `export function clientDeviceHeader(i: { app?: string|null; os: string; osVersion?: string|null; maker?: string|null; model?: string|null }): string`, fed by `expo-application` (`nativeApplicationVersion`, `nativeBuildVersion`) and `expo-device` (`osName`, `osVersion`, `manufacturer`, `modelName`).
  - All three send the header only when the path starts with `/api/auth/` or `/api/admin/`.

- [ ] **Step 1: Write the failing tests.**
  - Website (vm-load the asset as in `web-site/tests/pro-first.test.mjs`): with `fullVersionList` `[{brand:"Not A(Brand",version:"99.0.0.0"},{brand:"Chromium",version:"131.0.6778.86"},{brand:"Google Chrome",version:"131.0.6778.86"}]`, `platform:"Windows"`, `platformVersion:"15.0.0"`, `model:""`, after awaiting `start`, `header()` is `"browser=Google Chrome; browserVersion=131.0.6778.86; platform=Windows; platformVersion=15.0.0"`. With no `userAgentData`, it is `null`. A brand `"A;B=C"` becomes `"A B C"`.
  - Web-admin `hintsHeader`: the same inputs give the same string.
  - Mobile: `clientDeviceHeader({app:"1.9.2 (412)", os:"Android", osVersion:"14", maker:"Google", model:"Pixel 8"})` is `"app=1.9.2 (412); os=Android; osVersion=14; maker=Google; model=Pixel 8"`. Null parts are left out.
- [ ] **Step 2: Run to confirm the failure.** Run `node --test web-site/tests/client-device.test.mjs`, `node --test web-admin/src/lib/clientDevice.test.ts`, and `cd mobile && node --test src/lib/clientDevice.test.ts`. Expected: FAIL (module not found).
- [ ] **Step 3: Implement.**
  - The browser is the first `fullVersionList` brand that is neither `Chromium` nor contains `Not` and `Brand`.
  - Replace `;` and `=` in values with a space, and clip the header at 300 characters.
  - app.js `request(path, opts)` adds `headers["X-Client-Device"]` when `window.NfClientDevice && NfClientDevice.header()` and the path matches.
  - Call `start(navigator)` at load in each web client.
- [ ] **Step 4: Run the tests.** The Step 2 commands, then `cd mobile && npm test && npm run lint` and `cd web-admin && npm run lint`. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add web-site/assets/client-device.js web-site/tests/client-device.test.mjs web-site/assets/app.js web-site/app/index.html web-admin/src/lib/clientDevice.ts web-admin/src/lib/clientDevice.test.ts web-admin/src/api/client.ts web-admin/tsconfig.json mobile/src/lib/clientDevice.ts mobile/src/lib/clientDevice.test.ts mobile/src/api/client.ts`, then `git commit -m "Clients tell the server their exact device on sign-in and admin calls"`.

### Task 6: Only the owner's account reaches the admin routes (Part 1)

**Files:**
- Create: `src/NoteFusion.Core/Entities/AdminConsoleOwner.cs`, `src/NoteFusion.Infrastructure/Persistence/Configurations/AdminConsoleOwnerConfiguration.cs`, `src/NoteFusion.Application/Admin/Security/ConsoleOwner.cs` (settings, DTO, query, command), `web-admin/src/app/(console)/settings/ConsoleOwnerPanel.tsx`, `tests/NoteFusion.Tests/Admin/ConsoleOwnerTests.cs`
- Modify: `src/NoteFusion.Application/Common/Interfaces/IApplicationDbContext.cs`, `src/NoteFusion.Infrastructure/Persistence/ApplicationDbContext.cs`, `src/NoteFusion.Api/Auth/UserAccessCache.cs`, `src/NoteFusion.Api/Auth/AdminConsolePass.cs` (+ its callers `AuthController.cs:87` and `PasskeysController.cs:104`), `src/NoteFusion.Api/Controllers/AdminSecurityController.cs`, `src/NoteFusion.Api/Program.cs`, `src/NoteFusion.Core/Enums/AdminAuditAction.cs`, `ops/env/api.map`, `.github/workflows/railway-deploy.yml`, `web-admin/src/api/endpoints.ts`, `web-admin/src/api/types.ts`, `web-admin/src/app/(console)/settings/SettingsView.tsx`, `web-admin/src/lib/audit.ts`

**Interfaces:**
- Produces:
  - `AdminConsoleOwner { static readonly Guid RowId = new("6f1c2a54-0b7e-4d0e-9a8e-0c5f0a1d0001"); Guid Id; Guid UserId; DateTime SetAtUtc; static AdminConsoleOwner Set(Guid userId, DateTime utcNow); void Move(Guid userId, DateTime utcNow); }`. Table `admin_console_owner`, FK to users with cascade delete.
  - `public sealed class ConsoleOwnerSettings { public bool OwnerOnly { get; set; } = true; }`, bound from `"AdminPhoneLock"`.
  - `record UserAccess(..., DateTime? SessionsEndedAtUtc = null, bool BarredByOwner = false)` with `IsAdmin => CanSignIn && Role == Admin && !BarredByOwner`.
  - The `UserAccessCache` constructor becomes `(IMemoryCache cache, ConsoleOwnerSettings? owner = null)`, plus `void ForgetConsoleOwner()`.
  - `IUserAccessReset.ForgetConsoleOwner()` with an empty default body.
  - `AdminConsolePass.AttachAsync(HttpContext, LoginResponse, IAdminPhoneLock, IClientApp, IDateTimeProvider, UserAccessCache, IApplicationDbContext, CancellationToken)` replaces `Attach`.
  - `GET api/admin/security/console-owner` returns `ConsoleOwnerDto(bool On, bool Overridden, Guid? OwnerId, string? OwnerName, bool IsYou)`.
  - `PUT api/admin/security/console-owner` with body `SetConsoleOwnerBody(bool On)` is `[FreshPhoneUnlock]`. On sets the owner to the caller; off deletes the row. It writes the audit action `SetConsoleOwner = 62` and calls `ForgetConsoleOwner()`.
  - api.map gets `AdminPhoneLock__OwnerOnly ADMIN_OWNER_ONLY` right after the `AdminPhoneLock__RequirePasskey` line. The workflow gets `ADMIN_OWNER_ONLY: ${{ vars.ADMIN_OWNER_ONLY || secrets.ADMIN_OWNER_ONLY }}` right after `ADMIN_CONSOLE_REQUIRE_PASSKEY`.

- [ ] **Step 1: Write the failing tests** (`ConsoleOwnerTests`, using the `Answer` helper pattern from `AdminRouteHardeningTests`):
  - `Once_the_owner_is_set_another_admin_gets_a_bare_404`: Francis sends `PUT {on:true}`. Rhoda's `UserAccess.IsAdmin` is `false`, her `/api/admin/users` answer is a 404 with an empty body, and Francis's answer is not 404.
  - `With_no_owner_row_every_admin_is_an_admin`.
  - `An_owner_who_is_no_longer_an_active_admin_is_ignored`: after Francis is suspended, and again after he is demoted to member, Rhoda's `IsAdmin` is `true`.
  - `Turning_owner_only_off_in_the_environment_ignores_the_row`: with `OwnerOnly=false`, Rhoda is an admin and GET returns `Overridden == true`.
  - `Setting_the_owner_is_audited_and_takes_effect_at_once`: an audit row with action `SetConsoleOwner`, and the cache answer changes without the clock moving.
  - `A_barred_admin_s_sign_in_gets_no_console_pass`: Rhoda's login response carries no `X-Admin-Session`.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~ConsoleOwnerTests"`. Expected: FAIL to compile.
- [ ] **Step 3: Implement.**
  - The cache reads the owner under the key `"console-owner"` for 30 s. It counts the owner only when `settings.OwnerOnly` is on and the owner user exists, is active, and has `Role == Admin`; otherwise it treats the owner as null.
  - `GetAsync` sets `BarredByOwner = owner is not null && userId != owner`.
  - `Forget(userId)` also forgets the owner key.
  - Run `~/.dotnet/tools/dotnet-ef migrations add AdminConsoleOwner -p src/NoteFusion.Infrastructure -s src/NoteFusion.Api`.
  - `ConsoleOwnerPanel` renders a `Card` with a `Switch` labelled "Only my account can open the console", a line naming the owner, and when `overridden` the note "Turned off on the server (ADMIN_OWNER_ONLY=false)". Put it in `SettingsView` above `PasskeysPanel`.
  - Add the audit label in `web-admin/src/lib/audit.ts`.
- [ ] **Step 4: Run the tests.** The Step 2 filter, the full suite, `python -m unittest discover -s ops/env`, and `cd web-admin && npm run lint`. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src tests/NoteFusion.Tests/Admin/ConsoleOwnerTests.cs ops/env/api.map .github/workflows/railway-deploy.yml web-admin/src`, then `git commit -m "Only the owner's account can open the admin console"`.

### Task 7: Pay with OPay on the server (Part 3a)

**Files:**
- Create: `src/NoteFusion.Application/Billing/BachsOpay.cs`, `tests/NoteFusion.Tests/Billing/PayWithOpayTests.cs`
- Modify: `src/NoteFusion.Application/Billing/Commands/InitiateCheckoutCommand.cs`, `src/NoteFusion.Application/Common/Interfaces/IPaymentGateway.cs`, `src/NoteFusion.Infrastructure/Billing/BachsOptions.cs`, `src/NoteFusion.Infrastructure/Billing/Gateways/BachsPaymentGateway.cs`, `src/NoteFusion.Infrastructure/Billing/BillingDependencyInjection.cs`, `src/NoteFusion.Application/Common/Errors/BillingErrors.cs`, `src/NoteFusion.Application/Billing/Dtos/BillingDtos.cs`, `src/NoteFusion.Application/Billing/Queries/GetPlansQuery.cs`, `src/NoteFusion.Api/Controllers/BillingController.cs`, `mobile/src/api/types.ts`, `ops/env/api.map`, `.github/workflows/railway-deploy.yml`
- Test: `tests/NoteFusion.Tests/Billing/PayWithOpayTests.cs`, `tests/NoteFusion.Tests/Billing/BachsPaymentGatewayTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class BachsOpaySettings { public bool On { get; init; } }`
  - `public static class BachsOpay { public const string PayWith = "opay"; public const string Corridor = "NGN_OPAY"; public const long MinimumMinor = 20_000; public static bool Offered(string currency, long amountMinor, BachsOpaySettings? s); }`
  - `BachsOptions.OPay` (bool, default false), registered as `new BachsOpaySettings { On = bachs.IsConfigured && bachs.OPay }`
  - `InitiateCheckoutCommand(..., string? UnlockJobId = null, string? PayWith = null)` and `CheckoutBody(..., string? PayWith = null)`
  - `GatewayInitiationRequest(..., string? CustomerName, IReadOnlyList<string>? PaymentMethodTypes = null)`
  - `PlanDto(..., int Songs = 1, bool PayWithOpay = false)` and the TypeScript `payWithOpay?: boolean` on `Plan`
  - `BillingErrors.OpayNotAvailable = Error.Validation("BILLING_OPAY_NOT_AVAILABLE", "Pay with OPay isn't available for this plan. You can pay the usual way.")`
  - api.map gets `Bachs__OPay BACHS_OPAY` right after `Bachs__AutoRenew BACHS_AUTO_RENEW`. The workflow gets `BACHS_OPAY: ${{ vars.BACHS_OPAY || secrets.BACHS_OPAY }}` right after `BACHS_AUTO_RENEW`.

- [ ] **Step 1: Write the failing tests** (reuse `PaystackAutoRenewTests`' `SeedPlans`, `Account(h,"NG")` and `FakeGateway`):
  - `Naira_plans_at_or_above_the_floor_offer_opay_while_it_is_on`: with on, NGN plans with `AmountMinor >= 20_000` have `PayWithOpay == true` and USD plans `false`. With off, none do.
  - `An_opay_checkout_goes_to_bachs_in_naira_for_opay_only`: Bachs receives `Currency == "NGN"`, `PaymentMethodTypes == ["NGN_OPAY"]` and `Recurring == false`, and the row's `Provider == Bachs`.
  - `Opay_is_refused_with_no_row_written` for: auto-renew `true`, an offer key, `client:"app"`, `payWith:"cash"`, a plan at 19_999, and settings off. Each returns `BILLING_OPAY_NOT_AVAILABLE` and `PaymentTransactions` stays empty.
  - `An_opay_checkout_never_reuses_a_pending_paystack_link_and_back`: after a Paystack checkout, the OPay checkout returns a different URL from Bachs. A second Paystack click reuses the first link.
  - In `BachsPaymentGatewayTests`: a one-off with `PaymentMethodTypes ["NGN_OPAY"]` posts `payment_method_types: ["NGN_OPAY"]`. A recurring one still posts `["USD_CARD"]`.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~PayWithOpayTests|FullyQualifiedName~BachsPaymentGatewayTests"`. Expected: FAIL to compile.
- [ ] **Step 3: Implement.**
  - Validate `PayWith` right after the auto-renew checks. It must be null or `"opay"` (ordinal, case-insensitive), with a web client, `!AutoRenew`, no offer, and `Offered(plan.Currency, plan.AmountMinor, settings)`.
  - Pick the gateway before the in-flight query: `opay ? _gateways.Resolve(PaymentProvider.Bachs) : _gateways.SelectForCurrency(plan.Currency)`.
  - Add `t.Provider == gateway.Provider` to the in-flight filter.
  - Pass `PaymentMethodTypes: opay ? [BachsOpay.Corridor] : null`.
  - Bachs payload: `payment_method_types = request.Recurring ? new[] { "USD_CARD" } : request.PaymentMethodTypes`.
  - `GetPlansQuery` (and the public and single plan lists that build `PlanDto`) sets `PayWithOpay`.
- [ ] **Step 4: Run the tests.** The Step 2 filter, the full suite, `python -m unittest discover -s ops/env`, and `cd mobile && npm run lint`. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src tests/NoteFusion.Tests/Billing mobile/src/api/types.ts ops/env/api.map .github/workflows/railway-deploy.yml`, then `git commit -m "Pay with OPay: naira one-offs through Bachs's NGN_OPAY corridor"`.

### Task 8: The OPay button on the website, terms and docs (Part 3b)

**Files:**
- Create: `web-site/assets/opay.js`, `web-site/tests/opay.test.mjs`
- Modify: `web-site/assets/app.js` (`renderCta`, `checkout`), `web-site/app/index.html` (`<script src="/assets/opay.js?v=1" defer></script>` before app.js; app.js `?v=177` → `?v=178`), `web-site/terms/index.html` (§6 payments and the refunds section; "Last updated 18 December 2026" stays), `web-site/privacy/index.html` (payment processors), `docs/DEPLOYMENT.md` (§1.1 Bachs), `CLAUDE.md` (billing paragraph)

**Interfaces:**
- Produces: `window.NfOpay = { offered(plan, offer), body(base) }`. `offered` is true only when `plan.payWithOpay === true` and there is no offer. `body` returns `{ ...base, payWith: "opay" }` with `autoRenew` removed.
- Consumes: `PlanDto.payWithOpay` (Task 7)

- [ ] **Step 1: Write the failing tests.** In `opay.test.mjs` (vm-load):
  - `offered({payWithOpay:true}, null) === true`, `offered({payWithOpay:true}, {key:"x"}) === false`, `offered({}, null) === false`.
  - `body({planId:"p", client:"web", autoRenew:true})` deep-equals `{planId:"p", client:"web", payWith:"opay"}`.
- [ ] **Step 2: Run to confirm the failure.** Run `node --test web-site/tests/opay.test.mjs`. Expected: FAIL (file missing).
- [ ] **Step 3: Implement.**
  - `renderCta()` adds a second button "Pay with OPay" under the main CTA when `NfOpay.offered(chosen, offerFor(chosen))`, using the existing secondary button class with no CSS change. Its click calls `checkout(chosen, btn, { payWith: "opay" })`. `checkout` builds the body through `NfOpay.body` when `opts.payWith`.
  - The terms and privacy pages say OPay payments are taken by Bachs and OPay, and add "An OPay payment cannot be refunded to your OPay wallet; we refund it another way or as account credit." If the spec's wording differs, use the spec's.
  - DEPLOYMENT.md gets a §1.1 subsection: turn on Bachs Dashboard › Settings › Checkouts › Pay with OPay, then set `BACHS_OPAY=true`, and test one ₦200 payment.
  - CLAUDE.md's billing paragraph gets one sentence on `payWith:"opay"`, its rules and `NGN_OPAY`.
- [ ] **Step 4: Run the tests.** Run `node --test web-site/tests/*.test.mjs`. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add web-site/assets/opay.js web-site/tests/opay.test.mjs web-site/assets/app.js web-site/app/index.html web-site/terms/index.html web-site/privacy/index.html docs/DEPLOYMENT.md CLAUDE.md`, then `git commit -m "Pay with OPay button beside Paystack on the website"`.

### Task 9: Reading the real address behind Cloudflare (Part 2a)

> **Deviation for the controller:** The spec assumes a request sent straight to Railway can never come from a Cloudflare address. Cloudflare Workers and WARP send traffic from Cloudflare ranges, so the range alone is not proof. The server steps one hop left only when the trusted hop is a Cloudflare address and the request carries `X-NF-Edge` equal to `Edge__CloudflareSecret`. A Cloudflare request-header Transform Rule (on all plans) adds that header. Without the secret, nothing changes from today. The secret and the Transform Rule must be live before the DNS record is proxied.

**Files:**
- Create: `src/NoteFusion.Infrastructure/Geo/CloudflareRanges.cs`, `src/NoteFusion.Infrastructure/Geo/EdgeSettings.cs`, `tests/NoteFusion.Tests/Api/CloudflareAddressTests.cs`
- Modify: `src/NoteFusion.Infrastructure/Geo/ClientIpAddress.cs`, `src/NoteFusion.Api/Common/RequestClientIpAddress.cs`, `src/NoteFusion.Api/Common/RequestCountryResolver.cs`, `src/NoteFusion.Api/RateLimiting/AuthRateLimiting.cs` (`PartitionKey`), `src/NoteFusion.Api/Program.cs` (bind `"Edge"`), `ops/env/api.map` (append `Edge__CloudflareSecret EDGE_CLOUDFLARE_SECRET` at the end), `.github/workflows/railway-deploy.yml` (append `EDGE_CLOUDFLARE_SECRET: ${{ vars.EDGE_CLOUDFLARE_SECRET || secrets.EDGE_CLOUDFLARE_SECRET }}` after `STATUS_ENABLED`)

**Interfaces:**
- Produces:
  - `public static class CloudflareRanges { public static bool Contains(string? address); }`. It holds the ranges from cloudflare.com/ips-v4 and /ips-v6. Re-read those pages on implementation day and cite the date in a comment. Today's list: 173.245.48.0/20, 103.21.244.0/22, 103.22.200.0/22, 103.31.4.0/22, 141.101.64.0/18, 108.162.192.0/18, 190.93.240.0/20, 188.114.96.0/20, 197.234.240.0/22, 198.41.128.0/17, 162.158.0.0/15, 104.16.0.0/13, 104.24.0.0/14, 172.64.0.0/13, 131.0.72.0/22; 2400:cb00::/32, 2606:4700::/32, 2803:f800::/32, 2405:b500::/32, 2405:8100::/32, 2a06:98c0::/29, 2c0f:f248::/32.
  - `public sealed class EdgeSettings { public const string Header = "X-NF-Edge"; public string? CloudflareSecret { get; set; } public bool Vouches(string? header); }`. `Vouches` uses `CryptographicOperations.FixedTimeEquals` and returns false when the secret is empty.
  - `ClientIpAddress.Resolve(string? forwardedFor, string? remoteAddress, int trustedProxyHops, bool edgeVouched)`. The old 3-argument overload passes `false`.
  - `CF-Connecting-IP` is never read.

- [ ] **Step 1: Write the failing tests.**
  - `Behind_cloudflare_the_address_left_of_its_hop_is_used`: `Resolve("102.89.34.17, 172.68.10.20", "10.0.0.5", 1, true)` is `"102.89.34.17"`.
  - `A_cloudflare_hop_without_the_edge_secret_is_not_stepped_past`: the same chain with `false` gives `"172.68.10.20"`.
  - `Without_cloudflare_nothing_changes`: `("185.220.101.4, 102.89.34.17", ..., 1, true)` gives `"102.89.34.17"`, because the trusted hop is not a Cloudflare address.
  - `A_spoofed_cf_connecting_ip_is_ignored`: via `RequestClientIpAddress` with header `CF-Connecting-IP: 1.2.3.4`, the result is not `1.2.3.4`.
  - `Vouches` is false for null, `""`, and a wrong value; true for the exact secret; false when no secret is configured.
  - `PartitionKey` uses the stepped address when vouched.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~CloudflareAddressTests|FullyQualifiedName~EdgeProtectionTests|FullyQualifiedName~CountryResolutionTests"`. Expected: FAIL to compile.
- [ ] **Step 3: Implement.** When `edgeVouched && CloudflareRanges.Contains(chain[^hops])` and the chain is long enough, use `chain[^(hops + 1)]`. Every caller gets `EdgeSettings` from DI and passes `edge.Vouches(Request.Headers[EdgeSettings.Header])`.
- [ ] **Step 4: Run the tests.** The Step 2 filter, the full suite, and `python -m unittest discover -s ops/env`. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src tests/NoteFusion.Tests/Api ops/env/api.map .github/workflows/railway-deploy.yml`, then `git commit -m "Read the visitor's address behind Cloudflare only when the edge vouches for it"`.

### Task 10: The edge rule as code, checked against the routes (Part 2b)

> **Deviation for the controller:** A rule that blocks every admin request without `X-Admin-Session` would break the console after a reload and the phone's background admin calls. Those calls depend on the server's JSON 403, and custom JSON block pages need Cloudflare Pro. So the rule also lets through requests that carry a JWT bearer token. The server still returns a bare 404 to anyone who is not an admin.

**Files:**
- Create: `src/NoteFusion.Api/Auth/AdminEdgeRule.cs`, `ops/cloudflare/api-admin-waf.md`, `tests/NoteFusion.Tests/Api/AdminEdgeRuleTests.cs`
- Modify: `docs/DEPLOYMENT.md` (§7), `docs/RAILWAY.md` (the `api` record), `CLAUDE.md` (admin security paragraph)

**Interfaces:**
- Produces: `public static class AdminEdgeRule { public const string Host = "api.notefusion.studio"; public static readonly string[] ExemptPrefixes = ["/api/admin/console-lock/", "/api/admin/phone-lock/"]; public static readonly string[] ExemptPaths = ["/api/admin/alerts/device/mute"]; public static string Expression(); }`. `Expression()` returns exactly:
```
(http.host eq "api.notefusion.studio"
 and starts_with(lower(http.request.uri.path), "/api/admin")
 and http.request.method ne "OPTIONS"
 and not starts_with(lower(http.request.uri.path), "/api/admin/console-lock/")
 and not starts_with(lower(http.request.uri.path), "/api/admin/phone-lock/")
 and lower(http.request.uri.path) ne "/api/admin/alerts/device/mute"
 and not any(lower(http.request.headers.names[*])[*] eq "x-admin-session")
 and not any(starts_with(http.request.headers["authorization"][*], "Bearer eyJ")))
```

- [ ] **Step 1: Write the failing tests.**
  - `The_edge_rule_lets_a_bearer_token_through_and_exempts_exactly_the_locked_phone_routes`. First, the expression contains `starts_with(http.request.headers["authorization"][*], "Bearer eyJ")`, `lower(http.request.uri.path)`, and `method ne "OPTIONS"`. Second, use reflection over `NoteFusion.Api` controllers to collect the lowercased route templates under `api/admin`. Every action with `[AllowLockedPhone]` (on the action or its class) must be matched by `ExemptPrefixes` or `ExemptPaths`. No action without that attribute may be matched by them.
  - `The_cloudflare_doc_holds_the_rule_as_written`: the text of `Path.Combine(CarolPathTests.RepoRoot(), "ops/cloudflare/api-admin-waf.md")` contains `AdminEdgeRule.Expression()`.
- [ ] **Step 2: Run to confirm the failure.** Run `dotnet test tests/NoteFusion.Tests --filter "FullyQualifiedName~AdminEdgeRuleTests"`. Expected: FAIL to compile.
- [ ] **Step 3: Implement.**
  - `api-admin-waf.md` holds:
    1. The Transform Rule: Modify Request Header, set `X-NF-Edge` to the secret, on `http.host eq "api.notefusion.studio"`.
    2. The WAF custom rule: the expression above with action Block.
    3. The switch order: set `EDGE_CLOUDFLARE_SECRET` in Railway and deploy, add the Transform Rule, set SSL to Full (strict), proxy the `api` CNAME to `8lfsy6uc.up.railway.app`, then add the WAF rule.
    4. What must stay open: `/api/billing/webhooks/*`, the Google Play, WhatsApp and Bachs callbacks, with no challenge and Bot Fight Mode off, and SSE responses not buffered.
    5. The checks: a phone-network sign-in shows the right place, a webhook test from each provider succeeds, `curl https://api.notefusion.studio/api/admin/users` returns Cloudflare 403, and the console still works after a reload.
  - DEPLOYMENT.md §7 and RAILWAY.md point to that document. CLAUDE.md gets one sentence on the owner row, the edge rule, and `X-NF-Edge`.
- [ ] **Step 4: Run the tests.** The Step 2 filter, then the full suite. Expected: PASS.
- [ ] **Step 5: Commit.** Run `git add src/NoteFusion.Api/Auth/AdminEdgeRule.cs ops/cloudflare/api-admin-waf.md tests/NoteFusion.Tests/Api/AdminEdgeRuleTests.cs docs/DEPLOYMENT.md docs/RAILWAY.md CLAUDE.md`, then `git commit -m "Cloudflare rule that keeps strangers off the admin routes, kept as code"`.

### Critical Files for Implementation
- /home/user/Notefusion/src/NoteFusion.Application/Admin/Security/SendAdminSecurityAlertsCommand.cs
- /home/user/Notefusion/src/NoteFusion.Application/Admin/Security/AdminSignIns.cs
- /home/user/Notefusion/src/NoteFusion.Api/Auth/UserAccessCache.cs
- /home/user/Notefusion/src/NoteFusion.Application/Billing/Commands/InitiateCheckoutCommand.cs
- /home/user/Notefusion/src/NoteFusion.Infrastructure/Geo/ClientIpAddress.cs