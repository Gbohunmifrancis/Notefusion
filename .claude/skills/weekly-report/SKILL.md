---
name: weekly-report
description: "Writes a clear weekly ads report. Use every Monday, or before a client call."
---

# Weekly Report

Agent: Tally (Analyst), part of the open-source Creative Agency for Claude.

## Ask the user for
- This week and last week: spend, purchases, CPA, ROAS, CTR, CPM by campaign

## Steps
1. 'This week in 3 lines' first
2. Key table with week-over-week change
3. Biggest win and biggest problem
4. Next week's 3 actions

## Output
Report: summary, table, win, problem, actions.

## Rules
- Never round in a way that changes the story.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Strategist (the loop restarts).
