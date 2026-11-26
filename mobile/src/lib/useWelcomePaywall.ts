/**
 * The welcome paywall's runtime (the rule is lib/welcomePaywall, tested): Home asks it once its account is signed in,
 * the subscription has been read and the account's age is known, and it opens screens/WelcomePaywallScreen over Home
 * once per account on this phone, before Home's own sheets (lib/welcomePaywallHold keeps those waiting). The plans are
 * read first, as the Upgrade screen reads them (the region's set from the server, Google Play's own prices where Play
 * sells), and a paywall whose plans cannot be read is not shown.
 */
import AsyncStorage from "@react-native-async-storage/async-storage";
import { useIsFocused, useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";
import { useEffect } from "react";

import { billingApi } from "../api/endpoints";
import type { Plan } from "../api/types";
import type { RootStackParams } from "../navigation/types";
import { useAuth } from "./auth";
import { isDialogShowing } from "./dialog";
import { offerFor, sellsOnPlay, type PlayOffer } from "./playBilling";
import { loadPlayOffers, playBillingReady, usesPlayBilling } from "./playStore";
import { formatPrice } from "./price";
import { refreshProfilePicture, useAccountJoinedAt } from "./profilePicture";
import { useSubscription } from "./subscription";
import {
  shouldShowWelcomePaywall,
  welcomePaywallKey,
  welcomePaywallUndecided,
  welcomePlans,
  yearPerMonthMinor,
  yearSavePercent,
} from "./welcomePaywall";
import {
  isWelcomePaywallDecided,
  setWelcomePaywallAccount,
  setWelcomePaywallShowing,
  welcomePaywallDecided,
} from "./welcomePaywallHold";

/** One of the paywall's two plans, priced as it will be charged. */
export interface WelcomeChoice {
  plan: Plan;
  /** "₦60,000", "$79.00", or Google Play's own "₦60,000.00". */
  price: string;
}

export interface WelcomeOffer {
  userId: string;
  monthly: WelcomeChoice;
  yearly: WelcomeChoice;
  /** The year's "SAVE n%", or null when it cannot be worked out or saves nothing. */
  savePercent: number | null;
  /** The year's share of a month ("₦5,000"), or null when Play's price could not be read as a number. */
  yearPerMonth: string | null;
}

/** The offer the paywall opens with, read just before it opens. */
let current: WelcomeOffer | null = null;

export function welcomeOffer(userId: string | undefined): WelcomeOffer | null {
  return current && current.userId === userId ? current : null;
}

/**
 * Pro's month and year as the Upgrade screen would sell them now: the server's region set, and on Android, once Google
 * Play sells Pro, only what Play sells at Play's own price. Null when either cannot be had.
 */
async function loadWelcomeOffer(userId: string): Promise<WelcomeOffer | null> {
  const [plans, ready] = await Promise.all([billingApi.plans(), playBillingReady()]);
  const offers = ready ? await loadPlayOffers().catch(() => new Map<string, PlayOffer>()) : new Map<string, PlayOffer>();
  const viaPlay = sellsOnPlay(usesPlayBilling, ready, offers);
  const sold = viaPlay ? plans.filter((p) => offerFor(p, offers) !== undefined) : plans;
  const pair = welcomePlans(sold);
  if (!pair) return null;
  const amounts = (plan: Plan): { amountMinor?: number; currency?: string } => {
    if (!viaPlay) return { amountMinor: plan.amountMinor, currency: plan.currency };
    const o = offerFor(plan, offers);
    return { amountMinor: o?.amountMinor, currency: o?.currency };
  };
  const price = (plan: Plan): string =>
    viaPlay ? offerFor(plan, offers)?.price ?? formatPrice(plan.amountMinor, plan.currency) : formatPrice(plan.amountMinor, plan.currency);
  const month = amounts(pair.monthly);
  const year = amounts(pair.yearly);
  return {
    userId,
    monthly: { plan: pair.monthly, price: price(pair.monthly) },
    yearly: { plan: pair.yearly, price: price(pair.yearly) },
    savePercent: yearSavePercent(month, year),
    yearPerMonth:
      year.amountMinor && year.currency
        ? formatPrice(yearPerMonthMinor({ amountMinor: year.amountMinor, currency: year.currency }), year.currency)
        : null,
  };
}

async function seenHere(userId: string): Promise<boolean> {
  try {
    return (await AsyncStorage.getItem(welcomePaywallKey(userId))) !== null;
  } catch {
    return true; // storage refused: never risk showing it on every open
  }
}

/** One decision at a time. */
let deciding = false;

/** Called by Home: opens the welcome paywall over it when this account is due one (see the file's note). */
export function useWelcomePaywall(): void {
  const navigation = useNavigation<NativeStackNavigationProp<RootStackParams>>();
  const { user } = useAuth();
  const { isPro, known } = useSubscription();
  const joinedAt = useAccountJoinedAt(user?.id);
  const focused = useIsFocused();
  const userId = user?.id ?? null;

  useEffect(() => {
    setWelcomePaywallAccount(userId);
    // The account's age comes with the profile read; the header's avatar asks for it too (the read is shared).
    if (userId) void refreshProfilePicture(userId);
  }, [userId]);

  useEffect(() => {
    if (!userId || isWelcomePaywallDecided(userId) || deciding) return;
    if (welcomePaywallUndecided({ known, isPro, joinedAt })) return;
    if (!focused) return;
    deciding = true;
    void (async () => {
      try {
        const seen = await seenHere(userId);
        if (!shouldShowWelcomePaywall({ signedIn: true, known, isPro, joinedAt, now: Date.now(), seen })) {
          welcomePaywallDecided(userId);
          return;
        }
        const offer = await loadWelcomeOffer(userId).catch(() => null);
        // No plans to show: straight on to Home, and asked again on the next launch within the day.
        if (!offer) {
          welcomePaywallDecided(userId);
          return;
        }
        // Home was left, or something is over it, while the plans were read: not this session (the key is unwritten,
        // so the next launch within the day asks again), and Home's other sheets are let go.
        if (!navigation.isFocused() || isDialogShowing()) {
          welcomePaywallDecided(userId);
          return;
        }
        current = offer;
        await AsyncStorage.setItem(welcomePaywallKey(userId), "1").catch(() => undefined);
        welcomePaywallDecided(userId);
        setWelcomePaywallShowing(true);
        navigation.navigate("WelcomePaywall");
      } finally {
        deciding = false;
      }
    })();
  }, [userId, known, isPro, joinedAt, focused, navigation]);
}
