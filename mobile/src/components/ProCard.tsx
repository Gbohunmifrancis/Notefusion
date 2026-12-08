import React, { useEffect, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";
import { Icon } from "./Icon";
import { Button } from "./Button";
import { Touchable } from "./Touchable";
import { fonts, radii, type Palette } from "../design/theme";
import { useColors, useThemedStyles } from "../lib/theme";
import { useAuth } from "../lib/auth";
import { useSubscription } from "../lib/subscription";
import { useProOffer } from "../lib/useProOffer";
import { logAnalyticsEvent } from "../lib/analytics";
import { PRO_CARD_KEY, proCardHiddenUntil, proCardLine, proCardShown, proCardTitle } from "../lib/proNudge";
import type { RootStackParams } from "../navigation/types";

/**
 * The Pro card on Home, under the ways in (board t-pro-nudge): one slim row for a free account, Pro's crown on a soft
 * tile, "Hear every sheet played", the price, See Pro, and × that puts it away for three days on this phone.
 */
export function ProCard() {
  const nav = useNavigation<NativeStackNavigationProp<RootStackParams>>();
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const { user } = useAuth();
  const { isPro, known, subscription } = useSubscription();
  const payPerSong = !!subscription?.payPerSong;
  const { monthly, price } = useProOffer();
  /** undefined while the stored "hidden until" is read: nothing shows until it is, so the card never flashes in and out. */
  const [hiddenUntil, setHiddenUntil] = useState<number | null | undefined>(undefined);
  useEffect(() => {
    let live = true;
    AsyncStorage.getItem(PRO_CARD_KEY)
      .then((v) => { if (live) setHiddenUntil(v ? Number(v) || null : null); })
      .catch(() => { if (live) setHiddenUntil(null); });
    return () => { live = false; };
  }, []);
  if (hiddenUntil === undefined || !proCardShown({ signedIn: !!user, known, isPro }, hiddenUntil, Date.now())) return null;

  const putAway = () => {
    const until = proCardHiddenUntil(Date.now());
    setHiddenUntil(until);
    void AsyncStorage.setItem(PRO_CARD_KEY, String(until)).catch(() => {});
    void logAnalyticsEvent("pro_card_hide");
  };
  const open = () => {
    void logAnalyticsEvent("pro_card_tap");
    nav.navigate("Upgrade", monthly ? { planId: monthly.id } : undefined);
  };

  return (
    <View style={styles.card}>
      <View style={styles.tile}>
        <Icon name="pro" size={18} color={c.premium} />
      </View>
      <View style={styles.text}>
        <Text style={styles.title} numberOfLines={1}>{proCardTitle(payPerSong)}</Text>
        <Text style={styles.line} numberOfLines={1}>{proCardLine(price, payPerSong)}</Text>
      </View>
      <Button label="See Pro" size="sm" onPress={open} accessibilityLabel="See Pro plans" />
      <Touchable onPress={putAway} style={styles.close} radius={radii.pill} ripple="borderless" hitSlop={6} accessibilityLabel="Hide this for three days">
        <Icon name="close" size={16} color={c.textFaint} />
      </Touchable>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      flexDirection: "row",
      alignItems: "center",
      gap: 10,
      marginTop: 18,
      paddingVertical: 10,
      paddingLeft: 10,
      paddingRight: 30,
      borderRadius: 16,
      backgroundColor: c.accentSoft,
      borderWidth: 1,
      borderColor: c.accent + "52",
    },
    tile: { width: 36, height: 36, borderRadius: 10, alignItems: "center", justifyContent: "center", backgroundColor: c.surface },
    text: { flex: 1, minWidth: 0 },
    title: { fontFamily: fonts.semibold, fontSize: 15, lineHeight: 20, color: c.text },
    line: { fontFamily: fonts.regular, fontSize: 13.5, lineHeight: 18, color: c.textMuted },
    close: { position: "absolute", top: 4, right: 4, width: 26, height: 26, alignItems: "center", justifyContent: "center" },
  });
