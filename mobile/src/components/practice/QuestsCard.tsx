/**
 * The day's three quests (the unslopped Practice): "Today's quests" with "n of 3 done" beside it, then one card led by
 * the 3D chest ("Open today's chest", "Finish all three for +20 XP"), each quest a line with a thin mint bar and its
 * count in mono. Read off the server's `progress.quests`; the phone reports nothing.
 *
 * The chest opening, once the take's marks have landed (`landsAt`), never looping: it crouches, jumps with a stretch,
 * lands, a shine sweeps across it and "+20 XP" rises. Reduce Motion: the open chest, still.
 */

import React, { useEffect, useRef } from "react";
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
import { Object3d } from "./Object3d";
import type { DailyQuests } from "../../api/types";
import { fonts, nightFonts, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import { questProgress } from "../../lib/practiceArcade";
import { chestLead, questsDone } from "../../lib/practiceLook";

const CHEST = 40;

export function QuestsCard({ quests, landsAt = 0 }: { quests: DailyQuests; landsAt?: number }) {
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const open = quests.chestOpened;
  const lead = chestLead(quests);

  // -1 crouch, 1 the top of the jump, 0 at rest; the shine runs 0 → 1 across; the XP rises 0 → 1.
  const jump = useSharedValue(0);
  const shine = useSharedValue(0);
  const rise = useSharedValue(open ? 1 : 0);
  const wasOpen = useRef(open);
  useEffect(() => {
    const opened = open && !wasOpen.current;
    wasOpen.current = open;
    if (!opened || reduceMotion) {
      rise.value = open ? 1 : 0;
      return;
    }
    const after = Math.max(0, landsAt - Date.now()) + 400;
    jump.value = withDelay(
      after,
      withSequence(
        withTiming(-1, { duration: 160, easing: Easing.out(Easing.quad) }),
        withTiming(1, { duration: 220, easing: Easing.out(Easing.cubic) }),
        withTiming(-0.5, { duration: 180, easing: Easing.in(Easing.quad) }),
        withSpring(0, { damping: 10, stiffness: 240 }),
      ),
    );
    shine.value = 0;
    shine.value = withDelay(after + 560, withTiming(1, { duration: 480, easing: Easing.inOut(Easing.quad) }));
    rise.value = 0;
    rise.value = withDelay(after + 700, withTiming(1, { duration: 700, easing: Easing.out(Easing.cubic) }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, reduceMotion]);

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
  const xpStyle = useAnimatedStyle(() => ({
    opacity: rise.value,
    transform: [{ translateY: (1 - rise.value) * 10 }],
  }));

  return (
    <View style={styles.wrap}>
      <View style={styles.head}>
        <Text style={styles.title} accessibilityRole="header">Today's quests</Text>
        <Text style={styles.meta}>{questsDone(quests)}</Text>
      </View>
      <View style={styles.card}>
        <View
          style={styles.lead}
          accessible
          accessibilityLabel={open ? `Chest opened, ${quests.chestXp} XP` : `Chest: ${quests.chestXp} XP for all three`}
        >
          <Animated.View style={[styles.chest, chestStyle]}>
            <Object3d name="chest" size={CHEST} />
            <View style={styles.shineClip} pointerEvents="none">
              <Animated.View style={[styles.shine, shineStyle]} />
            </View>
          </Animated.View>
          <View style={styles.leadText}>
            <Text style={styles.leadTitle}>{lead.title}</Text>
            {open ? (
              <Animated.Text style={[styles.leadLine, styles.opened, xpStyle]} accessibilityLiveRegion="polite">
                {lead.line}
              </Animated.Text>
            ) : (
              <Text style={styles.leadLine}>{lead.line}</Text>
            )}
          </View>
        </View>
        {quests.quests.map((q) => {
          const pr = questProgress(q);
          return (
            <View key={q.code} style={styles.quest} accessible accessibilityLabel={`${q.title}: ${pr.text}${q.done ? ", done" : ""}`}>
              <View style={styles.row}>
                <Text style={styles.questTitle}>{q.title}</Text>
                <Text style={styles.count}>{pr.text}</Text>
              </View>
              <View style={styles.track}>
                <View style={[styles.fill, { width: `${Math.round(pr.fraction * 100)}%` }]} />
              </View>
            </View>
          );
        })}
      </View>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    wrap: { marginTop: 20, marginBottom: 12 },
    head: { flexDirection: "row", alignItems: "baseline", justifyContent: "space-between", gap: 8 },
    title: { fontFamily: fonts.medium, fontSize: 17, lineHeight: 24, color: c.text },
    meta: { fontFamily: fonts.regular, fontSize: 13, color: c.textMuted },
    card: {
      marginTop: 12,
      paddingVertical: 16,
      paddingHorizontal: 20,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    lead: { flexDirection: "row", alignItems: "center", gap: 12, paddingBottom: 12, borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: c.border },
    chest: { width: CHEST, height: CHEST },
    shineClip: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, overflow: "hidden", borderRadius: 8 },
    shine: { position: "absolute", top: -8, bottom: -8, width: 10, backgroundColor: "#FFFFFF" },
    leadText: { flex: 1, minWidth: 0 },
    leadTitle: { fontFamily: fonts.medium, fontSize: 15, lineHeight: 20, color: c.text },
    leadLine: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted },
    opened: { color: c.successText },
    quest: { paddingTop: 12 },
    row: { flexDirection: "row", alignItems: "baseline", justifyContent: "space-between", gap: 8 },
    questTitle: { fontFamily: fonts.regular, fontSize: 14, lineHeight: 20, color: c.text, flexShrink: 1 },
    count: { fontFamily: nightFonts.mono, fontSize: 12, color: c.textMuted, fontVariant: ["tabular-nums"] },
    track: { height: 4, borderRadius: 2, marginTop: 8, backgroundColor: c.surfaceAlt, overflow: "hidden" },
    fill: { height: 4, borderRadius: 2, backgroundColor: c.success },
  });
