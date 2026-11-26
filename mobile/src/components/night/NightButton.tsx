import React, { useEffect, useRef, useState } from "react";
import {
  ActivityIndicator,
  Animated,
  Easing,
  Pressable,
  StyleSheet,
  Text,
  View,
  type LayoutChangeEvent,
  type StyleProp,
  type ViewStyle,
} from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import { useReducedMotion } from "react-native-reanimated";
import { nightFonts, type NightPalette } from "../../design/theme";
import { useNight } from "../../lib/useNight";
import * as haptics from "../../lib/haptics";

type Variant = "white" | "blue" | "ghost";

interface Props {
  label: string;
  onPress?: () => void;
  /**
   * `blue` is the one primary (glow and sheen); `white` the solid alternative to it (white in Night, navy in Day);
   * `ghost` the quiet secondary choice beside either, edged.
   */
  variant?: Variant;
  loading?: boolean;
  disabled?: boolean;
  /** Drawn before the label, e.g. Google's "G". */
  icon?: React.ReactNode;
  /** A small trailing chip, e.g. "Last used". */
  badge?: string;
  style?: StyleProp<ViewStyle>;
}

/** The face's height: the 48 of the app's `md` button. A floor: a wrapped word grows it. */
const FACE = 48;
/** The lip showing under the face at rest. */
const LIP = 5;
/** Pressed, the face sinks onto the lip and leaves 1 px of it. */
const SINK = LIP - 1;
/** One sweep of the blue button's sheen, then the rest of its ~4 s cycle. */
const SHEEN_MS = 900;
const SHEEN_REST_MS = 3100;
const SHEEN_W = 56;

interface Look {
  face: string;
  lip: string;
  text: string;
  /** Edge around the face and the lip (the quiet button's), or none. */
  edge?: string;
  /** The highlight's top alpha over the face's upper part. */
  gloss: number;
  badgeFill: string;
  badgeText: string;
  /** The blue's glow behind it, or none. */
  glow?: string;
}

function lookOf(variant: Variant, c: NightPalette, dark: boolean): Look {
  if (variant === "blue") {
    return {
      face: c.blueDeep,
      lip: "#1538A0",
      text: "#FFFFFF",
      gloss: 0.35,
      badgeFill: "rgba(255, 255, 255, 0.14)",
      badgeText: "#FFFFFF",
      glow: dark ? "rgba(47, 123, 255, 0.55)" : "rgba(47, 123, 255, 0.30)",
    };
  }
  if (variant === "white") {
    return dark
      ? {
          face: "#FFFFFF",
          lip: "#AEB8CC",
          text: c.onWhite,
          gloss: 0.35,
          badgeFill: "rgba(10, 13, 20, 0.08)",
          badgeText: c.onWhite,
        }
      : {
          face: "#0F172A",
          lip: "#020617",
          text: "#FFFFFF",
          gloss: 0.22,
          badgeFill: "rgba(255, 255, 255, 0.14)",
          badgeText: "#FFFFFF",
        };
  }
  // The quiet one: an opaque face (the lip must not show through it) with an edge you can find on either canvas.
  return dark
    ? {
        face: "#161B26",
        lip: "#0B0E15",
        text: c.text,
        edge: c.dim,
        gloss: 0.08,
        badgeFill: c.blueSoft,
        badgeText: c.ice,
      }
    : {
        face: "#FFFFFF",
        lip: "#CBD5E1",
        text: c.text,
        edge: c.line2,
        gloss: 0.35,
        badgeFill: c.blueSoft,
        badgeText: c.ice,
      };
}

/**
 * The first-run screens' action (welcome, sign-in, verify, onboarding), drawn as a physical key in the look on screen:
 * a face on a darker lip, a gloss over its top, and pressed it sinks onto the lip and springs back. The blue one also
 * glows and, every ~4 s, a sheen crosses it. Disabled or loading it is flat (sunk, no gloss, no glow), disabled at
 * 40 %. Reduce Motion: no sheen, and the press is a step, not a movement.
 */
export function NightButton({
  label,
  onPress,
  variant = "white",
  loading = false,
  disabled = false,
  icon,
  badge,
  style,
}: Props) {
  const { c, dark } = useNight();
  const look = lookOf(variant, c, dark);
  const reduceMotion = useReducedMotion();
  const inactive = disabled || loading;
  const [focused, setFocused] = useState(false);
  const [faceWidth, setFaceWidth] = useState(0);

  const pressed = useRef(new Animated.Value(0)).current;
  const sheen = useRef(new Animated.Value(0)).current;

  const press = (to: number) => {
    if (reduceMotion) {
      pressed.setValue(to);
      return;
    }
    if (to === 1) {
      Animated.timing(pressed, { toValue: 1, duration: 70, easing: Easing.out(Easing.quad), useNativeDriver: true }).start();
    } else {
      Animated.spring(pressed, { toValue: 0, speed: 22, bounciness: 9, useNativeDriver: true }).start();
    }
  };

  const sweeping = variant === "blue" && !inactive && !reduceMotion && faceWidth > 0;
  useEffect(() => {
    if (!sweeping) {
      sheen.setValue(0);
      return undefined;
    }
    const loop = Animated.loop(
      Animated.sequence([
        Animated.delay(SHEEN_REST_MS),
        Animated.timing(sheen, { toValue: 1, duration: SHEEN_MS, easing: Easing.inOut(Easing.quad), useNativeDriver: true }),
        Animated.timing(sheen, { toValue: 0, duration: 0, useNativeDriver: true }),
      ]),
    );
    loop.start();
    return () => loop.stop();
  }, [sweeping, sheen]);

  const sink = inactive ? SINK + 1 : pressed.interpolate({ inputRange: [0, 1], outputRange: [0, SINK] });
  const sheenX = sheen.interpolate({ inputRange: [0, 1], outputRange: [-SHEEN_W * 2, faceWidth + SHEEN_W] });

  // Google's G keeps its colours on a white disc: its own blue would vanish on a coloured face.
  const leading = icon ? (variant === "ghost" ? icon : <View style={styles.disc}>{icon}</View>) : null;

  return (
    <Pressable
      onPress={inactive ? undefined : onPress}
      onPressIn={() => {
        if (inactive) return;
        press(1);
        haptics.play("light");
      }}
      onPressOut={() => press(0)}
      onFocus={() => setFocused(true)}
      onBlur={() => setFocused(false)}
      accessibilityRole="button"
      accessibilityLabel={label}
      accessibilityState={{ disabled: inactive, busy: loading }}
      style={[styles.root, style, disabled && styles.disabled]}
    >
      {/* The lip: the key's side, showing under the face. The glow rides on it so the face's clip cannot cut it. */}
      <View
        pointerEvents="none"
        style={[
          styles.lip,
          { backgroundColor: look.lip },
          look.edge ? { borderWidth: 1, borderColor: look.edge } : null,
          look.glow && !inactive ? { boxShadow: `0px 8px 22px ${look.glow}` } : null,
        ]}
      />
      <Animated.View
        onLayout={(e: LayoutChangeEvent) => setFaceWidth(e.nativeEvent.layout.width)}
        style={[
          styles.face,
          { backgroundColor: look.face, transform: [{ translateY: sink }] },
          look.edge ? { borderWidth: 1, borderColor: look.edge } : null,
        ]}
      >
        {inactive ? null : (
          <LinearGradient
            pointerEvents="none"
            colors={[`rgba(255, 255, 255, ${look.gloss})`, "rgba(255, 255, 255, 0)"]}
            style={styles.gloss}
          />
        )}
        {sweeping ? (
          <Animated.View pointerEvents="none" style={[styles.sheen, { transform: [{ translateX: sheenX }, { rotate: "20deg" }] }]}>
            <LinearGradient
              colors={["rgba(255, 255, 255, 0)", "rgba(255, 255, 255, 0.32)", "rgba(255, 255, 255, 0)"]}
              start={{ x: 0, y: 0.5 }}
              end={{ x: 1, y: 0.5 }}
              style={StyleSheet.absoluteFill}
            />
          </Animated.View>
        ) : null}
        <View style={[styles.row, loading && styles.hidden]}>
          {leading}
          <Text style={[styles.label, { color: look.text }]} numberOfLines={2}>
            {label}
          </Text>
          {badge ? (
            <View style={[styles.badge, { backgroundColor: look.badgeFill }]}>
              <Text style={[styles.badgeText, { color: look.badgeText }]}>{badge}</Text>
            </View>
          ) : null}
        </View>
        {loading ? (
          <View style={styles.spinner} pointerEvents="none">
            <ActivityIndicator color={look.text} size="small" />
          </View>
        ) : null}
      </Animated.View>
      {focused ? <View pointerEvents="none" style={[styles.focusRing, { borderColor: c.ice }]} /> : null}
    </Pressable>
  );
}

const styles = StyleSheet.create({
  /** The face plus the lip's room under it, so a press never moves the row around it. */
  root: { alignSelf: "stretch", paddingBottom: LIP },
  disabled: { opacity: 0.4 },
  lip: {
    position: "absolute",
    top: LIP,
    left: 0,
    right: 0,
    bottom: 0,
    borderRadius: 999,
  },
  face: {
    minHeight: FACE,
    paddingHorizontal: 22,
    paddingVertical: 6,
    borderRadius: 999,
    overflow: "hidden",
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
  },
  gloss: { position: "absolute", top: 0, left: 0, right: 0, height: "45%" },
  sheen: { position: "absolute", top: -FACE / 2, bottom: -FACE / 2, left: 0, width: SHEEN_W },
  row: { flexShrink: 1, flexDirection: "row", alignItems: "center", gap: 8 },
  hidden: { opacity: 0 },
  spinner: {
    position: "absolute",
    top: 0,
    right: 0,
    bottom: 0,
    left: 0,
    alignItems: "center",
    justifyContent: "center",
  },
  label: { flexShrink: 1, fontFamily: nightFonts.semibold, fontSize: 16, textAlign: "center" },
  badge: { height: 22, paddingHorizontal: 8, borderRadius: 999, justifyContent: "center" },
  // The app's smallest words: 12, never under.
  badgeText: { fontFamily: nightFonts.semibold, fontSize: 12 },
  disc: {
    width: 28,
    height: 28,
    borderRadius: 14,
    backgroundColor: "#FFFFFF",
    alignItems: "center",
    justifyContent: "center",
  },
  /** Outside the key, 2 px clear of it, for a keyboard or D-pad's focus. */
  focusRing: {
    position: "absolute",
    top: -4,
    right: -4,
    bottom: -4,
    left: -4,
    borderRadius: 999,
    borderWidth: 2,
  },
});
