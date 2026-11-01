# Project skills

Claude Code loads every `SKILL.md` here for sessions in this repository. The creative and ads skills read
`docs/marketing/brand-brief.md` first.

| Skills | From | Notes |
|---|---|---|
| `bachs` | Bachs | Payment integrations. |
| `scenario-kinetic-film` | Scenario (scenario-labs), "Kinetic launch films in code" | Kinetic-type films rendered from code. Needs Node + Playwright, ffmpeg, Python numpy/opencv; music, sound and pictures through the Scenario MCP (a paid service: dry-run prices first). Fonts under `engine/fonts` are SIL OFL 1.1 (licence files beside them). Renders 16:9; a 9:16 cut for TikTok/Reels needs its own layout. |
| `customer-research`, `competitor-scan`, `angle-finder`, `offer-audit`, `creative-brief` (strategist); `hook-writer`, `primary-text`, `headlines`, `ugc-scripts`, `landing-copy` (copywriter); `static-ads`, `carousels`, `brand-kit`, `resize-variants`, `thumbnails` (designer); `creator-brief`, `shot-list`, `hook-variations`, `ai-ugc-prompts`, `edit-notes` (UGC director); `campaign-setup`, `audience-builder`, `budget-planner`, `testing-plan`, `scaling-rules` (media buyer); `weekly-report`, `roas-diagnosis`, `creative-fatigue`, `attribution-check`, `next-tests` (analyst) | "The Creative Agency for Claude" (open source: "Free to use, change and share") | One folder per skill, flattened from its `agents/<role>/<skill>`; the brand-brief line points at `docs/marketing/brand-brief.md`. A few name a third-party tool (HeyOz) for making ads; that is their suggestion, not a dependency. |
| `ad-creative` | coreyhaines31/marketingskills (MIT), via the meta-ads bundle | Ad copy at scale for any platform. |
| `competitive-ads-extractor` | the meta-ads bundle | Reads competitors' ads from the ad libraries. |

The meta-ads bundle's account workflow (`ads-meta` and its `ads.py`, which creates and spends on Meta ads) comes in
separately, reworked for NoteFusion: app installs and sign-ups in the account's own currency, every spend behind a
written OK, leads and logs kept out of git.
