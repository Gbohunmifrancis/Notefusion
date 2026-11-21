/**
 * "More ways to sing" (the unslopped Practice): one list card of the modes the server says are live, each a 52 px row
 * of a muted line icon, the mode's name and a chevron (what it asks is read out with it). A list, never a wall of
 * tiles: the unit card stays the hero above it. Each mode is drawn as what you do in it.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Icon, type IconName } from "../Icon";
import { Touchable } from "../Touchable";
import type { PracticeModeId } from "../../api/types";
import type { ModeRow } from "../../lib/practiceModes";
import { fonts, motion, nightFonts, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";

export const MODE_ICON: Record<PracticeModeId, IconName> = {
  "warm-up": "warm-up",
  "pitch-match": "pitch",
  scales: "scales",
  runs: "runs",
  intervals: "intervals",
  harmony: "harmony",
  rhythm: "clap",
};

export function ModeList({ rows, onOpen }: { rows: readonly ModeRow[]; onOpen: (id: PracticeModeId) => void }) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <View style={styles.group}>
      {rows.map((r, i) => (
        <Touchable
          key={r.id}
          onPress={() => onOpen(r.id)}
          scaleTo={motion.scale.row}
          haptic="light"
          accessibilityRole="button"
          accessibilityLabel={[r.title, r.subtitle, r.value].filter(Boolean).join(". ")}
        >
          <View style={[styles.row, i > 0 && styles.rule]}>
            <Icon name={MODE_ICON[r.id]} size={18} color={c.textMuted} />
            <Text style={styles.title} numberOfLines={1}>{r.title}</Text>
            {r.value ? <Text style={styles.value}>{r.value}</Text> : null}
            <Icon name="chevron" size={16} color={c.textMuted} />
          </View>
        </Touchable>
      ))}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    group: { marginTop: 12, backgroundColor: c.surface, borderWidth: 1, borderColor: c.border, borderRadius: 16, overflow: "hidden" },
    row: { flexDirection: "row", alignItems: "center", gap: 12, height: 52, paddingHorizontal: 16 },
    rule: { borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: c.border },
    title: { flex: 1, fontFamily: fonts.regular, fontSize: 15, color: c.text },
    value: { fontFamily: nightFonts.mono, fontSize: 12, color: c.textMuted },
  });
