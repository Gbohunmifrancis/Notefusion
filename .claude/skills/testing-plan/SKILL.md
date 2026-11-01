---
name: testing-plan
description: "Plans which creatives to test, in what order. Use with every new batch from the Designer and UGC Director."
---

# Testing Plan

Agent: Blitz (Media Buyer), part of the open-source Creative Agency for Claude.

## Ask the user for
- New ads
- Budget for testing

## Steps
1. One variable per test (angle, hook, format, offer)
2. Set the success rule before launch
3. Decide spend per ad before judging
4. Lay out the week

## Output
Test table: test, variable, ads, success rule, budget, judge date.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Analyst.
