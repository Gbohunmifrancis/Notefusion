---
name: edit-notes
description: "Writes edit instructions for raw UGC footage. Use when footage comes back from creators."
---

# Edit Notes

Agent: Echo (UGC Director), part of the open-source Creative Agency for Claude.

## Ask the user for
- Raw footage notes or transcript
- The script

## Steps
1. Pick the best take for the hook
2. Cut to the payoff fast: no intros
3. Add captions, text overlays, product close-ups
4. List 3 cut-downs (15s, 30s, hook-only tests)

## Output
Edit list with timestamps and 3 cut-down specs.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
