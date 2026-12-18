# Deploying the API on Heroku — environment variables

The backend image runs unchanged from dev to prod; only environment variables differ
(see [CLAUDE.md](../CLAUDE.md) → "Config is env-driven"). .NET reads nested keys with a
double underscore, so `Paystack:SecretKey` in `appsettings.json` becomes `Paystack__SecretKey`
as a Heroku config var. Heroku config-var names are case-sensitive — copy them **exactly**.

Set one with:

```bash
heroku config:set Paystack__SecretKey='sk_live_xxx' --app <your-heroku-app>
```

> **Secrets never live in git.** Everything below is deliberately left out of
> `appsettings.json` (the committed defaults are blank/false). Set the real values only
> through `heroku config:set`. Any key that was pasted into a chat, terminal history, or
> a screenshot is considered compromised — **rotate it in the provider dashboard and set
> the fresh value here.** All values shown are placeholders, not real credentials.

---

## 1. Payment providers

Four providers are wired in the code (`Paystack`, `Flutterwave`, `Squad`, `Bachs`). Each
binds from its own section, so the var prefix is the provider name:

| Var | Required? | Notes |
|-----|-----------|-------|
| `<Provider>__SecretKey` | **yes, to go live** | Server-side secret key. Also the webhook HMAC key unless overridden below. A provider with no secret key stays disabled — it cannot half-charge. |
| `<Provider>__BaseUrl` | **yes, to go live** | Provider REST base, e.g. `https://api.paystack.co`. |
| `<Provider>__WebhookSecret` | optional | Only if the provider signs webhooks with a value different from the secret key. Defaults to `SecretKey`. |
| `<Provider>__SupportedCurrencies` | optional | Comma-separated ISO-4217, e.g. `USD,NGN`. Defaults to `USD`. |

> **Paystack, Bachs and Flutterwave have live adapters; `Squad` registers as a stub**
> regardless of config until its adapter is implemented. Bachs binds from a section of its
> own shape (§1.1), not from the generic table above, and Flutterwave needs its secret hash
> as well (§1.2).

**Paystack:**

```bash
heroku config:set \
  Paystack__SecretKey='sk_live_xxx' \
  Paystack__BaseUrl='https://api.paystack.co' \
  Paystack__SupportedCurrencies='NGN' \
  --app <your-heroku-app>
# Optional, only if Paystack's webhook signing secret differs from the secret key:
# heroku config:set Paystack__WebhookSecret='whsec_xxx' --app <your-heroku-app>
```

> **`NGN` only, deliberately.** This integration has never been enabled for USD, so declaring
> `USD,NGN` would advertise a currency it cannot collect. Nothing routes USD here today — Bachs
> takes it — but the factory falls back to any provider that claims the currency, so an
> over-broad list is a trap that springs only once the Bachs config is removed or expires.

**Squad (placeholder for when its adapter lands):**

```bash
heroku config:set Squad__SecretKey='...' Squad__BaseUrl='https://api-d.squadco.com' --app <your-heroku-app>
```

### 1.1 Bachs

Bachs needs more than a key and a URL, so it has its own section and its own required set.
**All three of `SecretKey`, `BaseUrl` and `WebhookSecret` must be present or the adapter
stays a stub** — a deployment missing the signing secret could take payments it can never
verify. A checkout is a one-off charge priced from our own plan row (a member buys the
next period again), and needs no catalog product. The exception is **Renew automatically**
(1.1.1 below): a recurring Bachs product per plan, named in `ProductMap`, and the switch
`Bachs__AutoRenew`. The key and the host must belong to the same environment; the API's startup log
says so (`Billing is not ready: Bachs__SecretKey is a sandbox key…`) when they do not.

| Var | Required? | Notes |
|-----|-----------|-------|
| `Bachs__SecretKey` | **yes** | `sk_sandbox_…` or `sk_live_…`. Sent as `Authorization: Bearer`. |
| `Bachs__BaseUrl` | **yes** | `https://sandbox-api.bachs.io` or `https://api.bachs.io`. There is no version header — going live is a key swap **and** a host swap. |
| `Bachs__WebhookSecret` | **yes** | The endpoint's `whsec_…` **signing secret**, which is a different credential from the API key and differs between sandbox and live. Copy it from the webhook endpoint in the Bachs dashboard; it is not retrievable via the API. Never set the API key here — a wrong key makes genuine and forged deliveries indistinguishable. |
| `Bachs__ProductMap__<plan_code>` | no | Only for Renew automatically (1.1.1): our plan code → Bachs catalog product id (`Bachs__ProductMap__pro_monthly_usd`, `…pro_yearly_usd`, `…choir_monthly_usd`, `…choir_yearly_usd`; a bare `pro_monthly` / `pro_yearly` key is honoured as a fallback). Recurrence comes from the product's `billing_cycle`, which is immutable, so monthly and yearly are two products, each priced exactly as the plan in `BillingSeeder`. Secrets `BACHS__PRODUCTMAP__…`; blank changes nothing. |
| `Bachs__AutoRenew` | no | `true` offers Renew automatically for the mapped plans. Default `false`. Repository variable `BACHS_AUTO_RENEW`. |
| `Bachs__SupportedCurrencies` | optional | Comma-separated ISO-4217. Defaults to `USD`. |
| `Bachs__WebhookToleranceSeconds` | optional | Replay window for the signature timestamp, two-sided. Defaults to `300`. |
| `Bachs__CheckoutExpiryMinutes` | optional | 1–1440. Defaults to `60`, matching Bachs' own default. |

```bash
heroku config:set \
  Bachs__SecretKey='sk_live_xxx' \
  Bachs__BaseUrl='https://api.bachs.io' \
  Bachs__WebhookSecret='whsec_xxx' \
  Bachs__SupportedCurrencies='USD' \
  --app <your-heroku-app>
```

**The billing model.** Nigerian accounts pay in naira through Paystack
(`Paystack__SupportedCurrencies='NGN'`); everyone else pays in dollars through Bachs
(`Bachs__SupportedCurrencies='USD'`), each payment a one-off for one period of Pro, a choir
plan, or one song. Currency routes the charge, so the two lists must not
overlap; `Billing__DefaultProvider='Bachs'` only breaks a tie if they ever do. On the EC2
deploy these are written to `.env` by `.github/workflows/deploy.yml` from the GitHub secrets
of the same names, and `docker-compose.prod.yml` defaults the base URLs and currency lists so a
missing secret cannot silently turn a provider into a stub. Before the dollar tier goes on sale,
confirm in the Bachs dashboard that the account is verified and can collect **one-off USD
payments** (a dollar price may be charged to the payer in naira by FX conversion; the adapter
verifies against the session's own USD amount).

Configuring Bachs does **not** by itself route checkouts through it if Paystack also lists USD —
the factory prefers `Billing__DefaultProvider`. To send USD traffic to Bachs, set that too (see
the table at the end of this section):

```bash
heroku config:set Billing__DefaultProvider='Bachs' --app <your-heroku-app>
```

**Creating the catalog products** — *only if a recurring USD plan is reinstated.* Every
checkout shipped today carries its amount on the session itself and needs no catalog entry. For a recurring plan, `ProductMap` needs `prod_…` ids, and a fresh Bachs
account's catalog is empty, so the product has to exist before the map can point at it. Bachs
publishes no OpenAPI document and `docs.bachs.io` refuses unauthenticated fetches, so the
request shape is recorded here — `price` and `billing_cycle` are objects, not scalars, and
`interval` must be one of `day`, `week`, `month`, `year`:

```bash
curl -X POST https://api.bachs.io/v1/products \
  -H "Authorization: Bearer $BACHS_SECRET_KEY" -H 'Content-Type: application/json' \
  -d '{"name":"NoteFusion Pro (Monthly)",
       "price":{"currency":"USD","amount":"9.99"},
       "billing_cycle":{"interval":"month","frequency":1}}'
```

The yearly product is the same call with the yearly price and `"interval":"year"`. Prices
are decimal strings in major units and **must** equal the `BillingSeeder` plan price, since
`BillingSeeder` is insert-only — it never revisits a plan row, so changing a price there
does nothing to an existing deployment and the drift surfaces only as a blocked
fulfilment. Omitting `price.amount` is rejected (`amount is required for a fixed price`)
rather than defaulting to zero, so a malformed call cannot create a free product.

In the Bachs dashboard subscribe the webhook endpoint to `checkout.completed` and
`collection.succeeded` (the fulfilment signal: either may come first, and the handler re-reads
the session for both) and `checkout.expired` (so an abandoned session is closed out rather than
left for the reconciliation worker). Subscriptions need enabling there only for a recurring
plan, which none is today.

Only `checkout.completed`, `collection.succeeded` and `checkout.expired` are handed to the
webhook worker, which re-reads the session for each (`BachsWebhookValidator.Settles`). Every
other event Bachs is subscribed to (`collection.failed` on a session still open, payouts,
disputes, subscription notices) is verified, kept in the inbox already `Processed` and answered
200, so it never retries into a parked failure. A delivery the inbox could not store is answered
503 — Bachs retries a 5xx and drops a 4xx — and the signature is checked over the request's bytes
as received. The readiness log also says at startup when `Bachs__SecretKey` and `Bachs__BaseUrl`
belong to different environments (a sandbox key against the live host or the reverse): every
checkout would be refused with nothing more than "could not open the payment page".

> Two known gaps, both fail-safe rather than fail-open:
>
> - **A declined payment (`collection.failed`) is acknowledged, not recorded.** It leaves the
>   session `open`, which is not a terminal Bachs state, so there is no verified outcome to
>   write; nothing is fulfilled either way, and the reconciliation worker closes the
>   transaction out.
> - **Subscription renewals (`invoice.paid`) are not fulfilled.** That event carries no
>   reference of any kind and can only be correlated by subscription id, which the webhook
>   handler does not do; it is acknowledged like any other non-settling event. First-cycle
>   checkouts are unaffected.
>
> A log line reading `disagrees with its own charge about the amount` (or `the currency`)
> means the checkout session and the charge inside it reported two different figures. Bachs'
> own API docs show that pair disagreeing, so the adapter refuses to pick one: verification
> is treated as unresolved, the transaction stays `Processing`, and nothing is fulfilled.
> Check the session in the Bachs dashboard and reconcile it by hand — retrying will not
> clear it, because the provider will keep returning the same two numbers.

**Point each provider's webhook at** `POST https://api.notefusion.studio/api/billing/webhooks/<provider>`
(e.g. `.../api/billing/webhooks/paystack`). The endpoint is anonymous by design —
providers authenticate by signature, not JWT.

**Non-secret billing knobs** (safe to commit; override only if the defaults don't fit):

| Var | Default | Notes |
|-----|---------|-------|
| `Billing__DefaultProvider` | `Paystack` | Provider chosen when a currency has more than one candidate. |
| `Billing__CheckoutCallbackUrl` | `https://api.notefusion.studio/api/billing/return` | Where the provider returns the browser after checkout: the API's own bridge page, which hands off to the app's deep link (website checkouts use the same path plus `/web`, which returns to `notefusion.studio/app?paid=1`). Must be an absolute https URL; Bachs refuses anything else. Blank, or a retired `herokuapp.com` host, falls back to the default. The real result still arrives via webhook, and the clients also ask `POST /api/billing/confirm`. |

#### 1.1.1 Renew automatically (Bachs subscriptions)

A standard-dollar Pro or choir plan bought on the website renews by itself: for any plan the
API marks `autoRenew` there is no box to tick, the plans dialog says "Subscribe, $9.99 a month"
and "Renews automatically …" under it, and the checkout is a Bachs subscription checkout (`product_cart` with the
plan's recurring product, `payment_method_types: ["USD_CARD"]`: Bachs bills subscriptions on
USD cards only). Never offered on the phone (Google Play's rules), for the naira
set, the one-song purchase, packs, or at an offer's price (Bachs gives recurring products no
discount). Code: `Application/Billing/BachsRenewals.cs`, `BachsSubscription` rows,
`Infrastructure/Billing/BachsSubscriptionsClient.cs`.

How it runs: the first payment is fulfilled like any checkout and ties the subscription
(`charge.subscription_id`, else our reference in its metadata) to the account. Every later
`invoice.paid` re-reads the subscription from Bachs and is recorded once, under the invoice id,
at the subscription's price (the invoice must be USD and cover it), adding one period as every
payment does; the first cycle's invoice is the checkout's own and is skipped.
`invoice.payment_failed` and `customer.subscription.*` keep Bachs' status: a failed renewal
changes no access (Account says it is being retried; Bachs retries the card). Stop auto-renew
(Account, `POST /api/billing/auto-renew/stop`), Cancel and closing the account ask Bachs to
stop at the period's end (`DELETE /v1/subscriptions/{id}` with `cancel_at_period_end`), and
nothing is recorded as stopped until Bachs says so. Before each charge the member is emailed
(`NotifyAutoRenewalCommand`, swept by `SubscriptionExpiryWorker`): the plan, the date and the
amount, 3 days ahead of a monthly charge and 7 of a yearly one, once per charge date
(`BachsSubscription.RenewalNoticeSentForUtc`), with a link to Account's Stop auto-renew. It keys
on Bachs' next charge date (`NextBilledAtUtc`, filled by `customer.subscription.created`), not
the membership's end.

Turning it on, sandbox first (`sk_sandbox_…`, `https://sandbox-api.bachs.io`):

1. In the Bachs dashboard, confirm the account may bill **USD cards on subscriptions** (a
   recurring checkout used to be refused with `CHECKOUT_CANNOT_SAVE_PAYMENT_METHOD`).
2. Create four **recurring** products, priced exactly as `BillingSeeder`: Pro monthly $9.99
   (month), Pro yearly $79 (year), Choir monthly $19.99 (month), Choir yearly $199 (year).
3. Put their ids in the secrets `BACHS__PRODUCTMAP__PRO_MONTHLY_USD`, `…PRO_YEARLY_USD`,
   `…CHOIR_MONTHLY_USD`, `…CHOIR_YEARLY_USD`.
4. On the webhook endpoint, add the events `invoice.paid`, `invoice.payment_failed`,
   `customer.subscription.created`, `customer.subscription.updated` and
   `customer.subscription.deleted` beside the checkout ones.
5. Set the repository variable `BACHS_AUTO_RENEW` to `true` and deploy.
6. In the sandbox: buy Pro monthly (Account then says "Renews
   automatically on …"); advance or renew the subscription in the dashboard and see one more
   period and one more payment, once, however often the event is sent again; fail a renewal
   (Account says it is being retried, Pro runs on); stop it from Account (the dashboard shows
   it cancelling at the period's end, no refund). Check also whether the processing fee passed
   to the payer is added to renewals (a renewal is recorded at the plan's price either way).

#### 1.1.2 Naira plans that renew on the card (Paystack; off until switched)

Off until the variable `PAYSTACK_AUTO_RENEW` (`Paystack__AutoRenew`) is `true`; it needs Paystack set up. On, the naira
Pro and choir plans (monthly and yearly) are offered on the website as renewing, as the dollar ones are: the plans
dialog says "Subscribe, ₦… a month", and paid **by card**, the card is kept (Paystack's reusable `authorization_code`,
with the payer's email and "Visa ending 4081"; never a card number) in a `PaystackRenewal` row (`paystack_renewals`,
one per account for Pro and one for a choir). Paid by transfer or USSD it is one payment for one period, as today, and
Account shows it as not renewing. Code: `Application/Billing/PaystackRenewals.cs`,
`Infrastructure/Billing/Gateways/PaystackChargesClient.cs`, `PaystackRenewalWorker` (hourly).

How it runs: 3 days before a monthly charge and 7 before a yearly one the member is emailed the plan, date and amount
(the expiry email is not sent beside it); 12 hours before the membership ends the card is charged the plan's price
(`POST /transaction/charge_authorization`, never retried) under a payment of its own (`nfr_…`, Processing), which
Paystack's `charge.success` webhook or the reconciliation sweep fulfils like any checkout, stacking one period. A
refused card is tried again a day later; after 3 refusals the renewal stops and the member gets the payment-failed
email. Nothing is taken away: the time paid for runs to its end. A membership over 3 days lapsed is never charged
back to life. Stop auto-renew, Cancel and closing the account stop it at once (there is nothing at Paystack to ask).
Turned off, nothing is charged or emailed and no checkout renews; the rows stay, and switching back on carries on.

Before turning it on: confirm on the Paystack dashboard that recurring charges are allowed for the business (live
`charge_authorization` needs it), and that the `charge.success` webhook is on (it already is for checkouts).

#### 1.1.3 Pay with OPay (naira, through Bachs; off until switched)

A second button under Paystack's in the web app's plans dialog, for naira one-off plans (never the phone, an offer,
auto-renew or a price under ₦200). The checkout is Bachs's, restricted to `NGN_OPAY`; an OPay payment cannot be
refunded, and the terms and privacy policy say so.

1. In the Bachs Dashboard turn on Settings › Checkouts › Pay with OPay.
2. Set the repository variable `BACHS_OPAY` to `true` (`Bachs__OPay`) and deploy. Off, no plan list carries
   `payWithOpay` and the button never shows.
3. Test one ₦200 payment end to end: the button opens Bachs's OPay checkout, the payment is applied once, and the
   console's payment row says Bachs.

### 1.2 Flutterwave (ready for dollars, off until switched)

Flutterwave Standard (`FlutterwavePaymentGateway`): a hosted page on `POST /v3/payments`, checked with
`GET /v3/transactions/verify_by_reference?tx_ref=<our reference>`. **Live only with all three of
`Flutterwave__SecretKey`, `Flutterwave__BaseUrl` and `Flutterwave__WebhookSecret`**; the secret hash never
falls back to the key. Live, it still takes nothing until it is the default provider: Bachs is registered
first and keeps dollars, Paystack keeps naira.

| Secret (GitHub) | Value |
|-----------------|-------|
| `FLUTTERWAVE__SECRETKEY` | Dashboard › Settings › API keys, the live secret key (`FLWSECK-…-X`). A `FLWSECK_TEST-…` key runs the same host in test mode. |
| `FLUTTERWAVE__WEBHOOKSECRET` | A value you make up (letters and digits) and type into Dashboard › Settings › Webhooks › Secret hash. Flutterwave sends it back in `verif-hash`. |
| `FLUTTERWAVE__BASEURL` | Optional; defaults to `https://api.flutterwave.com` (no `/v3`: the adapter adds it). |
| `FLUTTERWAVE__SUPPORTEDCURRENCIES` | Optional; defaults to `USD`. Keep naira off it: Paystack takes NGN. |

In the dashboard: Webhook URL `https://api.notefusion.studio/api/billing/webhooks/flutterwave`, with
"charge.completed" events on, and USD collection (international cards) enabled on the account. Redeploy.

**The switch** is one more secret, `BILLING__DEFAULTPROVIDER=Flutterwave`, and a redeploy; deleting it (or
setting `Bachs`) switches back. Checkouts already open stay with the provider that opened them.

How the adapter reads Flutterwave's answers:

- `successful` is paid; the amount is read in the currency's own decimals and must cover the price.
- Nothing else is final. Flutterwave keeps the page open after a declined card for another try, so `failed`
  is recorded as a declined attempt (the console's "Why checkouts end unpaid") and the row stays open; a page
  opened and never paid answers "No transaction was found", which reads as not paid yet. The page lives a day
  (`session_duration` 1440, Flutterwave's maximum), and the stale sweep closes what is still unpaid after that.
- Looked up by Flutterwave's own id, a transaction carrying another `tx_ref` is refused.

Before switching, pay once in test mode with a card that declines and then one that passes on the same page,
and check the row completes: Flutterwave does not document how a retry on one page is recorded.

### 1.3 Google Play Billing (the Android app)

The Android app sells only through Google Play (Play's payments policy; the website keeps its own checkout). The app
buys on Google's sheet and hands the purchase token to `POST /api/billing/google-play/purchases`; Google's real-time
developer notifications reach `POST /api/billing/google-play/notifications`. Both only name a token: the server reads
what it is worth from Google (`GooglePlaySync`), records each charged order as a completed payment (order id as the
reference, Google's order total as the amount), makes Pro or the choir end exactly when Google's access does
(renewal, cancellation, grace period, account hold, refund), and acknowledges the purchase (consumes a one-song one),
without which Google refunds it after three days. `GooglePlaySyncWorker` (15 min) catches anything missed. Without a
service account every purchase answers "try again" and stays safe with Google, and the app does not offer Google Play
at all: until `GooglePlay__ServiceAccountJson` is set (`GET /api/billing/google-play/status`) and Play sells the
products, Android keeps the website's checkout (Paystack, Bachs).

**Play Console › Monetize › Products** (prices per country as on the website: ₦ in Nigeria, the standard $ set everywhere
else; the regional $ set was retired on 5 December 2026, so set those countries to the standard prices too):

| Product id | Kind | Base plans |
|------------|------|------------|
| `pro` | Subscription, auto-renewing | `monthly`, `yearly` |
| `choir` | Subscription, auto-renewing | `monthly`, `yearly` |
| `one_song` | In-app (one-time) product | — |

**The service account** (reads purchases): Google Cloud › IAM › Service accounts › create one and a JSON key; enable the
"Google Play Android Developer API" for that project; Play Console › Users and permissions › invite its email with
**View financial data** and **Manage orders and subscriptions** for the app.

**Notifications**: Google Cloud › Pub/Sub › a topic (e.g. `play-billing`), with
`google-play-developer-notifications@system.gserviceaccount.com` as a Publisher on it; Play Console › Monetization
setup › Real-time developer notifications › that topic. Then a **push** subscription on the topic to
`https://api.notefusion.studio/api/billing/google-play/notifications` with **authentication enabled**: a service
account (e.g. `play-push@<project>.iam.gserviceaccount.com`) and the audience left as the endpoint URL. Send a test
notification from the Play Console; the API answers 204.

| Secret (GitHub) | Value |
|-----------------|-------|
| `GOOGLEPLAY__SERVICEACCOUNTJSON` | The JSON key, as Google hands it out or on one line (`base64 -w0 key.json`): the deploy base64-encodes a raw key before it reaches the server's `.env`, whose quotes it would otherwise break. |
| `GOOGLEPLAY__PUSHSERVICEACCOUNT` | The push subscription's service account email. Without it every notification is refused (401) and only the app's own call and the sweep apply purchases. |
| `GOOGLEPLAY__PUSHAUDIENCE` | Optional; defaults to the endpoint URL above. |

Testing: add testers under Play Console › License testing (their purchases are free and renew every few minutes) and
install from an internal testing track.

### 1.4 Region pricing (geolocation)

Which tier a user is offered follows the country stored on their row, resolved once from the
forwarded request address at sign-up — or on the next sign-in, for an account created before
countries existed. [docs/geo-billing-plan.md](geo-billing-plan.md) explains why the split exists.

| Var | Default | Notes |
|-----|---------|-------|
| `Geo__LookupUrl` | `https://get.geojs.io/v1/ip/country/{ip}` | Must answer with the bare two-letter country code as **plain text**; `{ip}` is substituted. An empty string switches resolution off — then nobody has a country and everybody is offered every tier. |
| `Geo__TrustedProxyHops` | `1` | How many proxies append to `X-Forwarded-For`. One is correct behind Heroku's router. |

> **Do not point this at ipapi.co, even though its `/{ip}/country/` fits the contract exactly.**
> Its free tier is metered per calling address, and a dyno shares one egress address with every
> other tenant on the host — so it answered this app's very first production lookup with HTTP 429.
> Nothing breaks when a lookup fails (the user keeps a null country and is offered every tier),
> which is exactly why a provider change should be followed by a look for
> `Geo lookup for … returned` in the log rather than by waiting for someone to complain about
> their price.

> **Setting `TrustedProxyHops` too high is the dangerous direction.** Heroku's router *appends*
> the address it observed, so the trustworthy entry is counted from the right-hand end of the
> chain. Raising the count walks the read leftwards into the part of the header the caller wrote,
> which lets a caller pick the country — and therefore the price — they are quoted.

---

### 1.5 Local currencies (Ghana, Kenya, South Africa; off until switched)

Outside Nigeria everyone is charged in US dollars on Bachs' card page. In Ghana and Kenya most people pay by mobile money,
and the analytics (11 Dec 2026) show a third of dollar checkouts closed within 20 seconds. Each of these countries can
instead be offered its own currency, paid through Paystack (or, later, Flutterwave). The
price sets are seeded off sale: Pro GHS 99 / KES 999 / ZAR 149 a month, GHS 799 / KES 7,900 / ZAR 1,199 a year, one song
GHS 20 / KES 199 / ZAR 29, the choir, carol and Notes packs alike (`BillingSeeder.LocalPlans`; a price change is a new
code). **Check these prices against the day's exchange rate before switching on.**

1. Have Paystack able to collect the currency. A Paystack account charges only the currencies enabled on it, and a
   business registered in Nigeria has naira (and dollars once approved); cedis, shillings and rand belong to a Paystack
   business registered in Ghana, Kenya or South Africa. Ask Paystack (support or your account manager) which of GHS,
   KES and ZAR your account can take. Without it, every checkout in that currency is refused "Currency not supported by
   merchant".
2. List the enabled ones beside naira: `PAYSTACK__SUPPORTEDCURRENCIES=NGN,GHS` (for example). A currency goes to the
   provider that lists it, so dollars still go to Bachs. (Flutterwave, once live per §1.2, can take a currency Paystack
   does not list: `FLUTTERWAVE__SUPPORTEDCURRENCIES`.)
3. Set `PRICING_LOCAL_CURRENCY_COUNTRIES` to the countries to switch on, for example `GH,KE` (any of `GH`, `KE`, `ZA`),
   and redeploy. Their set goes on sale and they see only it. Remove a country and redeploy to put it back on dollars.
   A member keeps the time they paid for either way.
4. A country whose currency no live provider lists is left out at startup (`LocalCurrencyRouting`; the log says which)
   and keeps the dollar plans, so naming one early never leaves its people with no way to pay.

Offers (dollar only) are not shown in a switched-on country, and nothing changes for the phone app's Google Play prices.

## 2. Google sign-in

The API only needs the OAuth **Client ID** (it validates Google ID tokens against it as
the expected audience — there is no client secret on the API side):

```bash
heroku config:set Google__ClientId='<google-oauth-client-id>.apps.googleusercontent.com' --app <your-heroku-app>
```

Use the **web** client ID here. The Android app deliberately asks Google for a token
audienced to the server rather than to itself, so the web client is the audience on
Android. Add a second variable only once the app ships on iOS, whose SDK audiences to
the iOS client instead:

```bash
heroku config:set Google__IosClientId='<ios-oauth-client-id>.apps.googleusercontent.com' --app <your-heroku-app>
```

Both are accepted when both are set; an unset one is simply not a valid audience.

> The mobile app carries its own Google client id in `mobile/app.json` → `expo.extra`;
> that is a separate, client-side value and is not a Heroku secret.
>
> Google sign-in is native-SDK based and therefore **cannot work in Expo Go** — the
> buttons hide themselves there. Use a development or production build.

**The Android OAuth client must list two SHA-1 fingerprints, not one.** Google matches an
Android client by package name plus signing certificate, and this app is enrolled in Play App
Signing — so the certificate depends on how the app was installed:

| Install route | Certificate presented | Where to find its SHA-1 |
|---|---|---|
| Sideload (any EAS `.apk`, `expo run:android`) | your **upload** key | Play Console → Test and release → Setup → App signing → *Upload key certificate* |
| Google Play | Google's **app signing** key | the *App signing key certificate* block on the same page |

Register **both** on the same Android OAuth client. Registering only the upload key is the
trap: sign-in then works on every build you test by hand and fails with `DEVELOPER_ERROR`
(code 10) for every user who installs from the store. A local debug keystore needs its own
entry too — `keytool -list -v -keystore ~/.android/debug.keystore -alias androiddebugkey
-storepass android`.

> **Check which GCP project you are in.** An OAuth client id is prefixed with the project
> *number* that owns it, so `21738378819-…` means those clients live in project `21738378819`.
> Register the fingerprints there. Adding them to a different project is silent: nothing
> errors, sign-in just keeps failing. The Play publishing service account
> ([DEPLOYMENT_MOBILE.md](DEPLOYMENT_MOBILE.md)) should live in this same project, so that
> auth and releases share one identity boundary.


---

## 3. Email (Resend)

One secret is the whole setup: the repository's existing **`RESEND__APIKEY`** GitHub Actions
secret (or a new `RESEND_API_KEY`) is written into the container as `Email__ApiKey`, and the next
deploy delivers mail as `NoteFusion <no-reply@notefusion.studio>` (or as `RESEND__FROM` when that
secret is set).
Without a key, mail is logged, not sent, so a deploy without one is safe. The API logs one line
at startup saying which of the two it is doing (`EmailReadiness`).

The domain must be verified in Resend (Domains → notefusion.studio, with its DNS records) for
mail to reach anyone; a key alone with an unverified domain is refused by Resend on every send,
and the refusal is in the API log as a warning.

| Var | Required? | Notes |
|-----|-----------|-------|
| `RESEND__APIKEY` / `RESEND_API_KEY` | **yes** | Resend API key; the deploy writes either as `Email__ApiKey`, and the app also reads `Resend__ApiKey`. Env-only — a key in `appsettings.json` is a key in git history. |
| `RESEND__FROM` | optional | Sender address override, read when `Email__FromAddress` is unset. |
| `Email__UseResend` | optional | Delivery turns on by itself when a key is present; set `false` to keep a keyed environment in the log. |
| `Email__FromAddress` | optional | Defaults to `no-reply@notefusion.studio`. Resend's sandbox `onboarding@resend.dev` needs no DNS but **only delivers to the address that owns the key** (dev only). |
| `Email__AssetBaseUrl` | recommended | Public origin the branded email fetches its logo from (`/email/logo.png`). **Point this at the marketing site, `https://notefusion.studio`** — the file lives in `web-site/email/`. It used to be the API's own URL, back when the API served the dashboard bundle out of `wwwroot`; nothing lands in `wwwroot` any more, so a Heroku URL here now yields a broken image. Unset falls back to a raw GitHub URL for the mobile icon. |
| `Email__FromName` | optional | Sender display name. Defaults to `NoteFusion`. |
| `Email__ReplyTo` | optional | Where replies land. Committed default is `hello@notefusion.studio`. |
| `Email__SupportEmail` | optional | Shown in the footer. Defaults to `hello@notefusion.studio`. |
| `Email__AppUrl` | optional | Marketing-site link in the footer/header. Defaults to `https://notefusion.studio`. |
| `Email__DailyLimit` / `EMAIL__DAILYLIMIT` | optional | The plan's cap for the last 24 hours. Defaults to `100` (Resend free). `0` = no daily cap. |
| `Email__WeeklyLimit` / `EMAIL__WEEKLYLIMIT` | optional | Cap for the last 7 days. Unset by default (no weekly cap). |
| `Email__MonthlyLimit` / `EMAIL__MONTHLYLIMIT` | optional | Cap for the last 31 days (Resend does not say which day its month starts, so 31 rolling days hold under either). Defaults to `3000`. `0` = no monthly cap. |
| `Email__PostalAddress` / `EMAIL__POSTALADDRESS` | set in production | One line: the company's postal address, the legal footer every seasonal offer email carries ("NoteFusion · {this}", §3.3). `docker-compose.prod.yml` defaults it to `651 N Broad Street, Middletown, DE 19709, USA`; the variable replaces it. Where it is blank (local runs) the console's preview and test show "[the company's postal address]" and **Send is refused** (`OFFER_POSTAL_ADDRESS_MISSING`). Not a secret, and only the offer emails show it. |
| `Email__OptionalShare` / `EMAIL__OPTIONALSHARE` | optional | Optional mail (welcome, waitlist, checkout reminder, failed-transcription tips, outreach, seasonal offers) goes only while every capped window is under this share of its cap, counting all mail; the rest is kept for verification codes, resets, receipts and security notices, which always send. Defaults to `0.6`. Held batch mail stays due for a later run. Sends are counted in `email_sends`; System Health shows the usage. |
| `Email__SignUpShare` / `EMAIL__SIGNUPSHARE` | optional | Sign-up mail (verification codes, the "you already have an account" notice) stops at this share of every capped window: anyone can have one sent to any address, so without a ceiling one script could spend the day and the next reset link or receipt would be refused. Defaults to `0.75`. Past it the sign-up form says codes cannot be sent right now (Google sign-in still works). |
| `Email__AccountShare` / `EMAIL__ACCOUNTSHARE` | optional | The same for mail an account has sent to itself (reset links, the password-changed and payment-failed notices, the deletion page's). Defaults to `0.9`. Above it only receipts, the admins' codes and alerts, and what a person sends from the console go. One inbox is also sent at most 8 sign-up and account emails in 24 hours, and the assistant's "needs you" emails to the admins stop at 12 a day (the console and phones are still told). |

> **Rotate the Resend key that was shared during development before using it** — treat it
> as burned. Create a new key in the Resend dashboard and set only that value above.

### 3.0 Two streams: transactional mail through Cloudflare, marketing mail through Resend

Cloudflare Email Service carries **transactional mail only** (its FAQ: "Can I use Email Service for marketing emails? No."),
so the app keeps two streams (`EmailStreams`, `RoutingEmailTransport`):

- **Transactional** — sign-up codes, resets, receipts, payment notices, security notices, the admins' codes and alerts,
  welcome, waitlist, failed-job tips, support follow-ups, a letter written in the console's Write: through **Cloudflare**
  once it is set up. When Cloudflare refuses a send for a reason of its own (its daily limit, its plan, the domain not set
  up yet, an outage) or cannot be reached before anything left, the same email goes through **Resend** instead, so nobody
  waits for a code. Never after a send that may have landed (a timeout once it had left), and never for a 400 (a bad
  recipient, or one on Cloudflare's suppression list after a bounce).
- **Marketing** — seasonal offers, the email library's templates (Send to everyone, a template in Write), founder notes,
  Advisor follow-ups and the abandoned-checkout reminder: through **Resend only**, from `Email__PromotionalDomain` when it
  is set, so a spam complaint about an offer never costs a code or a receipt its inbox.

Each stream has its own quota (`email_sends.Provider` says who took each email): Resend's windows below count only what
Resend sent, the transactional stream has `Email__TransactionalDailyLimit` (default `1000`, the ceiling the sign-up and
account shares are measured against) and `Email__TransactionalMonthlyLimit` (none). System Health shows both. Without
the Cloudflare settings everything goes through Resend exactly as before.

**Set up (once):**

1. Cloudflare dashboard → Workers & Pages → subscribe to **Workers Paid** ($5 a month: 3,000 emails included, then $0.35 per
   1,000). On the free Workers plan Email Sending only reaches your own verified addresses.
2. Cloudflare dashboard → **Email Service → Email Sending** → onboard `notefusion.studio` (the zone is on Cloudflare, so its
   DNS records are added for you). A new sender starts on a small daily allowance that grows with its reputation; past it
   the app falls back to Resend by itself.
3. Cloudflare dashboard → My Profile → API Tokens → **Create token** with only the account's **Email Sending: Send**
   permission. Save it as the GitHub secret `EMAIL__CLOUDFLAREAPITOKEN`. The account id is read from the existing
   `CLOUDFLARE_ACCOUNT_ID` (or `EMAIL__CLOUDFLAREACCOUNTID`). The next Railway deploy copies both (`ops/env/api.map`).
4. Resend: on its **free plan** (100 a day, 3,000 a month) keep `EMAIL__DAILYLIMIT` and `EMAIL__MONTHLYLIMIT` at their
   defaults and leave `EMAIL__PROMOTIONALDOMAIN` unset; set the variable `EMAIL__OPTIONALSHARE=0.9`, as the codes and
   receipts no longer need Resend's room (the last tenth is kept for the transactional emails Cloudflare turns away). That
   is about 90 marketing emails a day: a send to everyone takes (accounts ÷ 90) days. On **Pro** ($20 a month: 50,000
   emails, no daily limit) add `news.notefusion.studio` under Domains with its DNS records, then set
   `EMAIL__PROMOTIONALDOMAIN=news.notefusion.studio`, `EMAIL__DAILYLIMIT=0` (no daily cap) and `EMAIL__MONTHLYLIMIT=50000`.

| Setting | Needed | Notes |
|---|---|---|
| `Email__CloudflareApiToken` / `EMAIL__CLOUDFLAREAPITOKEN` | for the split | An API token with Email Sending's send permission only. With the account id it turns the split on. |
| `Email__CloudflareAccountId` / `EMAIL__CLOUDFLAREACCOUNTID` or `CLOUDFLARE_ACCOUNT_ID` | for the split | The Cloudflare account the domain is on. |
| `Email__UseCloudflare` / `EMAIL__USECLOUDFLARE` | optional | `false` sends everything through Resend again without removing the token. |
| `Email__PromotionalDomain` / `EMAIL__PROMOTIONALDOMAIN` | recommended | e.g. `news.notefusion.studio`, verified in Resend. Marketing mail keeps its sender's name before the @ and its replies go to the real inbox. Blank: marketing mail goes from the main domain. |
| `Email__TransactionalDailyLimit` / `EMAIL__TRANSACTIONALDAILYLIMIT` | optional | The transactional stream's last 24 hours. Defaults to `1000`. `0` = no cap (and no sign-up ceiling). |
| `Email__TransactionalMonthlyLimit` / `EMAIL__TRANSACTIONALMONTHLYLIMIT` | optional | Its last 31 days. No cap by default. |

The console's Mail › Sent reads Resend's log, so it lists the marketing mail and any transactional email that fell back;
what Cloudflare sent is in its dashboard's Email Sending activity log.

### 3.1 Outreach (the founder's customer-research emails)

A background job (`OutreachWorker`, hourly) writes to customers on the founder's behalf, once per
segment per account, ever: an unpaid checkout ("what stopped you?"), an active free user (a
10-minute chat), someone who transcribed once and went quiet ("did the sheet come out right?") and
someone who never transcribed ("was something in the way?"). Each is an email from
"Francis from NoteFusion" with `Reply-To` the founder's address, plus a one-line push when the
account has a registered device. At most one message per account a week, only 09:00–19:00 West
Africa Time, at most `BatchSize` accounts per run. Every send is a row in `outreach_messages`
(admin: `GET /api/admin/outreach`, and the dashboard's recent activity). Each email carries a
one-click unsubscribe link (`/api/email/unsubscribe?token=…`, signed with a key derived from the
JWT signing key, so there is nothing extra to set).

**Production needs nothing set by hand.** On the EC2 stack the deploy writes these defaults into
`.env` and `docker-compose.prod.yml` repeats them, so outreach is on, from Francis, replying to
`hello@notefusion.studio`. Any of them can be overridden by a GitHub Actions **repository variable**
or **secret** of the name in the first column (a variable wins over a secret). The code default for
`Outreach__Enabled` is `false`, so a local run, compose in dev and the tests never send.

| GitHub var/secret | Container var | Production default | Notes |
|-------------------|---------------|--------------------|-------|
| `OUTREACH_ENABLED` | `Outreach__Enabled` | `true` | Set `false` to stop all outreach. The API logs one line at startup saying whether outreach is on, and why not when it is off. |
| `OUTREACH_FOUNDER_NAME` | `Outreach__FounderName` | `Francis` | Who the emails are from and signed by. Blank turns outreach off. |
| `OUTREACH_REPLY_TO` | `Outreach__ReplyTo` | `hello@notefusion.studio` | Where replies land. Blank turns outreach off. |
| `OUTREACH_BATCH_SIZE` | `Outreach__BatchSize` | `5` | Most accounts written to per run (hourly, 10 sending hours: at most 50 a day), so a backlog trickles out and leaves the email quota room. |
| `OUTREACH_INTERVAL_MINUTES` | `Outreach__IntervalMinutes` | `60` | Minutes between runs. |
| — | `Outreach__ApiBaseUrl` | `https://api.notefusion.studio` | Public API origin the unsubscribe link points at (code default; not passed by the deploy). |

On Heroku (or anywhere without the deploy's defaults) set them yourself:

```bash
heroku config:set Outreach__Enabled='true' Outreach__FounderName='Francis' \
  Outreach__ReplyTo='hello@notefusion.studio' --app <your-heroku-app>
```

Push goes out through Expo in production (`Push__UseExpo` defaults to `true` in the prod compose and
the deploy; set the `PUSH__USEEXPO` secret to `false` to only log). With it off, every notification,
outreach included, is only logged, and outreach pushes are still recorded as sent.

### 3.2 The blog (Gemini drafts, publishing from the admin console)

Blog posts live in the database and are written, drafted and published in the admin console's
**Blog** section (full story in `docs/BLOG.md`). Two outside services are involved, both optional —
without either, that half is off and the console says so:

- **Gemini** drafts posts (on "Generate with Gemini", and twice a week on its own). Never publishes.
- **GitHub** runs the website's deploy workflow (`deploy-web.yml`, `workflow_dispatch` on `main`) when a
  post is published, unpublished, archived, edited while live, or goes live on its schedule. The
  workflow builds the blog from `GET /api/blog/published` and deploys it to Cloudflare (§7).

| GitHub secret/var | Container var | Default | Notes |
|-------------------|---------------|---------|-------|
| `GEMINI_API_KEY` (secret, **already exists** — the old PR drafter used it) | `Gemini__ApiKey` | — | From [Google AI Studio](https://aistudio.google.com/apikey). Without it drafting is off. |
| `GEMINI_MODEL` (variable, optional) | `Gemini__Model` | `gemini-3.8-flash` | A Pro model drafts better and costs more. |
| `GEMINI_FALLBACK_MODELS` (variable, optional) | `Gemini__FallbackModels` | `gemini-flash-latest,gemini-flash-lite-latest` | Tried in order (two tries each) when the chosen model stays overloaded (429/5xx after five tries, 15/30/60/60 s apart) or its id is gone (404). `none` turns fallback off. Never used for a refused key. |
| — | `Gemini__MaxOutputTokens` | `16384` | Thinking tokens count against it. |
| `GH_DEPLOY_TOKEN` (secret, **new**) | `GitHub__Token` | — | A **fine-grained personal access token**: Resource owner = the repository's owner, Repository access = *Only select repositories* → this repository, Permissions → **Actions: Read and write** (Metadata: read is added automatically). Nothing else. Without it, published posts reach the site only at the next deploy of `web-site/`. |
| — (the deploy passes `github.repository`) | `GitHub__Repo` | `Gbohunmifrancis/Notefusion` | `owner/name`. |
| — | `GitHub__Workflow`, `GitHub__Ref` | `deploy-web.yml`, `main` | |
| `BLOG_AUTODRAFT_ENABLED` (variable) | `Blog__AutoDraftEnabled` | `true` | The scheduled drafts. Set `false` to stop them. |
| `BLOG_AUTODRAFT_DAYS` (variable) | `Blog__AutoDraftDays` | every day | Day names, comma-separated; `none` for no days. Leave it unset for every day. |
| `BLOG_AUTODRAFT_TIME_UTC` (variable) | `Blog__AutoDraftTimeUtc` | `04:30,08:30,12:30,16:30,20:30` | One or more times, comma-separated (05:30, 09:30, 13:30, 17:30 and 21:30 in Lagos). |
| `ANTHROPIC_API_KEY` (secret, already used by the Social page) | `Anthropic__ApiKey` | — | While set, Claude writes the blog's drafts and plans its topics (Gemini otherwise). |
| — | `Blog__ClaudeEffort`, `Blog__TopicsLowWater`, `Blog__CoversEnabled` | `medium`, `15`, `true` | How hard Claude thinks over a post; plan more topics under this many waiting (`0` never); draw covers (needs R2). |
| — | `SearchConsole__SiteUrl`, `SearchConsole__ServiceAccountJson`, `SearchConsole__Enabled` | `sc-domain:notefusion.studio`, the Google Play key, `true` | The Search Console property the blog's topic planner reads searches from, with the service account added there as a Restricted user (docs/BLOG.md). |
| `BLOG_AUTODRAFT_COUNT` (variable) | `Blog__AutoDraftCount` | `1` | Drafts per slot (1–10). |
| `ADS_ENABLED` (variable) | `Ads__Enabled` | `false` | The phone's banner ads (`Ads/AppAds`): `true` shows them to every free account after its trial while no membership runs (not admin or team accounts). Off takes every ad down at the next deploy, no store build. |
| `ADS_SHARE_PERCENT` (variable) | `Ads__SharePercent` | `50` | The old ads test's half; it no longer decides who sees ads, and Growth's Ads test reads its history by it. |
| `ADS_ANDROID_BANNER_UNIT_ID` (variable) | `Ads__AndroidBannerUnitId` | — | The AdMob banner ad unit (`ca-app-pub-…/…`, not a secret); none and no ad shows. |
| `ADS_ANDROID_REWARDED_UNIT_ID` (variable) | `Ads__AndroidRewardedUnitId` | — | The AdMob rewarded ad unit ("Watch an ad to play it" on a locked sheet; not a secret), offered beside banner ads only. In AdMob turn on the unit's server-side verification with the callback `https://api.notefusion.studio/api/ads/admob/reward`: only that signed callback unlocks a sheet (`Ads/RewardedAds`, at most 5 an account a day). |
| `ADS_ANDROID_PRACTICE_REWARDED_UNIT_ID` (variable) | `Ads__AndroidPracticeRewardedUnitId` | — | The AdMob rewarded ad unit Practice offers (a heart back, a good take's XP doubled, or the fast lane before a send; not a secret), beside banner ads only. Turn on its server-side verification with the same callback; it grants at most 10 hearts, 5 doubles and 3 fast lanes (the next transcription sent within 10 minutes) an account a day, apart from the 5 unlocks. |
| `ADS_ANDROID_FASTLANE_REWARDED_UNIT_ID` (variable) | `Ads__AndroidFastLaneRewardedUnitId` | — | The AdMob rewarded ad unit the fast lane before a send plays (not a secret), so AdMob reports it apart; unset, the fast lane plays the practice unit. Turn on its server-side verification with the same callback. |
| — | `Blog__SiteUrl` | `https://notefusion.studio` | Where the API reads `/blog/catalogue.json` (the hymns and pages posts are checked against). |
| `BLOG_API_URL` (variable, read by `deploy-web.yml`) | — | `https://api.notefusion.studio` | Where the website's build reads the posts. |

The website's deploy fails (and the live site stays as it was) if it cannot read the posts from the
API within 15 minutes, so a site without its blog is never published.

On Heroku: `heroku config:set Gemini__ApiKey='…' GitHub__Token='github_pat_…' --app <your-heroku-app>`.

---

### 3.3 Seasonal offers (Operations › Offers)

An offer is a lower Pro price for a few days (Halloween, Christmas): 30% off Pro Monthly and Pro Yearly on the dollar
plans (never naira, choir or one song), rounded down, from its start until midnight at the end of
its last day in each person's own time zone (the UK's when unknown). The web app and the website's pricing read it at
`GET /api/offers/current`, and the checkout charges it when sent `offerKey` (the payment row keeps the offer's id). An
admin creates, switches on, previews, tests and sends it in the console (`/api/admin/offers`, Admins only, behind the
console lock; switching on and Send want a fresh unlock; every change is in the Audit Log). One enabled offer at a time.

The email is optional mail (`EmailKind.Offer`), so it waits on the same quota as outreach (§3, `Email__OptionalShare`):
Send queues everyone at once (`offer_emails`), and `OfferEmailWorker` sends every 5 minutes, 09:00–19:00 in each person's
own time, lapsed Pro first, then free accounts by last seen, then Pro members if ticked; nobody is sent it after their
own end, or after buying, becoming Pro or turning email off. On Resend's free plan (100 a day) that is about 57 a day:
move Resend to its paid plan and raise `Email__DailyLimit` (e.g. `1000`) and `Email__MonthlyLimit` (e.g. `50000`) before
sending to a large audience; the console reads the new limits at once. Unsubscribing uses the founder's notes' own
switch and link ("Notes and offers from NoteFusion").

| GitHub var/secret | Container var | Default | Notes |
|-------------------|---------------|---------|-------|
| `EMAIL__POSTALADDRESS` | `Email__PostalAddress` | `651 N Broad Street, Middletown, DE 19709, USA` (compose) | Set it only to change the address (see §3). |
| `OFFERS_ENABLED` | `Offers__Enabled` | `true` (compose and code) | `false` stops the offer email worker (queued emails wait); prices on the web still follow an enabled offer. The API logs a line at startup when it is off. |
| — | `Offers__BatchSize` | `200` | Most offer emails one run sends (code default). |
| — | `Offers__IntervalMinutes` | `5` | Minutes between runs (code default). |

### 3.4 Scheduled social posts (Content & mail › Social)

The console's Social page posts to NoteFusion's own Instagram and TikTok at the time chosen there: a caption, photos or
videos, the platforms. The files ride in the R2 bucket (`social/`, §4), and Instagram fetches them from
`R2__PublicBaseUrl`, so R2 must be on. The accounts are connected once from the page (each platform's own sign-in), and
their tokens are kept in the database encrypted under a key derived from the JWT signing key: rotating that key means
connecting the accounts again. Everything is off until a platform's app keys are set, and the page says so.

| GitHub var/secret | Container var | Default | Notes |
|---|---|---|---|
| `SOCIAL_INSTAGRAM_APP_ID` (var) | `Social__InstagramAppId` | — | The Meta app's **Instagram app ID** (App dashboard › Instagram › API setup with Instagram login), not the Facebook app id. |
| `SOCIAL_INSTAGRAM_APP_SECRET` (secret) | `Social__InstagramAppSecret` | — | The Instagram app secret beside it. |
| `SOCIAL_TIKTOK_CLIENT_KEY` (var) | `Social__TikTokClientKey` | — | TikTok for Developers › the app › Client key. |
| `SOCIAL_TIKTOK_CLIENT_SECRET` (secret) | `Social__TikTokClientSecret` | — | Client secret. |
| `SOCIAL_TIKTOK_DIRECT_POST` (var) | `Social__TikTokDirectPost` | `false` | `false`: each video lands in the TikTok app's inbox as a draft to finish there (scope `video.upload`, no audit). `true`: posted outright (`video.publish`), the scheduled videos too; until TikTok has audited the app it refuses a public account's direct post, and the video goes to the inbox as a draft instead. Reconnect TikTok after changing it (the scopes differ). |
| `ENGINE_SAMPLES_KEY` (secret) | `EngineSamples__Key` | — | The engine bench's key: `/api/engine/samples` reads only the recordings people chose to give (Help improve NoteFusion) and called off or close, with no names. 32+ random characters; the same secret is read by `engine-samples-bench.yml`. Unset, that door is shut. |
| `SOCIAL_AUTOMATION_KEY` (secret) | `Social__AutomationKey` | — | The scheduled video run's key (docs/SOCIAL.md, "Promo videos"): `/api/social/automation` can only send a video to TikTok (posted outright with `SOCIAL_TIKTOK_DIRECT_POST`, else an inbox draft) or keep it Ready. 32+ random characters; the same secret is read by `social-video.yml`. Unset, that door is shut. |
| — | `Social__ApiBaseUrl` | `Outreach__ApiBaseUrl` (`https://api.notefusion.studio`) | Where the platforms return after sign-in: `{it}/api/social/oauth/{instagram\|tiktok}/callback`. |
| — | `Social__ConsoleUrl` | `https://admin.notefusion.studio` | Where the browser lands afterwards (`/social`). |
| — | `Social__Enabled` | `true` | `false` stops the publishing worker. |

**Instagram** (Instagram API with Instagram Login): the account must be a **professional** account (Business or
Creator; Instagram app › Settings › Account type). At developers.facebook.com create an app (type Business), add the
**Instagram** product › *API setup with Instagram login*, add the redirect URL
`https://api.notefusion.studio/api/social/oauth/instagram/callback` under Business login settings, and add the
NoteFusion account as an Instagram tester while the app is in development (it can connect and post as soon as the
tester invitation is accepted in the Instagram app). For live use, App Review for `instagram_business_basic` and
`instagram_business_content_publish`, with business verification.

**TikTok**: at developers.tiktok.com create an app, add **Login Kit** (redirect URI
`https://api.notefusion.studio/api/social/oauth/tiktok/callback`, web) and **Content Posting API**, with the scopes
`user.info.basic` and `video.upload` (and `video.publish` for direct posting), and add the NoteFusion account under
Sandbox › target users while testing. Submit the app for review to use it beyond the sandbox, and for audit before
direct posts can be public.

Limits the page checks: a caption of 2,200 characters and 30 hashtags (Instagram); one photo, one video (a Reel) or a
carousel of 2–10 on Instagram; one video on TikTok; photos 8 MB (made JPEG on upload, which Instagram requires),
videos 95 MB (under the 100 MB a request may carry through Cloudflare); at most 60 days ahead. The worker never
publishes a post twice on its own: anything a platform refuses fails with its reason, and Retry is a person's choice.

**Draft with Claude.** The page's first card has Claude write a post from an idea, in the voice of
`docs/marketing/brand-brief.md` (baked into the API with `src/NoteFusion.Application/Social/Drafting/social-writer.md`):
hooks, the caption and hashtags, and per format a video's on-screen text, script and shot list (for a person to film),
a carousel's 5–8 cards or a flyer's one, the photo it needs, alt text, and what to check (`[PROOF]` marks a fact it
would not invent). Nothing is saved or posted: "Use caption" fills the composer, and "Make the cards" draws the cards
on the server (1080×1350 JPEGs, Archivo and Instrument Sans, SIL OFL, `Social/Fonts`) into the post's files. Motion
videos are made with the kinetic-film skill in a Claude Code session and uploaded like any video; photos are taken.

| GitHub var/secret | Container var | Default | Notes |
|---|---|---|---|
| `ANTHROPIC_API_KEY` (secret) | `Anthropic__ApiKey` | — | console.anthropic.com › API keys. Without it the card says drafting isn't set up yet. |
| `ANTHROPIC_MODEL` (var) | `Anthropic__Model` | `claude-opus-5-5` | |
| `ANTHROPIC_EFFORT` (var) | `Anthropic__Effort` | `medium` | `low` is quicker and cheaper; `high` thinks longer. |

Each draft is one call (through `OutboundResilience.Anthropic`: 150 s per try, one retry when Claude is busy), about
a minute and a few US cents.

---

### 3.5 Meta's Conversions API (ads on Facebook and Instagram)

Tells Meta which of our ads led to a sign-up, a checkout started or a payment, from our own server: no Meta pixel or
script on any page. Only visitors who arrived from one of our Meta ads are ever sent: `track.js` passes the link's
`fbclid` with the page view, the API keeps it as a `MetaAdClick` (with the browser's User-Agent, deleted after 28 days)
and ties it to the account once that browser signs in; `MetaConversionsWorker` (every 5 min) stages
`CompleteRegistration` (an account made within 7 days of the click), `InitiateCheckout` and `Purchase` (web checkouts,
never Google Play) once each as `MetaConversion` rows and sends them in batches (email and account id SHA-256 hashed, the
click id, the User-Agent, country; amount, currency and plan for checkouts), at most 3 tries, Meta deduplicating on each
row's id. The privacy policy's "Who else sees it" says so.

1. Events Manager › Connect data sources › Web: make a dataset for notefusion.studio (no pixel needed on the site). Its id
   is the dataset id.
2. Business settings › System users: a system user with the dataset assigned, then Generate token (permissions
   `ads_management`, `business_management`); keep it only as the GitHub secret below.
3. Optionally Events Manager › Test events: copy its test code into `META_TEST_EVENT_CODE`, deploy, click one of the ads,
   sign up, and watch the events arrive there; then empty the variable and deploy again to send live data.
4. Ads: point them at notefusion.studio pages (the converter tools, `/app`), and in the ad set choose the dataset and the
   event to optimise for (`CompleteRegistration` to start, `Purchase` once there are enough).

| GitHub var/secret | Container var | Default | Notes |
|---|---|---|---|
| `META_DATASET_ID` (var) | `MetaConversions__DatasetId` | — | Off unless both this and the token are set. |
| `META_CAPI_TOKEN` (secret) | `MetaConversions__AccessToken` | — | The system user's token. Never in chat or the repo. |
| `META_TEST_EVENT_CODE` (var) | `MetaConversions__TestEventCode` | — | Sends to Test events instead of live data while set. |

The worker's line on System Health is `MetaConversions` (staged, sent, failed, clicks deleted); a refused batch's reason is
kept on each row's `Error`.

**Running the ads** (`tools/ads/meta_ads.py`, the manual **Meta ads** workflow, the `meta-ads` skill): status, numbers, a plan
from `ads/*.toml` checked or created paused, and activate / pause / budget only with the owner's words in `approved`.

| GitHub var/secret | Notes |
|---|---|
| `META_ADS_TOKEN` (secret) | A system user's token with `ads_management`, the ad account and the Page assigned (can be the same system user as above). |
| `META_AD_ACCOUNT_ID` (var) | The ad account (USD), `act_…` or its number. Set a spending limit on it in Ads Manager too. |
| `META_PAGE_ID` (var) | NoteFusion's Facebook Page, which the ads run as. |
| `META_IG_ACTOR_ID` (var, optional) | The Instagram account the ads run as. |
| `META_ADS_MAX_DAILY_USD` (var) | The most the active ad sets may spend a day together (20 when unset). |

### 3.6 WhatsApp (people message NoteFusion's number)

People message NoteFusion's WhatsApp business number: a voice note, an audio file, a photo or PDF of sheet music (with
the word "solfa" for a tonic solfa page) or a song link becomes a transcription, and the sheet comes back in the chat as
text, a PDF and a link to the full result; a hymn's name is answered with its page and PDF; a voice and a carol ("alto
silent night", "all parts o holy night") is answered with that part's rehearsal track as a voice note, rendered by the
worker (`POST /v1/render/part`, Ogg Opus); `help`, `link`, `stop`, `start`, `remind me` and `reminders off` are commands.
Inside the 24-hour window a ready sheet's tune follows the PDF as a voice note (the same renderer: the tune alone after
a bar of clicks) when its owner may hear it played, the app's own rule for playback: Pro or a choir seat now, or the job
unlocked for good (the trial's, a bought one, a rewarded ad's), or an unlinked number's preview (a website visitor's
preview is never locked); the week's free sheet gets one line, "Hear it played with Pro: …/app?upgrade=1". The number's
last sheet (7 days) is played again on exactly `play`, at 75% on `slow`, and with one part loud (the others at 0.3) on
`soprano`, `alto`, `tenor` or `bass` when it has parts (`tune`: the tune); over fifteen minutes or 4,000 notes is too long
for a voice note and links to the app (`WhatsAppPlayback`, never as a template).
An unlinked number gets the website's one anonymous preview (a recording or link only) and Silent Night's tracks;
`link` sends a one-day `/app?wa=…` link that ties the number to a NoteFusion account, whose allowances (and carol pack or
Pro) then apply. Code: `Application/WhatsApp`, `Infrastructure/WhatsApp` (`GraphWhatsAppClient`, `SolfaSheetPdf`,
`WhatsAppWorker`), webhook `POST /api/whatsapp/webhook`; the console's page is Analytics › WhatsApp (`/whatsapp`,
`GET /api/admin/whatsapp`). Off, the webhook answers 404 and nothing is sent.

1. developers.facebook.com › My apps › Create app (type Business), add the **WhatsApp** product, and attach it to
   NoteFusion's Meta Business portfolio. Business verification (Business settings › Security centre) must be done for
   anything past the test number.
2. WhatsApp › API setup: add the phone number (one not already on WhatsApp), verify it by SMS or call, and set its
   display name ("NoteFusion"), which Meta reviews. Copy the **Phone number ID** (not the number).
3. Business settings › Users › System users: a system user (Admin), the app and the WhatsApp account assigned, then
   Generate token with `whatsapp_business_messaging` and `whatsapp_business_management`, expiry **Never**. Keep it
   only as the GitHub secret below.
4. App settings › Basic: the **App secret** (Show). Every webhook is signed with it.
5. Choose a verify token: any long random word of our own (e.g. `openssl rand -hex 24`).
6. Set the five settings below and deploy; then WhatsApp › Configuration › Webhook: callback URL
   `https://api.notefusion.studio/api/whatsapp/webhook`, the verify token from step 5, Verify and save (the API answers
   Meta's challenge only while on), and under Webhook fields subscribe to **messages**.
7. Send the number "hi" from a phone: a greeting (while a model is set up) and the "What I can do" list should come
   back within seconds.

| GitHub var/secret | Container var | Default | Notes |
|---|---|---|---|
| `WHATSAPP_ENABLED` (var) | `WhatsApp__Enabled` | `false` | `true` turns it on once the four below are set. |
| `WHATSAPP_PHONE_NUMBER_ID` (var) | `WhatsApp__PhoneNumberId` | — | The number's id from API setup. |
| `WHATSAPP_ACCESS_TOKEN` (secret) | `WhatsApp__AccessToken` | — | The system user's permanent token. Never in chat or the repo. |
| `WHATSAPP_APP_SECRET` (secret) | `WhatsApp__AppSecret` | — | Checks `X-Hub-Signature-256` on every delivery. |
| `WHATSAPP_VERIFY_TOKEN` (secret) | `WhatsApp__VerifyToken` | — | Echoed to Meta when it checks the webhook address. |
| `WHATSAPP_READY_TEMPLATE` (var) | `WhatsApp__ReadyTemplate` | — (off) | The approved "sheet ready" template's name, below. |
| `WHATSAPP_REMINDER_TEMPLATE` (var) | `WhatsApp__ReminderTemplate` | — (off) | The approved practice reminder template's name, below. |
| `WHATSAPP_CODE_TEMPLATE` (var) | `WhatsApp__CodeTemplate` | — (off) | The approved security code template's name (category Authentication), below. |

All eight are read as a repository variable or a secret (either works); EC2's deploy (`deploy.yml`) and Railway's
(`ops/env/api.map`) pass them on. Also read, with defaults: `WhatsApp__ApiVersion` (`v27.0`), `WhatsApp__SiteUrl`
(`https://notefusion.studio`), `WhatsApp__MessagesPerContactPerHour` (20), `WhatsApp__TemplateLanguage` (`en`). The
worker's line on System Health is `WhatsApp`; a failed delivery Meta reports is logged with Meta's error code.

**Linking, and what stops WhatsApp being a way round a plan.** Opening the `/app?wa=…` link links nothing yet: the
website shows a 6-digit code (and a button that opens the chat with `link 123456` typed) that must be sent **from that
number** within 10 minutes, one try (`WhatsAppContact.PendingLink*`: the account waiting, the code's salted SHA-256 and
its expiry; cleared when used, wrong, unlinked or the account is erased). So a link forwarded to someone else never ties
their account to the sender's number. `unlink` in the chat unlinks the number, as Account › WhatsApp does from the other
side. A number's transcriptions count on the device `whatsapp:` + its Meta id whatever account it is linked to, so
moving it between accounts never brings back a trial, the week's free one or the link preview. A WhatsApp submit has no
network address, so the website's per-address rules do not apply; these stand in (`WhatsAppLimits`, each a plain line in
the chat, nothing charged, counted on the console's WhatsApp page under "Held back"):

| Container var | Default | What it holds |
|---|---|---|
| `WhatsApp__MaxNumbersPerAccount` | 1 | Numbers linked to one account at a time (a choir has its own seats). At 1 a new number replaces the old one; above 1 the next is refused (`WHATSAPP_LINK_TOO_MANY`). |
| `WhatsApp__RelinkCooldownDays` | 30 | Within it a number may work for one other account only; 0 off. |
| `WhatsApp__PreviewsPerDay` | 100 | Free previews from unlinked numbers in a rolling day, all together (and at most 4 running); past it they are asked to link an account; 0 none. |
| `WhatsApp__PartTracksPerContactPerDay` | 10 | Part tracks a number is sent in a rolling day. |
| `WhatsApp__PartTracksPerAccountPerDay` | 10 | The same for all of an account's numbers together (chat replies are counted per account too). |
| `WhatsApp__PlaybacksPerDay` | 20 | Sheets played back as voice notes in a rolling day, per number and for an account's numbers together (apart from the part tracks); the one after a ready sheet counts and is left out quietly past it. |
| `WhatsApp__SendsPerMinute` | 120 | Messages the number sends in a minute, everyone's together; past it the inbox, sheets and reminders wait for the next run (security codes are not held); 0 no ceiling. |

One transcription runs per number at a time (a second gets "still writing out your last one"). Every file is read for
what its bytes are (`WhatsAppMediaCheck`), never the type the phone declared: a recording goes on only as a recording, a
page as a page, and a picture over 12,000 px a side or 40 MP is refused from its header. A delivery is stored only when
its `metadata.phone_number_id` is ours. The chat keeps only notefusion.studio links in what a model writes and never
sends a reply that repeats ten words running of the person's own message.

**The chat.** A text that is no command, link, carol part track or hymn's name gets a short conversational reply
(`WhatsAppChatWriter`, rules in `Application/WhatsApp/whatsapp-writer.md`, Claude at effort medium, at most 900
characters); a greeting ("hi", "good morning", "menu", "help") is greeted back by it and followed by the "What I can do"
list (ten rows, each answering how, `WhatsAppReplies.Capabilities`), and "thanks", "ok" or "great" gets a word back in
the conversation's terms; with no model, or past the day's replies, the list comes under the fixed menu and a thank-you
gets the fixed line. Who writes it, in order: Claude while
`Anthropic__ApiKey` is set (the key the Social page and Notes use; `Anthropic__Model`); else, or when Claude fails,
Gemini while `Gemini__ApiKey` is set (the blog's key: `Gemini__Model`, then `Gemini__FallbackModels`, one try each, on a
client of its own, `OutboundResilience.WhatsAppChat`, 30 s); else fixed replies in code (`WhatsAppChatRules`), so the bot
always answers and never with an error. A contact gets at most `WhatsApp__ChatRepliesPerDay` (30) replies a UTC day when
linked to an account and `WhatsApp__ChatRepliesPerDayUnlinked` (10) when not (counted from the outgoing rows
`chat_claude|chat_gemini|chat_rules`; 0 turns the chat off), then one line that day saying voice notes and hymns by name
still work (`chat_limit`); greetings and thank-yous a model wrote count among them; the hourly cap above still
applies. The model is given the message, the past day's last ten messages both ways (the person's words, a model's own
earlier replies, which are kept on their outgoing rows, and the rest of ours by kind) and, when linked, the account's
first name and plan, never an email address or a number; whatever it writes has addresses and numbers taken out. The
console's WhatsApp page counts the replies by who wrote them, never their words.

**The 24-hour window and templates.** Replies are free-form only within 24 hours of the person's last message (Meta's
rule). Past it only an approved template may go, and Meta charges for each one delivered; nothing is sent past the
window unless its template is set, and never to someone who sent STOP. Create both in WhatsApp Manager › Message
templates › Create template, language English, then put each name in its variable once Meta approves it:

- **Sheet ready** — category **Utility**, name `transcription_ready`. Body: `Your sheet *{{1}}* is ready in Tonic
  Solfa.` (sample: `Amazing Grace`). Button: **Visit website**, text `Open it`, URL type **Dynamic**,
  `https://notefusion.studio/{{1}}` (sample: `app?job=abc123`). Sent once, when a linked account's transcription
  finishes after the window has closed: `{{1}}` the sheet's title, the button's `{{1}}` `app?job=<id>`. A preview (an
  unlinked number) is never sent one.
- **Practice reminder** — category **Utility** (Meta may move it to Marketing, which costs more), name
  `practice_reminder`. Body, e.g.: `Hi {{1}}, Doh here! Your practice streak is {{2}} days. Two minutes of singing
  today keeps it going.` (samples `Ada`, `3`). No button needed. Sent only to a linked number that sent `remind me`,
  outside the window; inside it the reminder is a plain message in Doh's words.
- **Security code** — category **Authentication** (Meta requires it for one-time codes, inside the window too), name
  `security_code`, language English (the same code as `WhatsApp__TemplateLanguage`). Its body is Meta's own and cannot be
  edited: `*{{1}}* is your verification code.` Tick **Add security recommendation** ("For your security, do not share this
  code.") and **Add expiry time for the code**, 15 minutes (a reset code lives 15 minutes). Code delivery setup: **Copy
  code**, button text `Copy code`. Optionally set the message validity period to 10 minutes, so a code Meta could not
  deliver in time is dropped. The sample code: `123456`. Sent only to an account that linked its number and turned on
  "Security codes on WhatsApp too" (web Account settings, `GET|PUT /api/me/security-codes`; turning it on wants the
  password, or for a Google account a sign-in in the last 10 minutes, the token's `auth_time`, and a number linked a day
  or more), never to a number that sent
  STOP, at most 8 a day an account: the password reset's six-digit code (typed on `/reset-password`, beside the emailed
  link, which still goes) and an admin's phone code (the email still goes; never for an admin with a passkey, whose code
  stays in the console). Unset, the switch is not offered and nothing is sent.

**Practice reminders.** `remind me` (a linked number only; others are sent the link first) turns them on and `reminders
off` turns them off (`WhatsAppContact.RemindersFromUtc`; unlinking turns them off too). Every 10 minutes the worker
sends one to each such number whose account has not practised today, during the account's reminder hour (the phone's
setting, 19:00 by default) on its own time zone, once a local day, never 22:00–08:00; inside the window as text,
outside it as the reminder template when set, else not at all.

**Part tracks.** The carol pack's own rule decides (`CarolAccess`): Silent Night to anyone, every carol to Pro, a choir
seat or the pack's owner. At most 10 tracks a number a day, and each message counts toward the hourly cap. The track is
the web's: the part asked for loud with the others at 0.3 (or all four even), after a bar of clicks, in the book's key
at full speed, on the web's recorded soft piano (`server/app/data/samples`), or on sax, trumpet, violin, cello or guitar
for Pro ("alto silent night on violin"), Ogg Opus 48 kbps mono (MP3, sent as an audio file, if the worker's ffmpeg had
no Opus encoder). A sheet's playback is the same sound, and after each voice note the bot sends a "Hear it on…" list
(instruments, slower, a part) that replays the sheet as tapped.

### 3.7 Write a song and practice grooves (ElevenLabs Music)

Off until the owner switches it on, after ElevenLabs has confirmed the licence in writing. While it is off the API answers
`MUSIC_OFF` on every route but the anonymous `GET /api/music` (`enabled: false`), the web app says "Coming soon", and every
page and list that names it says "coming soon to Pro", never a date.

To switch it on, all three, in this order:

1. GitHub secret `ELEVENLABS_API_KEY` (`ElevenLabs__ApiKey`) set, and the repository variable `MUSIC_ENABLED=true`
   (`Music__Enabled`, `ops/env/api.map`); deploy the API (`railway-deploy.yml` copies the settings).
2. In the code, `MUSIC_OPEN = true` in `tools/blog/lib/site.mjs`, then `node tools/blog/build.mjs` and paste the home
   strip again (`writeStrip()` into `web-site/index.html`; `tools/blog/tests/write-a-song.test.mjs` fails until they
   match), and `web-site/llms.txt`'s two lines by hand. Deploy the website.
3. Nothing for the web app's own lines (Pro's lists in `pricing.js` and `/app`, the account note): they read
   `GET /api/music` and drop "coming soon" by themselves.

`MUSIC_ALLOW_DOWNLOAD` stays off unless the licence allows handing the files out.

### 3.8 Status alerts (the console's Status page)

The console's **System › Status** (`/status`) shows every server, website, background job and outside service, looked at
once a minute by the API (`ServiceStatusWorker`). When a service is down or unhealthy on **two looks in a row**, every
admin is emailed at once, marked highest priority (`X-Priority: 1`), with a console push and a phone push beside it. The
email is sent again every 6 hours while it lasts (`Status__RemindAfterHours`), and once more when two looks find it working
again. Nothing to set up: it is on by default.

- **Make it reach you first.** Every status email's subject begins `[NoteFusion]` and its dot (`🔴 DOWN`, `🟠 Unhealthy`,
  `✅ Recovered`). In Gmail, add a filter on `subject:"[NoteFusion]" (DOWN OR Unhealthy OR Still)` with **Never send it to
  Spam**, **Always mark it as important** and a star, and turn on that label's notifications on your phone.
- **Try it.** The page's **Send a test alert** sends the email and pushes to you alone.
- **Settings** (`ops/env/api.map`): `STATUS_ENABLED=false` stops the minute's looks and the alerts (the page still looks
  when opened). The SheetSage row reads `SHEETSAGE_URL`, so it is watched once that is set. `Status__WebsiteUrl`,
  `__WebAppUrl`, `__ConsoleUrl` and `__ApiUrl` default to production's addresses.
- **What it cannot tell you.** The looks run inside the API. If the API itself, or its database, is down, nobody is
  emailed: the page cannot be read and nothing can be claimed. Watch the API from outside too (for example a free uptime
  monitor on `https://api.notefusion.studio/health`).

## 4. Profile pictures (Cloudflare R2)

Avatar uploads are proxied through the API — `POST /api/me/picture` — so the signing secret
stays on the server and never ships inside the app binary. Until `R2__UseR2=true` *and* every
value below is set, uploads are refused: the endpoint answers 400 `USER_PICTURE_STORAGE_UNAVAILABLE` (a plain sentence the apps show as is)
("Photo uploads aren't available right now. Please try again later.") and the user's existing
photo, a Google one included, is left as it was. A deploy without a bucket is safe. The API logs
one line at startup saying where photos go, or warning that uploads are off (`MediaReadiness`).

On the EC2 stack the deploy workflow writes the `R2__*` values into `.env` and
`docker-compose.prod.yml` passes them to the `api` service (`R2__UseR2` defaults to `false` there).
Before that pass-through existed the API never saw them, and uploads were "saved" as dead
`https://images.invalid/...` URLs; the `RepairDeadProfilePictures` migration clears those, and a
Google account gets its Google photo back on its next sign-in.

```bash
heroku config:set \
  R2__UseR2='true' \
  R2__AccountId='<cloudflare-account-id>' \
  R2__AccessKeyId='<r2-access-key-id>' \
  R2__SecretAccessKey='<r2-secret-access-key>' \
  R2__BucketName='<bucket>' \
  R2__PublicBaseUrl='https://<your-custom-domain>' \
  --app <your-heroku-app>
```

| Var | Required? | Notes |
|-----|-----------|-------|
| `R2__UseR2` | **yes** | `true` (or `1` / `yes`, any case) to store uploads; anything else, blank included, turns uploads off. Read by hand, so a blank or misspelled value can never stop the API from starting. A half-configured deployment (flag on, value missing) also turns uploads off rather than failing each one against a bucket it cannot reach. |
| `R2__AccountId` | **yes, when UseR2=true** | Cloudflare account id. Also the S3 endpoint host: `https://<account-id>.r2.cloudflarestorage.com`. |
| `R2__AccessKeyId` | **yes, when UseR2=true** | From an R2 API token. Scope it **Object Read & Write** on this bucket only — nothing wider. |
| `R2__SecretAccessKey` | **yes, when UseR2=true** | The token secret, shown once at creation. Env-only — a key in `appsettings.json` is a key in git history. |
| `R2__BucketName` | **yes, when UseR2=true** | The bucket. |
| `R2__PublicBaseUrl` | **yes, when UseR2=true** | Origin the bucket is served from, no trailing slash. Required, not optional: without it the API would store the object and persist a URL nobody can fetch, which is worse than refusing the upload. |
| `R2__KeyPrefix` | optional | Key prefix. Defaults to `avatars`. |

**Making the bucket readable.** R2 buckets are private by default, and the API returns URLs the
app fetches directly, so the bucket needs public read access. Connect a **custom domain** under
the bucket's Settings → Public access; its zone must already be in the same Cloudflare account.
Two traps:

- Cloudflare documents the alternative `r2.dev` URL as rate-limited and "should only be used for
  development purposes" — it gets no caching and no WAF. Don't ship it.
- If you enable `r2.dev` *and* a custom domain, requests can reach the bucket by the `r2.dev`
  hostname and **bypass** the WAF and Access rules on your custom domain. Turn `r2.dev` off.

> Uploads are capped at 5 MB and limited to JPEG/PNG/WebP at the controller, then turned upright
> by their EXIF orientation, centre-cropped and re-encoded server-side (transparency on white) to a
> single 512×512 JPEG per user, so replacing a photo overwrites
> the old one instead of accumulating orphans. R2 has no cache purge, so the persisted URL carries
> a `?v=<timestamp>` stamp — that, not invalidation, is what makes a replacement appear at once.
> Face-aware cropping does not exist in R2; the client crops square before uploading instead.

---

## 5. Already required (for reference — do not echo their values)

These are set as part of standing up the app and are listed so the checklist is complete;
they are not part of this task and should not be printed back:

- `DATABASE_URL` — provisioned by the Heroku Postgres add-on.
- `ASPNETCORE_ENVIRONMENT` — `Production` on Heroku.
- `Jwt__*`, `Cors__AllowedOrigins__0` (the admin dashboard origin), `TranscriptionApi__BaseUrl`
  (the internal ML worker), and the `Seed__*` admin bootstrap.

## 6. The transcriber service — one process, always

The Python ML worker is a separate service from the API: the `transcriber` service of
`docker-compose.prod.yml` on the EC2 host, built and deployed with the API by `deploy.yml`
(images on GHCR). Only the API reaches it, at `http://transcriber:8000` on the compose network
(`TranscriptionApi__BaseUrl`); clients never call it.

It runs exactly **one uvicorn process** (`server/Dockerfile`'s `CMD`, no `--workers`), and that is a
correctness setting, not a performance one. `JobQueue` keeps its jobs in a plain in-process dict
(`server/app/jobs/queue.py`), so each process has its own: with *N* processes, (N−1)/N of the
`GET /v1/jobs/{id}` polls land on a process that has never heard of the job and answer **404**.
Measured on an earlier deployment that ran several, roughly 70% of polls 404'd and a transcription
that had succeeded looked to the phone like a job that vanished. Never add `--workers` or set
`WEB_CONCURRENCY` above 1, and never run a second replica, until `JobQueue` moves to a shared store
(Redis/Postgres).

Parallelism inside the one process is `NF_INFERENCE_WORKERS` (default 1, deliberately — see
`pyin_max_seconds` in `server/app/config.py` for the latency budget that assumes it) and the Pro
lane (`NF_PRO_LANE_WORKERS`). Those are the knobs to reach for.

The worker used to run on Heroku, with Railway as a standby; both setups (Procfile, Aptfile,
`railway.toml`, the Heroku scripts) were retired with the move to EC2 and are in the git history.

## 7. The website and the admin console (Cloudflare)

Both are static files served by Cloudflare as Workers static assets (no Worker code runs, so no request counts
against the Workers plan): the website from `web-site/` (`web-site/wrangler.jsonc`, worker `notefusion-web`, headers in
`web-site/_headers`, `.assetsignore` keeps README, tests and config off the domain) at notefusion.studio, and the console
as Next's static export (`web-admin/wrangler.jsonc`, worker `notefusion-admin`, `npm run build:cloudflare`) at
admin.notefusion.studio. They moved from Vercel on 29 Oct 2026, when the Hobby plan paused the account.
`deploy-web.yml` and `deploy-admin.yml` deploy them with `wrangler deploy` (pinned).

One-time setup:

1. **Put notefusion.studio on Cloudflare** (the account that holds the R2 bucket): Add a domain → notefusion.studio →
   Free. Cloudflare copies the DNS records it finds; before switching, check every one is there and keep these
   **DNS only (grey cloud)**: `api` A `3.136.214.229` (the EC2 API), the MX records (Zoho's three and
   `inbound-smtp.eu-west-1.amazonaws.com`, Resend's inbound), `send` MX and TXT (Resend's sending), the TXT records
   (`v=spf1 include:zohomail.com ~all`, `google-site-verification=…`, `zoho-verification=…`, `resend._domainkey`, any
   `_dmarc`). Delete the records pointing at Vercel (the root's `216.198.79.1`/`64.29.17.1`, `www` and `admin` CNAMEs to
   `vercel-dns`): the deploys create their own.
2. **Switch the nameservers** at name.com (Domains → notefusion.studio → Nameservers) to the two Cloudflare names
   given, and wait for Cloudflare to say the domain is active.
3. **An API token**: My Profile → API Tokens → Create → the "Edit Cloudflare Workers" template; Zone Resources:
   notefusion.studio; add Zone → DNS → Edit. Save it as the GitHub secret `CLOUDFLARE_API_TOKEN`, and the account id
   (Workers & Pages overview) as `CLOUDFLARE_ACCOUNT_ID`.
4. **Deploy**: run "Deploy website to Cloudflare" and "Deploy admin console to Cloudflare" (Actions → Run workflow).
   Each attaches its domain (a Workers custom domain) and smoke-checks it.
5. **www**: Rules → Redirect Rules → the "Redirect from WWW to root" template (301 to `https://notefusion.studio`),
   with a proxied `www` record (`AAAA www 100::`), as Vercel redirected it.
6. **The API's edge rule** (later, by hand): the `api` record is proxied, a Transform Rule stamps `X-NF-Edge`, and a WAF
   rule blocks admin requests that carry neither a pass nor a token. The rule's text, the order of the switch, what
   must stay open and the checks are in `ops/cloudflare/api-admin-waf.md`.

## Verify

```bash
heroku config --app <your-heroku-app>          # names only; review before/after
heroku logs --tail --app <your-heroku-app>      # watch the seeder + provider wiring on boot
```


## YouTube links ("YouTube is refusing automated downloads")

YouTube blocks anonymous downloads from datacenter addresses — every EC2 instance — with
"Sign in to confirm you're not a bot", rate limits them ("This content isn't available, try
again later"), withholds formats from clients that bring no proof-of-origin (PO) token, and
changes its player every few weeks so that an outdated yt-dlp stops working. Spotify and Apple
Music links are found on YouTube by title, artist and length, so when YouTube refuses, every
provider is affected. **The address is the root cause**, and no setting makes a datacenter
address look like a home connection; what follows makes the worker get through as often as it
can and fail plainly when it cannot.

**Terms.** Downloading from YouTube other than through its player is against YouTube's Terms of
Service, whatever tool or proxy does it. NoteFusion fetches only the section a user asks for,
audio only, and deletes it with the job; that limits what is taken but does not make it
permitted. The store-preview fallback (layer 6) is the licensed route.

The worker's layers, in order:

1. **Always-current yt-dlp.** Three ways, so no single cache or schedule can leave it stale:
   - every image build installs the newest stable yt-dlp in a layer of its own
     (`server/Dockerfile`; the deploy passes a new `YTDLP_REFRESH` build argument each run,
     because the `requirements.txt` layer is cached and used to keep an old yt-dlp for months);
   - (EC2's deploy also rebuilt the image every Monday; it was retired on 5 Dec 2026 and **Deploy to
     Railway** has no schedule, so the image is rebuilt only when `server/` changes or by hand);
   - the worker installs the newest **nightly** yt-dlp (the channel yt-dlp's README recommends,
     where YouTube fixes land first) beside the image's at startup and every 24 hours
     (`app/ingest/ytdlp_update.py`, into `/home/nf/.local/share/nf-ytdlp`, about 25 MB). An
     update is used only once it installs, starts and is newer; a failed one (no network, a bad
     release) is logged as `yt-dlp update failed (…); staying on …` and changes nothing. The log
     says which version is in use at startup and after each update.

   Knobs (`.env` on the server): `NF_YTDLP_UPDATE_CHANNEL=stable` if a nightly ever misbehaves;
   `NF_YTDLP_UPDATE_HOURS` (default 24; 0 = startup only); `NF_YTDLP_UPDATE_DIR=` (empty) turns
   self-update off.
2. **A JavaScript runtime.** The image ships Deno and `yt-dlp[default]` (which brings
   `yt-dlp-ejs`) so yt-dlp can solve YouTube's player challenges. Nothing to configure.
3. **Proof-of-origin tokens.** The `bgutil-provider` service in `docker-compose.prod.yml`
   (`brainicism/bgutil-ytdlp-pot-provider:2.0.2-deno`, the provider the yt-dlp wiki's PO Token
   Guide lists first; no published port, compose network only) mints the tokens, and the
   `bgutil-ytdlp-pot-provider` plugin in the image (pinned in `server/requirements.txt` to the
   same version — bump both together) fetches them from `NF_YTDLP_POT_URL`
   (`http://bgutil-provider:4416`, set in the compose file, apart from `NF_YTDLP_EXTRA_ARGS` so
   an override there can no longer drop the tokens). Memory: the sidecar's V8 heap is capped at
   160 MB (`NF_BGUTIL_HEAP_MB`) under a 320 MB container limit (`NF_BGUTIL_MEM_LIMIT`); it holds
   no state, so an out-of-memory restart only costs the tokens it had cached. Check it with
   `docker compose -f docker-compose.prod.yml logs bgutil-provider` and the **Check EC2 Status**
   workflow's `docker stats`. A token helps but does not get past an IP-based block by itself.
   The plugin is pinned while yt-dlp updates itself, and a yt-dlp that moved an internal the
   plugin imports drops it with no ERROR line (tokens just stop). So a self-update is kept only
   if the plugin still imports on it (`ytdlp_update.pot_plugin_loads`; refused updates log
   `the proof-of-origin plugin does not load on it`), and the probe prints `pot_plugin_loads`.
   IPv4 only: every yt-dlp call carries `--force-ipv4` (`NF_YTDLP_FORCE_IPV4`, `0` turns it off),
   as YouTube judges a server's IPv6 range as one unit and more harshly.
4. **Other player clients.** YouTube's bot check is given per player client. A refused
   extraction, and a refused download, is tried again with `NF_YTDLP_FALLBACK_CLIENTS` (default
   `mweb,android_vr,web_embedded`: `mweb` is the PO Token Guide's recommended client, with its
   token from the sidecar; `android_vr` and `web_embedded` need none; yt-dlp tries each within
   that one call). Empty switches the second try off. The old default, `tv_embedded`, no longer
   exists in yt-dlp, which skips a client it does not know — so that "second try" had quietly
   become a re-run of the defaults. Check the PO Token Guide when yt-dlp changes its clients.
5. **Cookies of a signed-in throwaway account** (see below). Optional.
6. **The store's 30-second preview.** When YouTube still refuses, a Spotify link uses the
   preview on its track page, an Apple Music link the one from the iTunes lookup, and a
   YouTube link the iTunes preview of the same title and artist. The job then comes back
   `truncated`, with `source.preview = true` and the notice "Only a 30-second preview was
   available for this song." That covers anonymous previews (30 s) and nearly covers free
   ones (60 s); Pro full songs still need YouTube. Store previews are licensed for promoting
   the song, so keep the song's store link visible next to a preview result. A private or
   removed YouTube video never falls back to someone else's recording.

A store link (Spotify, Apple Music) also tries the next-best YouTube upload (up to three clean
uploads of the right length, within four minutes) when the best one is gone, region-locked,
refused or turns out to be a live take; a later one starts on the rung the refusals reached.

How the worker tells failures apart (`links.classify`, from yt-dlp's ERROR lines): **blocked**
(bot check, rate limit, captcha, 403/429, missing PO token or formats, network) is worth
another rung and maps to the API's `refused` sentence; **unavailable** (private, removed,
members-only, region-locked) and **age-restricted** are never retried, because no client makes
a private video public.

### Watching the block rate

Every resolve that asks yt-dlp and every link job writes one line, with no URL, video id or
proxy in it:

```
link_attempt stage=fetch provider=spotify outcome=blocked route=clients ytdlp_calls=4 seconds=31.2 preview=yes totals=success:41,blocked:6,unavailable:2,other:0 block_rate=12%
```

`outcome` is `success`, `blocked`, `unavailable` or `other`; `route` is the rung that answered
(or refused last): `direct`, `clients` or `proxy`; `totals` and `block_rate` count since the
worker started, per stage. Filter Dozzle (`/logs`, transcriber) on `link_attempt`; the **Check
EC2 Status** workflow prints them with the other link lines and probes YouTube from inside the
worker with the yt-dlp in use. A block rate that jumps after a quiet spell usually means YouTube
changed something: wait for the daily update or run **Deploy to Railway**. If it stays high for
days, it is the address, and the proxy below is the lever left.

### A residential proxy (optional, a later step)

Not set up, and nothing needs one: with `YTDLP_PROXY` unset the ladder simply has no proxy rung.
It is the strongest lever there is, because it changes the one thing YouTube judges most — the
address — and it costs money, so it is kept for when the block rate says the free layers are
not enough.

- **What it does.** With the repository secret `YTDLP_PROXY` set to a proxy URL
  (`http://user:pass@host:port`, or `socks5://…`; URL-encode special characters in the
  password, and avoid `"` and `$`), the deploy writes it to `.env` as `NF_YTDLP_PROXY`. yt-dlp
  then goes through it **only after** YouTube refused this server directly and with the
  fallback clients, and, for a TikTok or Instagram link, only after the direct try (the fallback
  clients are YouTube's): the stores' metadata, previews and everything else go
  out directly. A video whose details were read through the proxy is downloaded through it too
  (YouTube binds the media addresses to the address that asked). The proxy's password is
  masked in the worker's log.
- **What to buy.** A *residential* or *ISP* (static residential) proxy, not a datacenter one —
  a datacenter proxy is the same problem again. Residential proxies are billed per gigabyte,
  cheaper per GB on bigger plans and noticeably dearer on small pay-as-you-go ones; ISP proxies
  are usually billed per address per month. Compare current prices; they change often.
- **How much traffic.** Very little: audio only, and only the section asked for. A six-minute
  song is a few megabytes (about 5–6 MB of m4a at 128 kb/s) plus well under a megabyte of page
  and API calls, and the proxy carries only what was refused directly. A thousand proxied songs
  is on the order of 5–10 GB.
- **A free thing to try first**, if it ever comes to that: Cloudflare WARP run as a small SOCKS
  proxy sidecar (then `YTDLP_PROXY=socks5://warp:1080`) is reported to get past some blocks;
  its addresses are Cloudflare's, not residential, so expect it to help less, and for less long.
- **To switch it off**, delete the secret and redeploy.

TikTok links are the reason to buy one: TikTok refuses a datacenter address outright, checked
2026-12-06 from a cloud server with and without browser impersonation ("Your IP address is
blocked from accessing this post"), and the image now asks as a browser and climbs to this
proxy rung when one is set, so a residential proxy is what switching TikTok on needs. Instagram
signed out serves a reel's video with no audio track (checked the same day: every format listed
has no audio, and the file decodes to nothing), so switching Instagram on needs the cookies of a
signed-in account, which nobody has tried yet. Either way, run the link matrix in production
(`probe --links`) and only set the flag once its case passes.

### Cookies

Optional, and a trade: a signed-in session gets past the bot check more often, but YouTube can
flag or suspend an account used from a server, and cookies expire or are rotated within weeks.
**Use a throwaway Google account made for this, never a personal or company one.**

**When they stop working you are told.** The worker notes on every yt-dlp call whether YouTube
took the cookies, and asks for itself 90 seconds after it starts and every six hours
(`app/ingest/cookies.py`, `NF_YTDLP_COOKIE_CHECK_HOURS`, 0 to leave it to the links people
paste). The moment YouTube turns them down:

- the console's bell and System Health say "YouTube links are failing" (the Transcription worker
  panel reads degraded), until fresh cookies are in;
- every admin's console browsers and phones get one notification, and one more each day it is
  left (and after an API restart while they are still rejected);
- the worker's log says `ytdlp_cookies_rejected: YouTube says the cookies are no longer valid
  (rotated or expired)` (or "asked for a sign-in although cookies were sent"), at most every 15
  minutes.

**Putting fresh ones in** (about five minutes, on a desktop browser):

1. Install the "Get cookies.txt LOCALLY" extension (Chrome, Edge or Firefox) and allow it in
   private windows (the browser's Extensions page, the extension's Details).
2. Open a **new private (incognito) window** and sign in to youtube.com with the throwaway
   account. Keep to that one tab.
3. In that same tab go to `https://www.youtube.com/robots.txt`, open the extension and export
   the cookies for the site in Netscape format (a `cookies.txt` file).
4. **Close the private window without signing out.** Signing out, or opening that session in a
   browser again, makes YouTube rotate the cookies and the file stops working.
5. On GitHub: the repository's Settings, Secrets and variables, Actions, the secret
   `YTDLP_COOKIES`, Update, and paste the whole file's contents. Then delete the file from the
   computer. Never commit it or paste it anywhere else.
6. Redeploy: Actions, **Deploy to Railway**, Run workflow on `main` (a push to `main` does it too).
7. Confirm: within about two minutes of the deploy the bell's "YouTube links are failing" is
   gone and System Health's worker panel is healthy; or run **Check EC2 Status** and read
   "youtube probe from inside the worker", where both videos should say `"fetched": true`.

Without the extension, `yt-dlp --cookies-from-browser chrome --cookies cookies.txt
"https://www.youtube.com/watch?v=dQw4w9WgXcQ"` on that machine writes the same file (it takes
the browser's ordinary session, so do not use that session in the browser afterwards).

What the deploy does with the secret: it writes `/opt/notefusion/ytdlp-cookies.txt`, the compose
file mounts it read-only into the transcriber, and `NF_YTDLP_COOKIES_FILE` points the worker at
it. yt-dlp writes its cookie jar back on exit, so the worker hands each job a private copy and
deletes it afterwards; the mounted file is never written. The worker runs as the unprivileged
`nf` user (uid 10001) and the file is `chmod 600`, so the image's entrypoint, while still root,
copies it to `/run/nf/ytdlp-cookies.txt` (0600, owned by `nf`) and points
`NF_YTDLP_COOKIES_FILE` there before dropping privileges.

### Links that are refused outright

The worker turns a link away when it is pasted, before any job exists, when it can never be a
song: a video id nothing is behind (oEmbed 400/404), a private or removed video, a live stream
or premiere, and a video longer than `NF_LINK_MAX_VIDEO_SECONDS` (default 7200, two hours; the
section picker is unusable on a ten-hour loop). The refusal is remembered for ten minutes, so
the submit of the same link is refused at once too. The worker names the reason by code and
the API answers in its own words (`TranscriptionErrors.ForLink`); the worker's sentence is
never shown.

### The job journal

The queue is in memory. With `NF_JOB_DIR` set (the compose file points it at the `job-data`
volume), every submitted job is journaled before it is queued — its options, an upload's audio
(moved onto the volume) and how many times it has been started — and the worker replays the
journal on startup under the same job ids, so the API's rows, the clients' polling and the
single song charge are untouched by a deploy or an out-of-memory kill. A job that was started
`NF_JOB_MAX_ATTEMPTS` (2) times without finishing is failed with a plain message instead, and
the API is told through the completion webhook, which is itself retried twice while the API
restarts. Audio is still deleted the moment the job ends, journal entry and all. The volume
predates the worker's non-root user, so the entrypoint creates `NF_JOB_DIR` if needed and
`chown -R`s it to `nf` on every start.

**Rotation.** Cookies expire, and YouTube rotates or revokes them (sooner when the account
is used from a server). When the console says "YouTube links are failing" (or the log shows
`ytdlp_cookies_rejected`, or link jobs start coming back as previews), put fresh ones in as
under "Cookies" above. Expect to do this every few weeks. yt-dlp keeps itself current (layer 1
above).

## Logs (Dozzle at `/logs`)

Dozzle reads the Docker socket, so anyone who reaches `/logs` reaches what it can do with that
socket (its read-only mount does not limit the Docker API). Give it a sign-in:

1. Make a bcrypt hash of the password (it never leaves your machine in clear):
   `docker run --rm amir20/dozzle:v11.3.2 generate --password 'a-long-password' admin`
   prints a users file; copy the `password:` value (`$2a$…`). `htpasswd -nbBC 11 admin
   'a-long-password' | cut -d: -f2` gives an equivalent hash.
2. Set the repository secrets `DOZZLE_USER` (letters, digits, `.`, `_`, `-`) and
   `DOZZLE_PASSWORD_HASH` (the hash, not the password).
3. Redeploy. The deploy writes `/opt/notefusion/dozzle-users.yml` (0600), mounts it at
   `/data/users.yml` and starts Dozzle with `DOZZLE_AUTH_PROVIDER=simple`. With either secret
   unset or malformed, the deploy warns and stops Dozzle: `/logs` answers 502 until the secrets
   are set and the deploy is run again. It is never served without a sign-in.

The Dozzle image is pinned (`amir20/dozzle:v11.3.2` in `docker-compose.prod.yml`); bump the tag
deliberately to upgrade.

**Or at the proxy.** The Caddyfile lives only on the server. To guard `/logs` there as well
(or instead), put `basic_auth` in front of the Dozzle route and reload Caddy
(`docker compose -f docker-compose.prod.yml exec caddy caddy reload --config /etc/caddy/Caddyfile`):

```caddyfile
{$DOMAIN_NAME} {
	handle /logs* {
		basic_auth {
			# caddy hash-password: docker run --rm caddy:2-alpine caddy hash-password --plaintext 'a-long-password'
			admin $2a$14$REPLACE_WITH_THE_HASH
		}
		reverse_proxy dozzle:8080
	}
	# … the existing API routes stay as they are
}
```

Using both asks for two passwords; one is enough.

## Building the Android app on GitHub (when EAS's cloud builds are used up)

`.github/workflows/android-build.yml` runs `eas build --local` on GitHub's Ubuntu runner, started by hand (Actions ›
Android build › Run workflow, profile `production-apk` for an APK to install or `production` for the Play Store bundle).
It is EAS's own build, not a copy of it: the keystore and the EAS environment's variables (the Sentry upload) come from
EAS, and the version code is the next one EAS hands out, exactly as a cloud build takes it. The file is the run's
artifact, kept 14 days. It needs one repository secret, **EXPO_TOKEN** (expo.dev › Account settings › Access tokens;
Settings › Secrets and variables › Actions › New repository secret). The repository is public, so its logs and
artifacts are too: the build prints no secret, and the APK is the same app the Play Store hands out.

## Listen from anywhere: what Google Play asks for

The Android app's "Listen from anywhere" (the floating button over other apps, the Listen notification and tile;
`mobile/modules/notefusion-listen`) adds two things the Play Console wants declared before the build is reviewed
(App content › Foreground service permissions, and Permissions declaration):

- **Foreground service, `specialUse`** — the service that keeps the floating button on screen while it waits (Pro
  members only; nothing runs for the Listen notification on its own). Play asks what it is for and for a short video: "A
  floating button the user switched on in Settings, drawn over other apps, that starts and stops a recording at the
  user's tap; it is the app's own Shazam-style shortcut." The video is the button being switched on, tapped over another
  app, and stopped.
- **`SYSTEM_ALERT_WINDOW`** (Display over other apps) — the floating button. The user grants it on Android's own
  Settings page, which the app opens from its setup sheet.

`microphone` (foreground service, "Background audio input") covers the take and "Find the key". The app declares no
`mediaPlayback` (expo-audio's `enableBackgroundPlayback` is off: nothing plays once the app is left) and no
`mediaProjection` ("This phone's sound" is gone; every take is the microphone); both are in `app.json`'s
`blockedPermissions`, so a library cannot bring them back unnoticed. None of this is an OTA: the first build
with it is a store build (EAS `production`, or the GitHub workflow above with the `production` profile).

## Secret scanning (no deploy with a key in the code)

`.github/workflows/secret-scan.yml` runs [gitleaks](https://github.com/gitleaks/gitleaks) (its own rules plus the
allowances in `.gitleaks.toml`) on every pull request, on every push to main, and as the first job of all three deploys
(`railway-deploy.yml`, `deploy-web.yml`, `deploy-admin.yml`), which wait for it. Any finding fails the check and nothing is
built or shipped. It scans the files as they are and the commits being added, so a key committed and then deleted in
the same push still stops it. Findings are printed redacted. Run it locally the same way:
`gitleaks dir . --config .gitleaks.toml --redact` and `gitleaks git . --config .gitleaks.toml --log-opts="origin/main..HEAD" --redact`.

**When it fires:** treat the key as public. Revoke it at the provider and make a new one, put the new one in the
repository's secrets, then take the key out of the code (the history keeps the old one, which is why revoking comes
first). Add an allowance to `.gitleaks.toml` only for a value that is public by design, with a description saying why.

**Also switch on, in the repository's settings** (Settings › Code security): *Secret Protection* and *Push protection*,
free for public repositories. GitHub then refuses a `git push` that carries a known key format before it reaches the
repository at all. GitGuardian already checks every pull request.

## Pinning the server's host key

The deploy and the server check reach the server over SSH and hand it every production secret, so they should refuse to
talk to anything but our server. Every action in the workflows is pinned to a commit (the version in the comment beside
it), and the SSH steps check the server's host key against the repository variable `EC2_HOST_FINGERPRINT`. Unset, the
key is not checked and the deploy says so in a warning.

The SSH client in those actions picks the server's **ECDSA** key, so that is the fingerprint to set, in the form
`SHA256:…`. Take it from a source an attacker cannot answer for: in the AWS console, the instance's *Actions › Monitor
and troubleshoot › Get system log* prints `BEGIN SSH HOST KEY FINGERPRINTS` at first boot; use the `(ECDSA)` line.
Or, on the server itself (an EC2 Instance Connect or Session Manager shell):
`ssh-keygen -lf /etc/ssh/ssh_host_ecdsa_key.pub`. Put it in Settings › Secrets and variables › Actions › Variables as
`EC2_HOST_FINGERPRINT`, then run *Check EC2 Status* once to see it connect. A new instance has new host keys: set the
variable again after moving or rebuilding the server (not after a resize, which keeps the disk). Keep an Elastic IP on
the instance, so its address is never handed to someone else while a deploy still points at it.

## Error reports (Sentry)

Four places report errors to Sentry, one Sentry project each (all in the same organisation). Each is off until its
setting is there, and the release on every report is the commit that was deployed (the app's own version for the phone).

| Where | What is sent | Setting |
|---|---|---|
| API (`Program.cs`) | unhandled exceptions and `LogError` lines, Information lines before them as breadcrumbs; of the request only its method and path (no body, headers, cookies, query string or IP address), every email address masked (`Api/Common/SentryScrub.cs`) | repository secret or variable `SENTRY_DSN_API` → `Sentry__Dsn` |
| ML worker (`app/telemetry.py`) | 5xx responses and crashed jobs (`JobQueue._crashed`; an expected failure is a warning, not an event); of the request only its method and address, no local variables, every URL and email address masked | `SENTRY_DSN_WORKER` → `NF_SENTRY_DSN` |
| Web app `/app` (`assets/errors.js`) | uncaught errors from the site's own scripts; Sentry's bundle (`assets/vendor`) loads only after the first one; no IP address, user, cookies or query strings, emails masked, the browser's name kept | repository variable `SENTRY_DSN_WEB`, written into the deployed `app/index.html` by `deploy-web.yml` |
| Phone app (`mobile/App.tsx`) | crashes and errors with device, IP address, the account's id and screen recordings (10% of sessions, and every session with an error) that show the screen as it was except password fields and Admin (`src/lib/replayPrivacy.tsx`), as the privacy policy says | the DSN in `App.tsx`; source maps below |

To set it up: in Sentry create the projects (ASP.NET Core, FastAPI, Browser JavaScript; the phone's React Native
project already exists), copy each project's DSN (Project settings → Client Keys) into the repository's Actions
secrets or variables as above, and deploy (re-run `deploy.yml` and `deploy-web.yml`, or merge anything). A DSN is
not a password (every app that reports carries one) but keep the server ones as secrets anyway. The web app's
`Content-Security-Policy` (`web-site/_headers`, `/app`) allows only this organisation's ingest host,
`o4508111757770752.ingest.us.sentry.io`; a project in another organisation needs that line changed.

**Sessions in the console** (board k-sessions). The console's Sessions page (`/sessions`) lists the phone's
recordings, newest first with a session still recording on top, plays one (its MP4 pieces, fetched through the API
and kept nowhere) beside what happened in it, and lists every project's unresolved errors. It reads Sentry with a
read-only token: in Sentry, Settings → Developer Settings → Custom Integrations → Create New Integration → Internal
Integration, permissions Organization, Project and Issue & Event set to Read and nothing else; its token goes in the
repository secret `SENTRY_API_TOKEN` (→ `SentryApi__Token`), the organisation's slug in the variable `SENTRY_ORG`
(→ `SentryApi__Org`, `fransix` when unset). Without the token the page says how to connect it. Sentry tells us
nothing, so the lists are read again every 30 s while the page is open, and a session still recording every 15 s.

**Phone source maps.** Without them a phone crash is minified JavaScript. The EAS `production` environment
holds the three values the upload needs: `SENTRY_AUTH_TOKEN` (a Sentry organisation token, visibility
Sensitive so a command on your machine can read it), `SENTRY_ORG` (`fransix`) and `SENTRY_PROJECT`
(`notefusion-mobile`), the slugs in the project's address, `https://<org>.sentry.io/projects/<project>/`.
An OTA update carries new JavaScript, so its maps go up with it: publish from `mobile/` with
`eas env:exec production 'npm run update:production' --non-interactive` (`eas update`, then
`sentry-expo-upload-sourcemaps dist`, the three values read from EAS rather than your shell).
A store build uploads its own (`@sentry/react-native/expo` in `app.json`): the store build of 20 October 2026
dropped `SENTRY_DISABLE_AUTO_UPLOAD=true` from `eas.json`'s `production` and `store` profiles. `eas.json` is part
of the Android fingerprint, so that build began a new runtime, and an OTA published from this commit on reaches
only builds made from it. While phones still run the older store build (runtime `6c685cab…`), publish each OTA
twice: once as above, and once with the two lines put back in `eas.json` (uncommitted, then restored), which
recomputes the old runtime for the same JavaScript.

## Backups

The `backup` service (ops/backup) makes encrypted, provider-neutral backups into its own bucket: a
`pg_dump` every 6 hours, WAL-G point-in-time recovery to the minute, and the photos, JWT key and Caddyfile
daily; a weekly GitHub Actions drill restores them for real. It needs five settings
(`BACKUP_S3_ENDPOINT`, `BACKUP_S3_BUCKET`, `BACKUP_S3_ACCESS_KEY_ID`, `BACKUP_S3_SECRET_ACCESS_KEY`,
`BACKUP_ENCRYPTION_PASSWORD`); without them it logs what is missing and waits. Setup, restores and a
zero-data-loss move to another provider: [BACKUP_AND_MIGRATION.md](BACKUP_AND_MIGRATION.md).
`Maintenance__ReadOnly=true` (repository variable `MAINTENANCE_READ_ONLY`) makes the API refuse writes
with a plain 503 while reads keep working, for that move.
