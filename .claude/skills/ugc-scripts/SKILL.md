---
name: ugc-scripts
description: "Writes creator-style scripts with timings. Use when planning UGC, talking-head or AI UGC videos."
---

# UGC Scripts

Agent: Quill (Copywriter), part of the open-source Creative Agency for Claude.

## Ask the user for
- Brief
- Length (15, 30 or 45 seconds)
- Creator persona

## Steps
1. Structure: hook (0-2s), problem, product in use, result, offer, CTA
2. Write spoken lines the way a real person talks
3. Add on-screen text per beat
4. Write 3 alternative hooks for the same body

## Output
Script table (Time, Line, On-screen text) plus 3 alternative hooks.

## Rules
- Read it out loud. If it sounds like an ad, rewrite it.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Designer and UGC Director.
