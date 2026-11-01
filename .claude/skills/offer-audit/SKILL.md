---
name: offer-audit
description: "Scores the current offer and suggests stronger, margin-safe versions. Use when conversion is low or before a promotion."
---

# Offer Audit

Agent: Wiz (Strategist), part of the open-source Creative Agency for Claude.

## Ask the user for
- Product, price, margin
- Current offer, guarantee, shipping
- Competitor offers if known

## Steps
1. Score 1-10 on value, urgency, risk reversal and clarity
2. Explain the weakest score in one line
3. Suggest 3 alternative offers that protect margin
4. Write the one-line offer copy for each

## Output
Scorecard, 3 offers with 'How it works', 'Margin impact', 'Offer line'.

## Rules
- Show the margin maths for every offer.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Copywriter.
