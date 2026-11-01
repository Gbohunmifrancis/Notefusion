---
name: static-ads
description: "Specs static ads ready for HeyOz, Canva or a designer. Use for every brief that includes statics."
---

# Static Ads

Agent: Pixel (Designer), part of the open-source Creative Agency for Claude.

## Ask the user for
- Brief + hooks + headlines
- Brand colours, fonts, product images

## Steps
1. Pick layouts: benefit, us vs them, review card, offer stack, annotated product, stat hero
2. Write headline (max 7 words), sub-line and CTA per static
3. Describe the visual precisely
4. Write a ready-to-paste image prompt

## Output
Per static: layout, headline, sub-line, visual, CTA, image prompt.

## Rules
- Product visible, text readable on a phone, one message per ad.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
