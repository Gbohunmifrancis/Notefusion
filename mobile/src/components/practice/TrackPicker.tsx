/**
 * TrackPicker — "How do you like to practise?": Playful or Focused, asked on the first visit to Practice and shown
 * again whenever the singer taps to change. A style, never an age. Doh hands the choice over; each option is its
 * picture first (Playful's sunburst, Focused's tuner), so the difference reads before any words. Choosing calls back;
 * the screen saves it (`PUT /api/practice/track`) and reloads today's drill, which is the track's own.
 *
 * On the first visit nothing is chosen yet, so one is suggested (audit L57): Playful wears a "Suggested" tag and a
 * primary button under the options starts it in one tap. Nothing is saved until a tap: the suggestion is only shown.
 */

import React, { useState } from "react";
import { ActivityIndicator, StyleSheet, Text, View } from "react-native";

import { Button } from "../Button";
import { Card } from "../Card";
import { Icon } from "../Icon";
import { Touchable } from "../Touchable";
import type { PracticeTrack } from "../../api/types";
import { fonts, radii, spacing, typography, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";
import { TRACK_OPTIONS, TRACK_QUESTION, mascotArt, trackArt } from "../../lib/practiceTrack";
import { Art, artRatio } from "./Art";
import { ProblemNote } from "../ProblemNote";

interface Props {
  current: PracticeTrack | null;
  /** The track being saved, while it is. */
  saving: PracticeTrack | null;
  error?: string | null;
  onPick: (track: PracticeTrack) => void;
  /** Shown when changing an existing choice: keep it as it is. */
  onCancel?: () => void;
}

/** The first visit's suggestion: the gentler start, which a singer who wants more can leave for Focused any time. */
const SUGGESTED: PracticeTrack = "playful";

export function TrackPicker({ current, saving, error, onPick, onCancel }: Props) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  // The scenes fill the option's width: measured once laid out, so each is drawn at its exact size.
  const [pictureWidth, setPictureWidth] = useState(0);

  return (
    <Card style={styles.card}>
      <View style={styles.head}>
        <Art name={mascotArt("handoff")} width={64} />
        <View style={styles.headText}>
          <Text style={styles.question} accessibilityRole="header">{TRACK_QUESTION}</Text>
          <Text style={styles.sub}>Your XP, streak and badges stay the same whichever you pick. Change it any time.</Text>
        </View>
      </View>
      {TRACK_OPTIONS.map((o) => {
        const on = current === o.track;
        const suggested = current === null && o.track === SUGGESTED;
        return (
          <Touchable
            key={o.track}
            onPress={() => !saving && onPick(o.track)}
            disabled={!!saving}
            radius={radii.md}
            accessibilityRole="radio"
            accessibilityState={{ selected: on, busy: saving === o.track }}
            accessibilityLabel={`${o.title}${suggested ? ", suggested" : ""}. ${o.blurb}`}
          >
            <View style={[styles.option, o.track === "playful" && styles.optionPlayful, on && styles.optionOn]}>
              <View
                style={[styles.picture, { aspectRatio: 1 / artRatio(trackArt(o.track)) }]}
                onLayout={(e) => setPictureWidth(Math.round(e.nativeEvent.layout.width))}
              >
                {pictureWidth > 0 ? <Art name={trackArt(o.track)} width={pictureWidth} /> : null}
              </View>
              <View style={styles.row}>
                <View style={styles.text}>
                  <View style={styles.titleRow}>
                    <Text style={styles.title}>{o.title}</Text>
                    {suggested ? (
                      <View style={styles.tag}>
                        <Text style={styles.tagText}>Suggested</Text>
                      </View>
                    ) : null}
                  </View>
                  <Text style={styles.blurb}>{o.blurb}</Text>
                </View>
                {saving === o.track ? (
                  <ActivityIndicator color={colors.accent} />
                ) : (
                  <Icon name={on ? "check" : "chevron"} size={20} color={on ? colors.link : colors.textFaint} />
                )}
              </View>
            </View>
          </Touchable>
        );
      })}
      {error ? <ProblemNote>{error}</ProblemNote> : null}
      {current === null ? (
        <Button
          label={`Start with ${TRACK_OPTIONS.find((o) => o.track === SUGGESTED)?.title ?? "Playful"}`}
          icon="next"
          block
          loading={saving === SUGGESTED}
          disabled={!!saving}
          onPress={() => onPick(SUGGESTED)}
        />
      ) : null}
      {/* The app's one text button, not grey words that do not look tappable. */}
      {onCancel ? (
        <Button
          label="Keep it as it is"
          variant="text"
          onPress={onCancel}
          accessibilityLabel="Keep my practice style"
          style={styles.cancel}
        />
      ) : null}
    </Card>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: { marginBottom: spacing.md, gap: spacing.md },
    head: { flexDirection: "row", alignItems: "center", gap: spacing.md },
    headText: { flex: 1, gap: 4 },
    question: { ...typography.heading, color: c.text },
    sub: { ...typography.caption, color: c.textMuted, lineHeight: 17 },
    option: {
      gap: spacing.sm,
      padding: spacing.xs + 2,
      paddingBottom: spacing.md,
      borderRadius: radii.md,
      borderWidth: 1.5,
      borderColor: c.border,
      backgroundColor: c.surfaceAlt,
    },
    optionPlayful: { borderColor: c.playBorder },
    optionOn: { borderColor: c.accent, backgroundColor: c.accentSoft },
    picture: { width: "100%" },
    row: { flexDirection: "row", alignItems: "center", gap: spacing.md, paddingHorizontal: spacing.sm },
    text: { flex: 1, gap: 2 },
    titleRow: { flexDirection: "row", alignItems: "center", flexWrap: "wrap", gap: spacing.sm },
    title: { ...typography.label, color: c.text, fontSize: 16, fontFamily: fonts.bold },
    // Playful's own orange, as its option's border: a word about this choice, not a selection (blue) or Pro (gold).
    tag: { paddingHorizontal: 8, paddingVertical: 2, borderRadius: radii.pill, backgroundColor: c.playSoft, borderWidth: 1, borderColor: c.playBorder },
    tagText: { fontFamily: fonts.semibold, fontSize: 12, lineHeight: 16, color: c.play },
    blurb: { ...typography.caption, color: c.textMuted, lineHeight: 17 },
    cancel: { alignSelf: "center" },
  });
