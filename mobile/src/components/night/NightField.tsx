import React, { forwardRef, useEffect, useRef, useState } from "react";
import {
  Animated,
  Easing,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
  type TextInputProps,
} from "react-native";
import { useReducedMotion } from "react-native-reanimated";
import { Icon } from "../Icon";
import { pressedLink, useNightStyles } from "./NightUI";
import { useNight } from "../../lib/useNight";
import { nightFonts, type NightPalette } from "../../design/theme";
import { SecretField, fillRow } from "../../lib/replayPrivacy";

interface Props extends Omit<TextInputProps, "style" | "placeholder" | "secureTextEntry"> {
  label: string;
  value: string;
  /** A password field: hidden by default, with an eye to show it. */
  secure?: boolean;
  /** One plain sentence under the field. Never server text. */
  error?: string;
}

/**
 * The floating-label field from the redesign: the label rests inside the field
 * like a placeholder and lifts to a small caption on focus or once there is a
 * value, so the field always says what it is for. The focused field is ringed
 * in blue.
 */
export const NightField = forwardRef<TextInput, Props>(function NightField(
  { label, value, secure = false, error, onFocus, onBlur, ...input },
  ref,
) {
  const { c } = useNight();
  const styles = useNightStyles(makeStyles);
  const [focused, setFocused] = useState(false);
  const [shown, setShown] = useState(false);
  const raised = focused || value.length > 0;
  const lift = useRef(new Animated.Value(raised ? 1 : 0)).current;
  const reduceMotion = useReducedMotion();

  useEffect(() => {
    // Reduce Motion: the label is simply in its new place, never slid and shrunk there.
    if (reduceMotion) {
      lift.setValue(raised ? 1 : 0);
      return;
    }
    Animated.timing(lift, {
      toValue: raised ? 1 : 0,
      duration: 160,
      easing: Easing.out(Easing.cubic),
      useNativeDriver: true,
    }).start();
  }, [raised, lift, reduceMotion]);

  const labelStyle = {
    transform: [
      { translateY: lift.interpolate({ inputRange: [0, 1], outputRange: [11, 0] }) },
      { scale: lift.interpolate({ inputRange: [0, 1], outputRange: [16 / 12, 1] }) },
    ],
  };

  return (
    <View>
      <View style={[styles.field, focused && styles.fieldFocused, !!error && styles.fieldError]}>
        {focused && <View pointerEvents="none" style={styles.ring} />}
        <Animated.Text
          pointerEvents="none"
          numberOfLines={1}
          style={[styles.label, labelStyle]}
        >
          {label}
        </Animated.Text>
        <View style={styles.inputRow}>
          <SecretField secret={Boolean(secure)} style={fillRow}>
            <TextInput
              ref={ref}
              value={value}
              secureTextEntry={secure && !shown}
              placeholderTextColor={c.faint}
              selectionColor={c.blue}
              cursorColor={c.ice}
              accessibilityLabel={label}
              // The problem is part of the field for a screen reader, not only drawn under it.
              accessibilityHint={error}
              onFocus={(e) => {
                setFocused(true);
                onFocus?.(e);
              }}
              onBlur={(e) => {
                setFocused(false);
                onBlur?.(e);
              }}
              style={styles.input}
              {...input}
            />
          </SecretField>
          {secure && (
            <Pressable
              onPress={() => setShown((s) => !s)}
              // A 20 pt eye: the slop makes it a 48 pt target inside the field.
              hitSlop={14}
              accessibilityRole="button"
              accessibilityLabel={shown ? "Hide password" : "Show password"}
              // The links' instant dim, so a tap on the eye is seen to land.
              style={({ pressed }) => [styles.eye, pressed && pressedLink]}
            >
              <Icon name={shown ? "eye-off" : "eye"} size={20} color={c.muted} />
            </Pressable>
          )}
        </View>
      </View>
      {error ? (
        // Said as it appears (on leaving the field, or a tap on the button), as the in-app TextField's ProblemNote is.
        <View style={styles.errorRow} accessibilityLiveRegion="polite">
          <Icon name="problem" size={14} color={c.amber} />
          <Text style={styles.error}>{error}</Text>
        </View>
      ) : null}
    </View>
  );
});

const makeStyles = (c: NightPalette, dark: boolean) =>
  StyleSheet.create({
    field: {
      height: 62,
      borderRadius: 18,
      backgroundColor: c.surface2,
      borderWidth: 1,
      // An edge you can find at rest: c.dim is 3.35:1 on the canvas (the old 7 % white hairline was 1.21:1). A
      // border, not a brighter fill, so the typing keeps its 16:1 (board n-ux-low Q3f).
      borderColor: c.dim,
      paddingHorizontal: 16,
    },
    fieldFocused: { borderColor: c.blueRing },
    fieldError: { borderColor: dark ? "rgba(245, 181, 68, 0.55)" : "rgba(180, 83, 9, 0.55)" },
    /** The soft 4px halo outside the focused border. */
    ring: {
      position: "absolute",
      top: -5,
      left: -5,
      right: -5,
      bottom: -5,
      borderRadius: 22,
      borderWidth: 4,
      borderColor: c.blueSoft,
    },
    label: {
      position: "absolute",
      left: 16,
      top: 10,
      // Lifted, it is the app's smallest words: 12, never under.
      fontSize: 12,
      fontFamily: nightFonts.medium,
      color: c.muted,
      transformOrigin: "left center",
    },
    inputRow: { flex: 1, flexDirection: "row", alignItems: "center", paddingTop: 18 },
    input: {
      flex: 1,
      height: "100%",
      paddingVertical: 0,
      // 16, as every field's typing is (and the resting label grows to match it).
      fontSize: 16,
      fontFamily: nightFonts.regular,
      color: c.text,
    },
    eye: { paddingLeft: 10 },
    /** A problem in plain words with a small amber icon, never red (board 7c). */
    errorRow: {
      flexDirection: "row",
      alignItems: "center",
      gap: 6,
      marginTop: 7,
      marginLeft: 4,
    },
    error: {
      flexShrink: 1,
      fontSize: 13,
      fontFamily: nightFonts.medium,
      color: c.muted,
    },
  });
