/**
 * The Practice tab's one quiet stats line, under the header: the 3D flame and the streak's days, the heart and the
 * hearts left ("∞" on Pro), the jewel and the XP, the ribbon and the grade. Numbers in JetBrains Mono, tabular; the
 * objects carry the colour, so the words stay ink. A tap opens "Your progress" (`PracticeProgress`: the stat cards,
 * the week and the badges). Every number is the server's progress.
 *
 * When a take adds XP the number counts up to it and "+N XP" rises into it, and when it adds a day the flame hops
 * and the days roll over, once the take's marks have landed (`landsAt`). Reduce Motion: the new numbers, still.
 */

import React, { useEffect, useRef, useState } from "react";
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
import { Touchable } from "../Touchable";
import { Object3d } from "./Object3d";
import type { Hearts, PracticeProgress } from "../../api/types";
import { fonts, nightFonts, radii, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import { progressStrip } from "../../lib/practiceModes";
import { heartsA11y, heartsShown } from "../../lib/practiceProgress";
import { countAt } from "../../lib/practiceLook";

const COUNT_MS = 700;

export function PracticeTopBar({
  progress,
  hearts,
  grade,
  landsAt = 0,
  onOpenProgress,
}: {
  progress: PracticeProgress;
  /** The singer's hearts (lib/practiceHearts); none from an older server, when the line shows none. */
  hearts?: Hearts | null;
  /** The path's grade ("Grade 1"), else the level's name. */
  grade?: string | null;
  /** When the latest take's marks have landed (ms since the epoch): the counts wait for it. */
  landsAt?: number;
  onOpenProgress: () => void;
}) {
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const strip = progressStrip(progress);
  const week = progress.weeklyGoal;
  const heartsSaid = heartsA11y(hearts);
  const days = progress.streak.current;

  // The XP shown, counting up to the server's when it rises; "+N" rising into it.
  const [xpShown, setXpShown] = useState(progress.xp);
  const [gain, setGain] = useState(0);
  const lastXp = useRef(progress.xp);
  const rise = useSharedValue(0);
  useEffect(() => {
    const from = lastXp.current;
    const to = progress.xp;
    lastXp.current = to;
    if (to <= from || reduceMotion) {
      setXpShown(to);
      return;
    }
    let frame = 0;
    const wait = setTimeout(() => {
      setGain(to - from);
      rise.value = 0;
      rise.value = withTiming(1, { duration: 900, easing: Easing.out(Easing.cubic) });
      const start = Date.now();
      const step = () => {
        const t = (Date.now() - start) / COUNT_MS;
        setXpShown(countAt(from, to, t));
        if (t < 1) frame = requestAnimationFrame(step);
      };
      frame = requestAnimationFrame(step);
    }, Math.max(0, landsAt - Date.now()));
    return () => {
      clearTimeout(wait);
      cancelAnimationFrame(frame);
    };
    // A new total is what starts it; `landsAt` is read as it stands.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [progress.xp, reduceMotion]);

  // The flame hops and the day count rolls when the streak grows.
  const lastDays = useRef(days);
  const hop = useSharedValue(0);
  const roll = useSharedValue(1);
  useEffect(() => {
    const grew = days > lastDays.current;
    lastDays.current = days;
    if (!grew || reduceMotion) return;
    const after = Math.max(0, landsAt - Date.now()) + 200;
    hop.value = withDelay(
      after,
      withSequence(
        withTiming(-1, { duration: 120 }),
        withTiming(1, { duration: 220, easing: Easing.out(Easing.quad) }),
        withSpring(0, { damping: 9, stiffness: 220 }),
      ),
    );
    roll.value = 0;
    roll.value = withDelay(after + 120, withTiming(1, { duration: 320, easing: Easing.out(Easing.cubic) }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [days, reduceMotion]);

  const flameStyle = useAnimatedStyle(() => {
    const v = hop.value;
    // -1 crouch (squash), 1 the top of the hop (stretch), 0 at rest.
    return {
      transform: [
        { translateY: v > 0 ? -10 * v : 0 },
        { scaleX: v < 0 ? 1 + 0.18 * -v : 1 - 0.08 * v },
        { scaleY: v < 0 ? 1 - 0.2 * -v : 1 + 0.12 * v },
      ],
    };
  });
  const daysStyle = useAnimatedStyle(() => ({
    opacity: roll.value,
    transform: [{ translateY: (1 - roll.value) * 10 }],
  }));
  const gainStyle = useAnimatedStyle(() => ({
    opacity: rise.value < 0.75 ? Math.min(1, rise.value * 4) : (1 - rise.value) * 4,
    transform: [{ translateY: 14 - 22 * rise.value }],
  }));

  return (
    <Touchable
      onPress={onOpenProgress}
      radius={radii.md}
      scaleTo={0.99}
      accessibilityRole="button"
      accessibilityLabel={`${strip.label}${heartsSaid ? ` ${heartsSaid}.` : ""} ${week.daysDone} of ${week.target} days this week. Your progress`}
      style={styles.wrap}
    >
      <View style={styles.row}>
        <View style={styles.stat}>
          <Animated.View style={flameStyle}>
            <Object3d name="fire" size={20} />
          </Animated.View>
          <Animated.Text style={[styles.num, daysStyle]}>{days}</Animated.Text>
          <Text style={styles.unit}>{days === 1 ? "day" : "days"}</Text>
        </View>
        {hearts ? (
          <View style={styles.stat}>
            <Object3d name="heart" size={20} />
            <Text style={styles.num}>{hearts.unlimited ? "∞" : heartsShown(hearts)}</Text>
          </View>
        ) : null}
        <View style={styles.stat}>
          <Object3d name="jewel" size={20} />
          <Text style={styles.num} numberOfLines={1}>{grouped(xpShown)}</Text>
          <Text style={styles.unit}>XP</Text>
          {gain > 0 ? (
            <Animated.Text pointerEvents="none" style={[styles.gain, gainStyle]}>+{gain}</Animated.Text>
          ) : null}
        </View>
        <View style={[styles.stat, styles.shrink]}>
          <Object3d name="ribbon" size={20} />
          <Text style={styles.word} numberOfLines={1}>{grade || progress.level.name}</Text>
        </View>
      </View>
    </Touchable>
  );
}

function grouped(n: number): string {
  return String(Math.round(n)).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    wrap: { marginBottom: 12 },
    row: { flexDirection: "row", alignItems: "center", gap: 14, minHeight: 44 },
    stat: { flexDirection: "row", alignItems: "center", gap: 6 },
    shrink: { flexShrink: 1, minWidth: 0 },
    num: { fontFamily: nightFonts.mono, fontSize: 14, color: c.text, fontVariant: ["tabular-nums"] },
    unit: { fontFamily: fonts.regular, fontSize: 13, color: c.textMuted },
    word: { fontFamily: fonts.medium, fontSize: 14, color: c.text, flexShrink: 1 },
    gain: {
      position: "absolute",
      right: 0,
      top: -14,
      fontFamily: nightFonts.mono,
      fontSize: 12,
      color: c.successText,
    },
  });
