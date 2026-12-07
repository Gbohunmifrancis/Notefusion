# Staff logins for the admin console — design

Date: 6 Dec 2026 · Owner: Gbohunmi Francis · Status: draft for approval

## Why

NoteFusion is a one-person console today: every account that can open admin.notefusion.studio is an Admin and sees
everything — payments, the ledger, refunds, security, every customer's name and email, every switch. The owner is
about to delegate day-to-day work to staff (Marketing, Growth, Support, others later) and needs:

- to create a login for each staff member, from the console, with a role;
- each staff member to see only what their job needs;
- to audit them strictly: what each opened and did, from the owner's side;
- nothing that emails a customer to leave without the owner's say.

## Goals

1. The owner (any account with `UserRole.Admin`) creates, changes and removes staff logins in the console.
2. A staff member holds one or more roles (Marketing, Growth, Support). Each role is a fixed bundle of permissions.
3. Every console route is closed to staff unless it is deliberately labelled with a permission. A new page added
   later is owner-only until someone opens it on purpose.
4. Marketing and Growth read the numbers and run campaigns (blog, social, offers, choir leads).
5. Support answers customers (chat, WhatsApp, replies to emails people sent us, feedback) and looks up an account,
   and never sees or touches money.
6. Customer email (and the other risky sends listed below) from staff waits in an approval list; it goes out only when
   the owner approves it with a passkey.
7. Every request a staff member makes to the admin API is logged — reads included — and the owner reads it per person.
8. Removing a staff member's access takes effect at once.

## Non-goals (v1)

- Editing permissions per person with checkboxes. Roles are fixed bundles in code; a new role is a code change.
- Staff on the phone app's Admin. The phone's Admin stays owner-only; staff use the web console.
- A second kind of owner, or splitting the owner's own powers.
- Staff using the customer-facing app as staff (their staff account is not a customer account).

## Anti-goals (a failure even if it works)

- A staff member ever sees a payment, the ledger, a checkout's money, or can gift/extend/end/revoke Pro or refund.
- A customer, or a choir lead, receives an email a staff member sent without the owner approving it — other than
  Support's reply to someone who wrote to us first.
- A console route reachable by staff because nobody remembered to lock it.
- A staff member can see, change or erase the record of what they did, or see other staff.
- Staff accounts counted as customers in the numbers, sent ads, flagged as same-device sign-ups, or sent admin alerts.

## Constraints

- Clean architecture as in CLAUDE.md: `Shared ← Core ← Application ← Infrastructure ← Api`; `Result`/`Error`;
  unit tests for every rule; EF migrations generated, never hand-edited; `web-admin/src/api/types.ts` mirrors the DTOs.
- The console's existing security stays and applies to staff in full: passkeys (`ConsolePasskeyRule`), the console
  lock and its pass (`X-Admin-Session`), remembered browsers, `AdminSession`s with `sid`, `SessionsEndedAtUtc`,
  blocked addresses, the bare 404 of a route that is not there.
- Today 76 places in code test `UserRole.Admin` (47 files): alerts to every admin, "admins left out of the numbers",
  sessions, sign-in emails, passkeys. Staff must not inherit the owner's perks or alerts by accident.

## Approaches

| | How | Trade-off |
|---|---|---|
| **1. Permissions, roles as bundles (chosen)** | A new `Staff` account role; each staff member holds roles, each role a fixed set of permissions; every admin route carries the permission it needs, an unlabelled route stays owner-only; the console menu is built from the caller's permissions; approvals and an access log beside. | More work up front (about 40 controllers reviewed), but one person can hold two roles, a new role is a new bundle, and the default is closed. |
| 2. One account role per job | `Marketing`, `Growth`, `Support` beside `Admin`; each controller lists the roles it allows. | Quicker, but one job per person, and a forgotten list on a new page fails open. |
| 3. A separate staff console | Its own small site with only staff pages. | Hardest to leak, but two consoles to build and keep. |

The owner picked 1 for its closed-by-default rule, which is what makes strict auditing hold over time.

## The design

### Accounts and roles

- `UserRole.Staff = 2` beside `User` and `Admin`. A staff login is its own account, made only by an owner.
- A `StaffMember` row per staff account: `UserId` (unique), `Roles` (a set of `StaffRole`: `Marketing`, `Growth`,
  `Support`), `Title` (free text, e.g. "Growth lead"), `CreatedByUserId`, `CreatedAtUtc`, `RemovedAtUtc`,
  `RemovedByUserId`. Role changes are audited (`AdminAuditLog`, new actions `AddStaff`, `ChangeStaffRoles`,
  `RemoveStaff`).
- `StaffPermission` (an enum in Core) and `StaffRoles.PermissionsOf(StaffRole)` (pure, in Core, tested): the bundles
  below. The owner's permissions are "all"; there is no permission for the owner-only areas, so no bundle can ever
  include them.
- `UserAccessCache` also carries the staff member's current permissions (read from `StaffMember`), so a role change
  or removal bites within its 30 s, and at once where `IUserAccessReset.Forget` is called (every staff change calls it).

### The bundles (my proposal; see "Calls made")

Numbers = aggregate pages only, never a named person.

| Permission | What it opens | Marketing | Growth | Support |
|---|---|---|---|---|
| `NumbersRead` | Overview (numbers), Growth, Insights, Traffic, Blog analytics, Search & AI, Export for AI, Practice, Listen, Notes analytics, WhatsApp analytics, Hymns recognised, Engine feedback (no audio samples), Activity insights | ✓ | ✓ | |
| `BlogWrite` | Blog: write, edit, check, schedule, publish, unpublish, topics queue, plan topics, covers | ✓ | | |
| `SocialWrite` | Social: compose, Claude drafts and cards, schedule, send, retry, dismiss (not connecting or disconnecting the Instagram/TikTok accounts) | ✓ | | |
| `OffersBuild` | Offers: create from a template, edit words, preview, test email to their own address, pause, audience counts, progress; send / last call / notification / switch on go to approval | ✓ | ✓ | |
| `ChoirLeads` | Choir leads: list, filter, status, notes; the drafted letter goes to approval | ✓ | ✓ | |
| `SupportChat` | Support inbox: read, reply (with picture), typing, Draft with Claude, close/reopen | | | ✓ |
| `Feedback` | Feedback list | | | ✓ |
| `MailReply` | Mail inbox: read messages people sent us and reply to them; Write (a new email) goes to approval | | | ✓ |
| `WhatsAppChat` | WhatsApp contacts and conversations, reply inside the 24-hour window | | | ✓ |
| `NotesFlags` | Notes "Needs a look" list (not View declined, Block, Clear pause) | | | ✓ |
| `AccountsRead` | Users list and an account's page, without its money panels, session recordings or admin actions; the account's journey and activity; Same device card | | | ✓ |
| `AccountHelp` | Send a password-reset link; give back free transcriptions after a failure of ours (`ResetUserTrialQuotaCommand`) | | | ✓ |

Owner-only, with no permission at all: Payments, Ledger, Webhooks, Unpaid checkouts, every subscription/Pro/refund
action, Advisor, Security, Sessions (recordings), Audit log, Staff, Approvals (deciding), Feature flags, Health,
Studio, Ads check, Outreach, Practice reminders log, Waitlist, Mail's Sent box, Send to everyone (deciding), the social
account connections, Suspend/Reactivate/Restore/Legal hold/Change role/Internal/Freeze referrals/Block Notes/Block
WhatsApp/WhatsApp controls, announcements, stale payments, admin phones and console push for payments.

### Enforcement on the server

- The `Admin` policy becomes the console policy: `CurrentAdminRequirement` is generalised to "the database calls this
  account an active owner, or an active staff member whose permissions include the one this endpoint is labelled
  with". The label is endpoint metadata, `[StaffAccess(StaffPermission.X)]` on an action (or a controller, where every
  action shares it). No label → owners only.
- A staff member refused a route gets exactly what an outsider gets: the bare 404 (`UnlockedPhoneResultHandler`). It
  is not counted as an address probe (`AdminProbeMiddleware`), but it is in the staff access log marked refused and
  it alerts the owner (below).
- Endpoints that serve owner and staff alike but mix numbers with people (Overview's recent activity, Activity
  insights' most active people, Traffic's who is on now if it names accounts, the command menu's "find someone") drop
  the people for a caller without `AccountsRead`, in the query handler, not in the page. The builder lists every such
  endpoint while tagging and either splits it or leaves it owner-only.
- An account page read by staff omits money (subscription, payments, ledger, checkouts, gifts) and session recordings
  in the DTO itself, not only in the page.
- A test enumerates every endpoint under `/api/admin` (and the admin-ish routes outside it: `/api/analytics`,
  `/api/blog-analytics`, `/api/traffic`, `/api/users`, `/api/activity`) and fails when one carries a `[StaffAccess]`
  that is not in an approved list kept in the test, so opening a route to staff is a reviewed change.
- The shell's shared endpoints answer staff for their own permissions only: `GET /api/admin/attention` (Support's
  badges for `SupportChat`, nothing about payments, webhooks or health), the live feed (`support` events for
  `SupportChat`, `blog` for `BlogWrite`; never payments, sign-ups or the cash register), console web push (support
  messages only).
- The 76 `UserRole.Admin` checks are reviewed one by one. Staff are internal everywhere the owner is
  (`AnalyticsScope`, same-device flags, ads, referral checks, Notes misuse limits, outreach) and get none of the
  owner's alerts, emails or phone pushes. The builder writes the list in the PR.

### Sign-in

- Add staff (Staff page): name, email, roles, title. The email must not belong to any existing account (staff and
  customer accounts never mix). Creates the `User` (`Role = Staff`, `IsInternal`, no password) and sends an invite
  (`EmailKind.StaffInvite`, essential mail, branded shell): a single-use link to `admin.notefusion.studio/join?t=…`,
  48 hours, only its hash kept.
- The join page has them set a password and, in the same step, register a passkey (the existing WebAuthn ceremony,
  opened to `Staff`). From then on `ConsolePasskeyRule` applies to them as to an owner: passkey only.
- Sessions, remembered browsers, the console lock, `[FreshPhoneUnlock]` confirmations and blocked addresses work for
  staff unchanged. The Security page lists staff sessions under each staff member and the owner can end them.
- Lost passkey: the owner sends a fresh invite (it retires the old password, passkeys and browsers).
- Remove access: `StaffMember.RemovedAtUtc`, the account suspended, `SessionsEndedAtUtc` set, refresh tokens, passkeys,
  remembered browsers and console pushes dropped, `IUserAccessReset.Forget` — refused on its very next request. The row
  and the logs are kept.

### Approvals

- `ApprovalRequest` row: `Kind` (`OfferSend`, `OfferLastCall`, `OfferPush`, `OfferSwitchOn`, `Broadcast`,
  `ComposeEmail` — a new email, including a choir-lead letter), `RequestedByUserId`, `RequestedAtUtc`, `Payload` (the
  exact command, JSON), `Preview` (subject, the rendered email, the recipient count and, for up to 20 addresses, the
  addresses; for switch-on, the offer and the prices), `SubjectVersion` (the offer's or template's version when asked),
  `Status` (`Pending`, `Approved`, `Rejected`, `Withdrawn`, `Expired`, `Failed`), `DecidedByUserId`, `DecidedAtUtc`,
  `Note`, `Outcome`.
- A staff member's call to one of those endpoints is answered 202 `{ approvalId }` (`APPROVAL_REQUESTED`) instead of
  running; an owner's call runs as today. The handlers stay as they are: the gate sits in front of them.
- Owner: Approvals page (`/approvals`) and its nav badge; each request shows the preview exactly as it would go. Approve
  (`[FreshPhoneUnlock]`, passkey) runs the stored command as the owner, crediting the requester in the audit summary;
  Reject needs a note. If the offer or template changed since it was asked (`SubjectVersion`), Approve refuses
  (`APPROVAL_STALE`) and the requester asks again. Unanswered requests expire after 7 days.
- Told: a new request rings the owner's console, phone and bell (once per request, existing alert plumbing); a decision
  rings the requester's console. Staff see their own requests and can withdraw a pending one.
- Support's reply to an email someone sent us (`replyToEmail`), chat and WhatsApp replies are not approvals.

### The access log and the owner's view

- `StaffAccessLog` row for every request a staff account makes to the admin API, success or refusal: user, time,
  method, route template, route values (ids), status code, the account acted on or read when the route names one,
  address (hashed after 90 days like admin sessions), the `sid`. Never a body or a query string beyond ids. Written by a
  middleware after the response, batched, so it cannot be skipped by a handler. Kept 2 years. Staff cannot read it.
- Staff actions still write `AdminAuditLog` as every admin action does, with the staff member as actor.
- Staff page (`/staff`, owner-only): every staff member with roles, title, last seen, sessions, pending approvals; per
  person a timeline (filters: everything, actions, accounts opened, refused), "accounts this person opened" with
  counts, and Remove access, Change roles, Resend invite.
- Alerts to the owner (console, phone, mail as the security alerts are): a staff route refused (once an hour per
  person), a staff sign-in from a new device (`AdminSignIns` extended), more than 50 customer accounts opened by one
  person in an hour.

### The console (web-admin)

- `GET /api/admin/me` (`getMyProfile`) returns `kind` (`owner` | `staff`), `roles` and `permissions`; `types.ts` mirrors.
- Every nav entry and command-menu entry names the permission it needs; the shell shows only what the caller holds.
  A page a staff member reaches by address shows "Not available to your role" (the server's 404 is the real guard).
- Pages that change for staff: the account page (no money cards, no recordings, no admin actions; Support's two help
  actions), Overview (numbers only), Offers and Mail Write (the send buttons read "Ask for approval" and show the
  request's state), the bell (their area only), sounds (support only).
- New pages: Staff and Approvals (owner), My requests (staff), Join (invite).

### Phone

- The phone's Admin stays owner-only. A staff account signing in on the phone app sees no Admin row.

## Calls made (the owner should check these)

1. Growth = numbers + offers + choir leads; Marketing = numbers + blog + social + offers + choir leads; Support as listed.
2. Switching an offer on and every choir-lead letter need approval, like customer email.
3. Blog and social posts publish without approval (public, not an inbox; unpublish and the log are the control).
4. Advisor stays owner-only (it names likely payers and sends founder notes).
5. Staff never connect or disconnect the Instagram/TikTok accounts.
6. A staff email address must be new to NoteFusion.
7. Support's "give back" is the existing reset of free transcriptions on the account.
8. Access log kept 2 years; addresses hashed after 90 days.

## Left to the builder

- Permission names, and the endpoint-by-endpoint tagging (the test's approved list is the record).
- Where each mixed numbers-and-people endpoint is split or left owner-only.
- The review of the 76 `UserRole.Admin` checks, written into the PR.
- The access log's batching and indexes; the invite email's words in the existing shell.
