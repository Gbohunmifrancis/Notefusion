/**
 * The lesson's summary, in the hero's place once its drills are sung (or early, when a free singer's hearts ran out):
 * the XP the lesson earned, how it went (Playful's stars, Focused's average), the streak, the reward track filling to
 * where the streak now stands, and each prize the lesson earned unwrapped with the chest's motion (it crouches, jumps,
 * lands, a shine crosses it, then the prize rises: "A free transcription is yours" with Use it now, which opens Record,
 * or "7 days of Pro are yours … Pro until …"). Out of hearts, the out-of-hearts card (an ad, Pro, the next heart's
 * clock) stands where a next drill would. The last take's "Watch an ad · double" waits here too, never between drills.
 * Done closes it, and only then may the break's ad be offered.
 *
 * Once, never looping; Reduce Motion: the end state, still.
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
import { Button } from "../Button";
import { NightButton } from "../night/NightButton";
import { Object3d } from "./Object3d";
import { OutOfHearts } from "./OutOfHearts";
import { DoubleXp } from "./DoubleXp";
import { PrizeTrack } from "./PrizeTrack";
import type { Hearts, PracticePrize, PracticeProgress, PrizeTrack as Track } from "../../api/types";
import type { DoublableTake } from "../../lib/usePracticeAd";
import { fonts, nightFonts, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import { LESSON_DRILLS, prizeUnwrap } from "../../lib/practiceLesson";
import { starsFor } from "../../lib/practiceTrack";

const CHEST = 44;
/** Each prize after the one before it, so two unwrap in turn. */
const PRIZE_STEP_MS = 900;

export function LessonSummary({
  xp,
  scores,
  playful,
  streak,
  fromStreak,
  track,
  prizes,
  outOfHearts,
  lastTake,
  pro = false,
  onProgress,
  onUseIt,
  onDone,
}: {
  /** The XP the lesson's takes earned. */
  xp: number;
  /** Each marked take's score, in order. */
  scores: number[];
  playful: boolean;
  /** The streak now, and where it stood when the lesson began. */
  streak: number;
  fromStreak: number;
  track: Track | null | undefined;
  /** The prizes the lesson's takes earned. */
  prizes: PracticePrize[];
  /** The hearts, when they ran out mid-lesson: the out-of-hearts card takes the next drill's place. */
  outOfHearts: Hearts | null;
  /** The lesson's last take: a free singer's "Watch an ad · double" offer for it waits for the summary. */
  lastTake: DoublableTake | null;
  /** A Pro member: a song prize is kept for later, with no Use it now (lib/practiceLesson `prizeUnwrap`). */
  pro?: boolean;
  onProgress: (p: PracticeProgress) => void;
  onUseIt: () => void;
  onDone: () => void;
}) {
  const styles = useThemedStyles(makeStyles);
  const n = scores.length;
  const how = n === 0
    ? "No drill marked this time"
    : playful
      ? `${scores.reduce((s, x) => s + starsFor(x), 0)} of ${n * 3} stars`
      : `Average score ${Math.round(scores.reduce((s, x) => s + x, 0) / n)}`;

  return (
    <View style={styles.card} accessibilityLiveRegion="polite">
      <Text style={styles.title} accessibilityRole="header">{outOfHearts ? "Out of hearts" : "Lesson done"}</Text>
      <Text style={styles.line}>
        {n} of {LESSON_DRILLS} drills sung · {how}
      </Text>

      <View style={styles.stats}>
        <View style={styles.stat} accessible accessibilityLabel={`${xp} XP this lesson`}>
          <Object3d name="jewel" size={24} />
          <Text style={styles.statText}>+{xp} XP</Text>
        </View>
        <View style={styles.stat} accessible accessibilityLabel={`${streak}-day streak`}>
          <Object3d name="fire" size={24} />
          <Text style={styles.statText}>{streak} {streak === 1 ? "day" : "days"}</Text>
        </View>
      </View>

      <PrizeTrack track={track} streak={streak} from={fromStreak} moving />

      {prizes.map((p, i) => (
        <PrizeUnwrap key={p.key} prize={p} pro={pro} delay={i * PRIZE_STEP_MS} onUseIt={onUseIt} styles={styles} />
      ))}

      {lastTake ? <DoubleXp take={lastTake} onProgress={onProgress} /> : null}

      {outOfHearts ? <OutOfHearts hearts={outOfHearts} onProgress={onProgress} /> : null}

      <NightButton label="Done" variant={outOfHearts ? "ghost" : "blue"} onPress={onDone} />
    </View>
  );
}

type Styles = ReturnType<typeof makeStyles>;

/** One prize: the chest crouches, jumps, lands and shines, then the prize rises from it. */
function PrizeUnwrap({
  prize, pro, delay, onUseIt, styles,
}: { prize: PracticePrize; pro: boolean; delay: number; onUseIt: () => void; styles: Styles }) {
  const reduceMotion = useReducedMotion();
  const words = prizeUnwrap(prize, pro);
  // -1 crouch, 1 the top of the jump, 0 at rest; the shine runs 0 → 1 across; the prize rises 0 → 1.
  const jump = useSharedValue(0);
  const shine = useSharedValue(0);
  const rise = useSharedValue(reduceMotion ? 1 : 0);

  useEffect(() => {
    if (reduceMotion) {
      rise.value = 1;
      return;
    }
    const after = 500 + delay;
    jump.value = withDelay(
      after,
      withSequence(
        withTiming(-1, { duration: 160, easing: Easing.out(Easing.quad) }),
        withTiming(1, { duration: 220, easing: Easing.out(Easing.cubic) }),
        withTiming(-0.5, { duration: 180, easing: Easing.in(Easing.quad) }),
        withSpring(0, { damping: 10, stiffness: 240 }),
      ),
    );
    shine.value = withDelay(after + 560, withTiming(1, { duration: 480, easing: Easing.inOut(Easing.quad) }));
    rise.value = withDelay(after + 700, withTiming(1, { duration: 600, easing: Easing.out(Easing.cubic) }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [reduceMotion]);

  const chestStyle = useAnimatedStyle(() => {
    const v = jump.value;
    return {
      transform: [
        { translateY: v > 0 ? -16 * v : 0 },
        { scaleX: v < 0 ? 1 + 0.16 * -v : 1 - 0.1 * v },
        { scaleY: v < 0 ? 1 - 0.18 * -v : 1 + 0.14 * v },
      ],
    };
  });
  const shineStyle = useAnimatedStyle(() => ({
    opacity: shine.value > 0 && shine.value < 1 ? 0.55 : 0,
    transform: [{ translateX: -CHEST + shine.value * CHEST * 2 }, { rotate: "20deg" }],
  }));
  const riseStyle = useAnimatedStyle(() => ({ opacity: rise.value, transform: [{ translateY: (1 - rise.value) * 10 }] }));

  return (
    <View style={styles.prize}>
      <Animated.View style={[styles.chest, chestStyle]}>
        <Object3d name="chest" size={CHEST} />
        <View style={styles.shineClip} pointerEvents="none">
          <Animated.View style={[styles.shine, shineStyle]} />
        </View>
      </Animated.View>
      <Animated.View style={[styles.prizeText, riseStyle]} accessible accessibilityLabel={`${words.title}. ${words.line}`}>
        <Text style={styles.prizeTitle}>{words.title}</Text>
        <Text style={styles.prizeLine}>{words.line}</Text>
        {words.action === "record" && words.actionLabel ? (
          <Button label={words.actionLabel} icon="mic" variant="secondary" size="sm" onPress={onUseIt} style={styles.useIt} />
        ) : null}
      </Animated.View>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      marginBottom: 12,
      padding: 20,
      gap: 14,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    title: { fontFamily: fonts.medium, fontSize: 22, lineHeight: 28, color: c.text },
    line: { fontFamily: fonts.regular, fontSize: 16, lineHeight: 23, color: c.textMuted, marginTop: -8 },
    stats: { flexDirection: "row", gap: 20 },
    stat: { flexDirection: "row", alignItems: "center", gap: 6 },
    statText: { fontFamily: nightFonts.mono, fontSize: 17, color: c.text },
    prize: {
      flexDirection: "row",
      alignItems: "flex-start",
      gap: 14,
      padding: 14,
      borderRadius: 14,
      borderWidth: 1,
      borderColor: c.success,
      backgroundColor: c.success + "14",
    },
    chest: { width: CHEST, height: CHEST },
    shineClip: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, overflow: "hidden", borderRadius: 8 },
    shine: { position: "absolute", top: -8, bottom: -8, width: 10, backgroundColor: "#FFFFFF" },
    prizeText: { flex: 1, minWidth: 0, gap: 2 },
    prizeTitle: { fontFamily: fonts.medium, fontSize: 16, lineHeight: 22, color: c.text },
    prizeLine: { fontFamily: fonts.regular, fontSize: 14, lineHeight: 20, color: c.textMuted },
    useIt: { alignSelf: "flex-start", marginTop: 6 },
  });
