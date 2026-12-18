/**
 * One folded row under the Practice tab's hero (the season's path, the day's quests, the choir's league, the arcade,
 * the modes): its title and a chevron, closed by default, and a tap opens its card in place under it. The screen holds
 * which are open, so "Play the Arcade" can open one and scroll to it.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Icon } from "../Icon";
import { Touchable } from "../Touchable";
import { fonts, motion, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";

export function FoldedRow({
  title,
  meta,
  open,
  onToggle,
  onLayoutY,
  children,
}: {
  title: string;
  /** A short note at the row's end ("Harder each level"), or none. */
  meta?: string | null;
  open: boolean;
  onToggle: () => void;
  /** Where the row sits in the scroll, for a way in that scrolls to it. */
  onLayoutY?: (y: number) => void;
  children: React.ReactNode;
}) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <View style={styles.wrap} onLayout={onLayoutY ? (e) => onLayoutY(e.nativeEvent.layout.y) : undefined}>
      <Touchable
        onPress={onToggle}
        scaleTo={motion.scale.row}
        radius={12}
        accessibilityRole="button"
        accessibilityLabel={meta ? `${title}, ${meta}` : title}
        accessibilityState={{ expanded: open }}
      >
        <View style={styles.row}>
          <Text style={styles.title} numberOfLines={1} accessibilityRole="header">{title}</Text>
          {meta ? <Text style={styles.meta} numberOfLines={1}>{meta}</Text> : null}
          <View style={open ? styles.chevronOpen : undefined}>
            <Icon name="down" size={18} color={c.textMuted} />
          </View>
        </View>
      </Touchable>
      {open ? <View style={styles.body}>{children}</View> : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    wrap: { marginTop: 8 },
    row: {
      flexDirection: "row",
      alignItems: "center",
      gap: 8,
      minHeight: 52,
      paddingHorizontal: 16,
      borderRadius: 12,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    title: { flex: 1, minWidth: 0, fontFamily: fonts.medium, fontSize: 16, lineHeight: 22, color: c.text },
    meta: { fontFamily: fonts.regular, fontSize: 13, color: c.textMuted, flexShrink: 1 },
    chevronOpen: { transform: [{ rotate: "180deg" }] },
    body: { marginTop: 4 },
  });
