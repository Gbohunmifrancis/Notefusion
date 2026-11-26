/**
 * The email library and "Send to everyone" (Mail): wire types and calls. The types mirror the C# `EmailTemplatesDto`,
 * `RenderedEmail`, `BroadcastsDto` and friends behind `/api/admin/mail` (camelCase). Change both together.
 *
 * A template is ready-written words (all editable but the button) and the library pictures it may carry; the server
 * checks the picture against the library, so no outside address is ever put in an email. Sending to everyone and
 * stopping it are confirmed with the admin's passkey or password (`[FreshPhoneUnlock]`) and go in the audit log.
 */

import { request } from "@/api/client";

/** One picture in the email library (`web-site/email/`). */
export interface EmailImage {
  key: string;
  label: string;
  alt: string;
  url: string;
  width: number;
  height: number;
}

export interface EmailTemplate {
  key: string;
  name: string;
  description: string;
  subject: string;
  heading: string;
  /** Paragraphs split by blank lines; "Hi Ada," is added for each person. */
  body: string;
  buttonLabel: string;
  buttonUrl: string;
  images: EmailImage[];
  defaultImage: string | null;
}

export interface EmailTemplates {
  templates: EmailTemplate[];
  /** Whether `Email__PostalAddress` is set; Send to everyone is refused until it is. */
  postalAddressSet: boolean;
}

/** An email as it goes out. */
export interface RenderedEmail {
  subject: string;
  preheader: string;
  html: string;
  text: string;
}

/** The template, picture and words an admin chose. `imageKey` null is "No picture". */
export interface TemplateChoice {
  templateKey: string;
  imageKey: string | null;
  subject: string;
  heading: string;
  body: string;
}

export interface Broadcast {
  id: string;
  templateKey: string;
  templateName: string;
  imageKey: string | null;
  imageUrl: string | null;
  subject: string;
  includeTeam: boolean;
  createdAtUtc: string;
  createdByEmail: string;
  total: number;
  queued: number;
  sent: number;
  skipped: number;
  failed: number;
  stoppedAtUtc: string | null;
  stoppedByEmail: string | null;
  /** About how many days the rest takes at the quota's room for optional mail; null when done or unlimited. */
  daysLeft: number | null;
  perDay: number | null;
}

export interface Broadcasts {
  items: Broadcast[];
  postalAddressSet: boolean;
  /** The most optional mail a day the email quota lets through. */
  perDay: number | null;
  /** Whether the worker is on (`Broadcasts__Enabled`). */
  sending: boolean;
}

export interface BroadcastAudience {
  count: number;
  /** Turned email from us off. */
  optedOut: number;
  /** Admins and the team's own accounts, left out unless included. */
  team: number;
}

export const getEmailTemplates = (signal?: AbortSignal) =>
  request<EmailTemplates>("/api/admin/mail/templates", signal ? { signal } : {});

export const previewEmailTemplate = (choice: TemplateChoice, signal?: AbortSignal) =>
  request<RenderedEmail>("/api/admin/mail/templates/preview", { method: "POST", body: choice, ...(signal ? { signal } : {}) });

export const getBroadcasts = (signal?: AbortSignal) =>
  request<Broadcasts>("/api/admin/mail/broadcasts", signal ? { signal } : {});

export const getBroadcastAudience = (includeTeam: boolean, signal?: AbortSignal) =>
  request<BroadcastAudience>(`/api/admin/mail/broadcasts/audience?includeTeam=${includeTeam}`, signal ? { signal } : {});

/** Queues the template for everyone (asks for a fresh unlock). */
export const sendBroadcast = (choice: TemplateChoice & { includeTeam: boolean }) =>
  request<Broadcast>("/api/admin/mail/broadcasts", { method: "POST", body: choice });

/** Stops a send to everyone: what is still queued is skipped (asks for a fresh unlock). */
export const stopBroadcast = (id: string) =>
  request<Broadcast>(`/api/admin/mail/broadcasts/${id}/stop`, { method: "POST" });
