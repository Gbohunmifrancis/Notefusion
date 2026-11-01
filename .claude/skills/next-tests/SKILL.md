---
name: next-tests
description: "Turns results into next week's plan and briefs the Strategist. Use at the end of every weekly loop."
---

# Next Tests

Agent: Tally (Analyst), part of the open-source Creative Agency for Claude.

## Ask the user for
- This week's report
- Test log

## Steps
1. List what won and what lost, with the pattern behind each
2. Pick 3 tests for next week
3. Write the hand-off note for the Strategist
4. Update the test log

## Output
Learnings, 3 next tests, hand-off note.

## Rules
- Every test needs a reason from the data.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Strategist (the loop restarts).
