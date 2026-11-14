/**
 * At zero hearts (a marked take would be refused, `PRACTICE_NO_HEARTS`), in the drill card's place and a mode's start:
 * "You're out of hearts", a rewarded ad for one back (only while one is offered), Pro's unlimited hearts (the Upgrade
 * screen, as every Pro row opens it) and the next heart's clock, live each second while it is on screen. When the clock
 * runs out the hearts are read again, and the card gives way to the start once the server agrees. They are read again too
 * whenever the screen comes back into view (back from Upgrade) and when the membership turns Pro, so a singer who bought
 * Pro here is not left locked out. The heart is the game's pink, never red or Pro's gold.
 */

import React, { useCallback, useEffect, useRef, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { useFocusEffect, useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";
import type { Hearts, PracticeProgress } from "../../api/types";
import type { RootStackParams } from "../../navigation/types";
import { Button } from "../Button";
import { Icon } from "../Icon";
import { HEART_BUTTON } from "../../lib/adRules";
import { nextHeartIn } from "../../lib/practiceProgress";
import { refreshHearts } from "../../lib/practiceHearts";
import { useHeartAd } from "../../lib/usePracticeAd";
import { useSubscription } from "../../lib/subscription";
import { toneText } from "../../design/gameColors";
import { fonts, radii, spacing, typography, type Palette } from "../../design/theme";
import { useTheme, useThemedStyles } from "../../lib/theme";

export function OutOfHearts({
  hearts,
  onProgress,
}: {
  hearts: Hearts;
  /** The progress read when a heart came back (by the ad or the clock), for a screen that draws it. */
  onProgress?: (p: PracticeProgress) => void;
}) {
  const { mode } = useTheme();
  const styles = useThemedStyles(makeStyles);
  const nav = useNavigation<NativeStackNavigationProp<RootStackParams>>();
  const ad = useHeartAd(hearts, onProgress);
  const [now, setNow] = useState(() => new Date());
  const clock = nextHeartIn(hearts, now);
  /** The `nextHeartAtUtc` already read again for, so a clock at 0:00 asks once, not every second. */
  const askedFor = useRef<string | null>(null);

  useEffect(() => {
    const t = setInterval(() => setNow(new Date()), 1000);
    return () => clearInterval(t);
  }, []);

  // Back in view (from Upgrade, or another screen) and Pro bought: the hearts as the server has them now.
  const reread = useCallback(() => {
    void refreshHearts().then((p) => { if (p) onProgress?.(p); });
  }, [onProgress]);
  const pro = !!useSubscription().subscription?.isActive;
  const firstFocus = useRef(true);
  useFocusEffect(
    useCallback(() => {
      // The card was drawn from a fresh read; only a return to it reads again.
      if (firstFocus.current) {
        firstFocus.current = false;
        return;
      }
      reread();
    }, [reread]),
  );
  const wasPro = useRef(pro);
  useEffect(() => {
    if (pro && !wasPro.current) reread();
    wasPro.current = pro;
  }, [pro, reread]);

  useEffect(() => {
    const due = hearts.nextHeartAtUtc;
    if (clock !== "0:00" || !due || askedFor.current === due) return;
    askedFor.current = due;
    reread();
  }, [clock, hearts.nextHeartAtUtc, reread]);

  const pink = toneText(mode, "pink");
  return (
    <View style={styles.card} accessibilityLiveRegion="polite">
      <View style={styles.head}>
        <Icon name="heart" size={28} color={pink} />
        <Text style={styles.title} accessibilityRole="header">You're out of hearts</Text>
      </View>
      {ad.offered ? (
        <Button label={HEART_BUTTON} accessibilityLabel="Watch an ad for one heart" onPress={() => void ad.watch()} loading={ad.watching} block />
      ) : null}
      <Button
        label="Unlimited with Pro"
        icon="pro"
        variant={ad.offered ? "secondary" : "primary"}
        onPress={() => nav.navigate("Upgrade")}
        disabled={ad.watching}
        block
      />
      {clock ? (
        <Text style={styles.clock} accessibilityLabel={`Next heart in ${clock}`}>
          Next heart in <Text style={[styles.clockValue, { color: pink }]}>{clock}</Text>
        </Text>
      ) : null}
      {ad.note ? <Text style={styles.note}>{ad.note}</Text> : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      gap: spacing.md,
      padding: spacing.lg,
      borderRadius: radii.lg,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
      marginBottom: spacing.md,
    },
    head: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    title: { ...typography.title, fontSize: 20, color: c.text, flexShrink: 1 },
    clock: { fontFamily: fonts.medium, fontSize: 15, color: c.textMuted, textAlign: "center" },
    clockValue: { fontFamily: fonts.bold, fontVariant: ["tabular-nums"] },
    note: { ...typography.caption, color: c.textMuted, textAlign: "center" },
  });
