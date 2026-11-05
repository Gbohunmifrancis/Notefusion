/**
 * Doh's tip under a marked take (the practice coach): the server writes it from the take's marks alone, once per take
 * (`practiceApi.coachTip`, the marks' `coachId`). Nothing shows until it comes, and nothing at all when the server has
 * no coach (no `coachId`) or the tip does not come: it is never in the way of the marks.
 */

import React, { useEffect, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { practiceApi } from "../../api/endpoints";
import { radii, spacing, typography, type Palette } from "../../design/theme";
import { logAnalyticsEvent } from "../../lib/analytics";
import { useThemedStyles } from "../../lib/theme";
import { Art } from "./Art";

/** Tips already written, by take: a take is asked once, and a screen drawn again shows the same tip. */
const written = new Map<string, string>();

export function DohTip({ coachId }: { coachId?: string | null }) {
  const styles = useThemedStyles(makeStyles);
  const [tip, setTip] = useState<string | null>(coachId ? written.get(coachId) ?? null : null);

  useEffect(() => {
    if (!coachId) {
      setTip(null);
      return;
    }
    const known = written.get(coachId);
    if (known) {
      setTip(known);
      return;
    }
    let live = true;
    practiceApi
      .coachTip(coachId)
      .then((t) => {
        if (!t?.tip) return;
        written.set(coachId, t.tip);
        if (live) setTip(t.tip);
        void logAnalyticsEvent("practice_tip_shown", {});
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [coachId]);

  if (!tip) return null;
  return (
    <View style={styles.box} accessible accessibilityLiveRegion="polite" accessibilityLabel={`Doh's tip: ${tip}`}>
      <Art name="doh-encourage" width={44} />
      <Text style={styles.text}>
        <Text style={styles.label}>Doh's tip: </Text>
        {tip}
      </Text>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    // A nested row's neutral fill, not the accent's wash (audit L59): blue is for what is active or selected, and the
    // tip is neither. Not Playful's orange either: Focused singers get tips too.
    box: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.sm,
      padding: spacing.md,
      borderRadius: radii.md,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    text: { ...typography.body, flex: 1, color: c.text, fontSize: 15, lineHeight: 21 },
    label: { fontWeight: "700", color: c.text },
  });
