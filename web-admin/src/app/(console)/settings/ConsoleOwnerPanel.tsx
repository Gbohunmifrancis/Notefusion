"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { toast } from "sonner";

import { getConsoleOwner, setConsoleOwner } from "@/api/endpoints";
import { Card } from "@/components/Card";
import { StateView } from "@/components/StateView";
import { Switch } from "@/components/ui/switch";

const QUERY_KEY = ["console-owner"] as const;

/**
 * "Only my account can open the console": on, every other admin account gets the bare 404 of a route that is not there.
 * Turning it on makes the signed-in admin the owner; the server's ADMIN_OWNER_ONLY=false switches the rule off whatever
 * is set here.
 */
export function ConsoleOwnerPanel() {
  const queryClient = useQueryClient();
  const state = useQuery({ queryKey: QUERY_KEY, queryFn: ({ signal }) => getConsoleOwner(signal) });
  const [busy, setBusy] = useState(false);

  async function change(on: boolean) {
    setBusy(true);
    try {
      await setConsoleOwner(on);
      toast.success(on ? "Only your account can open the console now." : "Every admin account can open the console again.");
      await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
    } catch {
      toast.error("Couldn’t change that. Try again.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card title="Console owner" hint="Other admin accounts see the console’s addresses as pages that do not exist.">
      <StateView state={state} loadingLabel="Loading the console owner">
        {(owner) => (
          <div className="flex items-start gap-3">
            <Switch
              checked={owner.on}
              disabled={busy || (owner.on && !owner.isYou)}
              onCheckedChange={(on) => void change(on)}
              aria-label="Only my account can open the console"
            />
            <div className="min-w-0 flex-1">
              <p className="text-[13.5px] font-medium text-foreground">Only my account can open the console</p>
              <p className="text-[12px] text-muted-foreground">
                {owner.on
                  ? owner.isYou
                    ? "Only your account can open the console."
                    : `Only ${owner.ownerName ?? "another admin"}’s account can open the console. They can turn this off.`
                  : "Every admin account can open the console."}
              </p>
              {owner.overridden && (
                <p className="mt-1 text-[12px] text-muted-foreground">Turned off on the server (ADMIN_OWNER_ONLY=false)</p>
              )}
            </div>
          </div>
        )}
      </StateView>
    </Card>
  );
}
