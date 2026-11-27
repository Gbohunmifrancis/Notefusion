/**
 * The weak-result card on the Result (lib/weakResult, the web's `#r-weak`): a sheet that did not come out clearly says
 * what in the recording held it back, then the way on — Pro's Fix a note and Trim for a free account, a member's own
 * tools — and tips for a cleaner recording, opened in place. A neutral card in the confidence note's place; Pro's gold
 * only on its crown.
 *
 * `onTrim`, when given, adds "Trim the recording" (the Trim tool's own way in; never for a photo or a PDF).
 */

import React, { useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { Button } from "../Button";
import { Icon } from "../Icon";
import type { WeakResultCard as Card } from "../../lib/weakResult";
import { fonts, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";

export function WeakResultCard({
  card,
  onPro,
  onFix,
  onTips,
  onTrim,
}: {
  card: Card;
  /** A free account's "Fix it with Pro": the app's Upgrade. */
  onPro: () => void;
  /** A member's "Fix a note": the sheet's note fixing. */
  onFix: () => void;
  /** The tips were opened (counted). */
  onTips?: () => void;
  /** The Trim tool's way in, when this build has it. */
  onTrim?: () => void;
}) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const [tipsOpen, setTipsOpen] = useState(false);
  return (
    <View style={styles.card} accessibilityRole="summary">
      <View style={styles.head}>
        <Icon name="problem" size={18} color={c.warning} />
        <Text style={styles.title} accessibilityRole="header">
          {card.title}
        </Text>
      </View>
      <Text style={styles.why}>{card.why}</Text>
      <Text style={styles.offer}>{card.offer}</Text>
      <View style={styles.acts}>
        {card.proButton ? <Button label={card.proButton} icon="pro" size="sm" onPress={onPro} /> : null}
        {card.fixButton ? <Button label={card.fixButton} icon="music" size="sm" onPress={onFix} /> : null}
        {card.trim && onTrim ? <Button label="Trim the recording" icon="too-long" size="sm" variant="secondary" onPress={onTrim} /> : null}
        <Button
          label={card.tipsButton}
          accessibilityLabel={`${card.tipsButton}, ${tipsOpen ? "shown" : "hidden"}`}
          size="sm"
          variant="text"
          icon={tipsOpen ? "up" : "down"}
          iconPosition="right"
          onPress={() => {
            if (!tipsOpen) onTips?.();
            setTipsOpen((o) => !o);
          }}
        />
      </View>
      {tipsOpen ? (
        <View style={styles.tips}>
          {card.tips.map((t) => (
            <View key={t} style={styles.tip}>
              <Text style={styles.bullet}>•</Text>
              <Text style={styles.tipText}>{t}</Text>
            </View>
          ))}
        </View>
      ) : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      marginTop: 12,
      padding: 14,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    head: { flexDirection: "row", alignItems: "flex-start", gap: 8 },
    title: { flex: 1, fontFamily: fonts.semibold, fontSize: 15, lineHeight: 20, color: c.text },
    why: { fontFamily: fonts.regular, fontSize: 13.5, lineHeight: 19, color: c.textMuted, marginTop: 6 },
    offer: { fontFamily: fonts.semibold, fontSize: 14, lineHeight: 19, color: c.text, marginTop: 8 },
    acts: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", gap: 8, marginTop: 10 },
    tips: { marginTop: 8, gap: 4 },
    tip: { flexDirection: "row", gap: 8 },
    bullet: { fontFamily: fonts.regular, fontSize: 13.5, lineHeight: 19, color: c.textMuted },
    tipText: { flex: 1, fontFamily: fonts.regular, fontSize: 13.5, lineHeight: 19, color: c.text },
  });
