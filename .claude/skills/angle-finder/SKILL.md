---
name: angle-finder
description: "Finds new reasons to buy the same product. Use when ads plateau, when only one message has been tested, or before a new batch."
---

# Angle Finder

Agent: Wiz (Strategist), part of the open-source Creative Agency for Claude.

## Ask the user for
- Product + buyer profile
- Angles already tested and how they did

## Steps
1. List 12 angles: problem, outcome, identity, proof, authority, us vs them, objection, value, mechanism, founder, convenience, sensory
2. Mark which are untested
3. Score each for this buyer (fit, proof available, ease to show)
4. Pick the top 3 and say why

## Output
Angle table with scores, then 'Test these 3 first'.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Copywriter.
