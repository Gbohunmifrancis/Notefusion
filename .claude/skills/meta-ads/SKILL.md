---
name: meta-ads
description: Runs NoteFusion's own Meta (Facebook and Instagram) ads through tools/ads/meta_ads.py and the "Meta ads" workflow - the account's status and numbers (spend, CTR, CPM, sign-ups and their cost, purchases, ROAS from the Conversions API), checking and launching a plan from ads/*.toml (always created paused), and the moves that change spend (switch on or off, budget), each only with the owner's written OK. Use when the talk is about NoteFusion's Meta or Facebook/Instagram ads, their numbers, a new campaign, or turning ads on, off, up or down.
---

# NoteFusion · Meta ads

The agent reads, works out and proposes; the owner says yes. One tool: `tools/ads/meta_ads.py`, run by the **Meta ads**
workflow (`.github/workflows/meta-ads.yml`; the token is the `META_ADS_TOKEN` secret and never leaves GitHub). Dispatch it
with the GitHub tools (`actions_run_trigger`, workflow `meta-ads.yml`, ref `main`) and read the run's log.

## The golden rule

**No dollar moves without the owner's written OK, for that action, that day.**

- On your own: `status`, `numbers`, `check-plan`.
- Only with a written OK in this chat: `launch-paused`, `activate`, `pause`, `budget`. Even a pause moves where money goes.
  Put the owner's own words, who and when, in the workflow's `approved` input; the tool refuses without it and prints it.
- Brakes that stay on whatever is said: everything is created paused; a raise is at most +20% at a time; the account's
  active daily total stays under `META_ADS_MAX_DAILY_USD` (default $20); the ad account's own spending limit in Ads Manager
  is the last word (ask the owner to set one before the first launch).

## What NoteFusion's ads are for

- Sign-ups on the website (the Conversions API's `CompleteRegistration`), then purchases (`Purchase`, Pro or one song) once
  there are enough sign-ups to learn from. Never app installs: phones from the Play Store send Meta nothing.
- Every ad links to a page on notefusion.studio: the converter tools (`/tools/hum-to-sheet-music`,
  `/tools/tonic-solfa-converter`, `/tools/youtube-to-sheet-music`, `/tools/sheet-music-to-tonic-solfa`,
  `/tools/tonic-solfa-of-worship-songs`) or `/app`. The tool adds `utm_source=facebook&utm_medium=paid_social` and the
  campaign and ad names, so the console's Traffic page shows the visits too.
- The one exception is click-to-WhatsApp (`ads/whatsapp-01.toml`: `destination = "whatsapp"` and a `[whatsapp]` table
  with the number, the message typed in and the greeting): the button opens a chat with the WhatsApp bot, the ad sets
  optimise for conversations started (`OUTCOME_ENGAGEMENT`, no dataset, no link), and `numbers` shows "WhatsApp chats"
  and their cost. Meta refuses it until the Facebook Page is linked to that WhatsApp number. Its words say only what the
  bot does (`WhatsAppReplies.cs`): a photo of sheet music needs an account and every carol but Silent Night is Pro's.
- Prices differ by region (naira in Nigeria, the regional dollar set across Africa and South Asia, the standard set
  elsewhere): read `CLAUDE.md` "Billing" before writing an ad that names a price, and never promise one an ad set's
  countries won't see.

## Making a launch

1. Plan with the media-buyer skills (`campaign-setup`, `audience-builder`, `budget-planner`, `testing-plan`) and write
   the words with `ad-creative`, `primary-text`, `headlines`, `hook-writer`; everything reads `docs/marketing/brand-brief.md`.
2. Creatives: the promo videos the site already makes every two hours (console › Content & mail › Social, the Ready posts;
   their files are on R2), or a kinetic film. Put the MP4's https address in `video_url`.
3. Copy `ads/launch-01.toml`, fill it in, `check-plan` it, show the owner the plan and its daily total, and only on their
   OK run `launch-paused`. Show the ids it printed; on a second OK, `activate` the campaign, its ad sets and its ads.

## Running it

- **Daily:** `numbers --days 1` and `--days 7` at the ad level. Turn off (proposal + OK) an ad with spend over 2x the
  target cost per sign-up and no sign-up; propose raising a winner by at most 20%. One proposal at a time.
- **Weekly:** `weekly-report`, `creative-fatigue` (frequency over 3, CTR falling) and `next-tests`.
- **Wrong numbers:** sign-ups in the console (Activity) but none in Meta means the Conversions API is off or failing:
  System Health's `MetaConversions` heartbeat, and the `MetaConversion` rows' `Error`.

## Setup the owner does once

`META_ADS_TOKEN` (secret: a system user's token with `ads_management`, its ad account and Page assigned),
`META_AD_ACCOUNT_ID`, `META_PAGE_ID`, optionally `META_IG_ACTOR_ID` (the Instagram account the ads run as), and
`META_ADS_MAX_DAILY_USD`. The Conversions API's own setup is in `docs/DEPLOYMENT.md` §3.5 (`META_DATASET_ID`, `META_CAPI_TOKEN`).
Never ask for a token in chat.
