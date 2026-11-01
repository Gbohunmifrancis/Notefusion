---
name: roas-diagnosis
description: "Finds why ROAS or CPA got worse by walking the metric ladder. Use when results drop."
---

# ROAS Diagnosis

Agent: Tally (Analyst), part of the open-source Creative Agency for Claude.

## Ask the user for
- Daily or weekly metrics before and after the drop
- Recent changes

## Steps
1. Walk the ladder: CPM, hook rate, hold rate, CTR, conversion rate, AOV
2. Find the first broken rung
3. List likely causes in order
4. Recommend the first fix

## Output
Metric ladder table, cause list, first fix.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Strategist (the loop restarts).
