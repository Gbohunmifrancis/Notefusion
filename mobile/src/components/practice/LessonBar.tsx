/**
 * The lesson's result bar: once a take's marks have landed (`landsAt`) it slides up from the bottom, over the tab bar's
 * edge, with the take's result (Playful's stars, Focused's score), the XP it earned, the heart it cost if one, where the
 * lesson stands ("Drill 2 of 3") and the one button: Continue (the next drill's tune, count-in and take at once), "See
 * how it went" after the lesson's last, or Retry. When the take could not be marked or the next drill could not be read,
 * it carries that sentence with Retry instead, so the lesson never leaves a blank screen.
 *
 * Reduce Motion: it is simply there.
 */

import React, { useEffect, useState } from "react";
import { StyleSheet, Text, View, type LayoutChangeEvent } from "react-native";
import Animated, {
  Easing,
  useAnimatedStyle,
  useReducedMotion,
  useSharedValue,
  withDelay,
  withTiming,
} from "react-native-reanimated";
import { NightButton } from "../night/NightButton";
import { ProblemNote } from "../ProblemNote";
import { HeartLoss } from "./HeartLoss";
import { Object3d } from "./Object3d";
import type { GradeResult } from "../../api/types";
import { fonts, nightFonts, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import { starsFor } from "../../lib/practiceTrack";
import { LESSON_DRILLS } from "../../lib/practiceLesson";

export function LessonBar({
  grade,
  playful,
  done,
  error,
  buttonLabel,
  onPress,
  loading = false,
  landsAt = 0,
  bottom,
  onLayout,
}: {
  /** The take just marked, or null when it could not be. */
  grade: GradeResult | null;
  playful: boolean;
  /** Drills of the lesson marked so far. */
  done: number;
  /** What stopped the lesson, or null. */
  error: string | null;
  buttonLabel: string;
  onPress: () => void;
  loading?: boolean;
  /** When the take's marks land (ms since the epoch): the bar rises then. */
  landsAt?: number;
  /** Its distance from the screen's bottom (above the tab bar). */
  bottom: number;
  onLayout?: (e: LayoutChangeEvent) => void;
}) {
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const rise = useSharedValue(reduceMotion ? 1 : 0);
  /** Taps wait for the bar to have risen: while the marks land it is invisible and must not take a Continue. */
  const [risen, setRisen] = useState(reduceMotion);
  const key = grade?.sessionId ?? (error ? `error:${error}` : "none");

  useEffect(() => {
    if (reduceMotion) {
      rise.value = 1;
      setRisen(true);
      return;
    }
    rise.value = 0;
    setRisen(false);
    const wait = grade ? Math.max(0, landsAt - Date.now()) : 0;
    rise.value = withDelay(wait, withTiming(1, { duration: 280, easing: Easing.out(Easing.cubic) }));
    const t = setTimeout(() => setRisen(true), wait + 280);
    return () => clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, reduceMotion]);

  const style = useAnimatedStyle(() => ({
    opacity: rise.value,
    transform: [{ translateY: (1 - rise.value) * 80 }],
  }));

  const stars = grade ? starsFor(grade.score) : 0;
  const xp = grade?.reward?.xpGained ?? 0;
  const result = grade ? (playful ? `${"★".repeat(stars)}${"☆".repeat(3 - stars)}` : `${Math.round(grade.score)}`) : null;
  const spoken = grade
    ? `${playful ? `${stars} of 3 stars` : `Score ${Math.round(grade.score)}`}${xp > 0 ? `, ${xp} XP` : ""}. Drill ${done} of ${LESSON_DRILLS}.`
    : "";

  return (
    <Animated.View
      style={[styles.bar, { bottom }, style]}
      pointerEvents={risen ? "auto" : "none"}
      onLayout={onLayout}
      accessibilityLiveRegion="polite"
    >
      {grade ? (
        <View style={styles.top} accessible accessibilityLabel={spoken}>
          <Text style={[styles.result, playful && styles.stars]}>{result}</Text>
          {xp > 0 ? (
            <View style={styles.xp}>
              <Object3d name="jewel" size={18} />
              <Text style={styles.xpText}>+{xp} XP</Text>
            </View>
          ) : null}
          <Text style={styles.where}>Drill {Math.min(done, LESSON_DRILLS)} of {LESSON_DRILLS}</Text>
        </View>
      ) : null}
      {grade ? <HeartLoss sessionId={grade.sessionId} hearts={grade.hearts} /> : null}
      {error ? <ProblemNote sentence>{error}</ProblemNote> : null}
      <NightButton label={buttonLabel} variant="blue" onPress={onPress} loading={loading} />
    </Animated.View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    bar: {
      position: "absolute",
      left: 12,
      right: 12,
      gap: 10,
      paddingTop: 14,
      paddingBottom: 12,
      paddingHorizontal: 16,
      borderRadius: 20,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
      shadowColor: "#000",
      shadowOpacity: 0.18,
      shadowRadius: 16,
      shadowOffset: { width: 0, height: 6 },
      elevation: 8,
    },
    top: { flexDirection: "row", alignItems: "center", gap: 12 },
    result: { fontFamily: nightFonts.mono, fontSize: 22, lineHeight: 28, color: c.text },
    stars: { color: c.play, letterSpacing: 2 },
    xp: { flexDirection: "row", alignItems: "center", gap: 4 },
    xpText: { fontFamily: nightFonts.mono, fontSize: 15, color: c.text },
    where: { marginLeft: "auto", fontFamily: fonts.regular, fontSize: 13, color: c.textMuted },
  });
