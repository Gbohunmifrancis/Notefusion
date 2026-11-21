/**
 * The unit as a modulator (the unslopped Practice): "Grade 1 · Unit 1 of 3" over the unit's title, then a narrow
 * modulator column — the scale's steps the drill sings, a semitone apart in height, the drill's own lit in soft blue —
 * beside the unit's drills as rows: the one to sing now raised, its blue dot holding the mic (a tap is the screen's
 * START: the drill card under it comes into view and its main action starts); those done a mint check; those ahead a
 * lock, their words muted. The unit's chest ends it. Playful's Doh stands beside the title (the drill card's steps aside).
 *
 * Motion, once the take's marks have landed (`landsAt`), never looping: a drill passed turns its dot to a mint check;
 * the next drill unlocking turns its lock to the mic; a unit finished fills the column from doh upward and its trophy
 * rises. Reduce Motion: the end state, still.
 */

import React, { useEffect, useRef } from "react";
import { StyleSheet, Text, View } from "react-native";
import Animated, {
  Easing,
  interpolateColor,
  useAnimatedStyle,
  useReducedMotion,
  useSharedValue,
  withDelay,
  withSequence,
  withSpring,
  withTiming,
  type SharedValue,
} from "react-native-reanimated";
import { Icon } from "../Icon";
import { Touchable } from "../Touchable";
import { Object3d } from "./Object3d";
import type { Drill } from "../../api/types";
import { fonts, motion, nightFonts, type Palette } from "../../design/theme";
import { useTheme, useThemedStyles } from "../../lib/theme";
import type { PathStop } from "../../lib/practiceArcade";
import { chestAfter, drillRow, modulatorRungs, unitHeading, type Rung } from "../../lib/practiceLook";

const DOT = 28;
const RUNG_H = 20;
/** The column's spacing per semitone, shrunk for a wide drill so it never towers over the rows. */
const SEMITONE_MAX = 24;
const SEMITONE_MIN = 10;
const COLUMN_MAX = 216;
const FILL_STEP_MS = 90;
/** Mint as a wash (hex alpha on the palette's `success`): a done dot, a filled rung. */
const MINT_WASH = "24";

export function UnitCard({
  drill,
  stops,
  doh,
  startLabel,
  done: dayDone = false,
  sung = false,
  unitDone = false,
  landsAt = 0,
  onStart,
}: {
  drill: Drill;
  stops: PathStop[];
  /** Playful's Doh, beside the title; null leaves him in the drill card (or off screen for one Doh). */
  doh: React.ReactNode | null;
  /** What the current row does, read out: "Sing it", "Continue", "Done for today". */
  startLabel: string;
  /** The day's marked drills are sung: the current row rests on a check. */
  done?: boolean;
  /** The drill on screen was just passed (the path moves on): its dot turns to a mint check. */
  sung?: boolean;
  /** The take finished the unit: the column fills from doh upward and the trophy rises. */
  unitDone?: boolean;
  /** When the take's marks have landed (ms since the epoch): the motion waits for it. */
  landsAt?: number;
  onStart: () => void;
}) {
  const { palette: c } = useTheme();
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const heading = unitHeading(drill);
  const rungs = modulatorRungs(drill.notes);
  const span = Math.max(1, rungs[rungs.length - 1]?.below ?? 1);
  const px = Math.max(SEMITONE_MIN, Math.min(SEMITONE_MAX, (COLUMN_MAX - RUNG_H) / span));
  const columnH = span * px + RUNG_H;
  const wait = () => Math.max(0, landsAt - Date.now());

  // The current dot: 1 shows the mic (or the check), 0 the lock it unlocked from; `check` 1 once it is passed.
  const unlock = useSharedValue(1);
  const check = useSharedValue(sung || dayDone ? 1 : 0);
  const pop = useSharedValue(1);
  const seen = useRef({ unit: drill.unitIndex, index: drill.drillIndex });
  useEffect(() => {
    const was = seen.current;
    seen.current = { unit: drill.unitIndex, index: drill.drillIndex };
    const onward = was.unit === drill.unitIndex && drill.drillIndex > was.index;
    check.value = sung || dayDone ? 1 : 0;
    if (!onward || reduceMotion) {
      unlock.value = 1;
      return;
    }
    unlock.value = 0;
    unlock.value = withDelay(150, withTiming(1, { duration: 260, easing: Easing.out(Easing.cubic) }));
    pop.value = withDelay(150, withSequence(withTiming(0.8, { duration: 90 }), withSpring(1, { damping: 8, stiffness: 260 })));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [drill.id]);
  const wasOn = useRef(sung || dayDone);
  useEffect(() => {
    const on = sung || dayDone;
    const turned = on && !wasOn.current;
    wasOn.current = on;
    if (!turned || reduceMotion) {
      check.value = on ? 1 : 0;
      return;
    }
    const after = wait() + 250;
    check.value = withDelay(after, withTiming(1, { duration: 220 }));
    pop.value = withDelay(after, withSequence(withTiming(0.75, { duration: 90 }), withSpring(1, { damping: 7, stiffness: 260 })));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sung, dayDone, reduceMotion]);

  // The unit finished: the column fills from doh upward, then the trophy rises with an overshoot.
  const fill = useSharedValue(unitDone ? 1 : 0);
  const trophy = useSharedValue(unitDone ? 1 : 0);
  const wasDone = useRef(unitDone);
  useEffect(() => {
    const turned = unitDone && !wasDone.current;
    wasDone.current = unitDone;
    if (!turned || reduceMotion) {
      fill.value = unitDone ? 1 : 0;
      trophy.value = unitDone ? 1 : 0;
      return;
    }
    const after = wait() + 300;
    fill.value = 0;
    fill.value = withDelay(after, withTiming(1, { duration: FILL_STEP_MS * rungs.length, easing: Easing.linear }));
    trophy.value = 0;
    trophy.value = withDelay(after + FILL_STEP_MS * rungs.length, withSpring(1, { damping: 7, stiffness: 160 }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [unitDone, reduceMotion]);

  const mint = c.success + MINT_WASH;
  const dotStyle = useAnimatedStyle(() => ({
    transform: [{ scale: pop.value }],
    backgroundColor: interpolateColor(check.value, [0, 1], [interpolateColor(unlock.value, [0, 1], [c.surface, c.primary]), mint]),
    borderColor: interpolateColor(check.value, [0, 1], [interpolateColor(unlock.value, [0, 1], [c.border, c.primary]), c.success]),
  }));
  const micStyle = useAnimatedStyle(() => ({ opacity: unlock.value * (1 - check.value) }));
  const lockStyle = useAnimatedStyle(() => ({ opacity: (1 - unlock.value) * (1 - check.value) }));
  const checkStyle = useAnimatedStyle(() => ({ opacity: check.value }));
  const trophyStyle = useAnimatedStyle(() => ({
    opacity: Math.min(1, trophy.value * 2),
    transform: [{ translateY: (1 - trophy.value) * 18 }, { scale: 0.6 + 0.4 * trophy.value }],
  }));

  const drillsInUnit = drill.drillCount;
  return (
    <View style={styles.card}>
      <View style={styles.head}>
        <View style={styles.headText}>
          {heading ? <Text style={styles.meta}>{heading.meta}</Text> : null}
          <Text style={styles.title} accessibilityRole="header" numberOfLines={2}>
            {heading?.title ?? drill.title}
          </Text>
        </View>
        {doh ? <View pointerEvents="none" style={styles.doh}>{doh}</View> : null}
      </View>

      <View style={styles.body}>
        {rungs.length > 0 ? (
          <View style={[styles.column, { height: columnH }]} importantForAccessibility="no-hide-descendants" accessibilityElementsHidden>
            <View style={styles.rail} />
            {rungs.map((r, i) => (
              <RungMark key={r.label} rung={r} top={r.below * px} fromBottom={rungs.length - 1 - i} count={rungs.length} fill={fill} styles={styles} />
            ))}
          </View>
        ) : null}

        <View style={styles.steps}>
          {stops.map((stop) => {
            if (stop.kind === "chest") {
              return (
                <View key={stop.index} style={styles.chestLine}>
                  {unitDone ? (
                    <Animated.View style={[styles.trophyRow, trophyStyle]} accessibilityLiveRegion="polite">
                      <Object3d name="trophy" size={32} />
                      <Text style={styles.chestText}>Unit {drill.unitIndex} done</Text>
                    </Animated.View>
                  ) : (
                    <>
                      <Object3d name="chest" size={28} />
                      <Text style={styles.chestText}>{chestAfter(drillsInUnit)}</Text>
                    </>
                  )}
                </View>
              );
            }
            const words = drillRow(stop, drill);
            if (stop.kind === "current") {
              return (
                <Touchable
                  key={stop.index}
                  onPress={onStart}
                  scaleTo={motion.scale.row}
                  haptic="medium"
                  radius={12}
                  accessibilityRole="button"
                  accessibilityLabel={`${startLabel}: drill ${drill.drillIndex} of ${drill.drillCount}, ${drill.title}`}
                >
                  <View style={[styles.step, styles.stepNow]}>
                    <Animated.View style={[styles.dot, dotStyle]}>
                      <Animated.View style={[styles.glyph, micStyle]}>
                        <Icon name="mic" size={15} color={c.onAccent} />
                      </Animated.View>
                      <Animated.View style={[styles.glyph, lockStyle]}>
                        <Icon name="lock" size={14} color={c.textMuted} />
                      </Animated.View>
                      <Animated.View style={[styles.glyph, checkStyle]}>
                        <Icon name="check" size={15} color={c.successText} />
                      </Animated.View>
                    </Animated.View>
                    <View style={styles.stepText}>
                      <Text style={styles.stepTitle} numberOfLines={1}>{words.title}</Text>
                      <Text style={styles.stepNotes} numberOfLines={1}>{words.line}</Text>
                    </View>
                  </View>
                </Touchable>
              );
            }
            const done = stop.kind === "done";
            return (
              <View key={stop.index} style={styles.step} importantForAccessibility="no-hide-descendants" accessibilityElementsHidden>
                <View style={[styles.dot, done && styles.dotDone]}>
                  <Icon name={done ? "check" : "lock"} size={14} color={done ? c.successText : c.textMuted} />
                </View>
                <View style={styles.stepText}>
                  <Text style={[styles.stepTitle, !done && styles.muted]} numberOfLines={1}>{words.title}</Text>
                  <Text style={styles.stepLine} numberOfLines={1}>{words.line}</Text>
                </View>
              </View>
            );
          })}
        </View>
      </View>
    </View>
  );
}

/** One rung: its syllable on a small plate; lit in soft blue when the drill sings it, filled when the unit is done. */
function RungMark({
  rung,
  top,
  fromBottom,
  count,
  fill,
  styles,
}: {
  rung: Rung;
  top: number;
  fromBottom: number;
  count: number;
  fill: SharedValue<number>;
  styles: ReturnType<typeof makeStyles>;
}) {
  const wash = useAnimatedStyle(() => ({ opacity: Math.max(0, Math.min(1, fill.value * count - fromBottom)) }));
  return (
    <View style={[styles.rung, { top }]}>
      <View style={[styles.plate, rung.lit && styles.plateLit]}>
        <Animated.View style={[StyleSheet.absoluteFill, styles.plateFill, wash]} />
        <Text style={[styles.syl, rung.lit && styles.sylLit]}>{rung.label}</Text>
      </View>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
      borderRadius: 16,
      paddingTop: 20,
      paddingHorizontal: 20,
      paddingBottom: 16,
      marginBottom: 12,
    },
    head: { flexDirection: "row", alignItems: "flex-start", gap: 12 },
    headText: { flex: 1, minWidth: 0 },
    meta: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 16, color: c.textMuted },
    title: { fontFamily: fonts.medium, fontSize: 22, lineHeight: 28, color: c.text, marginTop: 4 },
    doh: { marginTop: -8, marginRight: -8 },
    body: { flexDirection: "row", gap: 16, marginTop: 16 },
    column: { width: 40 },
    rail: { position: "absolute", left: 19.5, top: 6, bottom: 6, width: 1, backgroundColor: c.border },
    rung: { position: "absolute", left: 0, width: 40, height: RUNG_H, alignItems: "center", justifyContent: "center" },
    plate: { minWidth: 28, height: RUNG_H, paddingHorizontal: 4, borderRadius: 6, backgroundColor: c.surface, alignItems: "center", justifyContent: "center", overflow: "hidden" },
    plateLit: { backgroundColor: c.accentSoft },
    plateFill: { backgroundColor: c.success + MINT_WASH, borderRadius: 6 },
    syl: { fontFamily: nightFonts.mono, fontSize: 14, color: c.textMuted },
    sylLit: { color: c.accent },
    steps: { flex: 1, minWidth: 0, gap: 8 },
    step: {
      flexDirection: "row",
      alignItems: "center",
      gap: 12,
      minHeight: 52,
      paddingVertical: 8,
      paddingHorizontal: 12,
      borderRadius: 12,
      borderWidth: 1,
      borderColor: "transparent",
    },
    stepNow: { backgroundColor: c.surfaceAlt, borderColor: c.border },
    dot: {
      width: DOT,
      height: DOT,
      borderRadius: DOT / 2,
      borderWidth: 1,
      borderColor: c.border,
      alignItems: "center",
      justifyContent: "center",
    },
    dotDone: { borderColor: c.success, backgroundColor: c.success + MINT_WASH },
    glyph: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, alignItems: "center", justifyContent: "center" },
    stepText: { flex: 1, minWidth: 0 },
    stepTitle: { fontFamily: fonts.medium, fontSize: 15, lineHeight: 20, color: c.text },
    muted: { color: c.textMuted },
    stepNotes: { fontFamily: nightFonts.mono, fontSize: 13, lineHeight: 18, color: c.textMuted, marginTop: 2 },
    stepLine: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted, marginTop: 2 },
    chestLine: { flexDirection: "row", alignItems: "center", gap: 12, paddingVertical: 4, paddingHorizontal: 12, minHeight: 40 },
    trophyRow: { flexDirection: "row", alignItems: "center", gap: 12 },
    chestText: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 16, color: c.textMuted, flexShrink: 1 },
  });
