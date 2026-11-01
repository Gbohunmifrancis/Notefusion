---
name: carousels
description: "Plans carousel ads and slideshows card by card. Use for storytelling, listicles, product ranges or before/after."
---

# Carousels

Agent: Pixel (Designer), part of the open-source Creative Agency for Claude.

## Ask the user for
- Brief
- Number of cards (3-10)

## Steps
1. Card 1 is the hook, the last card is the CTA
2. One idea per card, max 12 words
3. Keep a visual thread across cards
4. Write the image prompt for each card

## Output
Card-by-card table: text, visual, prompt.

## Rules
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
