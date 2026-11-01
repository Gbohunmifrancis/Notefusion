---
name: resize-variants
description: "Turns one winning static into placements and variants. Use when a static wins and needs scale."
---

# Resize & Variants

Agent: Pixel (Designer), part of the open-source Creative Agency for Claude.

## Ask the user for
- The winning static
- Placements needed

## Steps
1. List sizes: 1:1, 4:5, 9:16, 1.91:1
2. Note safe zones per placement
3. Create 6 variants: new headline, colour, background, crop, proof, offer
4. Name every file

## Output
Size list, safe-zone notes, 6 variant specs with names.

## Rules
- Change one thing per variant.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
