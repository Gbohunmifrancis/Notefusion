"use client";

import { useQueryClient } from "@tanstack/react-query";
import { Archive, RotateCw } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";

import { dismissWebhook, retryWebhook } from "@/api/endpoints";
import type { AdminWebhookEventRow } from "@/api/types";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { Button } from "@/components/ui/button";

const KEY = "h-8 gap-1.5 rounded-sm text-[12.5px] font-semibold";

/**
 * Retry and Dismiss on a parked webhook, the only ways one stops being counted. Retry puts it back in the queue and
 * tries it at once (applying it is exactly-once, so a payment already credited is left alone); Dismiss puts away one
 * that needs nothing, such as a notice that was never ours to apply. Both behind a fresh unlock and in the audit log.
 */
export function WebhookActions({ row }: { row: AdminWebhookEventRow }) {
  const queryClient = useQueryClient();
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);

  if (row.status !== "Failed") return null;

  const name = (
    <span className="font-mono text-foreground">
      {row.eventType}
      {row.paymentReference ? ` · ${row.paymentReference}` : ""}
    </span>
  );

  const retry: ConfirmRequest = {
    title: "Retry this webhook",
    body: (
      <p>
        Tries {name} again now and, if it fails, keeps trying through the usual backoff. A payment it names that is
        already credited is left as it is.
      </p>
    ),
    confirmLabel: "Retry",
    confirmIdentity: true,
    onConfirm: async () => {
      const result = await retryWebhook(row.id);
      if (result.status === "Processed") toast.success("Webhook applied", { description: result.message });
      else toast.info("Webhook queued again", { description: result.message });
      void queryClient.invalidateQueries();
    },
  };

  const dismiss: ConfirmRequest = {
    title: "Dismiss this webhook",
    tone: "danger",
    body: (
      <p>
        Puts {name} away as needing nothing: it is not applied, stays on this page, and is no longer counted as a
        problem. Use it for a notice that was never a NoteFusion payment, or one a reconcile already settled.
      </p>
    ),
    confirmLabel: "Dismiss",
    noteLabel: "Why (kept in the audit log)",
    noteMaxLength: 300,
    confirmIdentity: true,
    onConfirm: async (note) => {
      const result = await dismissWebhook(row.id, note);
      toast.success("Webhook dismissed", { description: result.message });
      void queryClient.invalidateQueries();
    },
  };

  return (
    <div className="mb-3 flex flex-wrap gap-2">
      <Button type="button" variant="outline" className={KEY} onClick={() => setConfirm(retry)}>
        <RotateCw className="size-3.5" aria-hidden="true" />
        Retry
      </Button>
      <Button type="button" variant="outline" className={KEY} onClick={() => setConfirm(dismiss)}>
        <Archive className="size-3.5" aria-hidden="true" />
        Dismiss
      </Button>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </div>
  );
}
