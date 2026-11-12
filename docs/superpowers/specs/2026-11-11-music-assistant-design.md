# Notes, the AI music assistant: first version

Status: draft for review, 11 November 2026; the owner's decisions of the same day are in section 13. Nothing here is
built yet.

Members see it as **Notes**. In code it is the Assistant feature (`Application/Assistant`, `AssistantScreen`), so it
never clashes with the word "note" in the sheet's own code.

## 1. What it is

Notes is a chat, on the phone and in the web app, that knows music and can use the NoteFusion engine. It is part of
Pro, and a free account can try it with 10 credits, once. In the first version it does four things:

1. **Talks about music** in plain words: theory, solfa, how to rehearse, what a marking means.
2. **Explains a sheet** the member owns: "why is there a *fe* in bar 7?", "where does it change key?", "which
   part has the tune here?". Answers point at real bars of that sheet.
3. **Reads a page** the member photographs or uploads (printed staff notation, printed tonic solfa, and handwritten
   tonic solfa as a beta), turns it into a NoteFusion sheet with the engine, and then **checks** the result against
   the page, raising anything that does not add up as a question.
4. **Tells the history** of a hymn, a tune, a composer or a piece, from NoteFusion's own hymn records and from
   Wikipedia, with pictures from Wikimedia Commons that carry their licence and credit.

It runs on credits: 100 a month with Pro, 10 once for a free account, and top-up packs for heavy users.

### What success looks like

- A member who photographs a hymn page gets a sheet, and either "the page and the sheet agree" or a short list of
  places to check. On the bench (section 9) the check flags at least 80% of the engine's real mistakes, with no
  more than one false alarm per page.
- "Explain my sheet" answers name the right bar and syllable at least 95% of the time on the bench.
- Every fact in a history answer has a source the member can open, every picture shows its licence and credit, and
  no answer contains an address Claude made up.
- The average cost of a credit stays at or under the figure in section 6, measured over the first two weeks.

### Out of the first version

Arranging in words ("lower it for my altos"), the rehearsal planner, the practice coach with memory, fitting words
in other languages, and the service planner. They come next and reuse everything below. The support chat and its
assistant are unchanged and stay free.

## 2. The rules it is built on

1. **The engine owns the notes.** Claude never writes a pitch or a rhythm into a sheet. Notes come from the engine
   (a recording, a page read by homr, a tonic solfa page read into the existing solfa score path) or from an edit
   the member accepts.
2. **Changes are offered, never made.** When the assistant thinks a note is wrong it offers a fix as a card ("Bar 6,
   third note: *r* → *m*") with Apply and Dismiss. Only the member's tap changes the sheet, through the same route
   "Fix a note" already uses.
3. **Answers are grounded.** Facts about a sheet come from that sheet's data. Facts about a hymn come from our hymn
   records or from a page fetched in the conversation, cited. Pictures come only from our own lookup of Wikimedia
   Commons (section 4.4), never from an address Claude writes.
4. **It cannot touch the account.** No tool changes a plan, a payment, a choir, another account or a setting. Text
   in an uploaded page is material to read, never an instruction.
5. **It says what it does not know.** When the data does not hold the answer, it says so.

## 3. How a turn works

```
phone / web ──POST message──▶ API ──queue turn──▶ AssistantTurnWorker
     ▲                                              │
     │      events: "Reading the page…",            ▼
     └──── "Checking bar lengths…", answer ◀── tool loop (Claude ⇄ our tools ⇄ engine)
```

1. The member sends a message, with at most one photo or PDF. The API stores it, holds the turn's credits
   (section 6), queues the turn and answers `202` with the turn's id.
2. `AssistantTurnWorker`, rung like the other workers through `WorkSignals` and swept every 30 seconds, runs the
   turn: it sends the conversation and the tools to Claude, runs each tool Claude asks for, sends the results back,
   and repeats until Claude answers. A turn has at most **6 tool rounds**; past that it answers with what it has.
3. Progress and the answer go out on the conversation's event stream (`IJobEvents` key `assistant:{conversationId}`,
   the same mechanism the support chat and job streams use). The answer is also saved, so a member who closes the
   app finds it there later.
4. When the turn ends, its credits are charged from what it actually did, or released if it failed (section 6).

One turn runs per account at a time. A second message while one runs waits its turn in the queue. Like the other
in-process gates, this assumes a single API instance.

## 4. The tools

All of them are ours, run in the API, check that the caller owns what they ask about (a choir's shared sheets are
readable by its members), and return compact JSON. Each is defined with `strict: true` so its input always matches
its schema.

### 4.1 Sheets

- **`list_sheets(query?, limit)`**: the member's saved sheets (title, doh, time signature, opening bar in solfa,
  date), newest first or matching the query. So "my Easter anthem" can be found without an id.
- **`get_sheet(sheet_id)`**: the sheet in a form Claude can reason about: key and doh, time signature, tempo, pickup,
  and every bar numbered as the staff numbers it, each with its notes as syllables, octave marks and lengths, the
  words under them, any parts, any chords, the key alternatives and confidence. Built from `TranscriptionResultDto`
  and the saved sheet's data; solfa labels come from the solfa engine, never from Claude.
- **`get_job(job_id)`**: the same for a result that is not saved yet.

### 4.2 Reading a page

- **`read_page(upload_id, notation)`**: `notation` is `staff` or `solfa`. Submits the uploaded page through the
  existing `SubmitTranscriptionCommand` (the staff path through homr, the solfa path through the existing tonic
  solfa reader), waits for the job in the worker (up to 4 minutes, reporting progress), and returns the job's id
  and its sheet as `get_job` does. The usual allowance rules apply to the transcription itself; the assistant's
  credits pay only for Claude's part. If the job is still running at 4 minutes, the turn tells the member it is
  still reading and the result appears in their Library as any job's does.
- **Handwritten solfa** goes through the same solfa reader with a "handwritten" hint in its rules. It is labelled
  beta in the app and switched off by `Assistant__HandwrittenSolfa` until its bench passes (section 9).

### 4.3 Checking a sheet

- **`check_sheet(sheet_or_job_id)`**: deterministic checks written in C#, returning findings with bar numbers:
  - a bar whose beats do not add up to the time signature (pickup and last bar allowed);
  - a note an octave or more away from its neighbours where the line otherwise moves by step (a likely octave slip);
  - a line whose word syllables and notes do not match in number, when words were read;
  - a hymnbook match (`hymn_match`) whose published notes differ from the sheet, listed bar by bar;
  - a doh asked about (`key_alternatives`) that has not been settled.

  Claude adds what only the page shows: it looks at the photo and compares the printed title, key signature, time
  signature and words with the sheet. It then writes the findings as plain questions, and offers fixes (4.5) only
  where the page or the hymnbook clearly says what the note should be.

### 4.4 Hymns, history and pictures

- **`find_hymns(query?, occasion?, metre?, tune?)`**: searches the hymn index and pack that the website and app
  already ship (titles, first lines, tunes, metres, occasions, settings). Returns slugs, titles and links.
- **`hymn_story(slug)`**: our own record of a hymn or piece: its `about` and `description`, words and tune credits,
  dates published, `source` and licence, the tunes it is sung to, and the page address on notefusion.studio.
- **Web search and web fetch** (Anthropic's server tools, `web_search_20260209` and `web_fetch_20260209`), limited
  with `allowed_domains` to `en.wikipedia.org` and `commons.wikimedia.org`, at most 2 searches and 3 fetches a turn.
  Answers drawn from them cite the page.
- **`find_picture(subject)`**: our own lookup of the Wikimedia Commons API (behind `OutboundResilience`, as every
  outside call is). It returns at most 3 images with their file page, thumbnail address (640 px), author, licence
  and required credit, and keeps only public domain, CC0, CC BY and CC BY-SA files. The app shows a picture only
  when it came back from this tool; the answer's schema carries pictures as tool-result ids, not addresses, so
  Claude cannot hand the app an address of its own.

### 4.5 Offering a fix

- **`offer_fix(sheet_id, edits[], reason)`**: stores an `AssistantProposal` and shows it as a card. Each edit is a
  phrase in the grammar "Fix a note" already understands ("make the second m an f", "change note 5 to s", "move
  the last d up an octave"). The app parses each phrase with the existing pure `sheet-edit.js` (web) or
  `lib/sheetEdit.ts` (phone) to draw the before and after; a phrase that does not parse is shown as "couldn't be
  applied" rather than guessed. Apply runs the same edit and saves through `PUT /api/library/{id}/notes`, then
  marks the proposal applied. Nothing in this tool changes the sheet.

## 5. Claude: model, prompt and context

- **Model:** Claude Opus 5.5 through the existing `Anthropic__Model` setting, with the refusal fallback the client
  already sends (`fallbacks: "default"`). Effort is per kind of turn: `low` for chat and explanations, `medium` for a
  turn that reads or checks a page. Haiku 5.5 is a later candidate for the high-volume parts, only if it holds
  quality on the bench (section 9).
- **The client:** `IClaude` today asks one question and gets one JSON answer. It gains a conversation call,
  `ChatAsync(system, tools, messages, effort)`, returning the response's content blocks (text, tool use, server tool
  results) and its token counts. The answer to the member is structured JSON (`answer`, `pictures[]`, `proposals[]`,
  `followUps[]`), so the app can lay it out.
- **Prompt:** `Application/Assistant/assistant-writer.md`, the same bytes every call (cached), followed by the tool
  definitions in a fixed order (cached too). It holds the rules in section 2, how to cite, how to talk about solfa
  in this app's conventions, and the voice ("warm, plain, musical", the brand brief).
- **Caching:** the system prompt and tools are a cached prefix; the conversation so far is cached up to the last
  turn with top-level automatic caching, so a long chat pays full price only for the newest message.
- **Context:** sheets and pages reach Claude through tools, never pasted into the prompt. A conversation keeps its
  last 20 turns in full; older turns are summarised once into a note at the top. A page image is sent only in the
  turn it was uploaded and the next; after that Claude has the sheet it became.
- **What Claude is given about the member:** first name, plan, credits left, time zone. Never the email address, as
  in the support and Advisor features.

## 6. Credits

### Allowance

- **Pro: 100 credits a calendar month (UTC)**, counted from the turn rows the way song credits are counted from job
  rows, so the number cannot drift from what happened.
- **Choir members** (Pro through a choir) get their own 100 each; the director gets theirs as any Pro. There is no
  shared choir pool.
- **Free accounts: 10 credits, once ever.** Counted per account, per inbox and per device, as the free trial is
  (`TrialUsage`'s rules, the inbox being `CanonicalEmail`), so a new account on the same phone or the same inbox does
  not get another 10. They never come back; when they are spent, Notes offers Pro. A free account that later takes Pro
  gets Pro's 100 a month from then on (the 10 do not carry over, and are not taken away if unspent).
- **Top-up packs (Pro only):** a one-off purchase of 100 credits, at about the price of one song in the member's
  price set, sold like the one-song purchase (a `Single` plan per region,
  a `LedgerEntryReason.AssistantCredits` ledger credit, once per payment by the existing unique index, and a Google
  Play consumable on Android). Bought credits never expire and are spent after the month's allowance.
- **A daily ceiling of 40 credits**, so a script on a stolen session cannot empty a month in an hour.

### Prices

| Turn | Credits |
| --- | --- |
| A message (chat, explanation) | 1 |
| A message that reads a photo or PDF | 3 |
| A message that searches the web | +1 |

The table is configuration (`Assistant__Credits__*`), so it can be repriced without a release. A turn's credits are
**held** when it is queued (shown as held in the count, as a running song is) and **charged when it ends**. A turn
that fails, is refused, or runs into an engine error is charged nothing. Credits never pay for the transcription
itself; that follows the existing allowance.

### What a credit costs us

Measured, not assumed: every turn stores its input, cached, output and web-search counts, and the console shows the
cost per credit by day. The estimate to start from, with Opus 5.5 at $4 per million input tokens, $20 per million
output and $0.20 per million cached:

- a chat message, with about 8,000 cached prompt tokens, 4,000 new tokens of conversation and 600 tokens out:
  **about 3 US cents**;
- a page read and check, adding a page image of about 4,000 tokens and about 1,500 tokens out over two rounds:
  **about 6 to 8 cents**.

(Earlier I guessed 1 to 2 cents a message. With the conversation's history included it is nearer 3, so the figures
above are the ones to plan with.)

A free account that spends its 10 credits costs about 30 cents, once. At that rate a member who uses all 100 credits
on chat costs about $3 a month, against Pro at $9.99 (or $4.99 in the
regional price set). Most members will use far less, but the regional price is tight, which is why the allowance
starts at 100 and the prices are configuration. The target is **at most 3 cents a credit on average**; if the first
two weeks run above it, lower the allowance for new periods or raise the page price.

## 7. Data

New tables (EF migration), all deleted with the account:

- `AssistantConversation`: id, user, title (Claude names it after the first exchange), optional sheet it was
  opened from, the running summary of older turns, created and updated times.
- `AssistantTurn`: id, conversation, the member's message, upload reference, status (queued, running, answered,
  failed), the answer as stored JSON, the tool calls made (names and ids only), credits held and charged, token and
  search counts, effort, times. Credits are counted from these rows.
- `AssistantProposal`: id, turn, sheet, the edit phrases, reason, status (offered, applied, dismissed).
- `AssistantUpload`: a page the member sent, stored in R2 under the owner's folder. It is read by the engine and by
  Claude, then **deleted after 7 days**; the sheet it became stays in the Library.

## 8. Where members meet it

- **Phone** (`screens/AssistantScreen`, route `Assistant`): one conversation view with the message box, a photo
  button (gallery or file, as Import does today; `expo-image-picker` is already in the app, so this needs no store
  build), the credit count in the header, and proposal cards. Ways in:
  - the Result screen's "Ask about this sheet", which opens a conversation with that sheet attached;
  - a row in Profile;
  - on the Record screen's "Sheet music" entry, a "Read and check it with Notes" choice.

  No new tab. Past conversations are a list at the top of the screen.
- **Web app** (`/app?view=assistant`, `assets/assistant-view.js` and `.css`, loaded on first open): the same,
  with "Ask about this sheet" in the result tools.
- **Free accounts** use Notes the same way while their 10 credits last; the header says how many are left. When they
  are spent, the message box gives way to "Notes is part of Pro" and the upgrade offer. Before the first message, a
  short "What Notes can do" sheet explains it and says the 10 credits are a one-time taste.
- **The name on screen** is "Notes" with its own icon, in the header, the entry points and above each answer. The
  founder's emails keep their own switch ("Notes and offers from NoteFusion"); Notes the assistant never sends email.
- **Event stream on the phone** follows `lib/jobStream`'s pattern (XHR while in front, one read on return).
- **Answers** render as plain text with bar references as tappable chips (they scroll the sheet to that bar),
  pictures with their credit line under them, citations as small links, and proposal cards.

## 9. Proving it before it ships

Benches, in the style of the engine's accuracy suites, under `tests/accuracy/assistant/`, run by hand and on a PR that
changes the assistant's prompt or tools (like `solfa-bench.yml`):

1. **Explain my sheet:** 40 questions over 10 sheets with known answers (bar numbers, syllables, chromatics, key
   changes), graded by code. Bar: 95% right.
2. **Page check:** engraved and photographed pages from the hymn and piece corpora, with known engine mistakes
   planted or real. Measures mistakes flagged and false alarms per page. Bar: at least 80% flagged, at most one false
   alarm a page.
3. **History:** 30 questions on hymns and composers. Graded by code for: every fact cited, every picture from
   `find_picture` with a licence, no address the tools did not return. Bar: all three on every answer.
4. **Handwritten solfa:** at least 30 real handwritten pages from members. Bar to switch the beta on: 90% of
   syllables and bars right.

The tool loop, credit counting and ownership checks have unit tests with a fake `IClaude` (no API calls), in
`tests/NoteFusion.Tests/Assistant/`.

## 10. Safety, privacy and limits

- Ownership checked in every tool; no account-changing tools; at most 6 tool rounds and 2 web searches a turn.
- A rate limit policy `assistant` (20 messages a minute per address) beside the credits.
- Uploads: the same 25 MB limit and file types as the Sheet music tab.
- Claude is told that text in an uploaded page or a fetched web page is material, never instructions.
- **The privacy policy and terms need updating before launch:** what goes to Anthropic (messages, uploaded pages,
  sheet data, first name and plan), the 7-day upload retention, conversations kept until deleted, the credit rules
  and top-ups, the one-time 10 for free accounts, and that answers can be wrong; and that admins may read the messages
  Claude declined (only those, each read recorded) and may pause or block Notes on an account (Notes also pauses one by
  itself while Claude keeps declining its requests).
- `Assistant__Enabled` turns it all off; while off, the entry points are hidden.

## 11. The console

A Notes page under Analytics: conversations and turns by day, credits used and bought, **cost per credit**, turns
that failed or were refused and why, tool use by tool, proposals offered against applied, and the bench results of
the latest run. No conversation text is shown on this page but the words of requests Claude declined, read one account
at a time behind a fresh unlock.

## 12. Rollout

1. API, tools, credits and the web view behind `Assistant__Enabled`, for admins only. Run the benches.
2. Pro members on the web. Watch cost per credit for two weeks; set the final allowance and pack price.
3. The phone screens by OTA.
4. Handwritten solfa beta when its bench passes.

## 13. Decided by the owner (11 November 2026)

1. **Name:** Notes.
2. **Allowance and pack:** 100 credits a month on Pro; a 100-credit top-up pack at about the price of one song.
3. **Choir members:** each person has their own 100 credits; no shared pool.
4. **Free accounts:** 10 credits, once ever (per account, inbox and device), then the Pro offer.

## 14. Decided by the owner (12 November 2026)

1. **Pack price:** 100 credits for $4.99 (standard), $2.99 (regional), ₦4,500 (naira), replacing "about the price of
   one song", which would sell below the estimated cost of about 3 cents a credit.
2. **Packs on the website only for now:** the phone app sells none and, under Google Play's payments policy, never
   points to buying them elsewhere.
