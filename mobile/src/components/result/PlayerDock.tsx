import React, { useEffect, useRef } from "react";
import { ActivityIndicator, Animated, Easing, StyleSheet, Text, View, type LayoutChangeEvent } from "react-native";
import { useReducedMotion } from "react-native-reanimated";
import { Icon } from "../Icon";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { Touchable } from "../Touchable";
import { Button } from "../Button";
import { fonts, motion, radii, spacing, typography, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";
import { clamp, formatTime, useSeekDrag, type Practice } from "./usePractice";
import { ProblemNote } from "../ProblemNote";
import { BackingControl, type BackingControlProps } from "./BackingControl";

/** How much the sheet's scroll content must leave clear under the dock. */
export const DOCK_CLEARANCE = 112;

/** How far one screen-reader step moves the scrubber. */
const SEEK_STEP_SEC = 5;

/** The dock's arrival: in from 8 px low over 200 ms, the move Doh's first-open toast leaves with (board n-ux-low Q1f). */
const ENTER_MS = 200;
const ENTER_RISE = 8;

/**
 * The player docked over the bottom of the sheet: play, a scrubber with mono times,
 * and the sheet's one labelled next step, Practise (board m-ux-medium P1a): Learn my part when the sheet has
 * parts, else Rehearse's loop — what the first-open toast offers, kept on screen after it goes. The audio is
 * the piano rendering of the notes; on a sheet with the song's backing (boards o-backing O1, O3) the dock grows a
 * hairline and "Song backing" with its switch and the Solfa · Backing balance, and play, pause and the scrubber drive
 * both on one clock. Every other sheet's dock is exactly as it was.
 *
 * `locked` (lib/playbackLock: a free account's weekly sheet, made after its trial) keeps the dock's place but plays
 * nothing: the play button wears a lock, the line says why ("Without Pro, this sheet is to read."), the one under it
 * what opens it, and a tap anywhere on it opens the plans. No scrubber, no Practise and no backing, as each of them is
 * playback.
 */
export function PlayerDock({
  practice,
  onPractise,
  lift = 0,
  onHeight,
  backing,
  locked,
  quiet = false,
}: {
  practice: Practice;
  /** Learn my part, or Rehearse for a sheet without parts (ResultScreen `practiseNow`). */
  onPractise: () => void;
  /** Raised this far above its place, over a card pinned under it (a guest's "Keep this sheet"). */
  lift?: number;
  /** The dock's height as laid out, for what floats over it (an unsaved sheet's Save to Library). */
  onHeight?: (height: number) => void;
  /** The song's backing rows; absent (or `none`) on every sheet without a backing to speak of. */
  backing?: BackingControlProps;
  /**
   * Playback is Pro on this sheet: the line to show (why), the one under it (what opens it; "See Pro plans" when
   * absent), what a screen reader hears, and where a tap goes (the plans).
   */
  locked?: {
    line: string;
    hint?: string;
    accessibilityLabel?: string;
    onUnlock: () => void;
    /** A free account the server shows ads to may watch one to open this sheet's playback (lib/adRules). */
    watch?: { label: string; busy: boolean; onPress: () => void };
  };
  /**
   * Save to Library floats over the dock (an unsaved sheet): Play steps back to the quiet circle, still playing, so
   * Save is the screen's one filled button (audit M26).
   */
  quiet?: boolean;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const insets = useSafeAreaInsets();
  const { panResponder, dragFraction, onTrackWidth } = useSeekDrag(practice);
  const { ready, isLoading, isPlaying, position, duration, error } = practice;
  const reduceMotion = useReducedMotion();

  // Fades in and rises as it mounts (after the first-open toast, or with the sheet), rather than appearing in one frame.
  const enter = useRef(new Animated.Value(0)).current;
  useEffect(() => {
    Animated.timing(enter, { toValue: 1, duration: ENTER_MS, easing: Easing.out(Easing.cubic), useNativeDriver: true }).start();
  }, [enter]);
  const rise = enter.interpolate({ inputRange: [0, 1], outputRange: [reduceMotion ? 0 : ENTER_RISE, 0] });

  const played = dragFraction ?? (duration > 0 ? clamp(position / duration, 0, 1) : 0);

  /** A screen reader's swipe up or down on the scrubber: five seconds on or back, as a drag cannot be done by it. */
  const nudge = (seconds: number) => {
    if (!ready || duration <= 0) return;
    void practice.seekTo(clamp(position + seconds, 0, duration));
  };

  const dockStyle = [styles.dock, { bottom: insets.bottom + 10 + lift, opacity: enter, transform: [{ translateY: rise }] }];
  const onLayout = onHeight ? (e: LayoutChangeEvent) => onHeight(Math.round(e.nativeEvent.layout.height)) : undefined;

  if (locked) {
    return (
      <Animated.View style={dockStyle} onLayout={onLayout}>
        <Touchable
          onPress={locked.onUnlock}
          style={styles.row}
          radius={radii.lg}
          accessibilityRole="button"
          accessibilityLabel={locked.accessibilityLabel ?? `${locked.line} See Pro plans`}
        >
          <View style={[styles.play, styles.playIdle]}>
            <Icon name="lock" size={18} color={colors.text} />
          </View>
          <View style={styles.progress}>
            <Text style={styles.lockedLine}>{locked.line}</Text>
            <Text style={styles.lockedHint}>{locked.hint ?? "See Pro plans"}</Text>
          </View>
          <Icon name="chevron" size={16} color={colors.textFaint} />
        </Touchable>
        {locked.watch ? (
          <Button
            label={locked.watch.label}
            icon="play"
            variant="secondary"
            size="sm"
            loading={locked.watch.busy}
            onPress={locked.watch.onPress}
            style={styles.watch}
            accessibilityLabel={`${locked.watch.label}. A short ad opens playback and Learn my part on this sheet.`}
          />
        ) : null}
      </Animated.View>
    );
  }

  return (
    <Animated.View style={dockStyle} onLayout={onLayout}>
      <View style={styles.row}>
        <Touchable
          onPress={() => void practice.togglePlay()}
          disabled={!ready || isLoading}
          style={[styles.play, (!ready || quiet) && styles.playIdle, quiet && ready && styles.playQuiet]}
          scaleTo={motion.scale.large}
          radius={22}
          accessibilityRole="button"
          accessibilityLabel={isPlaying ? "Pause playback" : "Play melody"}
        >
          {isLoading ? (
            <ActivityIndicator size="small" color={colors.bg} />
          ) : (
            <Icon
              name={isPlaying ? "pause" : "play"}
              size={20}
              color={ready ? (quiet ? colors.text : colors.bg) : colors.textFaint}
              style={isPlaying ? undefined : styles.playGlyph}
            />
          )}
        </Touchable>

        <View style={styles.progress}>
          <View
            style={styles.track}
            onLayout={(e) => onTrackWidth(e.nativeEvent.layout.width)}
            accessible
            accessibilityRole="adjustable"
            accessibilityLabel="Playback position"
            accessibilityValue={{
              min: 0,
              max: Math.round(duration),
              now: Math.round(position),
              text: `${formatTime(position)} of ${formatTime(duration)}`,
            }}
            accessibilityActions={[{ name: "increment" }, { name: "decrement" }]}
            onAccessibilityAction={(e) => nudge(e.nativeEvent.actionName === "increment" ? SEEK_STEP_SEC : -SEEK_STEP_SEC)}
            {...panResponder.panHandlers}
          >
            <View style={styles.rail}>
              <View style={[styles.fill, { width: `${played * 100}%` }]} />
            </View>
            <View style={[styles.thumb, { left: `${played * 100}%` }]} pointerEvents="none" />
          </View>
          {/* While the piano is made (a long sheet's takes a few seconds, in slices: lib/melodyAudio), the line under
              the scrubber says so in place of two 0:00s (audit L67): a spinner on a grey Play alone read as stuck. */}
          {!ready && !error ? (
            <Text style={styles.getting} accessibilityLiveRegion="polite" numberOfLines={1}>
              Getting the piano ready…
            </Text>
          ) : (
            <View style={styles.times}>
              <Text style={styles.time}>{formatTime(position)}</Text>
              <Text style={styles.time}>{formatTime(duration)}</Text>
            </View>
          )}
        </View>

        {/* Button's secondary look at 44 px, in the dock's glass; the scrubber gives up the room and keeps its drag. */}
        <Touchable
          onPress={onPractise}
          style={styles.practise}
          radius={22}
          accessibilityRole="button"
          accessibilityLabel="Practise this tune"
        >
          <Icon name="rehearse" size={18} color={colors.text} />
          <Text style={styles.practiseLabel}>Practise</Text>
        </Touchable>
      </View>
      {backing ? <BackingControl place="dock" {...backing} /> : null}
      {/* The hook's error can be a platform message; the dock says it plainly instead. */}
      {error ? <ProblemNote>This sheet could not be played. Try closing it and opening it again.</ProblemNote> : null}
    </Animated.View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    /** At the Result's gutter, its corners on the scale (board n-ux-low Q1g). */
    dock: {
      position: "absolute",
      left: spacing.lg,
      right: spacing.lg,
      backgroundColor: c.glass,
      borderRadius: radii.xl,
      borderWidth: 1,
      borderColor: c.border,
      paddingVertical: 12,
      paddingHorizontal: 14,
      shadowColor: "#000000",
      shadowOffset: { width: 0, height: 14 },
      shadowOpacity: 0.35,
      shadowRadius: 24,
      elevation: 12,
    },
    row: { flexDirection: "row", alignItems: "center", gap: 12 },
    /** The text colour as a fill: white on night, ink on day — the board's white button either way round. */
    play: {
      width: 44,
      height: 44,
      borderRadius: 22,
      backgroundColor: c.text,
      alignItems: "center",
      justifyContent: "center",
    },
    playIdle: { backgroundColor: c.surfaceAlt },
    playQuiet: { borderWidth: 1, borderColor: c.controlEdge },
    /** The play triangle's optical centre sits left of its box. */
    playGlyph: { marginLeft: 2 },
    progress: { flex: 1 },
    track: { height: 22, justifyContent: "center" },
    rail: { height: 3, borderRadius: 2, backgroundColor: c.border, overflow: "hidden" },
    fill: { height: "100%", backgroundColor: c.text, borderRadius: 2 },
    thumb: {
      position: "absolute",
      top: "50%",
      width: 12,
      height: 12,
      borderRadius: 6,
      marginTop: -6,
      marginLeft: -6,
      backgroundColor: c.text,
    },
    times: { flexDirection: "row", justifyContent: "space-between", marginTop: 2 },
    time: { fontFamily: typography.mono.fontFamily, fontSize: 12, color: c.textMuted },
    /** The words in place of the times: the same line, in the reading face. */
    getting: { fontFamily: fonts.regular, fontSize: 12, color: c.textMuted, marginTop: 2 },
    practise: {
      height: 44,
      flexDirection: "row",
      alignItems: "center",
      gap: 7,
      paddingLeft: 13,
      paddingRight: 16,
      borderRadius: 22,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    practiseLabel: { fontFamily: fonts.semibold, fontSize: 15, color: c.text },
    lockedLine: { fontFamily: fonts.semibold, fontSize: 15, color: c.text },
    lockedHint: { fontFamily: fonts.regular, fontSize: 13, color: c.textMuted, marginTop: 2 },
    watch: { marginTop: spacing.md, alignSelf: "stretch" },
  });
