/**
 * A practice mode as a path (the unslopped Practice; the arithmetic is `lib/practiceModes` `modePath`, the web's
 * mirrored, read off the best marks the server lists): each unit a list card titled "Unit 1 · <its group>", its
 * exercises as rows — the mode's own line icon (a hand to clap, the mic to sing), the name, the best mark or "Not
 * tried yet", and three small star dots; the one to sing now raised with a Start button. A locked unit has a quiet
 * "Jump here" (its first exercise) and its rows locked. The unit ends on a 3D trophy row: what opens the next, or done.
 * A unit starred while the path is on screen raises its trophy once (Reduce Motion: still).
 */

import React, { useEffect, useRef } from "react";
import { StyleSheet, Text, View } from "react-native";
import Animated, { useAnimatedStyle, useReducedMotion, useSharedValue, withSpring } from "react-native-reanimated";
import { Button } from "../Button";
import { Icon, type IconName } from "../Icon";
import { Touchable } from "../Touchable";
import { Object3d } from "./Object3d";
import type { PracticeModeId } from "../../api/types";
import type { ModePath as Path, PathStop, PathUnit } from "../../lib/practiceModes";
import { modeUnitTitle, stopLine, unitTrophyLine } from "../../lib/practiceLook";
import { fonts, motion, nightFonts, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";

export function ModePath({
  path,
  mode,
  title,
  onOpen,
}: {
  path: Path;
  /** The mode: its rows wear what you do in it. */
  mode: PracticeModeId;
  /** The mode's name, so a unit named after it is just "Unit 1". */
  title: string;
  onOpen: (index: number) => void;
}) {
  const icon: IconName = mode === "rhythm" ? "clap" : "mic";
  return (
    <View>
      {path.units.map((u, i) => (
        <Unit key={u.eyebrow} unit={u} index={i} count={path.units.length} modeTitle={title} icon={icon} onOpen={onOpen} />
      ))}
    </View>
  );
}

function Unit({
  unit,
  index,
  count,
  modeTitle,
  icon,
  onOpen,
}: {
  unit: PathUnit;
  index: number;
  count: number;
  modeTitle: string;
  icon: IconName;
  onOpen: (index: number) => void;
}) {
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const name = modeUnitTitle(unit.title, index, modeTitle);
  const jump = unit.open ? null : unit.stops.find((s) => s.state === "jump") ?? null;

  const rise = useSharedValue(1);
  const wasComplete = useRef(unit.complete);
  useEffect(() => {
    const turned = unit.complete && !wasComplete.current;
    wasComplete.current = unit.complete;
    if (!turned || reduceMotion) return;
    rise.value = 0;
    rise.value = withSpring(1, { damping: 7, stiffness: 160 });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [unit.complete, reduceMotion]);
  const trophyStyle = useAnimatedStyle(() => ({
    opacity: Math.min(1, rise.value * 2),
    transform: [{ translateY: (1 - rise.value) * 16 }, { scale: 0.6 + 0.4 * rise.value }],
  }));

  return (
    <View style={styles.unit} accessibilityLabel={`${name}. ${unit.stars} of ${unit.maxStars} stars.${unit.open ? "" : " Locked."}`}>
      <View style={styles.head}>
        <Text style={[styles.unitTitle, !unit.open && styles.muted]} numberOfLines={2} accessibilityRole="header">{name}</Text>
        {jump ? (
          <Touchable onPress={() => onOpen(jump.index)} radius={8} accessibilityLabel={`Jump here: ${jump.title}`}>
            <View style={styles.jump}>
              <Text style={styles.jumpText}>Jump here</Text>
            </View>
          </Touchable>
        ) : (
          <Text style={styles.count}>{unit.stars}/{unit.maxStars}</Text>
        )}
      </View>
      {unit.stops.map((s) => (
        <Row key={s.index} stop={s} icon={icon} onOpen={onOpen} />
      ))}
      <View style={styles.reward}>
        <Animated.View style={trophyStyle}>
          <Object3d name="trophy" size={32} />
        </Animated.View>
        <Text style={[styles.rewardText, unit.complete && styles.rewardDone]}>{unitTrophyLine(unit, index, count)}</Text>
      </View>
    </View>
  );
}

function Row({ stop, icon, onOpen }: { stop: PathStop; icon: IconName; onOpen: (index: number) => void }) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const shut = stop.state === "locked" || stop.state === "jump";
  const now = stop.state === "current";
  const label = `${stop.title}${shut ? ", locked" : `, ${stop.stars} of 3 stars`}`;
  const body = (
    <View style={[styles.row, now && styles.rowNow]}>
      <Icon name={shut ? "lock" : icon} size={18} color={now ? c.accent : c.textMuted} />
      <View style={styles.rowText}>
        <Text style={[styles.rowTitle, shut && styles.muted]} numberOfLines={1}>{stop.title}</Text>
        <Text style={styles.rowLine} numberOfLines={1}>{stopLine(stop)}</Text>
      </View>
      {now ? (
        <Button label="Start" size="sm" onPress={() => onOpen(stop.index)} accessibilityLabel={`Start: ${stop.title}`} />
      ) : shut ? null : (
        <View style={styles.stars}>
          {[0, 1, 2].map((k) => (
            <View key={k} style={[styles.star, k < stop.stars && styles.starOn]} />
          ))}
        </View>
      )}
    </View>
  );
  if (shut) {
    return (
      <View accessible accessibilityLabel={label}>
        {body}
      </View>
    );
  }
  return (
    <Touchable onPress={() => onOpen(stop.index)} scaleTo={motion.scale.row} radius={0} accessibilityRole="button" accessibilityLabel={label}>
      {body}
    </Touchable>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    unit: {
      marginTop: 12,
      paddingVertical: 4,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
      overflow: "hidden",
    },
    head: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: 12, paddingTop: 16, paddingBottom: 8, paddingHorizontal: 16 },
    unitTitle: { flex: 1, fontFamily: fonts.medium, fontSize: 15, lineHeight: 20, color: c.text },
    muted: { color: c.textMuted },
    count: { fontFamily: nightFonts.mono, fontSize: 12, color: c.textMuted },
    jump: { height: 32, paddingHorizontal: 12, borderRadius: 8, borderWidth: 1, borderColor: c.border, justifyContent: "center" },
    jumpText: { fontFamily: fonts.medium, fontSize: 13, color: c.textMuted },
    row: {
      flexDirection: "row",
      alignItems: "center",
      gap: 12,
      minHeight: 60,
      paddingHorizontal: 16,
      borderTopWidth: StyleSheet.hairlineWidth,
      borderTopColor: c.border,
    },
    rowNow: { backgroundColor: c.surfaceAlt },
    rowText: { flex: 1, minWidth: 0 },
    rowTitle: { fontFamily: fonts.regular, fontSize: 15, lineHeight: 20, color: c.text },
    rowLine: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 16, color: c.textMuted, marginTop: 2 },
    stars: { flexDirection: "row", gap: 4 },
    star: { width: 8, height: 8, borderRadius: 4, borderWidth: 1, borderColor: c.controlEdge, backgroundColor: c.surfaceAlt },
    starOn: { backgroundColor: c.success, borderColor: c.success },
    reward: {
      flexDirection: "row",
      alignItems: "center",
      gap: 12,
      paddingTop: 12,
      paddingBottom: 12,
      paddingHorizontal: 16,
      borderTopWidth: StyleSheet.hairlineWidth,
      borderTopColor: c.border,
    },
    rewardText: { flex: 1, fontFamily: fonts.regular, fontSize: 13, lineHeight: 16, color: c.textMuted },
    rewardDone: { color: c.successText },
  });
