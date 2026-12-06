"use client";

import { useQueryClient } from "@tanstack/react-query";
import { CircleSlash } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";

import { markPaymentIncomplete } from "@/api/endpoints";
import type { AdminPaymentRow } from "@/api/types";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { Button } from "@/components/ui/button";

/**
 * Closes a checkout that is still waiting (Pending or Processing) once the admin has seen on the provider's own
 * dashboard that it will not be paid. The server asks the provider once more first, so money that did move is
 * credited instead of closed; and a closed checkout that is paid later still reopens and credits, as every one the
 * sweep closes does. Behind a fresh unlock, with the reason in the audit log.
 */
export function MarkIncompleteButton({ payment, compact = false }: { payment: AdminPaymentRow; compact?: boolean }) {
  const queryClient = useQueryClient();
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);

  if (payment.status !== "Pending" && payment.status !== "Processing") return null;

  const request: ConfirmRequest = {
    title: "Mark this payment incomplete",
    tone: "danger",
    body: (
      <>
        <p>
          Closes <span className="font-mono text-foreground">{payment.reference}</span> as unpaid. Use it once{" "}
          <span className="font-semibold text-foreground">{payment.provider}</span> has shown you the customer is not
          going to pay this checkout.
        </p>
        <p>
          {payment.status === "Processing"
            ? "The provider is asked once more first: if the money did go through, it is credited instead and you are told so. "
            : ""}
          If the customer does pay it after all, the payment is still credited. Nothing is sent to the customer.
        </p>
      </>
    ),
    confirmLabel: "Mark incomplete",
    noteLabel: "Why (kept in the audit log)",
    noteMaxLength: 300,
    confirmIdentity: true,
    onConfirm: async (note) => {
      const result = await markPaymentIncomplete(payment.id, note);
      if (result.status === "Failed") toast.success("Marked incomplete", { description: result.outcome });
      else toast.info(`It was paid: now ${result.status}`, { description: result.outcome });
      void queryClient.invalidateQueries();
    },
  };

  return (
    <>
      <Button
        type="button"
        variant="outline"
        onClick={() => setConfirm(request)}
        className={compact ? "size-8 rounded-sm p-0" : "h-8 gap-1.5 rounded-sm text-[12.5px] font-semibold"}
        aria-label={compact ? "Mark incomplete" : undefined}
        title="Mark incomplete: close it as unpaid, on the provider's word"
      >
        <CircleSlash className="size-3.5" aria-hidden="true" />
        {compact ? null : "Mark incomplete"}
      </Button>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </>
  );
}

/** A status badge's words: a checkout an admin closed reads "Incomplete" rather than "Failed". */
export function paymentStatusLabel(payment: Pick<AdminPaymentRow, "status" | "closedByAdminAtUtc">): string {
  return payment.status === "Failed" && payment.closedByAdminAtUtc ? "Incomplete" : payment.status;
}
