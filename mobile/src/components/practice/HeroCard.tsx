/**
 * The Practice tab's hero: today's one thing. Its heading and line (lib/practiceLesson `heroLine`: "1 drill keeps your
 * 6-day streak", "Lesson done"), where the drill sits ("Grade 2 · Unit 1 of 3 · Doh is C"), the drill as a hymn book
 * prints a line (`| m :r | d :– ||`, the note due underlined while it is sung) with the unit's modulator rungs small under
 * it (low to high, the drill's own lit in soft blue),
 * then whatever the moment shows (`children`: the take's state, its marks) and the one big button: "Start lesson ▶",
 * "Another lesson". It replaces the unit card and the drill card at the top of the tab.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { NightButton } from "../night/NightButton";
import type { Drill } from "../../api/types";
import { fonts, nightFonts, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import { hymnLine, modulatorRungs, unitHeading } from "../../lib/practiceLook";


export function HeroCard({
  title,
  line,
  drill,
  due = -1,
  doh,
  action,
  children,
}: {
  title: string;
  line: string;
  drill: Drill | null;
  /** The note being sung (its index), underlined; -1 for none. */
  due?: number;
  /** Playful's Doh beside the heading, or none. */
  doh?: React.ReactNode | null;
  /** The one button, or none while a take runs or the lesson's bar leads. */
  action?: { label: string; onPress: () => void; loading?: boolean; disabled?: boolean } | null;
  children?: React.ReactNode;
}) {
  const styles = useThemedStyles(makeStyles);
  const heading = drill ? unitHeading(drill) : null;
  const where = drill ? (heading ? `${heading.meta} · ${drill.dohHeader}` : drill.dohHeader) : null;
  const parts = drill ? hymnLine(drill.notes, drill.timeSignature) : null;
  // The column's rungs, top first: shown low to high along one small row.
  const rungs = drill ? [...modulatorRungs(drill.notes)].reverse() : [];

  return (
    <View style={styles.card}>
      <View style={styles.head}>
        <View style={styles.headText}>
          <Text style={styles.title} accessibilityRole="header">{title}</Text>
          <Text style={styles.line}>{line}</Text>
          {where ? <Text style={styles.meta} numberOfLines={1}>{where}</Text> : null}
        </View>
        {doh ? <View pointerEvents="box-none" style={styles.doh}>{doh}</View> : null}
      </View>

      {drill ? (
        <View style={styles.drill}>
          <View
            style={styles.score}
            accessible
            accessibilityLabel={`${drill.title}. Sing: ${drill.notes.map((n) => n.solfa + n.octaveMark).join(" ")}`}
          >
            {parts ? (
              <Text style={styles.scoreLine}>
                {parts.map((p, i) => (
                  <Text key={i} style={p.note == null ? styles.scoreMark : due === p.note ? styles.scoreOn : undefined}>
                    {p.text}
                  </Text>
                ))}
              </Text>
            ) : (
              <View style={styles.spaced}>
                {drill.notes.map((n, i) => (
                  <Text key={i} style={[styles.spacedSyl, due === i && styles.scoreOn]}>{n.solfa}{n.octaveMark}</Text>
                ))}
              </View>
            )}
          </View>
          {rungs.length > 0 ? (
            <View style={styles.rungs} importantForAccessibility="no-hide-descendants" accessibilityElementsHidden>
              {rungs.map((r) => (
                <View key={r.label} style={[styles.rung, r.lit && styles.rungLit]}>
                  <Text style={[styles.syl, r.lit && styles.sylLit]}>{r.label}</Text>
                </View>
              ))}
            </View>
          ) : null}
        </View>
      ) : null}

      {children}

      {action ? (
        <NightButton
          label={action.label}
          variant="blue"
          onPress={action.onPress}
          loading={action.loading}
          disabled={action.disabled}
        />
      ) : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      marginBottom: 12,
      padding: 20,
      gap: 16,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    head: { flexDirection: "row", alignItems: "flex-start", gap: 12 },
    headText: { flex: 1, minWidth: 0, gap: 4 },
    title: { fontFamily: fonts.medium, fontSize: 22, lineHeight: 28, color: c.text },
    line: { fontFamily: fonts.regular, fontSize: 16, lineHeight: 23, color: c.text },
    meta: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted },
    doh: { marginTop: -8, marginRight: -8 },
    drill: { gap: 8 },
    rungs: { flexDirection: "row", flexWrap: "wrap", justifyContent: "center", gap: 4 },
    rung: { minWidth: 24, height: 20, paddingHorizontal: 4, borderRadius: 6, alignItems: "center", justifyContent: "center", backgroundColor: c.surfaceAlt },
    rungLit: { backgroundColor: c.accentSoft },
    syl: { fontFamily: nightFonts.mono, fontSize: 12, color: c.textMuted },
    sylLit: { color: c.accent },
    /** The drill as a line from a hymn book, in mono on a raised plate. */
    score: {
      paddingVertical: 16,
      paddingHorizontal: 12,
      borderRadius: 12,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
      alignItems: "center",
    },
    scoreLine: { fontFamily: nightFonts.mono, fontSize: 22, lineHeight: 30, color: c.text, textAlign: "center" },
    scoreMark: { color: c.textMuted },
    // The note being sung is more than a colour: blue and underlined, so it reads to a colour-blind singer.
    scoreOn: { color: c.accent, textDecorationLine: "underline" },
    spaced: { flexDirection: "row", flexWrap: "wrap", justifyContent: "center", columnGap: 14, rowGap: 4 },
    spacedSyl: { fontFamily: nightFonts.mono, fontSize: 20, lineHeight: 28, color: c.text },
  });
