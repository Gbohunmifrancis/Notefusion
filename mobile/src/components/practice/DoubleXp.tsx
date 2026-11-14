/**
 * "Watch an ad · double +N XP" under a take marked 80 or more (the drill's marks, a mode's `ModeResult`, the season's
 * path): a free singer's offer, once per take, gone once the ad is earned; the toast says when the server has counted
 * it, or one quiet line says it has not yet (lib/usePracticeAd).
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import type { PracticeProgress } from "../../api/types";
import { Button } from "../Button";
import { doubleXpButton } from "../../lib/adRules";
import { useDoubleXpAd, type DoublableTake } from "../../lib/usePracticeAd";
import { spacing, typography, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";

export function DoubleXp({ take, onProgress }: { take: DoublableTake | null; onProgress?: (p: PracticeProgress) => void }) {
  const styles = useThemedStyles(makeStyles);
  const ad = useDoubleXpAd(take, onProgress);
  if (!ad.offered && !ad.note) return null;
  return (
    <View style={styles.wrap}>
      {ad.offered ? (
        <Button
          label={doubleXpButton(take?.doubleXp)}
          icon="reward"
          variant="secondary"
          size="sm"
          onPress={() => void ad.watch()}
          loading={ad.watching}
        />
      ) : null}
      {ad.note ? <Text style={styles.note}>{ad.note}</Text> : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    wrap: { gap: spacing.xs, alignItems: "flex-start" },
    note: { ...typography.caption, color: c.textMuted },
  });
