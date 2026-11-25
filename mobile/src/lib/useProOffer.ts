import { useEffect, useState } from "react";
import { billingApi } from "../api/endpoints";
import type { Plan } from "../api/types";
import { limitOffer, monthPrice, type LimitOffer } from "./price";
import { useAuth } from "./auth";
import { useSubscription } from "./subscription";
import { freeAccount } from "./proNudge";

/** The plans read once a session for every Pro offer on screen (the pill, the card): they do not change while the app is open. */
let cached: Promise<LimitOffer> | null = null;

function readOffer(): Promise<LimitOffer> {
  if (!cached) {
    cached = Promise.all([
      billingApi.plans().catch(() => [] as Plan[]),
      billingApi.singlePlans().catch(() => [] as Plan[]),
    ]).then(([pro, single]) => limitOffer(pro, single));
    // A failed read is not kept: the next screen asks again.
    cached.then((o) => { if (!o.monthly) cached = null; }, () => { cached = null; });
  }
  return cached;
}

/**
 * Whether this is a free account Pro is offered to (lib/proNudge `freeAccount`), and the region's monthly plan and its
 * price ("₦7,500 a month") once the plans have answered; the plans are read only for a free account.
 */
export function useProOffer(): { free: boolean; monthly: Plan | undefined; price: string | null } {
  const { user } = useAuth();
  const { isPro, known } = useSubscription();
  const free = freeAccount({ signedIn: !!user, known, isPro });
  const [offer, setOffer] = useState<LimitOffer>({});
  useEffect(() => {
    if (!free) return;
    let live = true;
    void readOffer().then((o) => { if (live) setOffer(o); });
    return () => { live = false; };
  }, [free]);
  return { free, monthly: offer.monthly, price: monthPrice(offer.monthly) };
}
