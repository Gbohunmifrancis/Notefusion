/**
 * The reward track under the hero: "Next prize", four dots for the streak's prizes (7 · 14 · 30 · 60 days), a thin
 * mint bar filled to the streak, and its one line (lib/practiceLesson `prizeLine`: "1 day to a free song"). An earned
 * dot is mint with a check, the next one ringed in blue, the rest quiet. Read off the server's `progress.prizes`; an
 * older server sends none and the track is not drawn.
 *
 * `moving` (the lesson's summary): the bar fills from where the streak stood to where it stands now and the dot it
 * reached pops, once, never looping. Reduce Motion: the end state, still.
 */

import React, { useEffect } from "react";
import { StyleSheet, Text, View } from "react-native";
import Animated, {
  Easing,
  useAnimatedStyle,
  useReducedMotion,
  useSharedValue,
  withDelay,
  withSequence,
  withSpring,
  withTiming,
} from "react-native-reanimated";
import { Icon } from "../Icon";
import type { PrizeTrack as Track } from "../../api/types";
import { fonts, nightFonts, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";
import { prizeLine } from "../../lib/practiceLesson";

const DOT = 22;
/** Mint as a wash (hex alpha on the palette's `success`), as the unit card's done dots. */
const MINT_WASH = "24";

/** How far along the bar a streak sits: each prize's dot a quarter further, the days between spread evenly. */
function filled(days: readonly number[], streak: number): number {
  if (days.length === 0) return 0;
  let from = 0;
  for (let i = 0; i < days.length; i++) {
    const to = days[i]!;
    if (streak < to) return (i + Math.max(0, streak - from) / Math.max(1, to - from)) / days.length;
    from = to;
  }
  return 1;
}

export function PrizeTrack({
  track,
  streak,
  moving = false,
  from,
}: {
  track: Track | null | undefined;
  /** The streak now, in days. */
  streak: number;
  /** The summary's track: it fills from `from` to `streak` once. */
  moving?: boolean;
  /** The streak before the lesson, where the moving bar starts. */
  from?: number;
}) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const days = track?.steps.map((s) => s.day) ?? [];
  const to = filled(days, streak);
  const start = moving && from != null ? filled(days, from) : to;
  const fill = useSharedValue(reduceMotion ? to : start);
  const pop = useSharedValue(1);
  const reached = track?.steps.find((s) => s.state === "earned" && s.day === streak)?.key ?? null;

  useEffect(() => {
    if (!moving || reduceMotion) {
      fill.value = to;
      return;
    }
    fill.value = start;
    fill.value = withDelay(300, withTiming(to, { duration: 700, easing: Easing.out(Easing.cubic) }));
    if (reached) pop.value = withDelay(1000, withSequence(withTiming(1.3, { duration: 140 }), withSpring(1, { damping: 7, stiffness: 260 })));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [to, moving, reduceMotion]);

  const fillStyle = useAnimatedStyle(() => ({ width: `${Math.round(fill.value * 1000) / 10}%` }));
  const popStyle = useAnimatedStyle(() => ({ transform: [{ scale: pop.value }] }));

  if (!track || track.steps.length === 0) return null;
  const line = prizeLine(track);
  return (
    <View style={styles.wrap} accessible accessibilityLabel={`Next prize. ${line ?? ""}`.trim()}>
      <View style={styles.head}>
        <Text style={styles.title}>Next prize</Text>
        {line ? <Text style={styles.line} numberOfLines={2}>{line}</Text> : null}
      </View>
      <View style={styles.road} importantForAccessibility="no-hide-descendants" accessibilityElementsHidden>
        <View style={styles.bar}>
          <Animated.View style={[styles.barFill, fillStyle]} />
        </View>
        {track.steps.map((s, i) => {
          const earned = s.state === "earned";
          const nextOne = s.state === "next";
          return (
            <View key={s.key} style={[styles.stop, { left: `${((i + 1) / track.steps.length) * 100}%` }]}>
              <Animated.View
                style={[styles.dot, earned && styles.dotEarned, nextOne && styles.dotNext, s.key === reached && popStyle]}
              >
                {earned ? <Icon name="check" size={12} color={c.successText} /> : null}
              </Animated.View>
              <Text style={[styles.day, nextOne && styles.dayNext]}>{s.day}</Text>
            </View>
          );
        })}
      </View>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    wrap: {
      marginBottom: 12,
      paddingTop: 14,
      paddingBottom: 10,
      paddingHorizontal: 20,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    head: { flexDirection: "row", alignItems: "baseline", justifyContent: "space-between", gap: 8 },
    title: { fontFamily: fonts.medium, fontSize: 15, lineHeight: 20, color: c.text },
    line: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted, flexShrink: 1, textAlign: "right" },
    // The stops hang off the bar, their day under each; the last stop's right half sits in the card's padding.
    road: { height: DOT + 22, marginTop: 10, marginRight: DOT / 2 },
    bar: { position: "absolute", left: 0, right: 0, top: DOT / 2 - 2, height: 4, borderRadius: 2, backgroundColor: c.surfaceAlt, overflow: "hidden" },
    barFill: { height: 4, borderRadius: 2, backgroundColor: c.success },
    stop: { position: "absolute", top: 0, width: DOT + 16, marginLeft: -(DOT + 16) / 2, alignItems: "center" },
    dot: {
      width: DOT,
      height: DOT,
      borderRadius: DOT / 2,
      borderWidth: 1.5,
      borderColor: c.border,
      backgroundColor: c.surface,
      alignItems: "center",
      justifyContent: "center",
    },
    dotEarned: { borderColor: c.success, backgroundColor: c.success + MINT_WASH },
    dotNext: { borderColor: c.primary },
    day: { marginTop: 4, fontFamily: nightFonts.mono, fontSize: 12, color: c.textMuted },
    dayNext: { color: c.accent },
  });
