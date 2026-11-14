/**
 * The result's short beat when a marked take cost a heart (the spec's "the heart empties"): the game's pink heart and
 * "−1 ♥︎ · 3 left", or "Out of hearts", one quiet line with the marks (lib/practiceProgress `heartLost`, against the hearts
 * held before the take, lib/heartsState `heartsBefore`). It fades in, or simply shows under Reduce Motion; never a dialog.
 */

import React, { useEffect, useMemo, useRef } from "react";
import { Animated, StyleSheet, Text } from "react-native";
import { useReducedMotion } from "react-native-reanimated";
import type { Hearts } from "../../api/types";
import { Icon } from "../Icon";
import { heartLost } from "../../lib/practiceProgress";
import { heartsBefore } from "../../lib/practiceHearts";
import { gameColorsFor, toneText } from "../../design/gameColors";
import { fonts, spacing, type Palette } from "../../design/theme";
import { useTheme, useThemedStyles } from "../../lib/theme";

const FADE_MS = 360;

export function HeartLoss({ sessionId, hearts }: { sessionId?: string | null; hearts?: Hearts | null }) {
  const { mode } = useTheme();
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  // Read once for the take: the hearts held before it do not change afterwards.
  const lost = useMemo(() => heartLost(heartsBefore(sessionId), hearts), [sessionId, hearts]);
  const fade = useRef(new Animated.Value(reduceMotion ? 1 : 0)).current;

  useEffect(() => {
    if (!lost) return;
    if (reduceMotion) {
      fade.setValue(1);
      return;
    }
    fade.setValue(0);
    Animated.timing(fade, { toValue: 1, duration: FADE_MS, useNativeDriver: true }).start();
  }, [lost, reduceMotion, fade]);

  if (!lost) return null;
  const spoken = lost.left === 0 ? "One heart spent. Out of hearts." : `One heart spent. ${lost.left} left.`;
  return (
    <Animated.View style={[styles.row, { opacity: fade }]} accessible accessibilityLabel={spoken} accessibilityLiveRegion="polite">
      <Icon name="heart" size={16} strokeWidth={2.25} color={gameColorsFor(mode).tones.pink.fill} />
      <Text style={[styles.line, { color: toneText(mode, "pink") }]}>{lost.line}</Text>
    </Animated.View>
  );
}

const makeStyles = (_c: Palette) =>
  StyleSheet.create({
    row: { flexDirection: "row", alignItems: "center", gap: spacing.xs },
    line: { fontFamily: fonts.semibold, fontSize: 14 },
  });
