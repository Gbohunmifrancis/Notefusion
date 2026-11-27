import type { DialogChoice } from "./AppDialog";
import { showDialog } from "../lib/dialog";
import { logAnalyticsEvent } from "../lib/analytics";
import { formatPrice, type LimitOffer } from "../lib/price";
import { proFirst } from "../lib/proFirst";

/**
 * The free limit's offer sheet, Pro first (lib/proFirst; the web's plans dialog does the same): Pro Monthly leads with
 * its value set against the single song, and the song is offered only after "Not now", on a sheet of its own under Pro
 * again. With no song on sale the sheet is Pro's alone. `open(planId, single)` opens the Upgrade screen on that plan
 * (the single one with `reason: "limit"`, so it is shown there too); `lead` are rows that go first (a free way on).
 */
export function showProFirstSheet(o: {
  title: string;
  message: string;
  offer: LimitOffer;
  open: (planId: string | undefined, single: boolean) => void;
  lead?: DialogChoice[];
  revealed?: boolean;
}): void {
  const pf = proFirst([o.offer.monthly, o.offer.yearly, o.offer.single], { revealed: o.revealed });
  const monthly = pf.monthly;
  const pro: DialogChoice = {
    label: pf.headline,
    detail: pf.valueLine ?? "Unlimited hums · 20 songs a month",
    price: monthly ? formatPrice(monthly.amountMinor, monthly.currency) : undefined,
    priceUnit: monthly ? "/ month" : undefined,
    icon: "pro",
    tone: "premium",
    chips: [{ label: "Recommended", tone: "accent" }],
    onPress: () => {
      void logAnalyticsEvent("pro_first_pro_tap", { via: "sheet" });
      o.open(monthly?.id, false);
    },
  };
  if (!o.revealed) void logAnalyticsEvent("pro_first_shown", { via: "sheet" });
  const single = pf.single;
  const song: DialogChoice[] =
    pf.showSingle && single
      ? [
          {
            label: "Just this song",
            detail: "One more transcription. No subscription.",
            price: formatPrice(single.amountMinor, single.currency),
            icon: "song",
            onPress: () => {
              void logAnalyticsEvent("pro_first_single_tap", { via: "sheet" });
              o.open(single.id, true);
            },
          },
        ]
      : [];
  showDialog({
    title: o.revealed ? pf.revealTitle : o.title,
    message: o.revealed ? pf.revealMessage : o.message,
    choices: [...(o.lead ?? []), pro, ...song],
    // "Not now" (or the sheet swiped away) offers the song, once; after that it only closes.
    actions: [
      pf.applies && !o.revealed
        ? {
            label: "Not now",
            style: "cancel",
            onPress: () => {
              void logAnalyticsEvent("pro_first_single_reveal", { via: "sheet" });
              showProFirstSheet({ ...o, revealed: true });
            },
          }
        : { label: "Not now", style: "cancel" },
    ],
  });
}
