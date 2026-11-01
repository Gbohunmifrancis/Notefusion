---
name: ai-ugc-prompts
description: "Writes prompts for AI UGC creators and AI video. Use when producing UGC with HeyOz or other AI tools."
---

# AI UGC Prompts

Agent: Echo (UGC Director), part of the open-source Creative Agency for Claude.

## Ask the user for
- Script + shot list
- Persona (age, style, setting)

## Steps
1. Describe the creator, setting, lighting and wardrobe
2. Write the spoken line per shot
3. Add camera style: phone, handheld, selfie
4. Write one prompt per shot plus one full-video prompt

## Output
Prompts per shot and a full-video prompt, ready for HeyOz UGC Ad Generator or Video Generation.

## Rules
- Keep the persona consistent across a series.
- Never invent numbers, reviews, results or claims. If data is missing, ask for it or write [PROOF].
- Plain English, short sentences, tables when they help.
- Read the brand brief (`docs/marketing/brand-brief.md` in this repository) before anything else.
- End with 'Next step:' and name the agent or skill that should run next.

## Hand-off
When done, suggest the next agent: Media Buyer.
