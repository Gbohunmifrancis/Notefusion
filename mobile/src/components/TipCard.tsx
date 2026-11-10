/**
 * "Tips for you" on Home: the API's one suggestion for this account (`lib/userTip`), in Doh's card's place when Doh has
 * nothing to say. A neutral tile with the sparkle, one line in bold, a line or two under it, one text action, and × to
 * put it away. Never Doh: there is one Doh on a screen, and this is the account's own activity talking.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Icon } from "./Icon";
import { Button } from "./Button";
import { Touchable } from "./Touchable";
import type { UserTip } from "../api/types";
import { fonts, radii, type Palette, type Shadows } from "../design/theme";
import { useColors, useTheme, useThemedStyles } from "../lib/theme";

/** The text button's own side padding (`Button`), taken back so its word lines up with the lines above. */
const TEXT_PAD = 12;

export function TipCard({ tip, onAction, onClose }: { tip: UserTip; onAction: () => void; onClose: () => void }) {
  const c = useColors();
  const { mode } = useTheme();
  const styles = useThemedStyles(makeStyles);
  return (
    <View style={[styles.card, mode === "light" && styles.cardDay]}>
      <View style={styles.tile}>
        <Icon name="reward" size={20} color={c.icon} />
      </View>
      <View style={styles.text}>
        <Text style={styles.title}>{tip.title}</Text>
        {tip.body ? <Text style={styles.body}>{tip.body}</Text> : null}
        <Button
          label={tip.action || "Open"}
          variant="text"
          size="sm"
          icon="next"
          iconPosition="right"
          onPress={onAction}
          style={styles.action}
        />
      </View>
      <Touchable
        onPress={onClose}
        style={styles.close}
        radius={radii.pill}
        ripple="borderless"
        hitSlop={4}
        accessibilityLabel="Hide this tip"
      >
        <Icon name="close" size={18} color={c.textFaint} />
      </Touchable>
    </View>
  );
}

const makeStyles = (c: Palette, s: Shadows) =>
  StyleSheet.create({
    card: {
      flexDirection: "row",
      alignItems: "flex-start",
      gap: 12,
      marginTop: 18,
      paddingTop: 14,
      paddingBottom: 6,
      paddingLeft: 14,
      paddingRight: 40,
      borderRadius: 18,
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
    },
    cardDay: {
      ...s.card,
    },
    tile: {
      width: 40,
      height: 40,
      borderRadius: 12,
      alignItems: "center",
      justifyContent: "center",
      backgroundColor: c.surfaceAlt,
    },
    text: {
      flex: 1,
      minWidth: 0,
    },
    title: {
      fontFamily: fonts.semibold,
      fontSize: 15,
      lineHeight: 20,
      color: c.text,
    },
    body: {
      fontFamily: fonts.regular,
      fontSize: 13.5,
      lineHeight: 19,
      color: c.textMuted,
      marginTop: 3,
    },
    action: {
      alignSelf: "flex-start",
      marginLeft: -TEXT_PAD,
      marginTop: 2,
    },
    close: {
      position: "absolute",
      top: 4,
      right: 4,
      width: 36,
      height: 36,
      alignItems: "center",
      justifyContent: "center",
    },
  });
