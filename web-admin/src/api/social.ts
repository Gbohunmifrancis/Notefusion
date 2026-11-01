/**
 * The Social page: NoteFusion's own Instagram and TikTok accounts and the posts scheduled to them. The types mirror
 * the C# `SocialOverviewDto` and friends behind `/api/admin/social` (camelCase). Change both together.
 *
 * Connecting, disconnecting, scheduling and retrying are confirmed with the admin's passkey or password
 * (`[FreshPhoneUnlock]`); every change goes in the audit log.
 */

import { request } from "@/api/client";

export type SocialPlatform = "Instagram" | "TikTok";

/** `Pending` waits for its time; `Processing` the platform is taking the media in; `InInbox` a TikTok draft to finish. */
export type SocialTargetStatus = "Pending" | "Processing" | "InInbox" | "Published" | "Failed" | "Cancelled";

export interface SocialConnection {
  platform: SocialPlatform;
  /** The platform's app keys are on the server. */
  ready: boolean;
  connected: boolean;
  handle: string | null;
  connectedAtUtc: string | null;
  accessExpiresAtUtc: string | null;
  /** Why the last token refresh failed. */
  lastError: string | null;
  /** TikTok only: `inbox` (drafts to finish in the app) or `direct`. */
  mode: "inbox" | "direct" | null;
}

export interface SocialMedia {
  key: string;
  url: string;
  kind: "image" | "video";
  contentType: string;
  bytes: number;
}

export interface SocialTarget {
  platform: SocialPlatform;
  status: SocialTargetStatus;
  permalink: string | null;
  error: string | null;
  doneAtUtc: string | null;
}

export interface SocialPost {
  id: string;
  caption: string;
  media: SocialMedia[];
  scheduledAtUtc: string;
  createdAtUtc: string;
  cancelledAtUtc: string | null;
  targets: SocialTarget[];
  /** Made by the scheduled video run (social-video.yml): a TikTok inbox draft, or Ready. */
  automatic: boolean;
  /** A video the run made past TikTok's 5 drafts a day: no platform yet, waiting for a person to send or dismiss. */
  ready: boolean;
}

export interface SocialOverview {
  connections: SocialConnection[];
  posts: SocialPost[];
}

const base = "/api/admin/social";

export const getSocial = (signal?: AbortSignal) => request<SocialOverview>(base, signal ? { signal } : {});

/** The platform's sign-in address; the browser goes there and comes back to /social. */
export const connectSocial = (platform: SocialPlatform) =>
  request<{ url: string }>(`${base}/connect/${platform.toLowerCase()}`, { method: "POST" });

export const disconnectSocial = (platform: SocialPlatform) =>
  request<SocialOverview>(`${base}/connections/${platform.toLowerCase()}`, { method: "DELETE" });

export function uploadSocialMedia(file: File): Promise<SocialMedia> {
  const form = new FormData();
  form.append("file", file);
  return request<SocialMedia>(`${base}/media`, { method: "POST", body: form });
}

export interface NewSocialPost {
  caption: string;
  mediaKeys: string[];
  platforms: SocialPlatform[];
  /** ISO in UTC; null posts now. */
  scheduledAtUtc: string | null;
}

export const scheduleSocialPost = (post: NewSocialPost) =>
  request<SocialPost>(`${base}/posts`, { method: "POST", body: post });

export const cancelSocialPost = (id: string) => request<SocialPost>(`${base}/posts/${id}`, { method: "DELETE" });

/** Sends a Ready video to the platforms chosen, now (fresh unlock). */
export const sendReadySocialPost = (id: string, platforms: SocialPlatform[]) =>
  request<SocialPost>(`${base}/posts/${id}/send`, { method: "POST", body: { platforms } });

export const retrySocialPost = (id: string) => request<SocialPost>(`${base}/posts/${id}/retry`, { method: "POST" });

/** The page's limits, as the server checks them (`SocialUploads`, `ScheduleSocialPostCommandHandler`). */
export const SOCIAL_LIMITS = {
  captionChars: 2200,
  hashtags: 30,
  files: 10,
  imageMb: 8,
  videoMb: 95,
  daysAhead: 60,
} as const;

export const SOCIAL_ACCEPT = "image/jpeg,image/png,image/webp,video/mp4,video/quicktime";

export const hashtagCount = (caption: string) => (caption.match(/(^|[^\w])#\w+/g) ?? []).length;

// ── Draft with Claude ────────────────────────────────────────────────────────
// `/api/admin/social/drafts` and `/slides` (C# `SocialDraftDto`, `RenderSocialSlidesCommand`). Neither posts anything,
// so neither asks for a fresh unlock; the post is still scheduled through the composer.

export type SocialDraftFormat = "video" | "carousel" | "flyer" | "photo";

export type SocialCardTheme = "blue" | "night" | "paper";

export interface SocialScriptLine {
  at: string;
  line: string;
  shot: string;
}

export interface SocialSlide {
  title: string;
  body: string;
}

export interface SocialDraft {
  hooks: string[];
  caption: string;
  hashtags: string[];
  onScreenText: string[];
  script: SocialScriptLine[];
  shotList: string[];
  slides: SocialSlide[];
  altText: string;
  /** What a person must check or fill in (`[PROOF]` marks a fact Claude would not invent). */
  notes: string;
}

export const draftSocialPost = (idea: string, format: SocialDraftFormat, platforms: SocialPlatform[]) =>
  request<SocialDraft>(`${base}/drafts`, { method: "POST", body: { idea, format, platforms } });

/** Draws the cards (1 = a flyer, 2–10 = a carousel) as 1080×1350 JPEGs, stored ready for a post. */
export const renderSocialCards = (slides: SocialSlide[], theme: SocialCardTheme) =>
  request<SocialMedia[]>(`${base}/slides`, { method: "POST", body: { slides, theme } });

/** The caption with its hashtags at the end, each written once with its #. */
export function captionWithTags(caption: string, hashtags: string[]): string {
  const tags = [...new Set(hashtags.map((t) => t.trim().replace(/^#*/, "")).filter(Boolean))].map((t) => `#${t}`);
  return tags.length === 0 ? caption.trim() : `${caption.trim()}\n\n${tags.join(" ")}`;
}
