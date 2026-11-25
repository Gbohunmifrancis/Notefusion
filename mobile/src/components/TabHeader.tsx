import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { HeaderAvatar } from "./HeaderAvatar";
import { GoProPill } from "./GoProPill";
import { fonts, spacing, typography, type Palette } from "../design/theme";
import { useThemedStyles } from "../lib/theme";

/**
 * A tab's header (board a-core/04): the tab's name on the left, under a small line when it has one ("628 hymns
 * and tunes · offline"), and the account's avatar on the right, which opens Profile. No back button: a tab is
 * a place, not a step. `children` sit just before the avatar (Practice's style pill), and for a free account the Go Pro
 * pill before them (components/GoProPill, lib/proNudge).
 */
export function TabHeader({
  title,
  eyebrow,
  quiet = false,
  children,
}: {
  title: string;
  eyebrow?: string | null;
  /** The title in Geist medium, a size up, as a calm tab's (Practice). */
  quiet?: boolean;
  children?: React.ReactNode;
}) {
  const styles = useThemedStyles(makeStyles);
  return (
    <View style={styles.row}>
      <View style={styles.titleBlock}>
        {eyebrow ? (
          <Text style={styles.eyebrow} numberOfLines={1}>
            {eyebrow}
          </Text>
        ) : null}
        <Text
          style={[styles.title, quiet && styles.titleQuiet]}
          numberOfLines={1}
          // A large system text size (or a long pill beside it) shrinks the name a little rather than cutting it.
          adjustsFontSizeToFit
          minimumFontScale={0.7}
          accessibilityRole="header"
        >
          {title}
        </Text>
      </View>
      <View style={styles.actions}>
        <GoProPill where={title} />
        {children}
        <HeaderAvatar />
      </View>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    row: {
      flexDirection: "row",
      alignItems: "center",
      minHeight: 48,
      marginTop: spacing.sm,
      marginBottom: spacing.lg,
      gap: spacing.md,
    },
    titleBlock: { flex: 1 },
    eyebrow: {
      ...typography.caption,
      color: c.textFaint,
      textTransform: "uppercase",
      letterSpacing: 1,
      // The caption's own 12: the app's smallest words, never under (it was 10).
    },
    title: { ...typography.pageTitle, color: c.text, marginTop: 1 },
    titleQuiet: { fontFamily: fonts.medium, fontSize: 28, lineHeight: 32, letterSpacing: -0.3 },
    actions: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  });
