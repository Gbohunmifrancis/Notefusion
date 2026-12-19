import React, { useEffect, useId, useRef, useState } from "react";
import { AccessibilityInfo, Animated, Easing, StyleSheet, View, useColorScheme } from "react-native";
import { StatusBar } from "expo-status-bar";
import { LinearGradient } from "expo-linear-gradient";
import AsyncStorage from "@react-native-async-storage/async-storage";
import Svg, { Circle, Defs, RadialGradient, Stop } from "react-native-svg";
import { MARK_ASPECT, Mark } from "../components/night/NightUI";
import { MarkCostume } from "../components/season/Costume";
import { Snowfall } from "../components/season/Snowfall";
import { Bats } from "../components/season/Bats";
import { Crescent } from "../components/season/Crescent";
import { brimOnMark, costumeOf, seasonChime, type SeasonName, type SplashSeason } from "../lib/season";
import { prepareTune } from "../lib/seasonChime";
import { useNight } from "../lib/useNight";
import { onboarding } from "../lib/onboarding";
import {
  BRIEF,
  INTRO,
  REDUCED_FADE_MS,
  TAGLINE,
  WORD,
  startOf,
  type SplashTimeline,
} from "../lib/splashTimeline";
import { colors, darkColors, night, nightFonts, nightLight, type NightPalette } from "../design/theme";

/** Halloween's crescent moon behind the mark: its box, px (the moon itself fills about two thirds of it). */
const CRESCENT = 250;

/** The seven level bars a voice raises in the first beat of the intro. */
const BARS = [18, 34, 56, 30, 48, 22, 40];
/** Bar width plus gap: the distance between neighbouring bar centres. */
const PITCH = 16;
/**
 * The three that stay and become the mark's descending bars (56, 48, 40), and
 * how far each slides so the trio closes up around the centre.
 */
const STAY: Record<number, number> = { 2: 0, 4: -PITCH, 6: -PITCH * 2 };
/** The mark's own three bars: all the brief version raises. */
const MARK_BARS = Object.keys(STAY).map(Number);

/** The bloom behind the mark: its box, px. */
const BLOOM = 560;
/** The ripples' ring before it scales (0.75 → 2.3). */
const RIPPLE = 150;
/** The wordmark's size. */
const WORD_SIZE = 38;

/** The faint solfa letters drifting up behind everything: where each starts, as a share of the screen, and its size. */
const SOLFA = [
  { letter: "d", left: "14%", top: "64%", size: 26 },
  { letter: "m", left: "78%", top: "70%", size: 22 },
  { letter: "s", left: "24%", top: "26%", size: 20 },
  { letter: "r", left: "70%", top: "22%", size: 24 },
  { letter: "l", left: "86%", top: "46%", size: 18 },
  { letter: "t", left: "8%", top: "42%", size: 20 },
] as const;

type Play = "hold" | "intro" | "brief" | "still";

interface Props {
  /**
   * `intro` is the full first-run animation, `brief` the short one every later
   * cold start gets, `hold` the plain background alone while the fonts load,
   * and `still` (the default) the finished frame, for when the app is waiting on
   * something else after the splash has already played.
   */
  play?: Play;
  /**
   * The season as the phone last heard it (lib/appReady): `intro` once a season — the costume drops onto the mark as
   * it lights (1.0 s: 220 ms down, then a spring with a 4° wobble) and the season's few seconds play: at Christmas
   * the cap, a few flakes and "Joy to the world"; at Halloween the witch hat, eight bats across the top third and the
   * Mountain King's opening, under a faint crescent moon. `dressed` after that, the costume (and the moon) simply on;
   * `none` (the default) exactly as always. The still frame that may follow wears what the launch wore.
   */
  season?: SplashSeason;
  /** Which season it is (lib/appReady); Christmas when not said, as before Halloween was. */
  seasonName?: SeasonName | null;
}

/**
 * Whether this launch played the full intro, for the still frame that may follow
 * it (RootNavigator, while the session restores): the tagline belongs to it only.
 */
let introPlayed = false;
/** What this launch's splash wore for the season, for that still frame too. */
let launchSeason: SplashSeason = "none";
let launchSeasonName: SeasonName = "christmas";

/** The splash mark's height. */
const MARK_H = 132;

// ─── Day or Night ────────────────────────────────────────────────────────────

/**
 * The look the person chose (lib/theme's "nf.themeMode"), read the moment this module loads. App.tsx draws the splash
 * outside ThemeProvider (the provider is mounted once the splash has played), so the splash reads the choice itself;
 * by the time the fonts are in and it starts playing, the read has long answered. `undefined` while it is out.
 */
let storedLook: string | null | undefined;
/** A fresh install (onboarding not yet seen): with nothing stored it follows the phone, as lib/theme does. */
let freshInstall = false;
const lookRead: Promise<void> = Promise.all([
  AsyncStorage.getItem("nf.themeMode").catch(() => null),
  onboarding.seen(),
]).then(([value, seen]) => {
  storedLook = value;
  freshInstall = !seen;
});

/** `useNight()` where a ThemeProvider is above (RootNavigator's still frame), else null. */
function useProvidedLook(): { c: NightPalette; dark: boolean } | null {
  try {
    // useNight calls useContext first and only then throws, so the hooks run in the same order either way.
    return useNight();
  } catch {
    return null;
  }
}

/** The splash's colours: the app's own look, as lib/theme would resolve it (Night unless Day or a light phone says so). */
function useSplashLook(): { c: NightPalette; dark: boolean } {
  const provided = useProvidedLook();
  const system = useColorScheme();
  const [stored, setStored] = useState(storedLook);
  useEffect(() => {
    if (stored !== undefined) return;
    let cancelled = false;
    void lookRead.then(() => {
      if (!cancelled) setStored(storedLook ?? null);
    });
    return () => {
      cancelled = true;
    };
  }, [stored]);
  if (provided) return provided;
  const followPhone = stored === "system" || (stored == null && freshInstall);
  const dark = stored === "light" ? false : followPhone ? system !== "light" : true;
  return { c: dark ? night : nightLight, dark };
}

/** The bars' fill, top to bottom, and how strongly they glow. */
const BAR_FILL = {
  dark: { colors: ["#9CC2FF", "#2F7BFF"] as const, glow: 0.5 },
  light: { colors: ["#5B95FF", "#1D4ED8"] as const, glow: 0.3 },
};

// ─── The splash ──────────────────────────────────────────────────────────────

/**
 * The animated splash (board a-core/02), in the app's own look: the night canvas in Night, its pale twin in Day. The
 * first launch on a phone, about 1.7 s (numbers in lib/splashTimeline):
 *
 *   0.0 s  a soft blue bloom opens where the mark will be; faint solfa letters drift up behind
 *   0.1 s  seven bars spring up one after another, like a sung level
 *   0.7 s  four drop away, the three that stay close up
 *   0.9 s  the mark springs in over them and two ripples run out from it
 *   1.0 s  "Notefusion" rises letter by letter
 *   1.1 s  "Hear it." "See it." "Notate it." arrive one by one, and the app takes over at 1.7 s
 *
 * Every cold start after it, 0.6 s: the bloom, the mark's own three bars, then the mark, one ripple and the wordmark
 * landing together, with no tagline. Coming back from the background shows no splash at all: the app is still in memory.
 *
 * Nothing here blocks a tap: the app mounts the moment `useAppReady` says so. Reduce Motion gets fades only (no rises,
 * springs, ripples or drifting letters). Every transform and opacity runs on the native driver.
 *
 * While `hold`, only the background is drawn (the native splash still covers the screen). The wordmark must first be
 * laid out once Nunito Black is in memory: laid out earlier, Android measures its letters in the fallback face and
 * keeps those boxes when the font arrives.
 */
export function SplashScreen({ play = "still", season, seasonName }: Props) {
  const { c, dark } = useSplashLook();
  const finished = play === "still";
  if (play === "intro") introPlayed = true;
  if (play !== "still" && play !== "hold" && season) {
    launchSeason = season;
    launchSeasonName = seasonName ?? "christmas";
  }
  const dress: SplashSeason = season ?? (finished ? launchSeason : "none");
  const which: SeasonName = season ? seasonName ?? "christmas" : launchSeasonName;
  const costume = costumeOf(which)!;
  const halloween = dress !== "none" && which === "halloween";
  /** The season's intro drops the costume on; every other dressed splash shows it on from the start. */
  const dropping = play === "intro" && dress === "intro";
  /** Where the costume's brim sits on the mark (lib/season): the drop's wobble turns about it. */
  const [pivotX, pivotY] = brimOnMark(costume, MARK_H);

  const v = (start: number) => new Animated.Value(start);
  const on = finished ? 1 : 0;
  /** The whole frame: drawn at once (each piece animates itself in), faded in under Reduce Motion. */
  const reveal = useRef(v(1)).current;
  const bloom = useRef(v(on)).current;
  const barIn = useRef(BARS.map(() => v(0))).current;
  const gather = useRef(v(0)).current;
  const barsOut = useRef(v(0)).current;
  const markFade = useRef(v(on)).current;
  const markPop = useRef(v(on)).current;
  const ripples = useRef([v(0), v(0)]).current;
  const letters = useRef(Array.from(WORD, () => v(on))).current;
  const phrases = useRef(TAGLINE.map(() => v(on))).current;
  const drift = useRef(SOLFA.map(() => v(0))).current;
  /** The season's costume: 0 above the mark and unseen, 1 on it. */
  const capIn = useRef(v(dropping ? 0 : 1)).current;
  /** Its wobble once landed, ±1 for ±4°. */
  const capTilt = useRef(v(0)).current;
  /** The season's few seconds of snow or bats, from the moment the costume drops. */
  const [sky, setSky] = useState(false);
  /** Whether the ripples and drifting letters are drawn (not under Reduce Motion, nor on the still frame). */
  const [motion, setMotion] = useState(false);
  const started = useRef(false);

  useEffect(() => {
    if (play === "hold" || play === "still" || started.current) return;
    started.current = true;
    let cancelled = false;
    const timers: ReturnType<typeof setTimeout>[] = [];
    let run: Animated.CompositeAnimation | null = null;
    const t: SplashTimeline = play === "intro" ? INTRO : BRIEF;

    // The season's first splash: its chime ("Joy to the world", or the Mountain King's tiptoe) as the costume lands
    // (1.0 s), rendered now so it is ready by then. It plays with Reduce Motion too (sound is not motion), never with
    // the app's sound off, and rings on after the splash hands over.
    if (dropping) {
      // The same splash was the plain cover a moment ago (`hold`), with the costume at rest: lift it for the drop.
      capIn.setValue(0);
      const startedAt = Date.now();
      const tune = seasonChime(which);
      void prepareTune(tune.notes, tune.bpm).then((chime) => {
        if (!chime || cancelled) return;
        const wait = Math.max(0, t.costume - (Date.now() - startedAt));
        timers.push(setTimeout(chime, wait));
      });
    }

    const timing = (value: Animated.Value, at: number, ms: number, easing = Easing.out(Easing.cubic), toValue = 1) =>
      Animated.timing(value, { toValue, duration: ms, delay: at, easing, useNativeDriver: true });
    /** A spring's look (overshoot, then settle) on a fixed clock, so the splash lands before the app takes over. */
    const overshoot = (amount: number) => Easing.out(Easing.back(amount));

    const dropCap = () =>
      Animated.sequence([
        Animated.delay(t.costume),
        Animated.timing(capIn, { toValue: 1, duration: 220, easing: Easing.out(Easing.cubic), useNativeDriver: true }),
        Animated.sequence([
          Animated.timing(capTilt, { toValue: 1, duration: 60, useNativeDriver: true }),
          Animated.spring(capTilt, { toValue: 0, friction: 3.2, tension: 140, useNativeDriver: true }),
        ]),
      ]);

    // Reduce Motion: the finished frame, faded in. No bars, ripples or drifting letters.
    const fadeOnly = () => {
      for (const value of [bloom, markFade, markPop, capIn, ...letters]) value.setValue(1);
      if (play === "intro") for (const value of phrases) value.setValue(1);
      reveal.setValue(0);
      run = timing(reveal, 0, REDUCED_FADE_MS);
      run.start();
    };

    AccessibilityInfo.isReduceMotionEnabled()
      .catch(() => false)
      .then((reduce) => {
        if (cancelled) return;
        if (reduce) return fadeOnly();
        setMotion(true);

        // The later cold starts' bars start closed up (`gather` at 1), so only the mark's own three rise.
        if (!t.settle) gather.setValue(1);
        const rising = t.settle ? barIn : MARK_BARS.map((i) => barIn[i]!);

        run = Animated.parallel([
          // The bloom opens where the mark will be.
          timing(bloom, t.bloom.at, t.bloom.ms),

          // The bars spring up, left to right.
          ...rising.map((value, n) => timing(value, startOf(t.bars, n), t.bars.ms, overshoot(1.7))),

          // Four drop away and three close up.
          ...(t.settle ? [timing(gather, t.settle.at, t.settle.ms, Easing.inOut(Easing.cubic))] : []),

          // The mark springs in as the kept bars fade under it.
          timing(barsOut, t.mark.at, Math.round(t.mark.ms * 0.55)),
          timing(markFade, t.mark.at, Math.round(t.mark.ms * 0.55)),
          timing(markPop, t.mark.at, t.mark.ms, overshoot(1.6)),

          // Ripples out from the mark as it lands.
          ...ripples
            .slice(0, t.ripples.count)
            .map((value, n) => timing(value, startOf(t.ripples, n), t.ripples.ms, Easing.out(Easing.quad))),

          // The wordmark, letter by letter.
          ...letters.map((value, n) => timing(value, startOf(t.letters, n), t.letters.ms, overshoot(1.4))),

          // The promise, phrase by phrase.
          ...(t.tagline ? phrases.map((value, n) => timing(value, startOf(t.tagline!, n), t.tagline!.ms)) : []),

          // Faint solfa letters drifting up behind everything.
          ...(t.solfa ? drift.map((value, n) => timing(value, startOf(t.solfa!, n), t.solfa!.ms, Easing.out(Easing.sin))) : []),

          // Once a season, the costume drops on as the mark lands.
          ...(dropping ? [dropCap()] : []),
        ]);
        run.start();
        // The season's few flakes or bats start with the costume.
        if (dropping) timers.push(setTimeout(() => setSky(true), t.costume));
      });

    return () => {
      cancelled = true;
      timers.forEach(clearTimeout);
      // A native-driven animation left running past unmount crashes Android (connectAnimatedNodes on a dropped node).
      run?.stop();
    };
  }, [play]);

  const statusBar = <StatusBar style={dark ? "light" : "dark"} />;

  // The fonts are not in memory yet: the plain background alone (the native splash itself is still up, so nothing
  // visible changes). See the note above.
  if (play === "hold") {
    return (
      <View style={[styles.root, { backgroundColor: c.bgDeep }]} accessible accessibilityLabel="NoteFusion">
        {statusBar}
      </View>
    );
  }

  const showTagline = play === "intro" || (play === "still" && introPlayed);
  const fill = dark ? BAR_FILL.dark : BAR_FILL.light;
  const markColor = dark ? "#FFFFFF" : c.blueDeep;
  const ringPeak = dark ? 0.5 : 0.35;
  const solfaPeak = dark ? 0.16 : 0.12;
  const barsOpacity = barsOut.interpolate({ inputRange: [0, 1], outputRange: [1, 0] });

  return (
    <View style={[styles.root, { backgroundColor: c.bgDeep }]} accessible accessibilityLabel="NoteFusion">
      {statusBar}
      <Animated.View style={[StyleSheet.absoluteFill, { opacity: reveal }]}>
        {/* Faint solfa letters drifting up behind everything (not under Reduce Motion). */}
        {motion
          ? SOLFA.map((s, i) => (
              <Animated.Text
                key={s.letter}
                accessibilityElementsHidden
                importantForAccessibility="no-hide-descendants"
                style={[
                  styles.solfa,
                  {
                    left: s.left,
                    top: s.top,
                    fontSize: s.size,
                    color: dark ? c.ice : c.blueDeep,
                    opacity: drift[i]!.interpolate({
                      inputRange: [0, 0.2, 0.7, 1],
                      outputRange: [0, solfaPeak, solfaPeak * 0.6, 0],
                    }),
                    transform: [{ translateY: drift[i]!.interpolate({ inputRange: [0, 1], outputRange: [0, -90] }) }],
                  },
                ]}
              >
                {s.letter}
              </Animated.Text>
            ))
          : null}

        <View style={styles.column}>
          <View style={styles.stage}>
            {/* The bloom, centred on the mark. */}
            <Animated.View
              pointerEvents="none"
              style={[
                styles.bloom,
                {
                  opacity: bloom,
                  transform: [{ scale: bloom.interpolate({ inputRange: [0, 1], outputRange: [0.6, 1] }) }],
                },
              ]}
            >
              <Bloom color={c.blue} strength={dark ? 0.4 : 0.18} />
            </Animated.View>

            {/* Halloween's faint crescent, behind and to the right of the mark: it fades in with the mark and stays. */}
            {halloween ? (
              <Animated.View pointerEvents="none" style={[styles.crescent, { opacity: markFade }]}>
                <Crescent size={CRESCENT} />
              </Animated.View>
            ) : null}

            {!finished && (
              <Animated.View style={[styles.centre, { opacity: barsOpacity }]}>
                <View style={styles.bars}>
                  {BARS.map((h, i) => {
                    const stays = i in STAY;
                    const rise = barIn[i]!;
                    const shown = rise.interpolate({ inputRange: [0, 0.3], outputRange: [0, 1], extrapolate: "clamp" });
                    const transform = [
                      {
                        translateX: stays ? gather.interpolate({ inputRange: [0, 1], outputRange: [0, STAY[i]!] }) : 0,
                      },
                      { translateY: stays ? 0 : gather.interpolate({ inputRange: [0, 1], outputRange: [0, 22] }) },
                      { scaleY: rise },
                    ];
                    const opacity = stays
                      ? shown
                      : Animated.multiply(shown, gather.interpolate({ inputRange: [0, 1], outputRange: [1, 0] }));
                    return (
                      <Animated.View
                        key={i}
                        style={[styles.bar, { height: h, opacity, transform, shadowColor: c.blue, shadowOpacity: fill.glow }]}
                      >
                        <LinearGradient colors={fill.colors} style={StyleSheet.absoluteFill} />
                      </Animated.View>
                    );
                  })}
                </View>
              </Animated.View>
            )}

            {/* Ripples out from the mark as it lands. */}
            {motion
              ? ripples.map((value, i) => (
                  <View key={i} pointerEvents="none" style={styles.centre}>
                    <Animated.View
                      style={[
                        styles.ripple,
                        {
                          borderColor: c.blue,
                          opacity: value.interpolate({ inputRange: [0, 0.12, 1], outputRange: [0, ringPeak, 0] }),
                          transform: [{ scale: value.interpolate({ inputRange: [0, 1], outputRange: [0.75, 2.3] }) }],
                        },
                      ]}
                    />
                  </View>
                ))
              : null}

            <Animated.View
              style={[
                styles.centre,
                {
                  opacity: markFade,
                  transform: [{ scale: markPop.interpolate({ inputRange: [0, 1], outputRange: [0.82, 1] }) }],
                },
              ]}
            >
              {dress === "none" ? (
                <Mark height={MARK_H} color={markColor} />
              ) : (
                <View style={styles.capped}>
                  <Mark height={MARK_H} color={markColor} />
                  <Animated.View
                    pointerEvents="none"
                    style={[
                      StyleSheet.absoluteFill,
                      {
                        transformOrigin: [pivotX, pivotY, 0],
                        opacity: capIn.interpolate({ inputRange: [0, 0.4, 1], outputRange: [0, 1, 1] }),
                        transform: [
                          { translateY: capIn.interpolate({ inputRange: [0, 1], outputRange: [-44, 0] }) },
                          { rotate: capTilt.interpolate({ inputRange: [-1, 1], outputRange: ["4deg", "-4deg"] }) },
                        ],
                      },
                    ]}
                  >
                    <MarkCostume height={MARK_H} costume={costume} />
                  </Animated.View>
                </View>
              )}
            </Animated.View>
          </View>

          {/* "Notefusion" in the wordmark's face (as NightUI's Wordmark draws it), one letter at a time. */}
          <View style={styles.word} accessible accessibilityRole="header" accessibilityLabel="NoteFusion">
            {letters.map((value, i) => (
              <Animated.Text
                key={i}
                maxFontSizeMultiplier={1.2}
                accessibilityElementsHidden
                importantForAccessibility="no-hide-descendants"
                style={[
                  styles.letter,
                  {
                    color: c.text,
                    marginLeft: i === 0 ? 0 : -3 - WORD_SIZE * 0.02,
                    opacity: value.interpolate({ inputRange: [0, 0.5], outputRange: [0, 1], extrapolate: "clamp" }),
                    transform: [{ translateY: value.interpolate({ inputRange: [0, 1], outputRange: [16, 0] }) }],
                  },
                ]}
              >
                {WORD[i]}
              </Animated.Text>
            ))}
          </View>

          {showTagline ? (
            <View style={styles.tagline}>
              {TAGLINE.map((phrase, i) => (
                <Animated.Text
                  key={phrase}
                  maxFontSizeMultiplier={1.4}
                  style={[
                    styles.phrase,
                    {
                      color: c.muted,
                      opacity: phrases[i]!,
                      transform: [{ translateY: phrases[i]!.interpolate({ inputRange: [0, 1], outputRange: [8, 0] }) }],
                    },
                  ]}
                >
                  {phrase}
                </Animated.Text>
              ))}
            </View>
          ) : null}
        </View>
      </Animated.View>

      {/* The season's few seconds (its intro only): they start with the costume and play on as the app takes over —
          flakes falling at Christmas, bats across the top third at Halloween. */}
      {dropping && which === "christmas" ? (
        <Snowfall run={sky} seed={21} color={dark ? c.text : c.dim} style={StyleSheet.absoluteFill} />
      ) : null}
      {dropping && which === "halloween" ? (
        <Bats run={sky} seed={5} color={dark ? darkColors.bat : colors.bat} style={styles.batSky} />
      ) : null}
    </View>
  );
}

/** A soft round bloom of `color`, strongest in the middle: SVG, as React Native has no radial gradient of its own. */
function Bloom({ color, strength }: { color: string; strength: number }) {
  // useId gives ":r1:"; colons are not safe inside an SVG url(#…) reference.
  const id = "bloom" + useId().replace(/[^a-zA-Z0-9]/g, "");
  const r = BLOOM / 2;
  return (
    <Svg width={BLOOM} height={BLOOM} pointerEvents="none">
      <Defs>
        <RadialGradient id={id} cx={r} cy={r} r={r} gradientUnits="userSpaceOnUse">
          <Stop offset="0" stopColor={color} stopOpacity={strength} />
          <Stop offset="0.45" stopColor={color} stopOpacity={strength * 0.4} />
          <Stop offset="1" stopColor={color} stopOpacity={0} />
        </RadialGradient>
      </Defs>
      <Circle cx={r} cy={r} r={r} fill={`url(#${id})`} />
    </Svg>
  );
}

const STAGE_W = 220;
const STAGE_H = 200;

const styles = StyleSheet.create({
  root: { flex: 1 },
  column: { flex: 1, alignItems: "center", justifyContent: "center", paddingBottom: 40 },
  stage: { width: STAGE_W, height: STAGE_H, marginBottom: 18 },
  centre: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, alignItems: "center", justifyContent: "center" },
  bloom: { position: "absolute", left: STAGE_W / 2 - BLOOM / 2, top: STAGE_H / 2 - BLOOM / 2, width: BLOOM, height: BLOOM },
  capped: { width: MARK_H * MARK_ASPECT, height: MARK_H },
  /** Behind and to the right of the mark, centred above its top right. */
  crescent: { position: "absolute", left: 110 + 92 - CRESCENT / 2, top: 100 - 62 - CRESCENT / 2 },
  /** The top third of the screen. */
  batSky: { top: 0, left: 0, right: 0, height: "34%" },
  bars: { flexDirection: "row", alignItems: "center", gap: PITCH - 9 },
  bar: {
    width: 9,
    borderRadius: 5,
    overflow: "hidden",
    shadowRadius: 9,
    shadowOffset: { width: 0, height: 0 },
  },
  ripple: { width: RIPPLE, height: RIPPLE, borderRadius: RIPPLE / 2, borderWidth: 1.25 },
  word: { flexDirection: "row", paddingHorizontal: 2 },
  /** Each letter keeps 1.5 px clear either side, so Android cannot shave a glyph; the row's margins take it back. */
  letter: { fontFamily: nightFonts.wordmark, fontSize: WORD_SIZE, paddingHorizontal: 1.5 },
  tagline: { flexDirection: "row", marginTop: 8, gap: 5 },
  phrase: { fontSize: 15, fontFamily: nightFonts.regular },
  solfa: { position: "absolute", fontFamily: nightFonts.mono },
});
