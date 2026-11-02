# The X build journal

NoteFusion posts its building journey on X by itself, three times a week: one short, first-person post
from Francis about something that shipped, with a real screenshot of the product. It is a GitHub Actions
workflow, not part of the API, so it cannot touch the live product, its database or its users.

```
.github/workflows/x-build-journal.yml   the schedule, the on/off switch, the state branch
tools/social/
  run.mjs              one run: story → screenshot → words → post (or dry run)
  backlog.json         evergreen founder-journey angles, used in order when nothing new shipped
  voice.md             the style rules and example posts Gemini is given; edit it to change the tone
  fixtures/            demo data for the screenshots (Old Hundredth with its four parts)
  lib/stories.mjs      what to post about (merged PRs via the GitHub API, or local git for testing)
  lib/scenes.mjs       the screens a post can show, and which one a story gets
  lib/shoot.mjs        serves web-site/, drives Chromium against a mocked API, frames the screenshot
  lib/compose.mjs      Gemini draft → checks → one revision → template fallback
  lib/validate.mjs     the checks every post passes (length as X counts it, hashtags, hype, leaks, numbers)
  lib/x-api.mjs        media upload, alt text and the post, X API v2 with OAuth 1.0a (lib/oauth1.mjs)
```

## What a run does

1. **Picks one story.** The newest pull request merged into the default branch in the last 14 days that
   has not been posted. Ops-only PRs are skipped (CI, deploys, dependency bumps, refactors, admin-only
   work: matched on the title; put `[skip social]` in a PR's title or body to skip it by hand). Hymn-library
   import batches (`CCEH: …`) are folded into one "the library grew" post at most every 14 days. When nothing
   new shipped, the next unused item from `backlog.json`. When that is used up too, the run posts nothing.
2. **Takes a screenshot.** Builds the site (`node tools/blog/build.mjs`), serves `web-site/` on
   127.0.0.1 and opens the screen that fits the story in headless Chromium at phone size (390×844 at 2×;
   desktop only for a story about a desktop surface) against a **mocked API** that serves committed demo
   data: Amazing Grace from its own hymn page and Old Hundredth with its four parts. The account is
   "NoteFusion Demo"; nothing comes from production. Ads, analytics and Google sign-in are blocked. The
   shot is framed on the page's own background at 1080×1350 (4:5, which X shows uncropped), PNG, well under
   5 MB. The admin console is never a scene. Scenes: home, hymns-index, hymn-page, identify (the hymn finder's
   "This sounds like Amazing Grace"), app-staff, app-solfa, app-parts, practice (Learn my part),
   hymnbook ("Use the hymnbook version?"), shared-sheet.
3. **Writes the post** with Gemini (`GEMINI_MODEL`, default `gemini-3.8-flash` like the API's blog; a
   rate limit or server error is retried, then `gemini-flash-latest`) in the voice of `voice.md`, from the
   PR's title and description (or the backlog item's facts). Every draft is checked in code: at most 260
   characters as X counts them (a link is 23, an emoji 2), 0–2 hashtags, at most one emoji and one em dash,
   no mentions, no hype words, no email/IP/hostnames/config keys/tokens, no link unless links are allowed,
   and **no number the story does not state**. A failing draft gets one revision with the reasons; if it
   still fails, or Gemini is not set up, a plain template from the PR title (or the backlog item's
   `fallback`) is used. If even that fails the checks, nothing is posted.
4. **Posts it** (only when switched on): uploads the image to `POST /2/media/upload`, sets its alt text
   (`POST /2/media/metadata`, describing the screen), then `POST /2/tweets` with the media id, all signed with
   OAuth 1.0a user context. The post is never retried: if X does not answer, the story is recorded as
   possibly posted and the run fails so you can check the account. A rate limit ends the run quietly and the
   story waits for the next run; a duplicate is recorded and skipped.
5. **Remembers it** in `x-history.json` on the orphan branch **`x-journal-state`** (date, story, PRs, post
   id, text, status). Never on `main`, which would deploy. Every run, posted or not, also keeps
   `post.json` and the screenshot as a workflow artifact for 30 days.

## Schedule

Monday, Wednesday and Friday at **16:07 UTC (17:07 in Lagos)**, the one `cron:` line at the top of the
workflow: `"7 16 * * 1,3,5"`. To post daily on weekdays: `"7 16 * * 1-5"`; twice a week: `"7 16 * * 2,4"`.
GitHub runs schedules only from the default branch's copy of the workflow and may start them a few
minutes late. Off-minute times (`7`, not `0`) dodge the top-of-the-hour queue.

## Turning it on

1. **Create the X app** at [developer.x.com](https://developer.x.com), signed in **as the @NoteFusion
   account** (the access token you generate belongs to whoever is signed in, and that is who posts).
   - Create a project and an app.
   - In the app's **User authentication settings**: App permissions **Read and write**; type of app **Web
     App, Automated App or Bot**; callback URL and website `https://notefusion.studio` (required by the form,
     not used).
   - In **Keys and tokens**: copy the **API Key and Secret** (consumer keys), then generate the **Access
     Token and Secret**. Generate the access token *after* setting Read and write; one made before stays
     read-only (regenerate it if posting fails with a 403 about permissions).
2. **Pay for the API.** As of 2026 X sells API access pay-per-use from credits bought in the Developer
   Console; per X's pricing page (docs.x.com/x-api/getting-started/pricing) creating a post costs $0.015,
   and **$0.20 when the post contains a URL**, so the journal leaves links out unless you set
   `X_INCLUDE_LINKS=true`. At three posts a week that is about $0.20 a month without links (alt text may add
   a little). The free tier was closed to new developers in February 2026, and the old Basic/Pro
   subscriptions to new sign-ups; if this account still has one, it works the same. Set a spending limit in
   the console. Rate limits are far above this: `POST /2/tweets` allows 100 requests per 15 minutes per user,
   media upload 500. Check the console for current prices before buying.
3. **Add the repository secrets** (Settings → Secrets and variables → Actions → Secrets):
   `X_API_KEY`, `X_API_SECRET`, `X_ACCESS_TOKEN`, `X_ACCESS_TOKEN_SECRET`, and `GEMINI_API_KEY` (the same
   Google AI Studio key the API's blog uses; optional, without it the plain template is posted).
4. **Dry-run it:** Actions → **X build journal** → Run workflow, with **dry_run** ticked. Open the run's
   summary for the post, and download the `x-journal-<run>` artifact for `post.json` and `shot.png`.
5. **Switch it on:** Settings → Secrets and variables → Actions → Variables → `X_POSTING_ENABLED` = `true`.
   The next scheduled run posts. To post right away: Run workflow with **dry_run** unticked.

Optional variables: `GEMINI_MODEL` (another Gemini model id), `X_INCLUDE_LINKS` (`true` allows one
notefusion.studio link at the end of a post when it helps; each such post costs $0.20).

## Steering it

- **Write about something specific now:** Run workflow with **topic** set to a backlog id
  (`learn-my-part`), a PR (`#105`), or free text ("Why I started with hymns"). Free text is the only fact
  the writer gets, so keep it factual.
- **Add angles:** append to `tools/social/backlog.json` (id, title, angle, facts, scene, optional link,
  and a `fallback` post that must pass the checks: `npm test` in `tools/social` checks every one).
- **Change the tone:** edit `tools/social/voice.md`.
- **Skip a PR:** `[skip social]` in its title or body. **Post one again / unskip:** remove its entry
  from `x-history.json` on the `x-journal-state` branch.

## Stopping it

Set `X_POSTING_ENABLED` to anything but `true` (runs carry on as dry runs, posting nothing), or disable the
workflow (Actions → X build journal → ⋯ → Disable workflow). Revoking the access token in the X console
stops it at the source.

## Running it locally

```bash
cd tools/social && npm ci && npm test              # 59 tests, no network, no browser
npx playwright-core install chromium               # once, or set PW_CHROMIUM_PATH to a Chromium
node tools/blog/build.mjs                          # from the repo root
node tools/social/run.mjs --local-git HEAD         # dry run from local merge commits → tools/social/out/
node tools/social/run.mjs --local-git --topic hum-to-find-a-hymn --scene identify
```

A local run without `GITHUB_TOKEN` reads PRs from `git log --merges` (title only, no description). Without
`GEMINI_API_KEY` it uses the template. It never posts without `--post`, `--history` and all four X secrets.
Behind an HTTPS proxy the browser cannot use (some sandboxes), run Node with `NODE_USE_ENV_PROXY=1`: the
fonts and the staff engraver are then fetched by Node.

## Promo videos

`.github/workflows/social-video.yml` makes one short vertical video for TikTok and Instagram Reels on demand,
everything on the team's Anthropic key. **Actions › Social video › Run workflow**, type the idea (or leave it blank),
pick dark or light, and wait about five minutes. The run's summary shows the plan and the caption; its artifact holds
`video.mp4` (1080×1920, 30 fps, H.264 + AAC, 15–35 s), `poster.jpg` and `post.json`. Upload the video on the console's
Social page and paste the caption, or tick **send_to_tiktok** to have it sent as below.

**Twelve a day: five to TikTok, the rest Ready.** The API starts the workflow itself once in every two-hour window
from midnight UTC (`SocialVideoWorker` + `SocialVideoScheduler`, a look every minute, `workflow_dispatch` through
`GitHub__Token`, the token the blog's site rebuilds use, with Actions read and write). GitHub's own schedule was tried
first and skipped most runs (three of eight overnight), so the workflow has no `cron:` any more. Before starting one the
API asks GitHub whether a run of the workflow was already created in that window (a restart, a second API or a run by
hand), so a window never gets two; a failure is tried again ten minutes on. `Social__VideoEveryHours` (the optional
variable `SOCIAL_VIDEO_EVERY_HOURS`) sets the window, 2 by default, 3 for eight a day, 0 to stop; it is also off without
`Social__AutomationKey` or `GitHub__Token`, and the API's log says so once at startup. Each run gets its own mix from
`tools/social/video/angles.mjs`, every part turning on its own step so the same hour is different tomorrow: an angle
(one for each of the 22 takes, so a day's twelve open on twelve different features, and the plan is refused unless its
first beat is that take and, past a core opening, it uses at most one of the hum, hymnbook, staff, solfa and parts
takes), a format (twelve: POV, a quiz, a how-to, before and after, a challenge, a list…), a tune for the piano when the
takes show none (eleven hymns from their own pages), the captions' look (white, blue or near-black boxes) and the app's
dark or light theme; it also reads the newest posts' captions (`GET /api/social/automation/recent`,
the last 30) and gives them to Claude, so no two videos open on the same hook. Then it films the video and hands it, with
its caption, to `POST /api/social/automation/videos`:

- While TikTok can take another (TikTok allows "at most 5 pending shares within any 24-hour period", and refuses a
  sixth as spam risk; `SocialAutomation.TikTokDraftsPerDay`, counting every TikTok post made here in 24 hours), it becomes a
  post marked **Automatic** that the scheduler sends to NoteFusion's TikTok. With `SOCIAL_TIKTOK_DIRECT_POST` true it is
  **posted outright** (public once TikTok has audited the app; until then TikTok refuses a public account's direct post,
  and the video goes to the inbox as a draft instead). Otherwise it is a **draft** in the TikTok inbox: nothing is public
  until someone opens TikTok, adds a sound if they like, and posts it. A draft is asked after every hour; once TikTok
  says it was posted it shows as posted, with its link.
- Past that, it waits on the Social page as **Ready for you**: watch it (the thumbnail opens it), then **Post to TikTok**
  (a draft), **Post to Instagram** (a Reel, public at once) or **Dismiss** (deleted). Posting one asks for the passkey or
  password, like scheduling. A post's files go 3 hours after every platform confirms it posted; anything else (a Ready
  video nobody posts, a failed copy, a draft never posted) goes 30 days on.

- That door has one credential, the `X-Social-Automation-Key` header, the secret `SOCIAL_AUTOMATION_KEY`, which the
  deploy also gives the API as `Social__AutomationKey`. Unset (or under 32 characters) the door answers 404 and the
  scheduled runs stop before spending anything. To make one in Windows PowerShell:
  `$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); -join ($b | % { $_.ToString('x2') })`,
  pasted as the repository secret `SOCIAL_AUTOMATION_KEY` (then redeploy so the API has it too).
- It never posts to Instagram by itself (its API has no drafts); on TikTok it posts publicly only with
  `Social__TikTokDirectPost` on and the app audited, else makes a draft. At most 16 automatic videos in any 24
  hours (`SocialAutomation.DailyCap`), made on behalf of the admin who connected TikTok. No audit-log row (no admin
  acted); the post itself says Automatic. Sending or dismissing a Ready video is in the audit log.
- To stop it: set the variable `SOCIAL_VIDEO_EVERY_HOURS` to 0 and redeploy, disable the workflow (Actions › Social video ›
  ⋯ › Disable workflow), or delete the secret.
- Cost: twelve plans a day, about 3 US cents each on the Anthropic key (about $11 a month), and about 5 minutes of GitHub
  Actions per video (about 1,800 minutes a month on top of CI and deploys, so a private repository may pass its plan's
  free minutes; the rest are billed per minute). Fewer a day: `SOCIAL_VIDEO_EVERY_HOURS` 3 for eight, 4 for six.

```
tools/social/video/
  make.mjs           one video: plan → film every take → end card → soundtrack → MP4, poster, post.json
  plan.mjs           Claude's plan (ANTHROPIC_API_KEY, Messages API, a JSON schema), checked in code, asked again once
  video-writer.md    the planner's rules; the brand brief (docs/marketing/brand-brief.md) follows it
  takes.mjs          the screens a video can show, each a script of taps and scrolls on the real site
  director.mjs       films a take frame by frame at 1080×1920: captions and the finger's ring drawn in the page
  studio.mjs         the browser: the built site, a 9:16 phone, the demo API (lib/shoot.mjs), a fake microphone
  soundtrack.mjs     a hymn on the site's own piano (Salamander Grand, CC BY 3.0, credited on the end card)
  endcard.mjs        the last 2.5 s: the mark, Claude's line, notefusion.studio
```

**What it looks like.** A creator's own screen recording: the NoteFusion app on a phone being used — a hum into the
recorder (its clock and level moving), "Transcribing your recording…", the sheet back with "Use the hymnbook
version?", the solfa, the four parts full screen, Learn my part, the hymn finder, the hymn library, the Practice tab and
its four arcade games played (Which note?, Note race, Name that hymn, Which scale?), the Piano tab's falling notes and
Play along tapped key by key, Slow & loop, Transpose, Fix a note typed in words, a song link pasted, a photo of a printed
page read, the Library searched — with a finger's ring on every tap, big caption boxes as people type on their own
videos, a hymn on the piano under it, and the end card. No person appears and nothing is spoken: no Anthropic model makes photoreal people or voices, so the captions
carry the message. Hard cuts between takes, as such videos are cut.

**What Claude decides** (`plan.mjs`, effort `ANTHROPIC_EFFORT`, model `ANTHROPIC_MODEL`): 2–5 takes from
`takes.mjs` by id, in order, each with its seconds (at least the take's minimum) and its caption (the first is the
hook, ≤ 7 words; the rest ≤ 9), the end card's line (≤ 6), which tune the piano plays, and the post's caption,
5–10 hashtags, alt text and notes. The whole video runs 15–35 s. Every plan is checked in code (takes, timings,
lengths, the brief's banned words, one emoji at most); a plan that fails is sent back once with the reasons, and a
second failure ends the run with them. Claude only picks takes and writes words: nothing it writes is run. One plan is
one call (two at most), a few US cents.

**Facts.** The demo data is the screenshots' (Amazing Grace from its hymn page, Old Hundredth with its parts, the
account "NoteFusion Demo"), plus `fixtures/practice.json`: a Playful singer's progress, next drill and an arcade stage of
each game, written by the API's own practice handlers over a seeded test database (regenerate it the same way when the
practice screens' DTOs change). A song link's details name no real video or channel, and a photo sent is the worker's
own engraved check page (`server/app/data/sheet_check/amazing-grace.png`); nothing comes from production, and the admin console is never filmed. Claude's words
follow the brand brief's "Proof we can use" and "Claims we must NOT make"; read `notes` and the captions before
posting all the same.

**Adding a take**: a new entry in `TAKES` (`about` is what Claude is told it shows, `min` its shortest length, `tune`
the tune it shows or null, `run` the script, using the director's `hold`, `scroll`, `tap`, `tapAt`, `type`, `live` and
the page) and its angle in `ANGLES` (a test holds one angle per take). Film it alone first:

```bash
node tools/blog/build.mjs
npm ci --prefix tools/social
echo '{"beats":[{"take":"solfa","seconds":6,"caption":"Test"},{"take":"parts","seconds":7,"caption":"Test"}],
  "endLine":"Hum it. Read it.","soundtrack":"amazing-grace","caption":"Test","hashtags":["a","b","c","d","e"],
  "altText":"Test","notes":""}' > /tmp/plan.json
node tools/social/video/make.mjs --plan-file /tmp/plan.json --out /tmp/video --keep-frames
```

`--plan-file` skips Claude; without it `ANTHROPIC_API_KEY` must be set. Rendering needs ffmpeg on the PATH.
