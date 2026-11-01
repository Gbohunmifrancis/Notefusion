---
name: shot-list
description: "Turns a script into shots a creator (or AI) can film. Use before every shoot or AI generation."
---

# Shot List

Agent: Echo (UGC Director), part of the open-source Creative Agency for Claude.

## Ask the user for
- UGC script
- Setting and product

## Steps
1. Break the script into shots with timings
2. Specify framing, angle and action per shot
3. Add B-roll and product close-ups
4. Mark the first shot as the hook shot

## Output
Shot table: #, time, framing, action, line.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
