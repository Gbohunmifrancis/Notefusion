# Cloudflare in front of the API (admin routes)

The API's `api.notefusion.studio` record is proxied (orange cloud) so Cloudflare can turn strangers away from the
admin routes before they reach Railway, and so Railway's own address stays out of sight. The rule's text is code
(`src/NoteFusion.Api/Auth/AdminEdgeRule.cs`), and a test keeps this page and the routes in step. The live changes are
made by hand in the Cloudflare dashboard for `notefusion.studio`. Nothing here is a secret except the edge secret,
which is written `<EDGE_CLOUDFLARE_SECRET>` and lives only in Railway and in the Transform Rule.

## 1. Transform Rule: stamp the edge secret

Rules > Transform Rules > Modify Request Header > Create rule.

- When: `http.host eq "api.notefusion.studio"`
- Then: **Set static**, header `X-NF-Edge`, value `<EDGE_CLOUDFLARE_SECRET>`.

"Set static" overwrites any `X-NF-Edge` a client sent, so only Cloudflare can make it right. The API reads the
visitor's address one hop further left only when the header equals `Edge__CloudflareSecret` (`EDGE_CLOUDFLARE_SECRET`
in Railway) and the request came from a Cloudflare address.

## 2. WAF custom rule: block admin requests with no pass and no token

Security > WAF > Custom rules > Create rule. Action **Block**. Expression (Edit expression, paste as is):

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

What it lets through:

- A request with `X-Admin-Session` (an open pass).
- A request with a JWT bearer token (`Authorization: Bearer eyJ...`). The console's first admin call after a reload
  and the phone's background admin calls have a token and no pass yet. They depend on the server's JSON
  `403 ADMIN_LOCKED`, and a custom JSON block page needs Cloudflare Pro, so the edge cannot ask for the pass alone.
  The server still answers a bare 404 to a token that is not an admin's.
- CORS preflight (`OPTIONS`).
- The routes that work while Admin is locked (`[AllowLockedPhone]`): `/api/admin/console-lock/*`,
  `/api/admin/phone-lock/*` and `/api/admin/alerts/device/mute` (the notification's Mute button). A test reads the
  controllers and fails if this list and the attribute drift apart.

`POST /api/admin/lock/password` is not exempt: it confirms an action in an open session, so it carries the pass.

The edge only turns away requests that carry neither a bearer token nor an `X-Admin-Session` header. It never checks
that either one is real: anyone can send `Authorization: Bearer eyJ...` and reach the origin. The server's bare 404
(`AdminRouteGuard`) is the real gate, and this rule only keeps the plainest probing off Railway.

The rule relies on Cloudflare's URL normalisation (Rules > Settings > "Normalize incoming URLs", on by default) so that
`/api/%61dmin/...` and paths with dot segments match `/api/admin`. Leave it on. Kestrel decodes those paths too, so
with it off they would reach the server, which still answers them; the edge would just let them past.

## 3. Order of the switch

1. Set `EDGE_CLOUDFLARE_SECRET` in Railway (GitHub secret, then `railway-deploy.yml`) and deploy.
2. Add the Transform Rule (section 1). It must exist before the record is proxied.
3. SSL/TLS > Overview: set the mode to **Full (strict)**.
4. DNS: turn the proxy on for the `api` CNAME to `8lfsy6uc.up.railway.app` (grey cloud to orange).
5. Add the WAF rule (section 2).

To undo, delete the WAF rule first, then switch the record back to DNS only.

## 4. What must stay open

Do not challenge, rate limit or block these, and leave Bot Fight Mode off for the host. Callers are servers, not
browsers.

Payment and platform webhooks and callbacks:

- `/api/billing/webhooks/*` and `/api/webhooks/*` (`PaymentWebhooksController`): Paystack, Bachs, Flutterwave.
- `/api/billing/google-play/notifications` (`GooglePlayBillingController`): Google Play Pub/Sub, signed by OIDC.
- `/api/whatsapp/webhook` (`WhatsAppWebhookController`): Meta's WhatsApp Cloud API.
- `/api/ads/admob/reward` (`AdsController`): AdMob's server-side reward callback.
- `/api/social/oauth/{platform}/callback` (`SocialOAuthController`): Instagram and TikTok sign-in redirects.
- `/api/social/automation/videos` and `/api/social/automation/tiktok-drafts` (`SocialAutomationController`): the
  promo video workflow on GitHub Actions, keyed by `X-Social-Automation-Key`.
- `/api/internal/webhooks/transcription/{jobId}` and its `/progress` (`WebhookController`): the Python worker's
  completion and progress callbacks. The API sends the worker `TranscriptionApi:WebhookBaseUrl`, which defaults to
  `http://api:8080` and is not set in `ops/env/api.map`, so they go over the private network and not through the
  public host. If that setting is ever pointed at `https://api.notefusion.studio`, they pass through Cloudflare and
  this line applies.

Email links opened by anyone:

- `/api/security/sign-ins/*` and `/api/security/blocks/*` (`SecurityController`): "Review this sign-in" and "Review and
  block".
- `/api/email/unsubscribe` and `/api/email/unsubscribe/confirm` (`EmailController`): mail apps post the one-click
  unsubscribe.

Resend inbound mail is read by the API from Resend (polled), not delivered to a route, so nothing is open for it.

Streams must not be buffered or cached. Server-sent events (`text/event-stream`) carry job progress and the console's
live notices: `/api/transcriptions/jobs/{id}/events`, `/api/preview/jobs/{id}/events`,
`/api/admin/analytics/live/events` (it carries a bearer token, so the rule passes it), `/api/support/events` and
`/api/assistant/conversations/{id}/events`. Add no Cache Rule for `/api/*` and no feature that holds a response until
it ends.

Cloudflare's own limits apply to every proxied request:

- **100 seconds** for the origin to start answering (a 524 after that). The slow synchronous routes are the ones
  that wait on the worker in the request: `POST /api/transcriptions/grade` and the practice grading routes
  (`/v1/grade`, `/v1/grade/run`, `/v1/grade/rhythm`, `/v1/range`), `POST /api/hymns/identify` (`/v1/identify`, at
  most 20 seconds of audio), `POST /api/transcriptions/harmonise` and the link lookups (`.../link/info`, which wait
  on yt-dlp). Each answers in seconds today; check them after the switch.
- **100 MB** request body on the Free plan (a 413 past it). The largest bodies are uploads: 25 MB for an account's
  recording, a page or the assistant's page, 10 MB for a preview, 5 MB for a support picture. All sit well under it.
- Server-sent event streams stay open far longer than 100 seconds. That is allowed because the timeout is a read
  timeout, started again by every byte, and each stream writes a ping every 20 seconds (`JobEventStream.Ping`). Do
  not lengthen the ping past about 90 seconds.

## 5. Checks after the switch

1. Sign in to an admin account from a phone network. The security email and push name the right place, not
   Cloudflare's.
2. Send a test event from each provider: Paystack, Bachs, Google Play, WhatsApp, and an AdMob test ad. Each is
   accepted (2xx).
3. `curl -i https://api.notefusion.studio/api/admin/users` returns Cloudflare's 403 page (no pass, no token).
4. Open the console, sign in, reload the page: it still works and asks for the lock as before.
5. Start a transcription: its progress stream runs live, and the job's result arrives.
