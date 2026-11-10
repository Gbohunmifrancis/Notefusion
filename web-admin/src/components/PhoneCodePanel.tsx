"use client";

import { Smartphone } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";

import { ApiError } from "@/api/client";
import { getAdminPhoneCodes } from "@/api/endpoints";
import type { AdminPhoneCode } from "@/api/types";
import { Card } from "@/components/Card";
import { Button } from "@/components/ui/button";

const WHAT: Record<AdminPhoneCode["purpose"], string> = {
  setup: "To set Admin up on the phone",
  unlock: "To open Admin on the phone",
};

function until(iso: string): string {
  return new Date(iso).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });
}

/**
 * Admin on a phone. Once this account has a passkey, the phone's 6-digit code is not emailed (an inbox can be taken
 * with the password): the phone asks for it with the password, and it is shown here after confirming with the
 * passkey. Nothing is kept on the page: the code is asked for each time, and cleared when it is hidden.
 */
export function PhoneCodePanel() {
  const [codes, setCodes] = useState<AdminPhoneCode[] | null>(null);
  const [busy, setBusy] = useState(false);

  async function show() {
    setBusy(true);
    try {
      setCodes(await getAdminPhoneCodes());
    } catch (e) {
      toast.error(e instanceof ApiError ? e.message : "Couldn’t read the code. Try again.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card
      title="Admin on a phone"
      hint="With a passkey on this account, a phone’s code is shown here, not emailed. On the phone, open Admin and type your password; then show the code and type it there."
      action={
        codes === null ? (
          <Button size="sm" variant="outline" className="min-h-11" onClick={() => void show()} disabled={busy}>
            <Smartphone aria-hidden />
            Show the code
          </Button>
        ) : (
          <Button size="sm" variant="ghost" className="min-h-11" onClick={() => setCodes(null)}>
            Hide
          </Button>
        )
      }
    >
      {codes === null ? (
        <p className="text-[13px] text-muted-foreground">You’ll be asked to confirm it’s you first.</p>
      ) : codes.length === 0 ? (
        <p className="text-[13px] text-muted-foreground">
          No phone is waiting for a code. Ask for one on the phone first (Admin, then your password); it works for 10 minutes.
        </p>
      ) : (
        <ul className="space-y-3">
          {codes.map((c) => (
            <li key={`${c.purpose}-${c.expiresAtUtc}`} className="rounded-[8px] border border-border px-4 py-3">
              <p className="text-[12px] text-muted-foreground">
                {WHAT[c.purpose] ?? "For the phone"} · works until {until(c.expiresAtUtc)}
              </p>
              <p className="mt-1 font-mono text-[28px] font-semibold tracking-[0.3em] text-foreground" aria-label={`Code ${c.code.split("").join(" ")}`}>
                {c.code}
              </p>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
