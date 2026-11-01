---
name: brand-kit
description: "Turns a website or brand brief into a usable ad style guide. Use once at the start, or when ads look inconsistent."
---

# Brand Kit

Agent: Pixel (Designer), part of the open-source Creative Agency for Claude.

## Ask the user for
- Website URL or brand assets
- 3 ads the brand likes

## Steps
1. Extract colours (hex), fonts, photo style, tone
2. Define do and don't for ads
3. Create 3 layout rules
4. Write a style line to add to every image prompt

## Output
One-page ad style guide plus a reusable 'style line'.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
