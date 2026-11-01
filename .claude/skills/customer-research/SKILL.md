---
name: customer-research
description: "Builds a buyer profile from reviews, comments and sales data. Use when starting a brand, before any brief, or when ads stop resonating."
---

# Customer Research

Agent: Wiz (Strategist), part of the open-source Creative Agency for Claude.

## Ask the user for
- Product, price and who buys today
- 20-200 reviews, comments, DMs or support tickets
- Any survey or sales data

## Steps
1. Group buyers into 2-3 distinct types (not one blended average)
2. For each: situation, desire, frustration, top objections, buying trigger
3. Pull the exact phrases customers use (keep their words)
4. Rank the types by size and how easy they are to reach with ads

## Output
A table per buyer type, a 'Their words' list of 15 exact phrases, and 'Lead with:' one recommendation.

## Rules
- Quote customers exactly. Never improve a quote.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Copywriter.
