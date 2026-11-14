import React from "react";
import { StyleSheet, Text, View, type StyleProp, type ViewStyle } from "react-native";
import { Icon } from "../Icon";
import { fonts, radii, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";

/**
 * "Fast lane" for a send a fast-lane ad put first (lib/useFastLaneAd), on Record and the link card: blue, never Pro's
 * gold, which is Pro's own fast lane.
 */
export function FastLanePill({
  label = "Fast lane",
  accessibilityLabel = "Fast lane: this one goes first",
  style,
}: {
  label?: string;
  accessibilityLabel?: string;
  style?: StyleProp<ViewStyle>;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <View style={[styles.pill, style]} accessibilityLabel={accessibilityLabel}>
      <Icon name="quick" size={12} color={colors.link} />
      <Text style={styles.text} maxFontSizeMultiplier={1.15}>
        {label}
      </Text>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    pill: {
      alignSelf: "center",
      flexDirection: "row",
      alignItems: "center",
      gap: 4,
      minHeight: 26,
      paddingHorizontal: 10,
      paddingVertical: 4,
      borderRadius: radii.pill,
      backgroundColor: c.accentSoft,
      borderWidth: 1,
      borderColor: c.accentGlow,
    },
    text: { fontFamily: fonts.medium, fontSize: 12, color: c.link },
  });
