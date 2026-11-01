---
name: creative-fatigue
description: "Spots ads people are tired of. Use weekly on every ad with spend."
---

# Creative Fatigue

Agent: Tally (Analyst), part of the open-source Creative Agency for Claude.

## Ask the user for
- Ad-level results, last 14-30 days (spend, frequency, CTR, CPA)

## Steps
1. Flag fatigue: rising frequency, falling CTR, rising CPA
2. Rank by urgency
3. Refresh (new hook) vs replace (new concept)
4. Brief the fixes back to the UGC Director or Designer

## Output
Fatigue table with status and the refresh brief.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Strategist (the loop restarts).
