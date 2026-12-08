import React, { useEffect, useRef, useState } from "react";
import { Image, StyleSheet, Text, View } from "react-native";
import Animated, {
  Easing,
  cancelAnimation,
  useAnimatedStyle,
  useReducedMotion,
  useSharedValue,
  withDelay,
  withSpring,
  withTiming,
  type SharedValue,
} from "react-native-reanimated";
import { Icon } from "./Icon";
import { Button } from "./Button";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "./Sheet";
import { fonts, type Palette } from "../design/theme";
import { useColors, useThemedStyles } from "../lib/theme";
import { PRO_FEATURES } from "../lib/proFeatures";
import { dayLabel } from "../lib/price";
import type { WelcomeKind } from "../lib/proWelcome";
import type { Subscription } from "../api/types";

export interface ProWelcome {
  subscription: Subscription;
  /** The account was already Pro (for a choir: the choir already ran) and this payment added time to it. */
  extended: boolean;
  /**
   * `song` for a one-song purchase: one more transcription, nothing about Pro. `choir` for a choir plan, which is the
   * choir's period whatever the director's own Pro does. Default `pro`.
   */
  kind?: WelcomeKind;
  /** Pay per song: the song was bought from Unlock this song, which the payment unlocked as it landed. */
  unlocked?: boolean;
}

/** The 3D crown (Icons8, "3D Fluency"; credited on the Help screen). Gold is Pro's, so only Pro and a choir show it. */
const CROWN = require("../../assets/pro/crown.webp");
const CROWN_SIZE = 148;
/** The crown waits for the sheet to rise (Sheet's 220 ms) before it rises itself. */
const CROWN_DELAY_MS = 180;
/** One gleam crosses it once the crown has settled. */
const GLEAM_DELAY_MS = CROWN_DELAY_MS + 520;
const GLEAM_MS = 800;
const EASE_IN_OUT = Easing.bezier(0.77, 0, 0.175, 1);

/** "Pro until 3 Nov 2026" (as the paywall says dates), or "Pro for life": a lifetime end date is a far-future sentinel. */
function untilLine(sub: Subscription): string | null {
  if (sub.isLifetime) return "Pro for life";
  if (!sub.currentPeriodEndUtc) return null;
  const date = dayLabel(new Date(sub.currentPeriodEndUtc));
  // Google Play renews it by itself (board h-play 02): the date is the next charge, not an end.
  return sub.autoRenews ? `renews ${date}` : `Pro until ${date}`;
}

/** "Sunday choir · Pro until 3 Nov 2026": the choir's own period, not the director's. */
function choirLine(sub: Subscription): string {
  const name = sub.choirName || "Your choir";
  return sub.choirPeriodEndUtc ? `${name} · Pro until ${dayLabel(new Date(sub.choirPeriodEndUtc))}` : name;
}

/**
 * A band of the crown's own shape in white, moving across it: the window (`overflow: hidden`) slides right while the
 * white crown inside slides left by as much, so the white stays on the crown and only the window moves. Plain views
 * and a tinted image, no mask, so it draws the same on every Android.
 */
function Glint({ centre, width, opacity }: { centre: SharedValue<number>; width: number; opacity: number }) {
  const window = useAnimatedStyle(() => ({ transform: [{ translateX: centre.value - width / 2 }] }));
  const inside = useAnimatedStyle(() => ({ transform: [{ translateX: width / 2 - centre.value }] }));
  return (
    <Animated.View pointerEvents="none" style={[glint.window, { width, opacity }, window]}>
      <Animated.Image source={CROWN} style={[glint.crown, glint.white, inside]} />
    </Animated.View>
  );
}

/**
 * The crown rises on a soft spring (opacity, a 16 dp lift, 0.92 → 1), then one gleam crosses it. Shown once per
 * payment, the rarest moment the app has, so it is the one that moves this much. Reduce Motion: a 200 ms fade, still.
 */
function Crown({ play }: { play: boolean }) {
  const reduceMotion = useReducedMotion();
  const rise = useSharedValue(0);
  const centre = useSharedValue(-CROWN_SIZE * 0.4);

  // Starts from the beginning each time the sheet opens; closing leaves it as it is, so it leaves with the sheet.
  useEffect(() => {
    if (!play) return;
    cancelAnimation(rise);
    cancelAnimation(centre);
    rise.value = 0;
    centre.value = -CROWN_SIZE * 0.4;
    if (reduceMotion) {
      rise.value = withDelay(CROWN_DELAY_MS, withTiming(1, { duration: 200 }));
      return;
    }
    rise.value = withDelay(CROWN_DELAY_MS, withSpring(1, { duration: 500, dampingRatio: 0.8 }));
    centre.value = withDelay(GLEAM_DELAY_MS, withTiming(CROWN_SIZE * 1.4, { duration: GLEAM_MS, easing: EASE_IN_OUT }));
  }, [play, reduceMotion, rise, centre]);

  const style = useAnimatedStyle(() => {
    const t = rise.value;
    return {
      opacity: Math.min(1, t * 1.6),
      transform: reduceMotion ? [] : [{ translateY: (1 - t) * 16 }, { scale: 0.92 + 0.08 * t }],
    };
  });

  return (
    <Animated.View style={[glint.box, style]} accessible={false} importantForAccessibility="no-hide-descendants">
      <Image source={CROWN} style={glint.crown} />
      {reduceMotion ? null : (
        <>
          <Glint centre={centre} width={CROWN_SIZE * 0.42} opacity={0.18} />
          <Glint centre={centre} width={CROWN_SIZE * 0.16} opacity={0.32} />
        </>
      )}
    </Animated.View>
  );
}

/**
 * The one moment a payment is acknowledged. Mounted by SubscriptionProvider, so it shows over
 * whatever screen the user is on when the payment lands — the checkout browser may have closed
 * minutes earlier and they have moved on.
 *
 * Pro and a choir: the 3D crown rising, a centred title and plan line, the perks as plain rows, one full-width pill.
 * A bought song keeps the plain sheet: a song mark on a neutral tile, as gold is Pro's crown alone.
 */
export function ProWelcomeModal({
  welcome,
  onClose,
  onAction,
}: {
  welcome: ProWelcome | null;
  onClose: () => void;
  /** The button's way on (`lib/proWelcome`), run once the sheet has gone; a swipe or the backdrop only closes it. */
  onAction?: (welcome: ProWelcome) => void;
}) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);

  // Retained through the exit, so the sheet leaves looking like itself.
  const [shown, setShown] = useState<ProWelcome | null>(welcome);
  useEffect(() => {
    if (welcome) setShown(welcome);
  }, [welcome]);
  /** The button's way on, waiting for the sheet to leave: one modal at a time on iOS. */
  const after = useRef<(() => void) | null>(null);

  const visible = welcome !== null && shown !== null;
  const sub = shown?.subscription;
  const song = shown?.kind === "song";
  const choir = shown?.kind === "choir";
  const until = sub && !song ? untilLine(sub) : null;
  const plan = sub?.planName || "NoteFusion Pro";

  const goOn = () => {
    const w = shown;
    after.current = w && onAction ? () => onAction(w) : null;
    onClose();
  };

  return (
    <Sheet
      visible={visible}
      onClose={onClose}
      onClosed={() => {
        const run = after.current;
        after.current = null;
        run?.();
      }}
    >
      {song ? (
        <>
          <SheetTitle
            leading={
              <View style={[styles.tile, { backgroundColor: c.sheetTile }]}>
                <Icon name="song" size={20} color={c.icon} />
              </View>
            }
          >
            {shown?.unlocked ? "Your song is unlocked" : "Your song is paid for"}
          </SheetTitle>
          {/* Pay per song: a song bought unlocks a sheet (this one, from Unlock this song; else any, later). */}
          <SheetMessage>
            {shown?.unlocked
              ? "The whole sheet, its playback and the parts, yours for good."
              : sub?.payPerSong
                ? "Open any of your sheets and press Unlock this song. Songs you buy never expire."
                : "One more transcription. Record, upload, or paste a song link: it never expires."}
          </SheetMessage>
          <SheetActions>
            <Button label={shown?.unlocked ? "See it" : sub?.payPerSong ? "Got it" : "Transcribe it"} onPress={goOn} />
          </SheetActions>
        </>
      ) : (
        <View style={styles.pro}>
          <Crown play={visible} />
          <Text style={styles.title} accessibilityRole="header">
            {choir
              ? shown?.extended
                ? "More choir time added"
                : "Your choir is Pro"
              : shown?.extended
                ? "More Pro time added"
                : "Welcome to Pro"}
          </Text>
          <Text style={styles.line}>
            {choir && sub
              ? `${choirLine(sub)}. Everyone who joins with your invite code is Pro too.`
              : until
                ? `${plan} · ${until}`
                : plan}
          </Text>
          <View style={styles.perks}>
            {PRO_FEATURES.map((f) => (
              <View key={f.text} style={styles.perk}>
                <Icon name={f.icon} size={20} color={c.text} />
                <Text style={styles.perkText}>{f.text}</Text>
              </View>
            ))}
          </View>
          <Button label={choir ? "Invite your singers" : "Start using Pro"} block onPress={goOn} />
        </View>
      )}
    </Sheet>
  );
}

const glint = StyleSheet.create({
  box: {
    width: CROWN_SIZE,
    height: CROWN_SIZE,
    alignSelf: "center",
  },
  crown: {
    width: CROWN_SIZE,
    height: CROWN_SIZE,
  },
  white: {
    tintColor: "#FFFFFF",
  },
  window: {
    position: "absolute",
    top: 0,
    left: 0,
    height: CROWN_SIZE,
    overflow: "hidden",
  },
});

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    tile: {
      width: 40,
      height: 40,
      borderRadius: 12,
      alignItems: "center",
      justifyContent: "center",
      backgroundColor: c.premiumSoft,
    },
    pro: {
      paddingTop: 4,
    },
    title: {
      marginTop: 14,
      fontFamily: fonts.bold,
      fontSize: 24,
      lineHeight: 30,
      letterSpacing: -0.5,
      color: c.text,
      textAlign: "center",
    },
    line: {
      marginTop: 6,
      fontFamily: fonts.regular,
      fontSize: 15,
      lineHeight: 22,
      color: c.textMuted,
      textAlign: "center",
    },
    perks: {
      gap: 14,
      marginTop: 22,
      marginBottom: 26,
    },
    perk: {
      flexDirection: "row",
      alignItems: "center",
      gap: 14,
    },
    perkText: {
      flex: 1,
      fontFamily: fonts.regular,
      fontSize: 15,
      lineHeight: 20,
      color: c.text,
    },
  });
