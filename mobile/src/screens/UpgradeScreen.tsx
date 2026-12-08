import React, { useCallback, useEffect, useRef, useState } from "react";
import {
  ActivityIndicator,
  Linking,
  RefreshControl,
  StyleSheet,
  Text,
  View,
} from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import { Icon, type IconName } from "../components/Icon";
import * as WebBrowser from "expo-web-browser";
import AsyncStorage from "@react-native-async-storage/async-storage";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { Screen } from "../components/Screen";
import { Card } from "../components/Card";
import { Button } from "../components/Button";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "../components/Sheet";
import { ChoiceRow } from "../components/SheetRows";
import { CheckoutExitSheet, type CheckoutExitAsk } from "../components/CheckoutExitSheet";
import { BackButton, Group, GroupNote, PageTitle, Row } from "../components/settings/Rows";
import { Touchable } from "../components/Touchable";
import { PlanCardSkeleton } from "../components/Skeleton";
import { BrandMark } from "../components/BrandMark";
import { billingApi, transcriptionsApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import { showDialog } from "../lib/dialog";
import { logAnalyticsEvent, logPaywallViewed } from "../lib/analytics";
import { proFirst } from "../lib/proFirst";
import { logAppEvent } from "../lib/appEvents";
import { showToast } from "../lib/toast";
import {
  fonts,
  gradients,
  radii,
  spacing,
  typography,
  type Palette,
  type Shadows,
} from "../design/theme";
import { useColors, useThemedStyles } from "../lib/theme";
import { useAuth } from "../lib/auth";
import { useSubscription } from "../lib/subscription";
import { PRO_FEATURES } from "../lib/proFeatures";
import type { CheckoutExit, Plan, Subscription } from "../api/types";
import type { RootStackParams } from "../navigation/types";
import { memberPlanLabel, memberStateLine } from "../lib/planTier";
import { siteUrls } from "../lib/env";
import {
  bestValuePlan,
  dayLabel,
  formatPrice,
  paidUntilLine,
  payLabel,
  periodLabel,
  plansInOrder,
  webFinePrint,
  yearNote,
  playYearNote,
} from "../lib/price";
import {
  parseAsked,
  rememberAsked,
  secondsOpen,
  shouldReportReturn,
  type PaymentCheckResult,
} from "../lib/checkoutExit";
import {
  isOnHold,
  manageUrl,
  offerFor,
  playButtonLabel,
  playFinePrint,
  playHint,
  playMemberState,
  playProblemNote,
  playStateLine,
  sellsOnPlay,
  type PlayOffer,
} from "../lib/playBilling";
import {
  buyOnPlay,
  loadPlayOffers,
  playBillingReady,
  registerPlayPurchase,
  restorePlayPurchases,
  usesPlayBilling,
} from "../lib/playStore";

type Props = { navigation: any; route?: any };

/**
 * The deep link the provider redirects to when hosted checkout finishes. It has to
 * match BillingSettings.CheckoutCallbackUrl on the server and app.json's "scheme",
 * so openAuthSessionAsync can detect the return and close the external browser.
 */
const RETURN_URL = "notefusion://billing/return";

/** The checkouts this device has asked "What stopped you?" about (references, newest first). */
const ASKED_KEY = "nf.checkoutAsked";

/** Where a question about paying goes: the app's help address. */
const HELP_EMAIL = "hello@notefusion.studio";

/** The refund policy as the Terms put it (§8), said where the money is asked for. */
const REFUND_LINE =
  "Write to us and we answer within 14 days. We refund in full where the service failed: a transcription you paid for was never delivered, the service was unavailable for a sustained period, or you were charged twice. It goes back to the same card or account.";

/** Key features displayed in the active Pro subscription hub. */
const PRO_BENEFITS: {
  icon: IconName;
  title: string;
  desc: string;
}[] = [
  {
    icon: "song",
    title: "Whole songs",
    desc: "Songs from a link or a recording, up to fifteen minutes each, twenty a month. Hummed tunes are never counted.",
  },
  {
    icon: "parts",
    title: "Four-part harmony",
    desc: "Alto, tenor and bass written under any tune the way a hymn arranger would — only when you ask.",
  },
  {
    icon: "export",
    title: "Every download",
    desc: "Clean PDF, MusicXML and MIDI with no watermark, ready for your choir.",
  },
  {
    icon: "quick",
    title: "Priority lane and sing-along",
    desc: "Never queued behind anyone, and sing a take to have every note marked.",
  },
];

/** A plan as the list and the pay bar name it: the one-song purchase and the choir plans by what they are. */
function planTitle(plan: Plan): string {
  if (isSongPack(plan)) return `${plan.songs} songs`;
  if (plan.interval === "single") return "Just this song";
  if (plan.choirSeats) return plan.interval === "yearly" ? "Choir · Yearly" : "Choir · Monthly";
  return plan.name;
}

/** The one-song purchase (pay per song: a song credit, `songs` 1 or absent). */
function isOneSong(plan: Plan): boolean {
  return plan.interval === "single" && (plan.songs ?? 1) <= 1;
}

/** Pay per song: songs bought a few at once (the five-song pack, `songs` 5); never sold on Google Play. */
function isSongPack(plan: Plan): boolean {
  return plan.interval === "single" && (plan.songs ?? 1) > 1;
}

/**
 * The Pro plans with the one-song purchase beside them (and, with pay per song, the five-song pack after it). The server
 * lists the purchase apart (`plans/single`), so a build that labels everything in the main list as Pro never shows it.
 */
function withSingle(pro: Plan[], single: Plan[]): Plan[] {
  // An API from before the split still lists it in the main list.
  const songs = single.length > 0 ? single : pro;
  return [...pro.filter((p) => p.interval !== "single"), ...songs.filter(isOneSong), ...songs.filter(isSongPack)];
}

/**
 * The plan the paywall opens on: one a limit sheet's row already chose; the one-song purchase when the song was asked
 * for (`songAsked`: "Just this song" on a limit sheet, the floating button's "Buy one song"); else, while the song is on
 * sale, Pro Monthly (Pro first, lib/proFirst: the song waits under "Just this one song?"); else the best value (the year).
 */
function preferredPlan(planList: Plan[], sub: Subscription | null, songAsked: boolean, askedPlanId?: string): Plan | undefined {
  const single = sub?.isActive ? undefined : planList.find(isOneSong);
  const asked = askedPlanId ? planList.find((p) => p.id === askedPlanId) : undefined;
  if (asked) return asked;
  if (songAsked && single) return single;
  const lead = single ? proFirst(planList) : null;
  return lead?.applies && lead.monthly ? lead.monthly : bestValuePlan(planList) ?? single;
}

/**
 * What the paywall last found on sale on this run of the app, for one account: shown at once when it opens again, while
 * it is read afresh behind it (a first open on 3G waited on four calls, and on Android on Google Play too). Not kept
 * across launches, so a price change is never shown late for long.
 */
let lastOnSale: {
  userId: string;
  plans: Plan[];
  choirPlans: Plan[];
  play: boolean;
  offers: Map<string, PlayOffer>;
} | null = null;

// ─── Component ────────────────────────────────────────────────────────────────

/**
 * UpgradeScreen — the Pro paywall and external-browser checkout.
 *
 * The app never collects card details (store-policy safe, Spotify-style): it asks
 * the API to start a hosted-checkout session, opens the returned provider URL in an
 * external browser, and — once the browser closes — hands the wait to SubscriptionProvider,
 * which polls confirm (the server verifies with the provider there and then instead of
 * waiting for the webhook) and shows the one welcome pop-up when the payment lands.
 *
 * If the caller is already Pro, the paywall is replaced by a status card.
 */
export function UpgradeScreen({ navigation, route }: Props) {
  // Opened for the one-song purchase itself ("Just this song" after a limit sheet's "Not now", the floating button's
  // "Buy one song"): the song is shown and chosen. Every other way in leads with Pro (lib/proFirst).
  // Unlock this song with no credit held (pay per song): the one song chosen and the pack beside it, nothing else; the
  // checkout names the job, so the payment unlocks it as it lands. Pro is the bar's own "or get Pro" on the sheet.
  const unlockJobId = route?.params?.unlockJobId;
  const unlockLead = route?.params?.unlockLine;
  const forLimit = route?.params?.reason === "limit" || Boolean(unlockJobId);
  // A plan already chosen, by a row of the limit sheet that showed its price.
  const askedPlanId = route?.params?.planId;
  // That plan's checkout started as soon as the plans have loaded (the welcome paywall's "Get Pro").
  const buyAsked = route?.params?.buy === true && askedPlanId ? (askedPlanId as string) : null;
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const insets = useSafeAreaInsets();
  const {
    refresh: refreshSubscription,
    beginCheckout,
    watchPayment,
    abandonCheckout,
    paymentCheck,
    pendingCheckout,
    subscription: liveSubscription,
  } = useSubscription();
  const { user } = useAuth();
  const userId = user?.id;

  // What was on sale when the paywall last opened on this run (`lastOnSale`), shown while it is read again.
  const [cached] = useState(() => (user && lastOnSale?.userId === user.id ? lastOnSale : null));
  const [loading, setLoading] = useState(!cached);
  const [plans, setPlans] = useState<Plan[]>(cached?.plans ?? []);
  // The choir plans, listed apart (a director buys one for the whole choir); empty if the list fails.
  const [choirPlans, setChoirPlans] = useState<Plan[]>(cached?.choirPlans ?? []);
  const [subscription, setSubscription] = useState<Subscription | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(() =>
    cached ? preferredPlan(cached.plans, liveSubscription, forLimit, askedPlanId)?.id ?? null : null,
  );
  // On Android, what Google Play sells and at what price (board h-play): a plan without an offer is not shown there.
  const [playOffers, setPlayOffers] = useState<Map<string, PlayOffer>>(cached?.offers ?? new Map());
  // Selling through Google Play (Android, the server ready, Play selling the products); else the website's checkout.
  const [play, setPlay] = useState(cached?.play ?? false);
  const [busy, setBusy] = useState(false); // opening checkout
  // Pay's own guard: a second tap before the render that shows Pay's spinner would open a second checkout.
  const busyRef = useRef(false);
  // The choir plans' own sheet, opened from the "For choir directors" row (board l-ux-high 03a).
  const [choirOpen, setChoirOpen] = useState(false);
  // "Questions? Help & refunds" (board m-ux-medium P4e), and what its row does once the sheet has gone.
  const [helpOpen, setHelpOpen] = useState(false);
  const afterHelp = useRef<(() => void) | null>(null);
  const closeHelp = (then?: () => void) => {
    afterHelp.current = then ?? null;
    setHelpOpen(false);
  };
  const [restoring, setRestoring] = useState(false);
  const [refreshing, setRefreshing] = useState(false); // pull-to-refresh
  // This opening's own read of the plans has answered (a cached list shows at once but is not what a purchase uses).
  const [loadedOnce, setLoadedOnce] = useState(false);

  // Guards against setState after the screen unmounts mid-poll.
  const mounted = useRef(true);
  useEffect(() => {
    return () => {
      mounted.current = false;
    };
  }, []);

  const load = useCallback(async () => {
    try {
      const readyAsked = playBillingReady();
      const [proList, sub, choirList, singleList, ready] = await Promise.all([
        billingApi.plans(),
        billingApi.mySubscription(),
        billingApi.choirPlans().catch(() => [] as Plan[]),
        // The one-song purchase is listed apart; a failure there leaves Pro on sale. With pay per song the five-song
        // pack comes beside it, asked for only where the website's checkout sells (never through Google Play).
        readyAsked.then((r) => billingApi.singlePlans(!r).catch(() => [] as Plan[])),
        readyAsked,
      ]);
      // Google Play is asked only once the server can confirm what it sells.
      const offers = ready ? await loadPlayOffers().catch(() => new Map<string, PlayOffer>()) : new Map<string, PlayOffer>();
      if (!mounted.current) return;
      const viaPlay = sellsOnPlay(usesPlayBilling, ready, offers);
      setPlay(viaPlay);
      setPlayOffers(offers);
      // Through Google Play only what it sells is shown, at its price.
      const sold = (p: Plan) => !viaPlay || (offerFor(p, offers) !== undefined && !isSongPack(p));
      // Unlock this song: the one song and the pack alone.
      const planList = withSingle(unlockJobId ? [] : proList, singleList).filter(sold);
      const choirSold = unlockJobId ? [] : choirList.filter(sold);
      setPlans(planList);
      setChoirPlans(choirSold);
      setSubscription(sub);
      if (userId) lastOnSale = { userId, plans: planList, choirPlans: choirSold, play: viaPlay, offers };
      // Default to Pro Monthly while the one-song purchase is on sale (Pro first), else the best-value (highest) plan,
      // so the recommended choice is preselected. A choice no longer on sale is let go.
      const preferred = preferredPlan(planList, sub, forLimit, askedPlanId);
      setSelectedId((cur) =>
        cur && (planList.some((p) => p.id === cur) || choirSold.some((p) => p.id === cur)) ? cur : preferred?.id ?? null,
      );
      // Only a read that answered: a failed one leaves any cached list on screen but never starts a purchase from it.
      setLoadedOnce(true);
    } catch {
      // A failed load leaves the empty state; the retry button re-runs this.
    } finally {
      if (mounted.current) setLoading(false);
    }
  }, [forLimit, askedPlanId, userId, unlockJobId]);

  const onRefresh = useCallback(async () => {
    setRefreshing(true);
    try {
      // Reconcile and confirm any in-flight checkout with the provider, and refresh the plans
      const [sub] = await Promise.all([
        billingApi.confirm().catch(() => billingApi.mySubscription()),
        Promise.all([billingApi.plans(), billingApi.singlePlans(!play).catch(() => [] as Plan[])])
          // The same filter as the first load: through Google Play, only what it sells (never the pack).
          .then(([proList, singleList]) =>
            setPlans(
              withSingle(unlockJobId ? [] : proList, singleList).filter(
                (p) => !play || (offerFor(p, playOffers) !== undefined && !isSongPack(p)),
              ),
            ),
          )
          .catch(() => undefined),
      ]);
      if (!mounted.current) return;
      if (sub) {
        setSubscription(sub);
        if (sub.isActive) {
          refreshSubscription(true).catch(() => undefined);
        }
      }
    } finally {
      if (mounted.current) setRefreshing(false);
    }
  }, [refreshSubscription, play, playOffers, unlockJobId]);

  useEffect(() => {
    load();
  }, [load]);

  // Once per opening, with why it opened (the free limit, or a plan already named).
  useEffect(() => {
    void logPaywallViewed(unlockJobId ? "unlock" : forLimit ? "limit" : askedPlanId ? "plan" : "other");
    // From the route params: fixed for the screen's life.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  /** A plan tapped in the list (not the default the screen opens on). */
  function choosePlan(plan: Plan) {
    setSelectedId(plan.id);
    logAppEvent("plan_selected", { plan: plan.code });
  }

  // ── "What stopped you?": asked once per checkout that comes back unpaid (board g-checkout) ──
  const [exitAsk, setExitAsk] = useState<CheckoutExitAsk | null>(null);
  /** The checkout asked about: what the answer is posted with, and the plan "Try again" reopens. */
  const exitFor = useRef<{ reference: string; secondsOpen: number; planId: string } | null>(null);
  /** Read when the quick check answers, which is after this render. */
  const paymentCheckRef = useRef(paymentCheck);
  paymentCheckRef.current = paymentCheck;
  const songPlanRef = useRef<Plan | undefined>(undefined);

  /**
   * The page was closed without the provider's return and the quick check found no payment: report the return
   * (with how long the page was open) and, if the API says this checkout is one to ask about, raise the sheet.
   */
  const askWhy = useCallback(
    async (found: PaymentCheckResult, reference: string, seconds: number, plan: Plan | undefined) => {
      const asked = parseAsked(await AsyncStorage.getItem(ASKED_KEY).catch(() => null));
      if (!plan || !shouldReportReturn({ returned: false, check: found, reference, asked })) return;
      let reply: CheckoutExit;
      try {
        reply = await billingApi.checkoutExit(reference, { secondsOpen: seconds });
      } catch {
        return; // offline or refused: nothing recorded, so nothing to ask about
      }
      await AsyncStorage.setItem(ASKED_KEY, JSON.stringify(rememberAsked(asked, reference))).catch(() => undefined);
      if (!reply.ask || !mounted.current || paymentCheckRef.current === "confirming") return;
      const song = songPlanRef.current;
      exitFor.current = { reference, secondsOpen: seconds, planId: plan.id };
      setExitAsk({
        reference,
        currency: reply.currency,
        price: formatPrice(reply.amountMinor, reply.currency),
        songPrice: song ? formatPrice(song.amountMinor, song.currency) : null,
        buyingSong: plan.interval === "single",
        keptMinutes: reply.keptMinutes,
      });
    },
    [],
  );

  /**
   * A plan chosen from an older read of what Google Play sells: said, rather than Pay doing nothing. The way out is a
   * button, the same read pull-to-refresh makes: a gesture named in a sentence is one few find.
   */
  function notOnPlay() {
    showDialog({
      title: "Not on sale in Google Play",
      message: "Google Play isn't selling this plan right now. Check again, or choose another plan.",
      icon: "problem",
      actions: [
        { label: "Choose another", style: "cancel" },
        { label: "Check again", onPress: () => void onRefresh() },
      ],
    });
  }

  /**
   * The Android purchase (board h-play 02): Google's own sheet, then the server, which asks Google before anything is
   * granted, then the welcome the provider shows once the membership has moved on.
   */
  async function buyWithPlay(plan: Plan) {
    const offer = offerFor(plan, playOffers);
    if (!offer) {
      notOnPlay();
      return;
    }
    if (!user) return;
    setBusy(true);
    beginCheckout(plan.id, subscription, plan.interval === "single", Boolean(plan.choirSeats));
    logAppEvent("play_purchase_started", { plan: plan.code });
    const outcome = await buyOnPlay(offer, user.id);
    logAppEvent("play_purchase_result", { plan: plan.code, result: outcome.kind, ...("code" in outcome && outcome.code ? { code: outcome.code } : {}) });
    if (outcome.kind !== "purchased") {
      abandonCheckout();
      if (mounted.current) setBusy(false);
      if (outcome.kind === "pending")
        showDialog({
          title: "Payment pending",
          message: "Google Play is waiting for your payment to go through. Pro unlocks the moment it does.",
          icon: "clock",
        });
      else if (outcome.kind === "unavailable")
        showDialog({
          title: "Google Play couldn't open",
          message: "Nothing was charged. Please try again in a moment.",
          icon: "problem",
          tone: "danger",
        });
      // The sheet opened and Google refused it (a declined card, say): not a Play that "couldn't open".
      else if (outcome.kind === "failed")
        showDialog({
          title: "The purchase didn't go through",
          message: "Nothing was charged. Check your payment method in Google Play, or try again.",
          icon: "problem",
          tone: "danger",
        });
      return;
    }
    try {
      await registerPlayPurchase(outcome.purchase);
      logAppEvent("play_purchase_registered", { plan: plan.code });
      // The server has it: the provider's next read sees the membership move on and shows the welcome.
      watchPayment();
    } catch (e) {
      abandonCheckout();
      playRefusal(e, offer.productId);
    } finally {
      if (mounted.current) setBusy(false);
    }
  }

  /** Restore purchases (board h-play 01/04): whatever this phone's Google account bought, handed to the server. */
  async function restore() {
    setRestoring(true);
    const found = await restorePlayPurchases(true);
    logAppEvent("purchases_restored", { restored: found.restored, other_account: Boolean(found.otherAccount), failed: Boolean(found.failed) });
    if (!mounted.current) return;
    setRestoring(false);
    if (found.restored > 0) {
      // Pro that has just arrived is welcomed by the provider, as any payment made away from this screen is.
      await refreshSubscription(false).catch(() => undefined);
      if (subscription?.isActive || !found.subscription?.isActive)
        showToast("Your Google Play purchases are up to date.");
      load();
      return;
    }
    if (found.otherAccount) {
      playRefusal({ code: "BILLING_PLAY_OTHER_ACCOUNT" }, null);
    } else if (found.failed) {
      showDialog({
        title: "Couldn't check just now",
        message: "Your purchases are safe with Google. Please try again in a minute.",
        icon: "problem",
        tone: "danger",
      });
    } else {
      showDialog({
        title: "Nothing to restore",
        message:
          "This phone's Google account has no NoteFusion purchase. If you paid with another Google account, switch to it in Google Play and try again.",
      });
    }
  }

  function playRefusal(e: unknown, productId: string | null) {
    const err = (e as { code?: string })?.code ? (e as { code: string }) : toApiError(e);
    if (err.code === "BILLING_PLAY_OTHER_ACCOUNT") {
      showDialog({
        title: "This purchase is on another account",
        message:
          "This Google Play purchase was bought while signed in to a different NoteFusion account. Sign in to that account to use it, or cancel it in Google Play.",
        actions: [
          { label: "Manage in Google Play", onPress: () => void Linking.openURL(manageUrl(productId)) },
          { label: "OK", style: "cancel" },
        ],
      });
      return;
    }
    showDialog({
      title: "Couldn't confirm your purchase",
      message: "Your purchase is safe with Google Play. It is confirmed the next time you open NoteFusion.",
      icon: "problem",
      tone: "danger",
    });
  }

  function payAgainAnyway(): Promise<boolean> {
    return new Promise((resolve) => {
      showDialog({
        title: "Your last payment is still being confirmed",
        message: pendingCheckout?.single
          ? "It usually lands within a few minutes, and your song unlocks by itself. Paying again now could charge you twice."
          : "It usually lands within a few minutes, and Pro unlocks by itself. Paying again now could charge you twice.",
        icon: "clock",
        actions: [
          { label: "Wait for it", style: "cancel", onPress: () => resolve(false) },
          { label: "Pay again anyway", onPress: () => resolve(true) },
        ],
        // Swiped away or Back: the sheet resolves its cancel action, so this is "Wait for it".
      });
    });
  }

  async function handleUpgrade(planId: string | null = selectedId) {
    if (!planId || busyRef.current) return;
    busyRef.current = true;
    try {
      await upgrade(planId);
    } finally {
      busyRef.current = false;
    }
  }

  async function upgrade(planId: string) {
    const plan = plans.find((p) => p.id === planId) ?? choirPlans.find((p) => p.id === planId);
    const single = plan?.interval === "single";
    const choir = choirPlans.some((p) => p.id === planId);
    logAppEvent("checkout_started", { plan: plan?.code, via: play ? "google_play" : "web", single, choir });
    if (play) {
      if (plan) await buyWithPlay(plan);
      else notOnPlay();
      return;
    }
    // A payment still being confirmed brings the plans back after a minute; paying again then would charge twice
    // once the first lands, so it is a choice made knowingly, never a tap on a button that looks ready.
    if (paymentCheck === "delayed" && pendingCheckout && !(await payAgainAnyway())) return;
    setBusy(true);
    try {
      // Unlock this song: the payment unlocks this job as it lands (the server checks it is this account's, locked).
      const forJob = single && unlockJobId ? unlockJobId : undefined;
      const session = await billingApi.checkout(planId, forJob);
      if (!session || !session.checkoutUrl) {
        setBusy(false);
        showDialog({
          title: "Checkout didn't open",
          message: "We couldn't open checkout. Check your connection and try again.",
          icon: "problem",
          tone: "danger",
        });
        return;
      }

      // Before the browser opens: what the provider compares the server's answer against, so a
      // member adding time is told apart from one whose checkout simply closed.
      beginCheckout(planId, subscription, single, choir, forJob);
      logAppEvent("checkout_opened", { plan: plan?.code, reference: session.reference });

      // Open Paystack hosted checkout in the in-app browser sheet. Every outcome —
      // returned via the deep link, dismissed, or the sheet failing to open — falls
      // through to watching for the payment, because none of them is evidence either way
      // and only the server knows whether money moved.
      //
      // In particular a dismissal must NOT reopen checkout: paying and then swiping the
      // sheet away is ordinary behaviour, and showing that person Paystack a second time
      // reads as "your payment didn't work" at the exact moment it did.
      // Only the provider sending the browser back to the app says a payment was made; a sheet
      // closed by hand is still watched, quietly, so the plans stay usable for a second try.
      let returned = false;
      // Only a session the app watched close says how long the page was open and that it was closed by hand.
      let watchedClose = true;
      const openedAt = Date.now();
      try {
        const outcome = await WebBrowser.openAuthSessionAsync(session.checkoutUrl, RETURN_URL);
        returned = outcome.type === "success";
      } catch {
        watchedClose = false;
        await WebBrowser.openBrowserAsync(session.checkoutUrl).catch((e) => {
          // Neither browser would open, so nothing can have been paid: no wait to leave behind.
          abandonCheckout();
          throw e;
        });
      }
      const seconds = secondsOpen(openedAt, Date.now());
      // Back from the provider's page: sent back by it (`returned`) or closed by hand; payment is the server's to say.
      logAppEvent("checkout_returned", { plan: plan?.code, reference: session.reference, returned, sec: seconds, watched: watchedClose });

      // The provider confirms from here, and owns the welcome when the payment lands, so it
      // carries on if this screen is left. Closed by hand, its first answer is the quick check
      // "What stopped you?" waits on; never after the provider's own return.
      watchPayment(
        !returned,
        returned || !watchedClose
          ? undefined
          : (found) => void askWhy(found, session.reference, seconds, plan),
      );
      if (!mounted.current) return;
      setBusy(false);
    } catch (e) {
      if (!mounted.current) return;
      setBusy(false);
      // An earlier checkout turned out to be paid: nothing to buy, so the welcome, not an error.
      if (toApiError(e).code === "BILLING_PAYMENT_ALREADY_RECEIVED") {
        // For one song the snapshot's count is lowered by one, so the purchase already made reads as landed.
        beginCheckout(
          planId,
          single && subscription
            ? { ...subscription, boughtTranscriptionsTotal: (subscription.boughtTranscriptionsTotal ?? 1) - 1 }
            : choir && subscription
              ? { ...subscription, choirPeriodEndUtc: null } // the choir's period as it is now reads as landed
              : subscription,
          single,
          choir,
          single && unlockJobId ? unlockJobId : undefined,
        );
        watchPayment();
        return;
      }
      // Unlock this song, refused: unlocked meanwhile (another phone, the website), or a store's preview that stood in.
      const code = toApiError(e).code;
      if (code === "SONG_NOT_LOCKED" || code === "TRANS_PREVIEW_NOT_UNLOCKABLE") {
        showDialog({
          title: code === "SONG_NOT_LOCKED" ? "Nothing to unlock" : "This song can't be unlocked",
          message: toApiError(e).message,
          icon: "about",
          actions: [{ label: "OK", style: "cancel", onPress: () => navigation.canGoBack() && navigation.goBack() }],
        });
        return;
      }
      showDialog({
        title: "Checkout failed",
        message: toApiError(e).message,
        icon: "problem",
        tone: "danger",
      });
    }
  }

  // One badge on the paywall (board m-ux-medium P4a): "Best value" on Pro's year, when the year does save on paying by
  // the month (the plan it opens on, unless the one-song purchase is on sale and Pro Monthly leads).
  const bestValue = bestValuePlan(plans);
  /**
   * The year's "₦5,000 a month · save ₦30,000": from the server's prices on the website's checkout, from Google
   * Play's own on Android (audit M37), where it had none and "Best value" stood on the server's prices instead.
   */
  const noteForYear = (plan: Plan): string | null => {
    if (!play) return yearNote(plan, plans);
    if (plan.interval !== "yearly") return null;
    const monthly = plans.find((p) => p.interval === "monthly" && Boolean(p.choirSeats) === Boolean(plan.choirSeats));
    return playYearNote(offerFor(plan, playOffers), monthly ? offerFor(monthly, playOffers) : undefined);
  };
  const bestValueId = bestValue && noteForYear(bestValue) ? bestValue.id : undefined;
  const selected = plans.find((p) => p.id === selectedId) ?? choirPlans.find((p) => p.id === selectedId);
  const buyingChoir = choirPlans.some((p) => p.id === selectedId);
  // A member who chose "Add more Pro time" sees the plans: each payment covers one period, and a
  // new one starts when the current time ends.
  const [extending, setExtending] = useState(false);
  // "Start a choir" opens the same plans: its heading says so rather than "Add time".
  const [startingChoir, setStartingChoir] = useState(false);
  // Until this screen's own read lands, the app's copy of the membership says which screen this is, so a member's
  // title does not flip from "NoteFusion Pro" to "Membership" and the paywall's hero does not pop in once it does.
  const membership = subscription ?? liveSubscription ?? null;
  // Pro paused on Google Play's account hold shows the member screen with its fix, not the plans.
  const onHold = play && isOnHold(membership);
  const isActive = ((membership?.isActive ?? false) || onHold) && !extending;
  // A member looking at the plans: Back (the header's, Android's button or gesture) returns to the member view, not
  // out of the screen, which read as the time-adding having been the whole page.
  const backToMember = useRef(false);
  backToMember.current = extending && ((membership?.isActive ?? false) || onHold);
  useEffect(
    () =>
      navigation.addListener("beforeRemove", (e: any) => {
        // Only a step back: the screen replaced by the choir after a purchase still goes.
        const type = e.data?.action?.type;
        if (!backToMember.current || (type !== "GO_BACK" && type !== "POP")) return;
        e.preventDefault();
        backToMember.current = false;
        setExtending(false);
        setStartingChoir(false);
      }),
    [navigation],
  );
  // Opened to buy a plan at once (`buy`): its checkout starts once, after this opening's read of what is on sale and
  // of the membership, exactly as Pay would start it. A member, or a plan no longer on sale, is left on the screen.
  const buyStarted = useRef(false);
  useEffect(() => {
    if (!buyAsked || buyStarted.current || !loadedOnce) return;
    buyStarted.current = true;
    if (isActive || !plans.some((p) => p.id === buyAsked)) return;
    void handleUpgrade(buyAsked);
    // handleUpgrade reads this render's plans, membership and seller.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [buyAsked, loadedOnce, isActive, plans]);
  // The one-song purchase, for a free account only (the server hides it from members too). Pro first (lib/proFirst):
  // Pro Monthly leads with its value set against the song, and the song is listed, quietly under Pro, only once asked
  // for ("Just this one song?"), or when a limit sheet already chose it.
  const singlePlan = subscription?.isActive || extending ? undefined : plans.find(isOneSong);
  // Pay per song: five songs at once, listed beside the one song wherever it shows (never on Google Play), and only
  // while the switch is on for this account, so with it off this screen reads exactly as it did.
  const packPlan = singlePlan && !play && membership?.payPerSong ? plans.find(isSongPack) : undefined;
  songPlanRef.current = singlePlan;
  // Compared at the prices this screen charges: Google Play's own on Android.
  const asCharged = (p: Plan): Plan => {
    const o = play ? offerFor(p, playOffers) : undefined;
    return o?.amountMinor && o.currency ? { ...p, amountMinor: o.amountMinor, currency: o.currency } : p;
  };
  const pf = singlePlan ? proFirst(plans.filter((p) => !p.choirSeats && !isSongPack(p)).map(asCharged)) : null;
  const leadsPro = Boolean(pf?.applies);
  const [singleAsked, setSingleAsked] = useState(false);
  /** Pay per song is on for this account: a song bought unlocks a sheet, rather than paying for a transcription. */
  const payPerSong = Boolean(membership?.payPerSong);
  const packNote = unlockJobId
    ? `This song, and ${Math.max(0, (packPlan?.songs ?? 5) - 1)} more to unlock whenever you like`
    : `${packPlan?.songs ?? 5} songs to unlock whenever you like. They never expire.`;
  const singleShown = Boolean(singlePlan) && (!leadsPro || singleAsked || forLimit || singlePlan?.id === askedPlanId);
  const proFirstSeen = useRef(false);
  useEffect(() => {
    if (!leadsPro || proFirstSeen.current) return;
    proFirstSeen.current = true;
    void logAnalyticsEvent("pro_first_shown", { via: "upgrade" });
  }, [leadsPro]);
  // On Android a member opens the plans only to start a choir: Google Play renews their own Pro.
  const proPlans = play && extending ? [] : plans.filter((p) => p.interval !== "single");
  const buyingSong = selected?.interval === "single";
  // The chosen plan's price as the bar says it: Google Play's own on Android.
  const selectedPrice = selected
    ? offerFor(selected, playOffers)?.price ?? formatPrice(selected.amountMinor, selected.currency)
    : null;
  // The plans are on screen: the chosen plan's price and Pay sit in a bar pinned to the bottom (board l-ux-high 03a).
  const choosing = !loading && paymentCheck !== "confirming" && !isActive && (plans.length > 0 || choirPlans.length > 0);
  // The choir plans fold into one row when there is something else to choose; alone (a member starting a choir on
  // Android), they are the list.
  const foldChoir = proPlans.length > 0 || Boolean(singlePlan);
  const choirSorted = plansInOrder(choirPlans);
  const choirFrom = choirSorted[0];

  // The provider drops its checkout snapshot when the payment lands (it shows the welcome
  // itself): back to the member hub, re-read so it carries the new dates. One song bought goes
  // back to where the person was (the recorder, or the link still in its field) to use it.
  const hadPending = useRef<{ single: boolean; bought: number; choir: boolean; unlockJobId?: string } | null>(null);
  useEffect(() => {
    if (pendingCheckout) {
      hadPending.current = {
        single: Boolean(pendingCheckout.single),
        bought: pendingCheckout.bought ?? 0,
        choir: Boolean(pendingCheckout.choir),
        unlockJobId: pendingCheckout.unlockJobId,
      };
    } else if (hadPending.current) {
      const was = hadPending.current;
      hadPending.current = null;
      backToMember.current = false;
      setExtending(false);
      setStartingChoir(false);
      // Bought from Unlock this song: back to the sheet once the job reads whole (the payment unlocks it as it lands;
      // a few reads at most), where it opens whole.
      if (was.single && was.unlockJobId && (liveSubscription?.boughtTranscriptionsTotal ?? 0) > was.bought) {
        void logAnalyticsEvent("unlock_paid");
        void untilWhole(was.unlockJobId).then(() => {
          if (mounted.current && navigation.canGoBack()) navigation.goBack();
        });
        return;
      }
      if (was.single && (liveSubscription?.boughtTranscriptionsTotal ?? 0) > was.bought && navigation.canGoBack()) {
        navigation.goBack();
        return;
      }
      // A choir bought: on to the choir, where the invite link is.
      if (was.choir && liveSubscription?.choirPeriodEndUtc) {
        navigation.replace("Choir");
        return;
      }
      load();
    }
  }, [pendingCheckout, load, liveSubscription, navigation]);

  /** Reads the unlocked job until it is whole (pay per song), at most five times a second apart; it never throws. */
  async function untilWhole(jobId: string) {
    for (let i = 0; i < 5; i++) {
      const whole = await transcriptionsApi
        .getJob(jobId)
        .then((j) => j.access?.state === "whole")
        .catch(() => false);
      if (whole || !mounted.current) return;
      await new Promise((r) => setTimeout(r, 1000));
    }
  }

  // ── Render ─────────────────────────────────────────────────────────────────

  /** What Pro brings: the same words before and after the plans load. */
  const featureList = (
    <Card style={styles.card}>
      {PRO_FEATURES.map((f, i) => (
        <View
          key={f.text}
          style={[styles.featureRow, i === 0 && styles.featureRowFirst]}
        >
          <View style={styles.featureIcon}>
            <Icon name={f.icon} size={16} color={colors.icon} />
          </View>
          <Text style={styles.featureText}>{f.text}</Text>
        </View>
      ))}
    </Card>
  );

  return (
    <View style={styles.flex}>
      <Screen
        scroll
        contentStyle={styles.screen}
        refreshControl={
          <RefreshControl
            refreshing={refreshing}
            onRefresh={onRefresh}
            tintColor={colors.accent}
            colors={[colors.accent]}
          />
        }
      >
        {/* ── Header: the app's shared back button (board n-ux-low Q2b g). A member's page opens as Settings and
            Notifications do, with its title under it; the paywall keeps its title beside it. ── */}
        {isActive || backToMember.current ? (
          <View style={[styles.memberHead, !isActive && styles.extendHead]}>
            <BackButton />
            <PageTitle>{isActive ? "Membership" : startingChoir ? "Start a choir" : "Add time"}</PageTitle>
          </View>
        ) : (
          <View style={styles.headerRow}>
            <BackButton />
            <View style={styles.titleBlock}>
              <Text style={styles.titleLabel}>{unlockJobId ? "NoteFusion" : "Membership"}</Text>
              <Text style={styles.titleMain} accessibilityRole="header">
                {unlockJobId ? "Your song" : "NoteFusion Pro"}
              </Text>
            </View>
          </View>
        )}

        {/* ── Hero badge (only on paywall when not active), there from the first frame ── */}
        {!isActive && !backToMember.current && (
          <View style={styles.hero}>
            <LinearGradient
              colors={gradients.brand}
              start={{ x: 0, y: 0 }}
              end={{ x: 1, y: 1 }}
              style={styles.heroBadge}
            >
              <BrandMark size={34} color="#FFFFFF" waveColor="rgba(255,255,255,0.7)" />
            </LinearGradient>
            <Text style={styles.heroTitle} accessibilityRole="header">
              {unlockJobId ? "Unlock this song" : "Unlock everything"}
            </Text>
            {/* What Pro is, no more: hummed tunes are never counted, whole songs are twenty a month (PRO_FEATURES).
                Unlock this song says what that one song opens (lib/songAccess `unlockLine`). */}
            <Text style={styles.heroSub}>
              {unlockJobId
                ? `${unlockLead ?? "The whole song, its playback and the parts"}, yours for good.`
                : "Unlimited hummed tunes, twenty whole songs a month, and every download."}
            </Text>
          </View>
        )}

        {/* ── Payment not confirmed after the quick checks: the provider keeps asking ── */}
        {!loading && paymentCheck === "delayed" && (
          <View style={styles.confirmNote}>
            <Icon name="clock" size={18} color={colors.icon} />
            <View style={styles.confirmNoteBody}>
              <Text style={styles.confirmNoteText}>
                {pendingCheckout?.single
                  ? "Your payment is still being confirmed. Your song unlocks automatically the moment it lands."
                  : "Your payment is still being confirmed. Pro unlocks automatically the moment it lands."}
              </Text>
              {/* Asks the provider now, as pull-to-refresh does, for someone who will not wait or does not know the gesture. */}
              <Button
                label="Check again"
                variant="text"
                size="sm"
                onPress={() => void onRefresh()}
                loading={refreshing}
                style={styles.confirmNoteAction}
              />
            </View>
          </View>
        )}

        {loading ? (
          <>
            {/* The perks are fixed words: shown while the plans load, so the plans arrive under them. */}
            {!isActive && !unlockJobId ? featureList : null}
            <View style={styles.loadingBlock}>
              <PlanCardSkeleton />
              <PlanCardSkeleton />
            </View>
          </>
        ) : paymentCheck === "confirming" ? (
          // The provider is asking the server; there is nothing to press until it answers.
          <Card style={styles.card}>
            <View style={styles.confirmBlock}>
              <ActivityIndicator color={colors.accent} />
              <Text style={styles.confirmTitle}>
                {play ? "Confirming with Google Play…" : "Confirming your payment…"}
              </Text>
              <Text style={styles.confirmText}>This usually takes a few seconds.</Text>
            </View>
          </Card>
        ) : isActive ? (
          <ActiveState
            subscription={membership!}
            onAndroid={play}
            onExtend={() => setExtending(true)}
            // The choir's plans, its first chosen (audit M39): this opened the Pro paywall with Pro's year
            // preselected, the choir folded into one row, so one tap on Pay bought Pro time instead.
            onStartChoir={() => {
              setExtending(true);
              setStartingChoir(true);
              const first = plansInOrder(choirPlans)[0];
              if (first) setSelectedId(first.id);
              setChoirOpen(true);
            }}
            onOpenChoir={() => navigation.navigate("Choir")}
            onHelp={() => setHelpOpen(true)}
            onChanged={() => {
              load();
              // The shared provider drives the tab label and the gold ring, so it has to
              // hear about a cancellation too — not just this screen's local copy.
              refreshSubscription().catch(() => undefined);
            }}
          />
        ) : plans.length === 0 && choirPlans.length === 0 ? (
          <EmptyState
            onRetry={() => {
              setLoading(true);
              load();
            }}
          />
        ) : (
          <>
            {unlockJobId ? null : featureList}

            {/* ── Plan selector ────────────────────────────────────────────── */}
            <View style={styles.sectionHeader}>
              <Text style={styles.sectionTitle} accessibilityRole="header">Choose a plan</Text>
            </View>

            {/* One radio group: a screen reader hears the plans as one choice, not loose radios. */}
            <View accessibilityRole="radiogroup" accessibilityLabel="Choose a plan">
              {singlePlan && singleShown && !leadsPro ? (
                <PlanOption
                  plan={singlePlan}
                  priceLabel={offerFor(singlePlan, playOffers)?.price}
                  viaPlay={play}
                  title={planTitle(singlePlan)}
                  note={
                    unlockJobId
                      ? "The whole sheet, its playback and the parts"
                      : payPerSong
                        ? "One song to unlock, whenever you like. No subscription."
                        : "One more transcription, any recording or song link. No subscription."
                  }
                  selected={singlePlan.id === selectedId}
                  onSelect={() => choosePlan(singlePlan)}
                />
              ) : null}
              {packPlan && singleShown && !leadsPro ? (
                <PlanOption
                  plan={packPlan}
                  viaPlay={false}
                  title={planTitle(packPlan)}
                  note={packNote}
                  selected={packPlan.id === selectedId}
                  onSelect={() => choosePlan(packPlan)}
                />
              ) : null}

              {plansInOrder(proPlans).map((plan) => (
                <PlanOption
                  key={plan.id}
                  plan={plan}
                  priceLabel={offerFor(plan, playOffers)?.price}
                  viaPlay={play}
                  selected={plan.id === selectedId}
                  bestValue={plan.id === bestValueId}
                  // The year in money (board m-ux-medium P4b); Google Play's own prices say their own. Pro Monthly,
                  // leading, says what it is worth against the single song.
                  note={(leadsPro && plan.id === pf?.monthly?.id ? pf?.valueLine : null) ?? noteForYear(plan) ?? undefined}
                  onSelect={() => choosePlan(plan)}
                />
              ))}

              {/* The song (and, with pay per song, the pack after it), asked for: under Pro, quieter (lib/proFirst). */}
              {singlePlan && leadsPro ? (
                singleShown ? (
                  <PlanOption
                    plan={singlePlan}
                    priceLabel={offerFor(singlePlan, playOffers)?.price}
                    viaPlay={play}
                    title={planTitle(singlePlan)}
                    note={payPerSong ? "One song to unlock. No subscription." : "One more transcription. No subscription."}
                    selected={singlePlan.id === selectedId}
                    quiet
                    onSelect={() => {
                      void logAnalyticsEvent("pro_first_single_tap", { via: "upgrade" });
                      choosePlan(singlePlan);
                    }}
                  />
                ) : (
                  <View style={styles.revealRow}>
                    <Button
                      label={pf?.revealLabel ?? "Just this one song?"}
                      variant="text"
                      size="sm"
                      onPress={() => {
                        void logAnalyticsEvent("pro_first_single_reveal", { via: "upgrade" });
                        setSingleAsked(true);
                      }}
                    />
                  </View>
                )
              ) : null}
              {packPlan && leadsPro && singleShown ? (
                <PlanOption
                  plan={packPlan}
                  viaPlay={false}
                  title={planTitle(packPlan)}
                  note={packNote}
                  selected={packPlan.id === selectedId}
                  quiet
                  onSelect={() => choosePlan(packPlan)}
                />
              ) : null}
            </View>

            {/* ── The choir plan: one director pays, the whole choir is Pro ───── */}
            {choirFrom && foldChoir ? (
              <Touchable
                onPress={() => setChoirOpen(true)}
                style={[styles.planOption, buyingChoir && styles.planOptionSelected]}
                radius={radii.lg}
                accessibilityLabel={
                  buyingChoir && selected
                    ? `For choir directors, ${planTitle(selected)} chosen. Open the choir plans`
                    : "For choir directors. Open the choir plans"
                }
              >
                <View style={styles.featureIcon}>
                  <Icon name="choir" size={16} color={colors.icon} />
                </View>
                <View style={styles.planInfo}>
                  <Text style={styles.planName}>For choir directors</Text>
                  <Text style={styles.planNote}>
                    {buyingChoir && selected
                      ? `${planTitle(selected)} · ${selectedPrice} ${periodLabel(selected.interval, play)}`
                      : `Pro for you and ${choirFrom.choirSeats ?? 25} singers · from ${
                          offerFor(choirFrom, playOffers)?.price ?? formatPrice(choirFrom.amountMinor, choirFrom.currency)
                        } ${periodLabel(choirFrom.interval, play)}`}
                  </Text>
                </View>
                <Icon name="chevron" size={18} color={colors.textFaint} />
              </Touchable>
            ) : choirPlans.length > 0 ? (
              <>
                <View style={styles.sectionHeader}>
                  <Text style={styles.sectionTitle} accessibilityRole="header">For choir directors</Text>
                </View>
                <View accessibilityRole="radiogroup" accessibilityLabel="Choir plans">
                  {choirSorted.map((plan) => (
                    <ChoirPlanOption
                      key={plan.id}
                      plan={plan}
                      priceLabel={offerFor(plan, playOffers)?.price}
                      viaPlay={play}
                      selected={plan.id === selectedId}
                      onSelect={() => choosePlan(plan)}
                    />
                  ))}
                </View>
              </>
            ) : null}

            <Text style={styles.finePrint}>
              {selected
                ? play
                  ? playFinePrint(selected)
                  : webFinePrint(selected)
                : "Secure checkout opens in your browser. You'll return here automatically."}
            </Text>

            {play ? (
              <View style={styles.restoreRow}>
                <Button label="Restore purchases" variant="text" onPress={() => void restore()} loading={restoring} />
              </View>
            ) : null}

            {/* A quiet row, not a link in the fine print: the pay bar keeps its one action. */}
            <Touchable
              onPress={() => setHelpOpen(true)}
              style={styles.helpRow}
              scaleTo={0.99}
              accessibilityLabel="Questions? Help and refunds"
            >
              <Icon name="help" size={20} color={colors.icon} />
              <Text style={styles.helpRowText}>Questions? Help & refunds</Text>
              <Icon name="chevron" size={16} color={colors.textFaint} />
            </Touchable>
          </>
        )}

        <CheckoutExitSheet
          ask={exitAsk}
          onClose={() => setExitAsk(null)}
          onAnswer={(reason, note) => {
            const at = exitFor.current;
            if (!at) return;
            // Best effort: the answer on screen does not wait on it, and a lost one is only a missing row.
            billingApi
              .checkoutExit(at.reference, { secondsOpen: at.secondsOpen, reason, ...(note ? { note } : {}) })
              .catch(() => undefined);
          }}
          onTryAgain={() => {
            // The same plan: the server hands back the same checkout while it is kept.
            const at = exitFor.current;
            if (at) void handleUpgrade(at.planId);
          }}
          onSong={() => {
            const song = songPlanRef.current;
            if (!song) return;
            setSelectedId(song.id);
            void handleUpgrade(song.id);
          }}
        />

        <Sheet
          visible={helpOpen}
          onClose={() => closeHelp()}
          onClosed={() => {
            const run = afterHelp.current;
            afterHelp.current = null;
            run?.();
          }}
        >
          <SheetTitle>Questions about paying?</SheetTitle>
          <SheetMessage>{REFUND_LINE}</SheetMessage>
          <Group cardStyle={styles.helpGroup}>
            <Row
              icon="mail"
              label="Email us"
              value={HELP_EMAIL}
              onPress={() =>
                closeHelp(() =>
                  void Linking.openURL(
                    `mailto:${HELP_EMAIL}?subject=${encodeURIComponent("Help with a payment")}`,
                  ).catch(() => undefined),
                )
              }
            />
            <Row
              icon="terms"
              label="Refunds and terms"
              external
              onPress={() => closeHelp(() => void WebBrowser.openBrowserAsync(siteUrls.terms).catch(() => undefined))}
            />
            <Row icon="help" label="FAQ & Help" chevron onPress={() => closeHelp(() => navigation.navigate("Help"))} />
          </Group>
        </Sheet>

        <Sheet visible={choirOpen} onClose={() => setChoirOpen(false)}>
          <SheetTitle>For choir directors</SheetTitle>
          <SheetMessage>One director pays and the whole choir is Pro, with one shared library.</SheetMessage>
          <View accessibilityRole="radiogroup" accessibilityLabel="Choir plans">
            {choirSorted.map((plan) => (
              <ChoirPlanOption
                key={plan.id}
                plan={plan}
                priceLabel={offerFor(plan, playOffers)?.price}
                viaPlay={play}
                selected={plan.id === selectedId}
                onSelect={() => {
                  choosePlan(plan);
                  setChoirOpen(false);
                }}
              />
            ))}
          </View>
        </Sheet>
      </Screen>

      {/* ── The pay bar: the chosen plan's price and Pay, where the thumb is ── */}
      {choosing ? (
        <View style={[styles.payBar, { paddingBottom: Math.max(insets.bottom, spacing.md) }]}>
          {selected && selectedPrice ? (
            <View style={styles.payLine}>
              <Text style={styles.payPlan} numberOfLines={1}>{planTitle(selected)}</Text>
              {/* On the website's checkout, how long it lasts (board m-ux-medium P4b); Google Play's own labels stay. */}
              {play ? (
                <Text style={styles.payPrice}>
                  {selectedPrice}
                  <Text style={styles.planPeriod}> {periodLabel(selected.interval, play)}</Text>
                </Text>
              ) : (
                <Text style={styles.payUntil}>{paidUntilLine(selected, membership, new Date())}</Text>
              )}
            </View>
          ) : null}
          <Button
            label={
              selected && play
                ? playButtonLabel(
                    selected,
                    selectedPrice ?? formatPrice(selected.amountMinor, selected.currency),
                    subscription?.choirRole === "director",
                  )
                : selected
                  // What one payment buys, on the website's checkout (board m-ux-medium P4d).
                  ? payLabel(selected)
                  : "Upgrade"
            }
            icon={buyingSong ? "song" : buyingChoir ? "choir" : "pro"}
            onPress={() => void handleUpgrade()}
            loading={busy}
            disabled={!selectedId}
            block
          />
        </View>
      ) : null}
    </View>
  );
}

// ─── Sub-components ───────────────────────────────────────────────────────────

/**
 * The member hub (board n-ux-low Q2b g), drawn as Settings and Notifications are: each fact once — the plan, its state
 * and date, the songs left — then the one primary (Add more Pro time) with Cancel as a text button under it, what Pro
 * includes, and the choir in a group of its own. Profile already shows who is signed in, so this page does not.
 */
function ActiveState({
  subscription,
  onAndroid,
  onChanged,
  onExtend,
  onStartChoir,
  onOpenChoir,
  onHelp,
}: {
  subscription: Subscription;
  /** The Android app, which pays through Google Play only: no website time is sold or cancelled here. */
  onAndroid: boolean;
  onChanged: () => void;
  onExtend: () => void;
  onStartChoir: () => void;
  onOpenChoir: () => void;
  /** The paywall's "Help & refunds" sheet: a member asks about refunds as much as a buyer (audit M40). */
  onHelp: () => void;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const [canceling, setCanceling] = useState(false);
  const [showCancelModal, setShowCancelModal] = useState(false);
  const [cancelReason, setCancelReason] = useState<string | null>(null);

  // "20 Oct 2027", as the pay bar says a date (built by hand: Hermes on Android can ignore toLocaleDateString's options).
  const renews = subscription.currentPeriodEndUtc ? dayLabel(new Date(subscription.currentPeriodEndUtc)) : null;
  const canceled = subscription.status === "canceled";
  const lifetime = subscription.isLifetime;
  const isGift = subscription.isGift ?? false;
  // Pro through a choir alone: the plan shown is the choir's, and there is no membership of one's own to cancel.
  const viaChoir = Boolean(subscription.choirRole) && (subscription.planCode ?? "").startsWith("choir_");
  // Google Play renews this membership (board h-play 03): it is managed, fixed and cancelled in Google Play.
  const play = onAndroid ? playMemberState(subscription) : null;
  const paidOnWeb = onAndroid && subscription.billedThrough === "web";
  const openPlay = () => void Linking.openURL(manageUrl(subscription.storeProductId));
  // A singer's Pro is the choir's: their director renews it, so there is nothing for them to add. On Android time is
  // never sold here: Google Play renews its own memberships, and the app may not point elsewhere.
  const canAdd = !lifetime && !onAndroid && !(viaChoir && subscription.choirRole === "member");
  const canCancel = !lifetime && !isGift && !canceled && !viaChoir && !onAndroid;

  async function cancel() {
    setCanceling(true);
    setShowCancelModal(false);
    try {
      await billingApi.cancel();
      // The survey's answer rides on the event (none when skipped): the server takes no reason of its own.
      logAppEvent("membership_cancelled", { plan: subscription.planCode, reason: cancelReason });
      // Re-read rather than patch the local copy: the server decides how long access runs,
      // and this screen's whole job is to report that date accurately.
      onChanged();
      showDialog({
        title: "Membership cancelled",
        // Nothing bought on the website renews, so cancelling stops no charge (CancelSubscriptionCommand): it only marks
        // the membership as ending. Said as that, not as "nothing more is charged", which was true before the tap too.
        message: renews
          ? `Your membership is marked as ending. Pro stays active until ${renews}. Add time again whenever you like.`
          : "Your membership is marked as ending. Pro stays active until the end of your paid period.",
        icon: "done",
      });
    } catch (e) {
      showDialog({
        title: "Could not cancel",
        message: toApiError(e).message,
        icon: "problem",
        tone: "danger",
      });
    } finally {
      setCanceling(false);
    }
  }

  /** Opens the reason-survey modal — the actual cancel() only fires once
   *  the user confirms; picking a reason is optional. */
  function openCancelFlow() {
    setCancelReason(null);
    setShowCancelModal(true);
  }

  return (
    <View style={styles.hubContainer}>
      {/* ── A renewal Google Play could not take: the one amber note, a problem ── */}
      {play && playProblemNote(play) ? (
        <View style={styles.noticeWarning}>
          <Icon name="problem" size={18} color={colors.warning} />
          <Text style={styles.noticeWarningText}>{playProblemNote(play)}</Text>
        </View>
      ) : null}

      {/* ── The plan, its state and its date, and the songs left: each said once ── */}
      <Group style={styles.hubFirst}>
        <Row
          icon="pro"
          pro
          label={memberPlanLabel(subscription)}
          hint={play ? playStateLine(play, renews) : memberStateLine(subscription, renews)}
        />
        {play ? <Row icon="card" label="Paid through" value="Google Play" /> : null}
        {typeof subscription.songCreditsTotal === "number" ? (
          <Row
            icon="song"
            label="Songs this month"
            value={`${subscription.songCreditsRemaining ?? subscription.songCreditsTotal} of ${subscription.songCreditsTotal} left`}
          />
        ) : null}
      </Group>
      <GroupNote>
        {play
          ? playHint(play, renews)
          : paidOnWeb && !viaChoir
          ? "This Pro was bought on the NoteFusion website. When it ends, this phone offers Pro through Google Play."
          : lifetime
          ? "Lifetime access — there is nothing to renew or cancel. Invoices and receipts were sent to your email."
          : viaChoir
            ? subscription.choirRole === "member"
              ? `You have Pro through ${subscription.choirName}. Your choir director renews the choir's plan.`
              : "Your singers are Pro while the choir's plan runs. Each payment adds one period after the time left."
          : isGift
            ? "Complimentary access granted by the NoteFusion team. No payment method is linked or billed."
            : canceled
              ? "Nothing more is charged, and every saved sheet stays safe in your Library. Add time again whenever you like."
              : "Each payment covers one period and nothing renews without you. Added time starts when your current time ends. Receipts are in your email inbox."}
      </GroupNote>

      {/* ── The one primary, and Cancel quietly under it (nothing is lost: Pro runs to its date) ── */}
      {play || canAdd || canCancel ? (
        <View style={styles.hubActions}>
          {/* Google Play: the fix, the way back, or the page where it is managed. */}
          {play === "grace" || play === "hold" ? (
            <Button label="Fix payment in Google Play" icon="card" onPress={openPlay} />
          ) : play === "cancelled" ? (
            <Button label="Resubscribe in Google Play" variant="secondary" icon="sync" onPress={openPlay} />
          ) : play === "renewing" ? (
            <Button label="Manage in Google Play" variant="secondary" icon="external" onPress={openPlay} />
          ) : null}
          {canAdd ? <Button label={viaChoir ? "Add choir time" : "Add more Pro time"} icon="add" onPress={onExtend} /> : null}
          {canCancel ? (
            <Button
              label="Cancel membership"
              variant="text"
              onPress={openCancelFlow}
              loading={canceling}
              style={styles.hubCancel}
            />
          ) : null}
        </View>
      ) : null}

      {/* ── What Pro includes ── */}
      <Group title="Included with Pro">
        {PRO_BENEFITS.map((item) => (
          <Row key={item.title} icon={item.icon} label={item.title} hint={item.desc} />
        ))}
      </Group>

      {/* ── The choir apart, in its violet: not a third button among the billing ── */}
      <Group title="Choir">
        {subscription.choirRole ? (
          <Row icon="choir" choir label="My choir" hint={subscription.choirName ?? undefined} chevron onPress={onOpenChoir} />
        ) : (
          <Row
            icon="choir"
            choir
            label="Start a choir"
            hint="Pro for you and up to 25 singers, one shared library"
            chevron
            onPress={onStartChoir}
          />
        )}
      </Group>

      <Group title="Help">
        <Row icon="help" label="Help & refunds" chevron onPress={onHelp} />
      </Group>

      {/* ── Cancel Reason Survey Modal ───────────────────────────────── */}
      <CancelReasonModal
        visible={showCancelModal}
        renews={renews}
        selectedReason={cancelReason}
        onSelectReason={setCancelReason}
        onConfirm={cancel}
        onDismiss={() => setShowCancelModal(false)}
        canceling={canceling}
      />
    </View>
  );
}

const CANCEL_REASONS = [
  "Too expensive",
  "Not using it enough",
  "Missing features I need",
  "Found a better alternative",
  "Other",
] as const;

/**
 * The survey shown before the membership is cancelled, as a bottom sheet: the reasons are rows
 * you tap once, then "Cancel membership" confirms. A quiet pill, not a red one: nothing is lost,
 * Pro runs to its date. A reason is optional — the server takes none, so cancelling never
 * waits on one; it is sent with the "membership_cancelled" app event.
 */
function CancelReasonModal({
  visible,
  renews,
  selectedReason,
  onSelectReason,
  onConfirm,
  onDismiss,
  canceling,
}: {
  visible: boolean;
  renews: string | null;
  selectedReason: string | null;
  onSelectReason: (r: string) => void;
  onConfirm: () => void;
  onDismiss: () => void;
  canceling: boolean;
}) {
  return (
    <Sheet visible={visible} onClose={onDismiss}>
      <SheetTitle>Before you go…</SheetTitle>
      {/* What the tap changes, and only that: nothing renews by itself, so there is no charge for it to stop. */}
      <SheetMessage>
        {renews
          ? `Nothing renews by itself, so there is no charge to stop: Pro stays active until ${renews} either way, with no refund. Cancelling marks it as ending. Why are you cancelling? (optional)`
          : "Nothing renews by itself, so there is no charge to stop. Cancelling marks your membership as ending. Why are you cancelling? (optional)"}
      </SheetMessage>
      {CANCEL_REASONS.map((reason) => (
        <ChoiceRow
          key={reason}
          title={reason}
          selected={selectedReason === reason}
          onPress={() => onSelectReason(reason)}
        />
      ))}
      <SheetActions style={{ marginTop: spacing.sm }}>
        <Button label="Keep Pro" variant="text" onPress={onDismiss} />
        <Button
          label="Cancel membership"
          variant="secondary"
          onPress={onConfirm}
          loading={canceling}
        />
      </SheetActions>
    </Sheet>
  );
}

/** A choir plan as a plan row: in the "For choir directors" sheet, or the list when it is all there is. */
function ChoirPlanOption({
  plan,
  priceLabel,
  viaPlay,
  selected,
  onSelect,
}: {
  plan: Plan;
  priceLabel?: string;
  viaPlay: boolean;
  selected: boolean;
  onSelect: () => void;
}) {
  return (
    <PlanOption
      plan={plan}
      priceLabel={priceLabel}
      viaPlay={viaPlay}
      title={planTitle(plan)}
      note={`Pro for you and up to ${plan.choirSeats ?? 25} singers, one shared library.`}
      selected={selected}
      onSelect={onSelect}
    />
  );
}

/** A selectable plan row with a radio and price, and the "Best value" tab on the plan the paywall opens on. */
function PlanOption({
  plan,
  selected,
  bestValue = false,
  title,
  note,
  priceLabel,
  viaPlay,
  quiet = false,
  onSelect,
}: {
  plan: Plan;
  selected: boolean;
  /** The one badge on the paywall: a small tab on the card's top edge, so the plan's name keeps its line. */
  bestValue?: boolean;
  /** The price as Google Play shows it, on Android, instead of the plan's own. */
  priceLabel?: string;
  /** Sold through Google Play, which renews: the price is a rate there, and what one payment buys on the website. */
  viaPlay: boolean;
  /** Overrides the plan's own name, as "Just this song" does for the one-song purchase. */
  title?: string;
  /** A plain line under the price. */
  note?: string;
  /** The one-song purchase under Pro (Pro first): a smaller, quieter card. */
  quiet?: boolean;
  onSelect: () => void;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const period = periodLabel(plan.interval, viaPlay);

  return (
    <View>
      <Touchable
        onPress={onSelect}
        style={[styles.planOption, quiet && styles.planOptionQuiet, selected && styles.planOptionSelected]}
        // Flat surface fill and no shadow, so the ripple can be clipped to the card's
        // own corner radius rather than painting a square over it.
        radius={radii.lg}
        accessibilityRole="radio"
        accessibilityState={{ selected }}
        // Everything the card shows, badge and note included: "Pro Yearly, ₦60,000 for a year, best value. ₦5,000 a month · save …".
        accessibilityLabel={`${title ?? plan.name}, ${priceLabel ?? formatPrice(plan.amountMinor, plan.currency)} ${period}${bestValue ? ", best value" : ""}${note ? `. ${note}` : ""}`}
      >
        <View
          style={[styles.radio, selected && styles.radioSelected]}
        >
          {selected && <View style={styles.radioDot} />}
        </View>

        <View style={styles.planInfo}>
          <View style={styles.planTitleRow}>
            <Text style={styles.planName}>{title ?? plan.name}</Text>
          </View>
          <Text style={[styles.planPrice, quiet && styles.planPriceQuiet]}>
            {priceLabel ?? formatPrice(plan.amountMinor, plan.currency)}
            <Text style={styles.planPeriod}> {period}</Text>
          </Text>
          {note ? <Text style={styles.planNote}>{note}</Text> : null}
        </View>

        {selected && (
          <Icon name="check" size={20} color={colors.link} />
        )}
      </Touchable>
      {/* Beside the card rather than in it: the card clips to its corners for the ripple, and the tab stands proud. */}
      {bestValue ? (
        <View style={styles.bestTab} pointerEvents="none">
          <Text style={styles.bestTabText}>Best value</Text>
        </View>
      ) : null}
    </View>
  );
}

/** Shown when plans can't be loaded (offline, or billing not configured server-side). */
function EmptyState({ onRetry }: { onRetry: () => void }) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <Card style={styles.card}>
      <View style={styles.emptyBlock}>
        <Icon name="offline" size={28} color={colors.textFaint} />
        <Text style={styles.emptyText}>Plans couldn't be loaded right now.</Text>
        <Button label="Try again" variant="secondary" onPress={onRetry} />
      </View>
    </Card>
  );
}

// ─── Styles ──────────────────────────────────────────────────────────────────

const makeStyles = (c: Palette, s: Shadows) =>
  StyleSheet.create({
    flex: { flex: 1, backgroundColor: c.bg },
    screen: {
      paddingBottom: spacing.xxxl,
    },

    // ── Header ──────────────────────────────────────────────────────────────
    headerRow: {
      flexDirection: "row",
      alignItems: "center",
      marginTop: spacing.sm,
      marginBottom: spacing.xl,
    },
    titleBlock: {
      flex: 1,
      marginHorizontal: spacing.md,
    },
    titleLabel: {
      ...typography.caption,
      color: c.textFaint,
      textTransform: "uppercase",
      letterSpacing: 1,
      fontSize: 12,
    },
    titleMain: {
      ...typography.title,
      color: c.text,
      fontSize: 22,
      letterSpacing: -0.4,
      marginTop: 1,
    },

    // ── Hero ────────────────────────────────────────────────────────────────
    hero: {
      alignItems: "center",
      marginBottom: spacing.xl,
    },
    heroBadge: {
      width: 64,
      height: 64,
      borderRadius: radii.lg,
      alignItems: "center",
      justifyContent: "center",
      marginBottom: spacing.lg,
      ...s.glow,
    },
    // One heading scale: the hero a step under the page's title (22), never over it.
    heroTitle: {
      ...typography.title,
      color: c.text,
      fontSize: 20,
      letterSpacing: -0.4,
      textAlign: "center",
      marginBottom: spacing.xs,
    },
    heroSub: {
      ...typography.body,
      color: c.textMuted,
      textAlign: "center",
      fontSize: 15,
      lineHeight: 21,
      paddingHorizontal: spacing.md,
    },

    // ── Shared card ─────────────────────────────────────────────────────────
    card: {
      marginBottom: spacing.xl,
    },

    loadingBlock: {
      paddingVertical: spacing.md,
      gap: spacing.md,
    },

    // ── Feature list ────────────────────────────────────────────────────────
    featureRow: {
      flexDirection: "row",
      alignItems: "center",
      paddingTop: spacing.md,
    },
    featureRowFirst: {
      paddingTop: 0,
    },
    featureIcon: {
      width: 30,
      height: 30,
      borderRadius: radii.sm,
      backgroundColor: c.sheetTile,
      alignItems: "center",
      justifyContent: "center",
      marginRight: spacing.md,
    },
    featureText: {
      ...typography.body,
      color: c.text,
      fontSize: 15,
      flex: 1,
    },

    // ── Section header ──────────────────────────────────────────────────────
    sectionHeader: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.xs,
      marginBottom: spacing.sm,
    },
    sectionTitle: {
      ...typography.label,
      color: c.textMuted,
      fontSize: 12,
      fontFamily: fonts.bold,
      textTransform: "uppercase",
      letterSpacing: 1,
    },

    // ── Plan option ─────────────────────────────────────────────────────────
    planOption: {
      flexDirection: "row",
      alignItems: "center",
      backgroundColor: c.surface,
      borderWidth: 1.5,
      borderColor: c.border,
      borderRadius: radii.lg,
      padding: spacing.lg,
      marginBottom: spacing.md,
    },
    planOptionSelected: {
      borderColor: c.accent,
      backgroundColor: c.accentSoft,
    },
    radio: {
      width: 22,
      height: 22,
      borderRadius: 11,
      borderWidth: 2,
      borderColor: c.textFaint,
      alignItems: "center",
      justifyContent: "center",
      marginRight: spacing.md,
    },
    radioSelected: {
      borderColor: c.accent,
    },
    radioDot: {
      width: 10,
      height: 10,
      borderRadius: 5,
      backgroundColor: c.accent,
    },
    planInfo: {
      flex: 1,
    },
    planTitleRow: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.sm,
      marginBottom: 2,
    },
    planName: {
      ...typography.label,
      color: c.text,
      fontSize: 15,
    },
    /**
     * "Best value" on the card's top edge (board m-ux-medium P4a), in a neutral tile: in the selected blue it made a
     * second blue card beside the chosen one when the one-song purchase was preselected.
     */
    bestTab: {
      position: "absolute",
      top: -11,
      right: spacing.lg,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.controlEdge,
      borderRadius: radii.pill,
      paddingHorizontal: 10,
      paddingVertical: 3,
    },
    bestTabText: {
      fontFamily: fonts.bold,
      fontSize: 12,
      color: c.text,
    },
    planPrice: {
      ...typography.heading,
      color: c.text,
      fontSize: 18,
    },
    planPeriod: {
      ...typography.body,
      color: c.textMuted,
      fontSize: 13,
    },
    // The plans' notes are read, not glanced at: 13.5 in the muted grey (board m-ux-medium P4c); the terms are 15.
    planNote: {
      fontFamily: fonts.regular,
      fontSize: 13.5,
      lineHeight: 19,
      color: c.textMuted,
      marginTop: 3,
    },

    // ── The pay bar: the canvas under a hairline, pinned to the bottom ────────
    payBar: {
      gap: spacing.sm,
      paddingTop: spacing.md,
      paddingHorizontal: spacing.lg,
      backgroundColor: c.bg,
      borderTopWidth: StyleSheet.hairlineWidth,
      borderTopColor: c.border,
    },
    payLine: {
      flexDirection: "row",
      alignItems: "baseline",
      justifyContent: "space-between",
      gap: spacing.md,
    },
    payPlan: {
      ...typography.caption,
      color: c.textMuted,
      flexShrink: 1,
    },
    payPrice: {
      ...typography.label,
      color: c.text,
      fontSize: 15,
    },
    payUntil: {
      fontFamily: fonts.semibold,
      fontSize: 13.5,
      color: c.text,
    },
    // The terms are read line by line: 15 and from the left edge, as running text is, not a centred block.
    finePrint: {
      fontFamily: fonts.regular,
      fontSize: 15,
      lineHeight: 21,
      color: c.textMuted,
      marginTop: spacing.md,
      paddingHorizontal: spacing.xs,
    },
    planOptionQuiet: {
      paddingVertical: spacing.sm,
      backgroundColor: "transparent",
      borderStyle: "dashed",
    },
    planPriceQuiet: {
      fontSize: 16,
    },
    revealRow: {
      alignItems: "center",
      marginTop: spacing.xs,
    },
    restoreRow: {
      alignItems: "center",
      marginTop: spacing.sm,
    },
    /** "Questions? Help & refunds": a 52 px row between hairlines, under the terms. */
    helpRow: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.md,
      minHeight: 52,
      marginTop: 14,
      paddingHorizontal: spacing.xs,
      borderTopWidth: StyleSheet.hairlineWidth,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    helpRowText: {
      flex: 1,
      fontFamily: fonts.medium,
      fontSize: 15,
      color: c.text,
    },
    helpGroup: {
      backgroundColor: c.sheetRow,
    },

    // ── Confirming a payment ────────────────────────────────────────────────
    confirmBlock: {
      alignItems: "center",
      gap: spacing.sm,
      paddingVertical: spacing.lg,
    },
    confirmTitle: {
      ...typography.label,
      color: c.text,
      fontSize: 15,
    },
    confirmText: {
      ...typography.body,
      color: c.textMuted,
      fontSize: 13,
      textAlign: "center",
    },
    confirmNote: {
      flexDirection: "row",
      alignItems: "flex-start",
      gap: spacing.sm,
      backgroundColor: c.accentSoft,
      borderWidth: 1,
      borderColor: c.accentGlow,
      borderRadius: radii.lg,
      padding: spacing.md,
      marginBottom: spacing.xl,
    },
    confirmNoteBody: {
      flex: 1,
      alignItems: "flex-start",
    },
    /** The text button's word on the note's own left edge (its pad, 12). */
    confirmNoteAction: {
      marginLeft: -12,
      marginTop: spacing.xs,
    },
    confirmNoteText: {
      ...typography.body,
      alignSelf: "stretch",
      fontSize: 13,
      lineHeight: 19,
      color: c.text,
    },

    // ── Active Pro Member Hub ───────────────────────────────────────────────
    hubContainer: {
      marginBottom: spacing.md,
    },
    /** Settings' spacing: the back button a step under the safe area, the title under it. */
    memberHead: {
      marginTop: spacing.xs,
    },
    /** A member adding time: the plans start where the member hub's first group does. */
    extendHead: {
      marginBottom: 20,
    },
    hubFirst: {
      marginTop: 20,
    },
    /**
     * One primary, and Cancel as a text button under it with its word on the page's edge (the text pad, 12), 16 px
     * apart: at 4 a thumb meant for Add more Pro time could land on Cancel.
     */
    hubActions: {
      alignItems: "flex-start",
      gap: spacing.lg,
      marginTop: spacing.lg,
    },
    hubCancel: {
      marginLeft: -12,
    },

    // ── Notice callout ──────────────────────────────────────────────────────
    noticeWarning: {
      flexDirection: "row",
      alignItems: "flex-start",
      gap: spacing.sm,
      backgroundColor: c.warning + "12",
      borderWidth: 1,
      borderColor: c.warning + "35",
      borderRadius: radii.lg,
      padding: spacing.md,
      // Under the title, above the plan's group (which keeps its own 20 above it).
      marginTop: 20,
    },
    noticeWarningText: {
      ...typography.body,
      flex: 1,
      fontSize: 15,
      lineHeight: 21,
      color: c.text,
    },

    // ── Empty state ─────────────────────────────────────────────────────────
    emptyBlock: {
      alignItems: "center",
      gap: spacing.md,
      paddingVertical: spacing.lg,
    },
    emptyText: {
      ...typography.body,
      color: c.textMuted,
      fontSize: 14,
      textAlign: "center",
    },
  });

