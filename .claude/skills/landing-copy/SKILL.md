---
name: landing-copy
description: "Writes or fixes the landing page so it matches the ad. Use when CTR is good but conversion is low."
---

# Landing Copy

Agent: Quill (Copywriter), part of the open-source Creative Agency for Claude.

## Ask the user for
- The ad (copy + creative)
- Current landing page text or screenshot

## Steps
1. Check message match: does the page continue the ad's promise?
2. Rewrite headline, sub-headline and first screen
3. Add proof and objection answers near the button
4. List 5 quick fixes by impact

## Output
New above-the-fold copy, proof block, objection block, fix list.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Designer and UGC Director.
