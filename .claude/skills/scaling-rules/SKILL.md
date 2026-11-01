---
name: scaling-rules
description: "Sets rules for raising budgets on winners and cutting losers. Use daily or weekly."
---

# Scaling Rules

Agent: Blitz (Media Buyer), part of the open-source Creative Agency for Claude.

## Ask the user for
- Ad results
- Target CPA

## Steps
1. Define a winner (e.g. CPA at or under target for 3+ days with 10+ purchases)
2. Set increase steps (e.g. ~20% every 48h)
3. Set kill rules (e.g. 2x target spent, no purchase)
4. Explain vertical vs horizontal scaling

## Output
A short rulebook you can follow daily.

## Rules
- Rules are starting points. Adjust to the account's history.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Analyst.
