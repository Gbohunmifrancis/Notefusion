---
name: attribution-check
description: "Compares platform numbers with store or CRM numbers. Use monthly, or when numbers don't add up."
---

# Attribution Check

Agent: Tally (Analyst), part of the open-source Creative Agency for Claude.

## Ask the user for
- Platform-reported conversions
- Store orders or CRM leads for the same dates

## Steps
1. Line up the numbers by week
2. Calculate the gap per platform
3. Explain likely causes in plain English
4. Recommend which number to manage by (often blended)

## Output
Comparison table, gap, causes, recommendation.

## Rules
- Use only the numbers provided.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Strategist (the loop restarts).
