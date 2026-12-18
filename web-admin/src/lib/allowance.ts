import type { BadgeTone } from "@/components/Badge";

/**
 * What paid for a transcription (the API's `JobAllowance` codes), in words, with a tone and a line on what it means.
 * Shown on an account's two transcription lists, so a free account's four can be told apart.
 */
const ALLOWANCE: Record<string, { label: string; tone: BadgeTone; hint: string }> = {
  pro: { label: "Pro", tone: "premium", hint: "Made while the account was Pro (a choir seat or a gift too)." },
  whole: { label: "Shown whole", tone: "success", hint: "Shown in full without being paid for one at a time." },
  writtenSong: { label: "Written song", tone: "neutral", hint: "Write a song: paid for by its own allowance." },
  songTrim: { label: "Song's trim", tone: "neutral", hint: "The one Trim that came with a song unlocked with a credit." },
  freeTake: { label: "Month's free take", tone: "blue", hint: "This month's one free take: only its first 30 seconds are shown." },
  freeTakeUnlocked: { label: "Free take, unlocked", tone: "success", hint: "The month's free take, opened in full with a song credit." },
  locked: { label: "Locked", tone: "warning", hint: "Read in full but shows nothing until a song credit opens it. At most 3 a day." },
  unlocked: { label: "Unlocked", tone: "success", hint: "A locked take opened with a song credit." },
  rough: { label: "Rough, free", tone: "neutral", hint: "Read under the accuracy floor: shown whole, free, with no playback or parts." },
  trial: { label: "Trial", tone: "neutral", hint: "Old rules: the one-time trial transcription." },
  bought: { label: "Extra one", tone: "success", hint: "Old rules: paid for with an extra transcription, bought or earned in Practice." },
  weeklyFree: { label: "Weekly free", tone: "neutral", hint: "Old rules: the week's free transcription." },
  linkPreview: { label: "Link preview", tone: "neutral", hint: "Old rules: the one free song link preview." },
  lowAccuracy: { label: "Free, low accuracy", tone: "neutral", hint: "Old rules: came out under the accuracy floor, so it cost nothing." },
  notCounted: { label: "Not counted", tone: "neutral", hint: "Failed, lost or answered with the store's preview: nothing was spent." },
};

export function allowanceOf(code: string | null | undefined) {
  if (!code) return null;
  return ALLOWANCE[code] ?? { label: code, tone: "neutral" as BadgeTone, hint: "" };
}
