/**
 * The welcome paywall: Pro offered once to a new account, right after sign-up and before Home (lib/useWelcomePaywall
 * decides; the rule is lib/welcomePaywall). Skippable: "Not now" and "Start free" close it to Home. "Get Pro" opens the
 * Upgrade screen on the chosen plan with its checkout started, the website's or Google Play's as Upgrade sells it.
 * Light or dark as the app is; no fine print, no payment provider named.
 */
import React, { useEffect, useMemo, useRef, useState } from "react";
import { Pressable, ScrollView, StyleSheet, Text, View, type ViewStyle } from "react-native";
import { LinearGradient } from "expo-linear-gradient";
import { StatusBar } from "expo-status-bar";
import { SafeAreaView } from "react-native-safe-area-context";
import Svg, { Defs, RadialGradient, Rect, Stop } from "react-native-svg";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";

import { Icon, type IconName } from "../components/Icon";
import { Mark } from "../components/night/NightUI";
import { night, nightFonts } from "../design/theme";
import { logAppEvent } from "../lib/appEvents";
import { useAuth } from "../lib/auth";
import { useTheme } from "../lib/theme";
import { welcomeOffer, type WelcomeChoice } from "../lib/useWelcomePaywall";
import { welcomeBuyLabel, welcomeEyebrow } from "../lib/welcomePaywall";
import { setWelcomePaywallShowing } from "../lib/welcomePaywallHold";
import type { RootStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<RootStackParams, "WelcomePaywall">;

const BENEFITS: { icon: IconName; text: string }[] = [
  { icon: "play", text: "Every sheet played, and Learn my part" },
  { icon: "song", text: "20 whole songs a month from any link" },
  { icon: "music", text: "Alto, tenor and bass under any tune" },
  { icon: "export", text: "MusicXML and MIDI downloads, and no ads" },
];

/** The two looks, as approved: the light one's own colours, and the app's night canvas. */
const LOOKS = {
  light: {
    canvas: "#F4F7FC",
    card: "#FFFFFF",
    hairline: "#E2E8F0",
    text: "#0F172A",
    muted: "#475569",
    eyebrow: "#1D4ED8",
    mint: "#047857",
    tile: "#EEF3FB",
    tileIcon: "#1D4ED8",
    planBg: "#FFFFFF",
    planBorder: "#E2E8F0",
    planSelectedBg: "#EEF3FB",
    planSelectedBorder: "#1D4ED8",
    saveBg: "#047857",
    saveText: "#FFFFFF",
    secondaryFace: "#FFFFFF",
    secondaryBorder: "#E2E8F0",
    secondaryLip: "#D5DDE8",
    secondaryText: "#0F172A",
    link: "#475569",
    bloom: false,
    status: "dark" as const,
  },
  dark: {
    canvas: night.bg,
    card: night.surface,
    hairline: night.line2,
    text: night.text,
    muted: night.muted,
    eyebrow: night.ice,
    mint: night.mint,
    tile: night.blueSoft,
    tileIcon: night.ice,
    planBg: night.surface,
    planBorder: night.line2,
    planSelectedBg: night.blueSoft,
    planSelectedBorder: night.blue,
    saveBg: night.mint,
    saveText: night.onWhite,
    secondaryFace: night.surface2,
    secondaryBorder: night.line2,
    secondaryLip: "#020306",
    secondaryText: night.text,
    link: night.muted,
    bloom: true,
    status: "light" as const,
  },
};
type Look = (typeof LOOKS)["light"] | (typeof LOOKS)["dark"];

/** How far the 3D buttons sit above their lip, and sink onto it when pressed. */
const LIP = 5;

export function WelcomePaywallScreen({ navigation }: Props) {
  const { mode } = useTheme();
  const look: Look = mode === "dark" ? LOOKS.dark : LOOKS.light;
  const styles = useMemo(() => makeStyles(look), [look]);
  const { user } = useAuth();
  const [offer] = useState(() => welcomeOffer(user?.id));
  const [period, setPeriod] = useState<"yearly" | "monthly">("yearly");
  /** Leaving by one of its buttons, already counted; Back or a swipe counts as a skip. */
  const left = useRef(false);

  useEffect(() => {
    if (!offer) {
      // Nothing to sell (opened without its plans): straight on, as if it had never risen, and Home's sheets let go.
      setWelcomePaywallShowing(false);
      navigation.goBack();
      return;
    }
    logAppEvent("pro_welcome_shown", { plan: offer.yearly.plan.code });
    const off = navigation.addListener("beforeRemove", () => {
      if (!left.current) logAppEvent("pro_welcome_skip", { via: "back" });
      left.current = true;
    });
    return () => {
      off();
      setWelcomePaywallShowing(false);
    };
    // Once, for this opening.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (!offer) return <View style={styles.flex} />;

  const chosen: WelcomeChoice = period === "yearly" ? offer.yearly : offer.monthly;

  function skip(via: "not_now" | "start_free") {
    if (left.current) return;
    left.current = true;
    logAppEvent("pro_welcome_skip", { via });
    navigation.goBack();
  }

  function buy() {
    if (left.current) return;
    left.current = true;
    logAppEvent("pro_welcome_buy", { plan: chosen.plan.code });
    // The Upgrade screen's own checkout for this plan, started as Pay starts it; back from there is Home.
    navigation.replace("Upgrade", { planId: chosen.plan.id, buy: true });
  }

  return (
    <SafeAreaView style={styles.flex} edges={["top", "bottom", "left", "right"]}>
      <StatusBar style={look.status} />
      {look.bloom ? <Bloom /> : null}
      <View style={styles.topRow}>
        <Pressable
          onPress={() => skip("not_now")}
          hitSlop={12}
          style={styles.notNow}
          accessibilityRole="button"
          accessibilityLabel="Not now"
        >
          <Text style={styles.notNowText}>Not now</Text>
        </Pressable>
      </View>

      <ScrollView contentContainerStyle={styles.content} showsVerticalScrollIndicator={false}>
        <View style={styles.markWrap}>
          <LinearGradient
            colors={["#5B95FF", "#2F6BF2", "#1D4ED8"]}
            start={{ x: 0.2, y: 0 }}
            end={{ x: 0.8, y: 1 }}
            style={styles.markTile}
          >
            <Mark height={36} color="#FFFFFF" />
          </LinearGradient>
        </View>

        <Text style={styles.eyebrow}>{welcomeEyebrow(user?.fullName)}</Text>
        <Text style={styles.title} accessibilityRole="header">
          Hear every sheet you make
        </Text>
        <Text style={styles.line}>
          Your <Text style={styles.mint}>first transcription is free</Text>, with everything Pro has. Pro keeps it that way.
        </Text>

        <View style={styles.card}>
          {BENEFITS.map((b, i) => (
            <View key={b.text} style={[styles.benefit, i > 0 && styles.benefitRule]}>
              <View style={styles.tile}>
                <Icon name={b.icon} size={16} color={look.tileIcon} />
              </View>
              <Text style={styles.benefitText}>{b.text}</Text>
            </View>
          ))}
        </View>

        <View style={styles.plans}>
          <PlanCard
            look={look}
            selected={period === "yearly"}
            onPress={() => setPeriod("yearly")}
            label="Yearly"
            price={offer.yearly.price}
            under={offer.yearPerMonth ? `${offer.yearPerMonth} a month` : "a year"}
            tag={offer.savePercent ? `SAVE ${offer.savePercent}%` : null}
          />
          <PlanCard
            look={look}
            selected={period === "monthly"}
            onPress={() => setPeriod("monthly")}
            label="Monthly"
            price={offer.monthly.price}
            under="a month"
            tag={null}
          />
        </View>
      </ScrollView>

      <View style={styles.actions}>
        <PrimaryButton label={welcomeBuyLabel(chosen.price, period)} onPress={buy} />
        <SecondaryButton look={look} label="Start free" onPress={() => skip("start_free")} />
      </View>
    </SafeAreaView>
  );
}

/** Night's blue bloom behind the mark. */
function Bloom() {
  return (
    <View style={StyleSheet.absoluteFill} pointerEvents="none">
      <Svg width="100%" height={420}>
        <Defs>
          <RadialGradient id="welcomeBloom" cx="50%" cy="32%" rx="70%" ry="55%">
            <Stop offset="0" stopColor={night.blue} stopOpacity={0.32} />
            <Stop offset="1" stopColor={night.blue} stopOpacity={0} />
          </RadialGradient>
        </Defs>
        <Rect x="0" y="0" width="100%" height="420" fill="url(#welcomeBloom)" />
      </Svg>
    </View>
  );
}

function PlanCard({
  look,
  selected,
  onPress,
  label,
  price,
  under,
  tag,
}: {
  look: Look;
  selected: boolean;
  onPress: () => void;
  label: string;
  price: string;
  under: string;
  tag: string | null;
}) {
  const styles = useMemo(() => makeStyles(look), [look]);
  return (
    <Pressable
      onPress={onPress}
      style={[styles.plan, selected && styles.planSelected]}
      accessibilityRole="radio"
      accessibilityState={{ selected }}
      accessibilityLabel={`${label}, ${price}, ${under}${tag ? `, ${tag.toLowerCase()}` : ""}`}
    >
      {tag ? (
        <View style={styles.saveTag}>
          <Text style={styles.saveText}>{tag}</Text>
        </View>
      ) : null}
      <Text style={styles.planLabel}>{label}</Text>
      <Text style={styles.planPrice} numberOfLines={1} adjustsFontSizeToFit>
        {price}
      </Text>
      <Text style={styles.planUnder} numberOfLines={1}>
        {under}
      </Text>
    </Pressable>
  );
}

/** The 3D blue button: a gradient face over a darker lip, a gloss on its top half, a blue glow; it sinks when pressed. */
function PrimaryButton({ label, onPress }: { label: string; onPress: () => void }) {
  return (
    <Pressable onPress={onPress} accessibilityRole="button" accessibilityLabel={label} style={buttonBase.wrap}>
      {({ pressed }) => (
        <>
          <View style={[buttonBase.lip, primary.lip]} />
          <View style={[buttonBase.face, primary.glow, pressed && buttonBase.facePressed]}>
            <LinearGradient
              colors={["#5B95FF", "#2F6BF2", "#1D4ED8"]}
              style={[StyleSheet.absoluteFill, buttonBase.round]}
            />
            <LinearGradient
              colors={["rgba(255,255,255,0.38)", "rgba(255,255,255,0.06)"]}
              style={primary.gloss}
            />
            <Icon name="pro" size={18} color="#FFE08A" />
            <Text style={primary.text} numberOfLines={1} adjustsFontSizeToFit>
              {label}
            </Text>
          </View>
        </>
      )}
    </Pressable>
  );
}

/** "Start free": a quiet raised button on the same lip. */
function SecondaryButton({ look, label, onPress }: { look: Look; label: string; onPress: () => void }) {
  return (
    <Pressable onPress={onPress} accessibilityRole="button" accessibilityLabel={label} style={buttonBase.wrap}>
      {({ pressed }) => (
        <>
          <View style={[buttonBase.lip, { backgroundColor: look.secondaryLip }]} />
          <View
            style={[
              buttonBase.face,
              { backgroundColor: look.secondaryFace, borderWidth: StyleSheet.hairlineWidth, borderColor: look.secondaryBorder },
              pressed && buttonBase.facePressed,
            ]}
          >
            <Text style={[primary.text, { color: look.secondaryText }]}>{label}</Text>
          </View>
        </>
      )}
    </Pressable>
  );
}

const FACE = 54;
const RADIUS = 16;

const buttonBase = StyleSheet.create({
  wrap: { height: FACE + LIP, alignSelf: "stretch" },
  round: { borderRadius: RADIUS },
  lip: { position: "absolute", left: 0, right: 0, top: LIP, height: FACE, borderRadius: RADIUS },
  face: {
    height: FACE,
    borderRadius: RADIUS,
    flexDirection: "row",
    alignItems: "center",
    justifyContent: "center",
    gap: 8,
    paddingHorizontal: 18,
  },
  facePressed: { transform: [{ translateY: LIP }] },
});

const primary = StyleSheet.create({
  lip: { backgroundColor: "#1538A0" },
  glow: {
    backgroundColor: "#2F6BF2",
    shadowColor: "#2F6BF2",
    shadowOffset: { width: 0, height: 8 },
    shadowOpacity: 0.45,
    shadowRadius: 16,
    elevation: 8,
  } as ViewStyle,
  gloss: {
    position: "absolute",
    left: 1,
    right: 1,
    top: 1,
    height: FACE / 2,
    borderTopLeftRadius: RADIUS - 1,
    borderTopRightRadius: RADIUS - 1,
  },
  text: { fontFamily: nightFonts.semibold, fontSize: 16, color: "#FFFFFF", flexShrink: 1 },
});

function makeStyles(look: Look) {
  return StyleSheet.create({
    flex: { flex: 1, backgroundColor: look.canvas },
    topRow: { flexDirection: "row", justifyContent: "flex-end", paddingHorizontal: 16, paddingTop: 4 },
    notNow: { minHeight: 44, minWidth: 44, justifyContent: "center", paddingHorizontal: 4 },
    notNowText: { fontFamily: nightFonts.medium, fontSize: 15, color: look.link },
    content: { paddingHorizontal: 20, paddingBottom: 16, alignItems: "stretch" },
    markWrap: {
      alignSelf: "center",
      marginTop: 4,
      marginBottom: 22,
      borderRadius: 22,
      shadowColor: "#2F6BF2",
      shadowOffset: { width: 0, height: 10 },
      shadowOpacity: 0.5,
      shadowRadius: 22,
      elevation: 12,
      backgroundColor: "#2F6BF2",
    },
    markTile: { width: 76, height: 76, borderRadius: 22, alignItems: "center", justifyContent: "center" },
    eyebrow: {
      fontFamily: nightFonts.mono,
      fontSize: 12,
      letterSpacing: 1.6,
      color: look.eyebrow,
      textAlign: "center",
      marginBottom: 8,
    },
    title: {
      fontFamily: nightFonts.semibold,
      fontSize: 28,
      letterSpacing: -0.8,
      lineHeight: 34,
      color: look.text,
      textAlign: "center",
    },
    line: {
      fontFamily: nightFonts.regular,
      fontSize: 15,
      lineHeight: 22,
      color: look.muted,
      textAlign: "center",
      marginTop: 10,
      marginBottom: 22,
      paddingHorizontal: 6,
    },
    mint: { fontFamily: nightFonts.medium, color: look.mint },
    card: {
      backgroundColor: look.card,
      borderRadius: 18,
      borderWidth: 1,
      borderColor: look.hairline,
      paddingHorizontal: 14,
    },
    benefit: { flexDirection: "row", alignItems: "center", gap: 12, paddingVertical: 12 },
    benefitRule: { borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: look.hairline },
    tile: {
      width: 32,
      height: 32,
      borderRadius: 10,
      backgroundColor: look.tile,
      alignItems: "center",
      justifyContent: "center",
    },
    benefitText: { flex: 1, fontFamily: nightFonts.medium, fontSize: 15, lineHeight: 20, color: look.text },
    plans: { flexDirection: "row", gap: 12, marginTop: 18 },
    plan: {
      flex: 1,
      minHeight: 104,
      borderRadius: 16,
      borderWidth: 1.5,
      borderColor: look.planBorder,
      backgroundColor: look.planBg,
      paddingHorizontal: 14,
      paddingTop: 16,
      paddingBottom: 14,
    },
    planSelected: { borderColor: look.planSelectedBorder, backgroundColor: look.planSelectedBg },
    planLabel: { fontFamily: nightFonts.medium, fontSize: 14, color: look.muted },
    planPrice: { fontFamily: nightFonts.semibold, fontSize: 22, letterSpacing: -0.5, color: look.text, marginTop: 6 },
    planUnder: { fontFamily: nightFonts.regular, fontSize: 13, color: look.muted, marginTop: 2 },
    saveTag: {
      position: "absolute",
      top: -10,
      right: 10,
      backgroundColor: look.saveBg,
      borderRadius: 999,
      paddingHorizontal: 8,
      paddingVertical: 3,
    },
    saveText: { fontFamily: nightFonts.monoBold, fontSize: 11, letterSpacing: 0.6, color: look.saveText },
    actions: { paddingHorizontal: 20, paddingTop: 8, paddingBottom: 12, gap: 10 },
  });
}
