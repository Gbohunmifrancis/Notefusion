"use client";

import { useQueryClient } from "@tanstack/react-query";
import { useEffect } from "react";

import { followLiveFeed, type LiveEvent } from "@/lib/liveFeed";

/**
 * Every page kept up to date without a reload. The live feed (src/lib/liveFeed.ts) already says what moved; this hears
 * it once for the whole console and has the queries that show that kind of news read again. Only the ones on screen
 * fetch (react-query's default for `invalidateQueries`); the rest are marked stale, so opening their page fetches fresh.
 *
 * A burst (a deploy bringing everyone back online) is one round: each event's keys are read again at most every
 * `QUIET_MS`, the last event of a burst always heard. Pages that follow the feed themselves (Support, Mail, Security,
 * the Blog's drafting, the Advisor) keep doing so; their keys are not repeated here.
 */

/** What each feed event can change, by the first part of the query key. */
const KEYS_FOR: Partial<Record<LiveEvent, readonly string[]>> = {
  // Someone came online or signed up, a transcription started or ended, a preview, a payment.
  changed: [
    "overview",
    "users",
    "users-online-count",
    "user",
    "journey",
    "activity-log",
    "transcriptions",
    "payments",
    "payments-summary",
    "payment",
    "ledger",
    "unpaid-checkouts",
    "traffic-live",
    "engagement",
    "waitlist",
    "listen",
    "music",
    "practice-analytics",
    "notes-flags",
    "whatsapp-analytics",
    "whatsapp-contacts",
    "activity-feed",
  ],
  // Feedback that wants an answer, a payment to look at, a webhook that failed, a video ready to post.
  attention: ["feedback-list", "feedback-summary", "payments", "payments-summary", "webhooks", "webhook", "health", "social"],
};

const QUIET_MS = 4_000;

export function useLiveRefresh(): void {
  const queryClient = useQueryClient();
  useEffect(() => {
    const stops = (Object.entries(KEYS_FOR) as [LiveEvent, readonly string[]][]).map(([event, keys]) => {
      let last = 0;
      let pending: ReturnType<typeof setTimeout> | null = null;
      const refresh = () => {
        last = Date.now();
        pending = null;
        const wanted = new Set(keys);
        void queryClient.invalidateQueries({
          predicate: (query) => typeof query.queryKey[0] === "string" && wanted.has(query.queryKey[0]),
        });
      };
      const stop = followLiveFeed(() => {
        const wait = last + QUIET_MS - Date.now();
        if (wait <= 0) refresh();
        else pending ??= setTimeout(refresh, wait);
      }, event);
      return () => {
        stop();
        if (pending) clearTimeout(pending);
      };
    });
    return () => stops.forEach((stop) => stop());
  }, [queryClient]);
}
