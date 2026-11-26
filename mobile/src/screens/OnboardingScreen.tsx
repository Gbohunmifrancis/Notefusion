import React, { useEffect, useMemo, useRef, useState } from "react";
import {
  Animated,
  BackHandler,
  Pressable,
  StyleSheet,
  Text,
  View,
  useWindowDimensions,
  type FlatList,
  type NativeScrollEvent,
  type NativeSyntheticEvent,
} from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import { SafeAreaView } from "react-native-safe-area-context";
import { StatusBar } from "expo-status-bar";
import Svg, { Circle, Defs, LinearGradient as SvgGradient, Path, Stop, Text as SvgText } from "react-native-svg";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { useReducedMotion } from "react-native-reanimated";
import { NightButton } from "../components/night/NightButton";
import { Glow, Lockup, NightLink, pressedLink, useNightStyles, useNightText } from "../components/night/NightUI";
import { Icon } from "../components/Icon";
import { AppleMusicLogo, SpotifyLogo, YouTubeLogo, YouTubeMusicLogo } from "../components/SourceLogos";
import { onboarding } from "../lib/onboarding";
import { useNight } from "../lib/useNight";
import { useTheme } from "../lib/theme";
import { nightFonts, type NightPalette } from "../design/theme";
import type { AuthStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<AuthStackParams, "Onboarding">;

interface Slide {
  key: string;
  eyebrow: string;
  title: string;
  body: string;
  /** The tint of the bloom behind this card, in the palette on screen. */
  glow: (c: NightPalette) => string;
  Art: React.ComponentType<{ width: number }>;
}

const SLIDES: Slide[] = [
  {
    key: "sing",
    eyebrow: "01 · Sing",
    title: "Hum a tune.\nSee it as solfa.",
    body: "A few bars is enough. NoteFusion finds the doh, the beat and every note while you sing.",
    glow: (c) => c.blue,
    Art: PitchLineArt,
  },
  {
    key: "song",
    eyebrow: "02 · Any song",
    title: "Paste a link.\nGet the melody.",
    // Links and playing it back are Pro's after the trial, which is the first transcription alone, with everything
    // Pro has (`Common/FreeTrial`), then one a week: the cards say where they come free, so the limits are no surprise.
    body: "From YouTube, Spotify or Apple Music, free with your first transcription. The lead voice is lifted out of the band and written down.",
    glow: () => "#FF5A3C",
    Art: SourcesArt,
  },
  {
    key: "rehearse",
    eyebrow: "03 · Rehearse",
    title: "Teach it to\nthe whole choir.",
    body: "Play it back in parts with your first transcription, move it to your singers' key and send the folder as one link.",
    glow: (c) => c.mint,
    Art: RehearseArt,
  },
];

/**
 * Three cards that show the product itself rather than illustrations of it: the
 * pitch line the recorder draws, the services a song can come from, and the
 * rehearsal tools. Skip (on the first two) and the last card's button both lead to Welcome, where
 * the person chooses how to sign in, and the cards are not shown again.
 */
export function OnboardingScreen({ navigation }: Props) {
  const { width } = useWindowDimensions();
  const listRef = useRef<FlatList<Slide>>(null);
  const scrollX = useRef(new Animated.Value(0)).current;
  const [index, setIndex] = useState(0);
  const isLast = index === SLIDES.length - 1;
  // Reduce Motion: the words move with their page, no parallax; the blooms still cross-fade (a fade, not motion).
  const reduceMotion = useReducedMotion();
  const { c, dark } = useNight();
  const { setMode } = useTheme();
  const styles = useNightStyles(makeStyles);
  const text = useNightText();
  // The cards are FlatList cells: told to draw again when the look flips as well as with Reduce Motion.
  const cellData = useMemo(() => ({ reduceMotion, c }), [reduceMotion, c]);

  const finish = () => {
    onboarding.markSeen();
    navigation.replace("Welcome");
  };

  // The product before the email (audit M1): the guest's 30-second take is one tap from the last card, not a screen
  // behind it. Welcome sits under it, so closing the take lands where "Get started" would have.
  const tryFirst = () => {
    onboarding.markSeen();
    navigation.replace("Welcome");
    navigation.navigate("GuestRecord");
  };

  const next = () => {
    if (isLast) return finish();
    listRef.current?.scrollToOffset({ offset: width * (index + 1), animated: true });
    setIndex(index + 1);
  };

  const onSettled = (e: NativeSyntheticEvent<NativeScrollEvent>) =>
    setIndex(Math.round(e.nativeEvent.contentOffset.x / width));

  // Android back on the second or third card goes to the card before, instead of closing the app.
  useEffect(() => {
    if (index === 0) return undefined;
    const sub = BackHandler.addEventListener("hardwareBackPress", () => {
      listRef.current?.scrollToOffset({ offset: width * (index - 1), animated: true });
      setIndex(index - 1);
      return true;
    });
    return () => sub.remove();
  }, [index, width]);

  return (
    <View style={styles.root}>
      <StatusBar style={dark ? "light" : "dark"} />

      {/* One bloom per card, cross-faded with the swipe. */}
      {SLIDES.map((s, i) => (
        <Animated.View
          key={s.key}
          pointerEvents="none"
          style={[
            StyleSheet.absoluteFill,
            {
              opacity: scrollX.interpolate({
                inputRange: [(i - 1) * width, i * width, (i + 1) * width],
                outputRange: [0, 1, 0],
                extrapolate: "clamp",
              }),
            },
          ]}
        >
          {/* Half as strong on the light canvas, where a bloom reads far louder. */}
          <Glow y={0.3} radius={300} color={s.glow(c)} opacity={(s.key === "sing" ? 0.22 : 0.16) * (dark ? 1 : 0.5)} />
        </Animated.View>
      ))}

      <SafeAreaView style={styles.flex} edges={["top", "bottom"]}>
        <View style={styles.header}>
          <Lockup />
          <View style={styles.headerEnd}>
            {/* The look to switch to, on every card: the choice is kept and the whole app follows it. */}
            <Pressable
              onPress={() => setMode(dark ? "light" : "dark")}
              // 36 tall: the slop makes it a 44 pt target without moving it.
              hitSlop={{ top: 4, bottom: 4, left: 4, right: 4 }}
              style={({ pressed }) => [styles.lookPill, pressed && pressedLink]}
              accessibilityRole="button"
              accessibilityLabel={dark ? "Switch to the light look" : "Switch to the dark look"}
            >
              <Icon name={dark ? "day" : "night"} size={16} color={c.text} />
              <Text style={styles.lookText}>{dark ? "Light" : "Dark"}</Text>
            </Pressable>
            {/* Not on the last card, where "Get started" already goes the same way. Its room is kept there, unseen and
                not tappable, so the pill beside it does not move when it goes. */}
            <Pressable
              onPress={finish}
              disabled={isLast}
              // A short word: the slop makes it a 44 pt target without moving it.
              hitSlop={14}
              style={({ pressed }) => [pressed && pressedLink, isLast && styles.gone]}
              accessibilityRole="button"
              accessibilityLabel="Skip the introduction"
              accessibilityElementsHidden={isLast}
              importantForAccessibility={isLast ? "no-hide-descendants" : "auto"}
            >
              <Text style={styles.skip}>Skip</Text>
            </Pressable>
          </View>
        </View>

        <Animated.FlatList
          ref={listRef}
          data={SLIDES}
          keyExtractor={(s) => s.key}
          horizontal
          pagingEnabled
          bounces={false}
          showsHorizontalScrollIndicator={false}
          onMomentumScrollEnd={onSettled}
          onScroll={Animated.event([{ nativeEvent: { contentOffset: { x: scrollX } } }], {
            useNativeDriver: true,
          })}
          scrollEventThrottle={16}
          style={styles.flex}
          extraData={cellData}
          renderItem={({ item, index: i }) => {
            // The words drift a little slower than the page, so a swipe has depth.
            const drift = reduceMotion
              ? 0
              : scrollX.interpolate({
                  inputRange: [(i - 1) * width, i * width, (i + 1) * width],
                  outputRange: [width * 0.18, 0, -width * 0.18],
                  extrapolate: "clamp",
                });
            return (
              <View style={[styles.slide, { width }]}>
                {/* Pictures of the product: their letters and logos are not words to read aloud. */}
                <View style={styles.art} accessibilityElementsHidden importantForAccessibility="no-hide-descendants">
                  <item.Art width={width - 44} />
                </View>
                <Animated.View style={{ transform: [{ translateX: drift }] }}>
                  <Text style={text.eyebrow}>{item.eyebrow}</Text>
                  <Text style={[text.h1, styles.title]} accessibilityRole="header">
                    {item.title}
                  </Text>
                  <Text style={[text.lead, styles.body]}>{item.body}</Text>
                </Animated.View>
              </View>
            );
          }}
        />

        <View style={styles.footer}>
          <View
            style={styles.dots}
            accessible
            accessibilityLabel={`Card ${index + 1} of ${SLIDES.length}`}
            accessibilityLiveRegion="polite"
          >
            {SLIDES.map((s) => (
              <View key={s.key} style={styles.slot}>
                <View style={styles.dot} />
              </View>
            ))}
            {/* The current-card pill slides between the slots with the swipe. */}
            <Animated.View
              style={[
                styles.pill,
                {
                  transform: [
                    {
                      translateX: scrollX.interpolate({
                        inputRange: [0, width * (SLIDES.length - 1)],
                        outputRange: [0, (SLOT + SLOT_GAP) * (SLIDES.length - 1)],
                        extrapolate: "clamp",
                      }),
                    },
                  ],
                },
              ]}
            />
          </View>
          <NightButton
            label={isLast ? "Get started" : "Next"}
            variant={isLast ? "blue" : "white"}
            onPress={next}
          />
          {/* Its room is kept on every card, so the cards above do not jump when it appears on the last. */}
          <View style={styles.tryFirst}>
            {isLast ? <NightLink label="Try it first — hum a tune" onPress={tryFirst} /> : null}
          </View>
        </View>
      </SafeAreaView>
    </View>
  );
}

/** Each page dot sits in a slot as wide as the current-card pill. */
const SLOT = 22;
const SLOT_GAP = 4;

// ─── Card art ────────────────────────────────────────────────────────────────

/** The recorder's pitch line climbing d r m f s to a lit l. */
function PitchLineArt({ width }: { width: number }) {
  const { c, dark } = useNight();
  const w = Math.min(width, 346);
  // The lit end: white on the dark canvas, the deep blue on the light one, where white would vanish.
  const lit = dark ? "#FFFFFF" : c.blueDeep;
  const labels: [string, number, number][] = [
    ["d", 54, 172],
    ["r", 104, 148],
    ["m", 155, 124],
    ["f", 206, 100],
    ["s", 256, 76],
  ];
  return (
    <Svg width={w} height={(w * 230) / 346} viewBox="0 0 346 230">
      <Defs>
        <SvgGradient id="pitchLine" x1="0" y1="0" x2="1" y2="0">
          <Stop offset="0" stopColor={c.blue} stopOpacity={0.15} />
          <Stop offset="0.7" stopColor={dark ? "#5C9BFF" : c.blue} />
          <Stop offset="1" stopColor={dark ? "#BBD5FF" : c.blueDeep} />
        </SvgGradient>
      </Defs>
      <Path
        d="M0 190 C 14 186, 24 184, 38 184 L 70 184 C 78 184, 80 160, 88 160 L 120 160 C 128 160, 130 136, 138 136 L 172 136 C 180 136, 182 112, 190 112 L 222 112 C 230 112, 232 88, 240 88 L 272 88 C 280 88, 284 56, 296 50 C 306 45, 318 48, 330 48"
        fill="none"
        stroke="url(#pitchLine)"
        strokeWidth={4}
        strokeLinecap="round"
      />
      <Circle cx={330} cy={48} r={18} fill={dark ? "rgba(156, 194, 255, 0.22)" : "rgba(29, 78, 216, 0.14)"} />
      <Circle cx={330} cy={48} r={7} fill={lit} />
      {labels.map(([syl, x, y]) => (
        <SvgText key={syl} x={x} y={y} fontFamily={nightFonts.mono} fontSize={17} fill={c.muted} textAnchor="middle">
          {syl}
        </SvgText>
      ))}
      <SvgText x={330} y={24} fontFamily={nightFonts.monoBold} fontSize={24} fill={lit} textAnchor="middle">
        l
      </SvgText>
    </Svg>
  );
}

/** The source services around a song card whose first notes are already solfa. */
function SourcesArt({ width }: { width: number }) {
  const styles = useNightStyles(makeStyles);
  const w = Math.min(width, 346);
  const logo = (rotate: string, left: number, top: number, child: React.ReactNode) => (
    <View style={[styles.logo, { left: (left / 346) * w, top, transform: [{ rotate }] }]}>{child}</View>
  );
  return (
    <View style={{ width: w, height: 280 }}>
      {logo("-8deg", 14, 18, <YouTubeLogo />)}
      {logo("9deg", 276, 8, <YouTubeMusicLogo />)}
      {logo("6deg", 6, 214, <SpotifyLogo />)}
      {logo("-7deg", 282, 206, <AppleMusicLogo />)}
      <LinearGradient
        colors={["#FF9A3D", "#E8434F", "#6B1D4A"]}
        locations={[0, 0.55, 1]}
        start={{ x: 0, y: 0 }}
        end={{ x: 1, y: 1 }}
        style={[styles.songCard, { left: (w - 200) / 2 }]}
      >
        <Text style={styles.songTitle}>Amazing Grace</Text>
        <Text style={styles.songSolfa}>s │ d – m d │ m – r</Text>
      </LinearGradient>
    </View>
  );
}

/**
 * The four parts as a score: S A T B as the app writes them, one solfa line under another, the tune's line bright.
 * Drawn as the sheet looks, never as the voice buttons it has, so nothing in the picture looks tappable.
 */
const SCORE: { part: string; notes: string[] }[] = [
  { part: "S", notes: ["m", "f", "s", "–"] },
  { part: "A", notes: ["d", "r", "m", "–"] },
  { part: "T", notes: ["s,", "t,", "d", "–"] },
  { part: "B", notes: ["d,", "s,", "d,", "–"] },
];

/** The syllable sounding now, the four parts as a score, and the choir tools as a plain caption (board n-ux-low Q3c). */
function RehearseArt() {
  const styles = useNightStyles(makeStyles);
  return (
    <View style={styles.rehearse}>
      <View style={styles.syllables}>
        <Text style={[styles.syl, styles.sylFar]}>d</Text>
        <Text style={[styles.syl, styles.sylNear]}>r</Text>
        <Text style={styles.sylNow}>m</Text>
        <Text style={[styles.syl, styles.sylNear]}>f</Text>
        <Text style={[styles.syl, styles.sylFar]}>s</Text>
      </View>
      <View style={styles.score}>
        {SCORE.map(({ part, notes }, row) => (
          <View key={part} style={styles.scoreRow}>
            <Text style={[styles.scorePart, row === 0 && styles.scorePartTune]}>{part}</Text>
            {notes.map((n, i) => (
              <Text key={i} style={[styles.scoreNote, row === 0 && styles.scoreNoteTune]}>
                {n}
              </Text>
            ))}
          </View>
        ))}
      </View>
      <Text style={styles.caption}>Transpose for my choir · Share a folder</Text>
    </View>
  );
}

const makeStyles = (c: NightPalette, dark: boolean) =>
  StyleSheet.create({
    root: { flex: 1, backgroundColor: c.bg },
    flex: { flex: 1 },
    header: {
      height: 52,
      paddingHorizontal: 22,
      flexDirection: "row",
      alignItems: "center",
      justifyContent: "space-between",
    },
    headerEnd: { flexDirection: "row", alignItems: "center", gap: 16 },
    lookPill: {
      height: 36,
      paddingHorizontal: 12,
      borderRadius: 18,
      flexDirection: "row",
      alignItems: "center",
      gap: 6,
      backgroundColor: c.surface2,
      borderWidth: 1,
      borderColor: c.line2,
    },
    gone: { opacity: 0 },
    lookText: { fontSize: 13, fontFamily: nightFonts.medium, color: c.text },
    skip: { fontSize: 14, fontFamily: nightFonts.medium, color: c.muted },
    slide: { paddingHorizontal: 22, justifyContent: "flex-end", paddingBottom: 8 },
    art: { flex: 1, alignItems: "center", justifyContent: "center", minHeight: 240 },
    title: { marginTop: 10 },
    body: { marginTop: 12 },
    footer: { paddingHorizontal: 22, paddingTop: 20, paddingBottom: 12 },
    tryFirst: { minHeight: 44, marginTop: 4, alignItems: "center", justifyContent: "center" },
    dots: { flexDirection: "row", alignSelf: "center", gap: SLOT_GAP, marginBottom: 20 },
    slot: { width: SLOT, height: 7, alignItems: "center" },
    dot: { width: 7, height: 7, borderRadius: 4, backgroundColor: dark ? "rgba(255, 255, 255, 0.2)" : "rgba(15, 23, 42, 0.16)" },
    pill: { position: "absolute", left: 0, top: 0, width: SLOT, height: 7, borderRadius: 4, backgroundColor: dark ? "#FFFFFF" : c.blueDeep },

    logo: {
      position: "absolute",
      shadowColor: "#000",
      shadowOpacity: dark ? 0.5 : 0.16,
      shadowRadius: 20,
      shadowOffset: { width: 0, height: 10 },
      elevation: 10,
    },
    songCard: {
      position: "absolute",
      top: 70,
      width: 200,
      height: 150,
      borderRadius: 22,
      padding: 14,
      justifyContent: "flex-end",
      shadowColor: "#E8434F",
      shadowOpacity: dark ? 0.35 : 0.22,
      shadowRadius: 30,
      shadowOffset: { width: 0, height: 20 },
      elevation: 12,
    },
    songTitle: { fontSize: 17, fontFamily: nightFonts.semibold, color: "#FFFFFF" },
    songSolfa: { marginTop: 2, fontSize: 12, fontFamily: nightFonts.mono, color: "rgba(255,255,255,0.85)" },

    rehearse: { alignItems: "center" },
    syllables: { flexDirection: "row", alignItems: "baseline", gap: 20 },
    syl: { fontFamily: nightFonts.mono },
    sylFar: { fontSize: 22, color: c.dim },
    sylNear: { fontSize: 30, color: c.muted },
    sylNow: {
      fontSize: 104,
      lineHeight: 110,
      fontFamily: nightFonts.mono,
      color: c.text,
      textShadowColor: dark ? "rgba(156, 194, 255, 0.5)" : "rgba(29, 78, 216, 0.22)",
      textShadowRadius: 30,
    },
    // The score: words people read, so `faint` (5.69:1) for the lower parts, not the art's `dim` (3.35:1); the tune's
    // line in ink. The fading syllables beside "m" above stay `dim`: a picture of sound trailing off, not words.
    score: { marginTop: 26, gap: 6 },
    scoreRow: { flexDirection: "row", alignItems: "baseline", gap: 10 },
    scorePart: { width: 22, fontSize: 12, letterSpacing: 0.5, fontFamily: nightFonts.semibold, color: c.faint },
    scorePartTune: { color: c.muted },
    scoreNote: { width: 34, textAlign: "center", fontSize: 18, fontFamily: nightFonts.mono, color: c.faint },
    scoreNoteTune: { color: c.text },
    caption: { marginTop: 18, fontSize: 13, letterSpacing: 0.2, fontFamily: nightFonts.medium, color: c.faint },
  });
