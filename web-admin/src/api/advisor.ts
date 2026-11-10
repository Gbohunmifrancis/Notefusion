/**
 * The Advisor (Analytics › Advisor): wire types and calls. The types mirror the C# `AdvisorDto` and friends behind
 * `/api/admin/advisor` (camelCase). Change both together.
 *
 * The scores, forecast and lists are worked out by the API in code from each account's own rows, and calibrated on what
 * happened to the people it scored 37 days back; Claude only explains them (the brief) and reads one person at a time
 * and drafts their follow-up. Nothing is sent until an admin taps Send, and a send is optional mail, held by the quota.
 */

import { request } from "@/api/client";
import type { CurrencyAmount } from "@/api/types";

export interface AdvisorPulse {
  onlineNow: number;
  visitorsNow: number;
  signupsToday: number;
  signupsLastWeek: number;
  activeToday: number;
  activeLastWeek: number;
  transcriptionsToday: number;
  transcriptionsLastWeek: number;
  paymentsToday: number;
  revenueToday: CurrencyAmount[];
  paymentsLast7Days: number;
  revenueLast7Days: CurrencyAmount[];
  lastPaymentUtc: string | null;
}

export interface AdvisorForecastDay {
  dayUtc: string;
  expected: number;
}

export interface AdvisorForecast {
  /** The first day by which at least one payment is more likely than not; null when not within 30 days. */
  nextLikelyByUtc: string | null;
  chanceIn7Days: number;
  expected7Days: number;
  expected30Days: number;
  expectedRevenue30Days: CurrencyAmount[];
  renewalsDue30Days: number;
  renewalsExpected30Days: number;
  renewalRate: number;
  paidLast30Days: number;
  daysBetweenPayments: number | null;
  lastPaymentUtc: string | null;
  days: AdvisorForecastDay[];
}

/** Why someone is on the follow-up list. */
export type AdvisorReason = "renew" | "lapsed" | "checkout" | "limit" | "rescue" | "new";

export type AdvisorStage =
  | "member"
  | "member_ending"
  | "lapsed"
  | "checkout_left"
  | "at_limit"
  | "new"
  | "active_free"
  | "quiet";

export interface AdvisorPersonRow {
  userId: string;
  name: string;
  email: string;
  country: string | null;
  stage: AdvisorStage;
  reason: AdvisorReason | null;
  why: string;
  payChance: number | null;
  renewChance: number | null;
  expectedPayUtc: string | null;
  expectedAmountMinor: number | null;
  currency: string | null;
  daysToEnd: number | null;
  painPoints: string[];
  emailOptedOut: boolean;
  draftedAtUtc: string | null;
  followedUpAtUtc: string | null;
}

export interface AdvisorSource {
  source: string;
  visitors: number;
  signups: number;
  transcribed: number;
  paid: number;
  signupRate: number | null;
  paidRate: number | null;
}

export interface AdvisorBand {
  low: number;
  high: number;
  people: number;
  paid: number;
  rate: number;
}

export interface AdvisorBacktest {
  asOfUtc: string;
  scored: number;
  paid: number;
  baseRate: number | null;
  top: number;
  topPaid: number;
  topRate: number | null;
  bands: AdvisorBand[];
  renewalsDue: number;
  renewed: number;
  renewalsCalledRight: number;
}

export interface AdvisorInsight {
  title: string;
  detail: string;
  tone: "good" | "watch" | "bad";
}

export interface AdvisorAction {
  title: string;
  why: string;
  impact: "high" | "medium" | "low";
  area: "conversion" | "retention" | "product" | "marketing" | "support";
}

export interface AdvisorBrief {
  headline: string;
  summary: string;
  insights: AdvisorInsight[];
  actions: AdvisorAction[];
  sources: { source: string; advice: string }[];
  predictions: { title: string; detail: string; confidence: "low" | "medium" | "high" }[];
}

export interface AdvisorSent {
  userId: string;
  name: string;
  reason: string;
  subject: string;
  sentAtUtc: string;
  cameBack: boolean;
  paidSince: boolean;
}

export interface Advisor {
  nowUtc: string;
  pulse: AdvisorPulse;
  forecast: AdvisorForecast;
  followUps: AdvisorPersonRow[];
  likelyToPay: AdvisorPersonRow[];
  atRisk: AdvisorPersonRow[];
  sources: AdvisorSource[];
  backtest: AdvisorBacktest;
  brief: AdvisorBrief | null;
  briefAtUtc: string | null;
  ai: { ready: boolean; asksToday: number; asksPerDay: number };
  sent: AdvisorSent[];
  /** What the watch noticed by itself and has not been put away, newest first (absent on an older API). */
  alerts?: AdvisorAlert[];
}

export type AdvisorAlertKind = "ready_to_pay" | "going_quiet" | "failure_spike" | "source_converts";

/** Something the Advisor's watch raised: `url` is the console page it opens on, `drafted` that Claude's note is ready. */
export interface AdvisorAlert {
  id: string;
  kind: AdvisorAlertKind;
  userId: string | null;
  title: string;
  detail: string;
  nextStep: string;
  url: string;
  createdAtUtc: string;
  drafted: boolean;
}

/** How sure a difference is: Fisher's exact p under 0.01, 0.05, 0.15, not at all, or a group too small to say. */
export type AdvisorStrength = "clear" | "likely" | "hint" | "none" | "few";

/** One first-week behaviour against one outcome (C# `AdvisorDriverDto`). */
export interface AdvisorDriver {
  key: string;
  label: string;
  did: number;
  didGot: number;
  didNot: number;
  didNotGot: number;
  /** The share of the people who did it. */
  reach: number;
  rateWith: number | null;
  rateWithout: number | null;
  lift: number | null;
  pValue: number;
  strength: AdvisorStrength;
  direction: "more" | "less" | "same";
  /** How many more would have got the outcome had those who did not do it matched those who did. */
  extra: number;
}

export interface AdvisorOutcome {
  key: "paid" | "stayed";
  label: string;
  people: number;
  got: number;
  baseRate: number | null;
  drivers: AdvisorDriver[];
}

export interface AdvisorDecision {
  title: string;
  evidence: string;
  do: string;
  measure: string;
  confidence: "high" | "medium" | "low";
}

export interface AdvisorDecisions {
  headline: string;
  decisions: AdvisorDecision[];
  cautions: string[];
}

/** What the people who pay, and who come back, did in their first week that the others did not (C# `AdvisorDriversDto`). */
export interface AdvisorDrivers {
  fromUtc: string;
  toUtc: string;
  people: number;
  outcomes: AdvisorOutcome[];
  decisions: AdvisorDecisions | null;
  decisionsAtUtc: string | null;
}

export type AdvisorCta = "upgrade" | "app" | "none";

export interface AdvisorEmail {
  send: boolean;
  subject: string;
  /** Without the greeting ("Hi Ada," is added) and the sign-off (the founder's name is added). */
  paragraphs: string[];
  cta: AdvisorCta;
}

export interface AdvisorReading {
  summary: string;
  painPoints: string[];
  churnRead: string;
  payRead: string;
  nextStep: string;
  when: string;
  email: AdvisorEmail;
  notes: string;
}

export interface AdvisorPerson {
  row: AdvisorPersonRow;
  timeZone: string | null;
  signupSource: string;
  joinedUtc: string;
  activeDays14: number;
  transcriptions30: number;
  failed30: number;
  payments: number;
  membership: string | null;
  drivers: { label: string; weight: number }[];
  feedbackNotes: string[];
  timeline: { atUtc: string; line: string }[];
  reading: AdvisorReading | null;
  readingAtUtc: string | null;
  sent: AdvisorSent[];
}

export const getAdvisor = (signal?: AbortSignal) =>
  request<Advisor>("/api/admin/advisor", signal ? { signal } : {});

export const writeAdvisorBrief = () => request<AdvisorBrief>("/api/admin/advisor/brief", { method: "POST" });

export const getAdvisorPerson = (id: string, signal?: AbortSignal) =>
  request<AdvisorPerson>(`/api/admin/advisor/people/${encodeURIComponent(id)}`, signal ? { signal } : {});

export const readAdvisorPerson = (id: string, fresh = false) =>
  request<AdvisorReading>(`/api/admin/advisor/people/${encodeURIComponent(id)}/reading${fresh ? "?fresh=true" : ""}`, {
    method: "POST",
  });

/** Claude's answer to a question (C# `AdvisorAnswerDto`): plain words, the figures behind it, and what the numbers lack. */
export interface AdvisorAnswer {
  answer: string;
  points: string[];
  actions: { title: string; why: string }[];
  /** Questions worth asking next. */
  next: string[];
  confidence: "high" | "medium" | "low";
  /** Empty when the numbers answered it. */
  missing: string;
}

export interface AdvisorAsked {
  id: string;
  question: string;
  answer: AdvisorAnswer;
  atUtc: string;
}

export const getAdvisorAsks = (signal?: AbortSignal) =>
  request<AdvisorAsked[]>("/api/admin/advisor/asks", signal ? { signal } : {});

export const askAdvisor = (question: string) =>
  request<AdvisorAsked>("/api/admin/advisor/ask", { method: "POST", body: { question } });

export const getAdvisorDrivers = (signal?: AbortSignal) =>
  request<AdvisorDrivers>("/api/admin/advisor/drivers", signal ? { signal } : {});

export const writeAdvisorDecisions = () =>
  request<AdvisorDecisions>("/api/admin/advisor/drivers/decisions", { method: "POST" });

export const dismissAdvisorAlert = (id: string) =>
  request<void>(`/api/admin/advisor/alerts/${encodeURIComponent(id)}/dismiss`, { method: "POST" });

export const sendAdvisorFollowUp = (
  id: string,
  body: { reason: string; subject: string; paragraphs: string[]; cta: AdvisorCta },
) =>
  request<void>(`/api/admin/advisor/people/${encodeURIComponent(id)}/send`, { method: "POST", body });
