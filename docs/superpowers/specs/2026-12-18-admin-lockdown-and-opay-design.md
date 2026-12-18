# Admin lockdown, alert places and Pay with OPay

Approved by the owner on 18 Dec 2026 ("sounds right, run with it"). Built in this order: 1 and 4, then 3, then 2.

## Why

The owner got "Someone is trying the NoteFusion admin routes" and could not tell who or where. They want every admin
sign-in or attempt to say where it came from and on what device, as exactly as can be told; the admin routes open to
their own account alone; strangers kept from reaching the server's admin routes at all; and Bachs's new Pay with OPay
offered to Nigerian customers.

## 1. Admin routes for the owner's account only

- The console's Settings has "Only my account opens the console" (fresh unlock, audited `SetConsoleOwner`): on, it
  records the caller as the owner (one row, `AdminConsoleOwner`); off, the row goes. Only the owner can reach the switch
  once it is on.
- While a row exists, `UserAccessCache` counts as an admin only that account: every other admin account gets the bare
  404 of a made-up route, as a stranger does (`AdminRouteGuard`, `UnlockedPhoneResultHandler` unchanged otherwise), and
  its sign-in to the console gets no pass. Alerts and emails still go to every admin account (nothing new is sent to a
  locked-out one beyond what it gets today).
- Escape hatch: `AdminPhoneLock__OwnerOnly=false` (deploy variable `ADMIN_OWNER_ONLY`, default on) ignores the row, for
  an owner who lost their account.
- Non-goal: changing who has the Admin role. Anti-goal: the owner locked out by turning it on (the switch records the
  caller, so the caller is always the one let in).

## 2. Strangers stopped before the server (Cloudflare)

- `api.notefusion.studio` goes behind Cloudflare (the DNS record proxied; it is DNS-only today, `8lfsy6uc.up.railway.app`).
- The address the server reads: when the hop the server trusts today (`TrustedProxyHops` from the right of
  `X-Forwarded-For`) is one of Cloudflare's published ranges, the one before it is the visitor (Cloudflare appends the
  visitor). Both readers do this (`ClientIpAddress.Resolve`, `AuthRateLimiting.PartitionKey`), so the change works
  before and after the DNS switch with no setting changed, and a request sent to the Railway address directly is read
  as before (it cannot arrive from a Cloudflare address). `CF-Connecting-IP` is never believed on its own.
- A Cloudflare WAF custom rule on the zone: a request to `api.notefusion.studio` whose path starts `/api/admin`, that is
  not `OPTIONS`, not one of the routes that work before an unlock (the `[AllowLockedPhone]` ones: `console-lock/*`,
  `phone-lock/*`, `lock/password`, `alerts/device/mute`) and carries no `X-Admin-Session` header, is blocked at the edge.
  Every other admin route already needs an open pass on the server (console and phone alike), so nothing the owner does
  is blocked; the phone's Admin section keeps working. A test holds the rule's list of exempt paths to the
  `[AllowLockedPhone]` routes in code.
- The server keeps every check it has (the pass, the role, owner-only), so the Railway address, which skips Cloudflare,
  is no weaker than today.
- Probes blocked at the edge never reach the server, so they make no probe email; Cloudflare's Security events list
  them. Probes of the unlock routes, or of the Railway address, still do.
- Before the switch: the zone's SSL mode must be Full (strict) or Full (Railway serves a certificate for the domain),
  payment and store webhooks (`/api/billing/webhooks/*`, Google Play's notifications, WhatsApp, Bachs) must not meet a
  challenge (Bot Fight Mode off for the API, or a skip rule), and job streams (`text/event-stream`) are not buffered by
  Cloudflare. The switch is made after the address change is deployed, checked by a sign-in from a phone network and a
  webhook test.

## 3. Pay with OPay (Bachs)

- Each naira plan sold on the website gets a "Pay with OPay" button under the usual one in the plans dialog (web `/app`
  only: never the phone, which pays through Google Play). It opens a Bachs checkout restricted to `NGN_OPAY`
  (`payment_method_types`). Naira stays on Paystack otherwise; currency routing is unchanged.
- `InitiateCheckoutCommand` takes `payWith: "opay"`: allowed only with `client: "web"`, a naira plan, no auto-renew, no
  offer, a price of at least ₦200 (Bachs's floor for OPay), and while `Bachs__OPay` is on (deploy variable `BACHS_OPAY`,
  default off) and Bachs is configured; else `BILLING_OPAY_NOT_AVAILABLE`. The Bachs gateway is chosen explicitly
  (`IPaymentGatewayFactory.Resolve(Bachs)`), not by currency. A checkout in flight is handed back only to the same
  provider's button (reuse narrowed on provider).
- `PlanDto.payWithOpay` (true for the naira one-off plans while it is on) tells the web to show the button. A renewing
  naira Pro bought with OPay is one period.
- Fulfilment, verification and the webhook are Bachs's as they are (currency-agnostic). The console's payment row says
  Bachs.
- Terms §6 and the privacy policy say OPay payments go through Bachs and OPay, and that an OPay payment cannot be
  refunded (Bachs: "An OPay payment cannot be refunded"). docs/DEPLOYMENT.md says how to switch it on (Bachs Settings ›
  Checkouts › Pay with OPay, then `BACHS_OPAY=true`).

## 4. Place and device on every admin alert

- Device as exactly as can be told: `AdminDevice.Describe` reads the User-Agent for browser and version, system and
  version, and the model where it is given, and a client's own `X-Client-Device` header (web-admin and the web app:
  `navigator.userAgentData.getHighEntropyValues` model, platform version and full version, where the browser offers
  them; the phone app: maker, model, Android version and app build from `Platform.constants`, an OTA). Clipped to 160
  characters, control characters dropped, labelled as the device's own word. A bot's User-Agent is shown as its product
  token ("python-requests/2.31").
- `AdminSession.DeviceDetail` (new, 160) keeps it; `AdminSignIn.Device` stays the coarse family it is, so a browser
  update is not a "new device" email.
- Place: `IGeoPlaceLookup` (geojs: city, region, country, network) via `AdminAlertPlaces`, an in-memory cache of an hour,
  for alerts that have no stored place; a sign-in uses its session's place, looked up and saved there if it is not yet.
- Every alert:
  - Admin sign-in push: method, place ("Lagos, Nigeria") and device. Read from the `AdminSession`s started in the window.
  - New-device email: device, address, city, region, country, network, time.
  - Probing: `AdminProbeLog` also keeps each subscriber's last exact address, last device and up to 5 distinct paths;
    the email lists address, place, network, device and the paths; the push the place.
  - Locked by wrong passwords: an in-memory `AdminFailedSignIns` (admin accounts only, from the login, console-lock
    password, phone-lock code and change-password failures) keeps the last 5 attempts' address, device and time; the
    email lists them with places, the push the last one's place and device.
  - Pushes never carry the address; emails do (admins only).
- Single wrong passwords below the lock stay unalerted (the owner's question was left open; the lock is the alert).

## Left to the builder

The DTO and column names, where the cache lives, the exact wording within these rules, the WAF rule's expression, and
which Cloudflare settings need changing (read before changing).
