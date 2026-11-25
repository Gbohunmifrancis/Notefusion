import React from "react";
import { StyleSheet, Text } from "react-native";
import { useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";
import { Icon } from "./Icon";
import { Touchable } from "./Touchable";
import { fonts, radii, type Palette } from "../design/theme";
import { useColors, useThemedStyles } from "../lib/theme";
import { useProOffer } from "../lib/useProOffer";
import { logAnalyticsEvent } from "../lib/analytics";
import { leaveThrough } from "../lib/leaveGuard";
import type { RootStackParams } from "../navigation/types";

/**
 * "Go Pro" beside the avatar in a tab's header, for a free account only (lib/proNudge): the app's blue, Pro's gold crown,
 * a tap to the plans. Never for Pro, a choir seat, a guest or an account not yet read.
 */
export function GoProPill({ where }: { where: string }) {
  const nav = useNavigation<NativeStackNavigationProp<RootStackParams>>();
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const { free, monthly } = useProOffer();
  if (!free) return null;
  return (
    <Touchable
      onPress={() => {
        void logAnalyticsEvent("go_pro_tap", { where });
        leaveThrough(() => nav.navigate("Upgrade", monthly ? { planId: monthly.id } : undefined));
      }}
      style={styles.pill}
      radius={radii.pill}
      hitSlop={{ top: 7, bottom: 7, left: 4, right: 4 }}
      accessibilityLabel="Go Pro: see the plans"
    >
      <Icon name="pro" size={15} color={c.premium} />
      <Text style={styles.label} numberOfLines={1}>Go Pro</Text>
    </Touchable>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    pill: {
      flexDirection: "row",
      alignItems: "center",
      gap: 6,
      height: 34,
      paddingHorizontal: 12,
      borderRadius: radii.pill,
      backgroundColor: c.accent,
    },
    label: { fontFamily: fonts.semibold, fontSize: 13.5, lineHeight: 18, color: c.onAccent },
  });
