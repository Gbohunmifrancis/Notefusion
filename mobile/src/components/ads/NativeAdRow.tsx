import React, { useEffect, useState } from "react";
import { Image, StyleSheet, Text, View } from "react-native";
import { adsReady, adsSdk } from "../../lib/ads";
import { logAppEvent } from "../../lib/appEvents";
import { fonts, radii, spacing, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";

type LoadedAd = import("react-native-google-mobile-ads").NativeAd;

/**
 * A native ad drawn as one of a list's rows (`lib/adRules` `nativeAdUnit` / `nativeAdAfter` decide whether and
 * where): the Library's sheets and the Hymns tab's A to Z. Marked "Ad" beside its headline (AdMob draws its own
 * AdChoices mark in the corner), with the advertiser's icon, one line of its words and its button in the app's
 * secondary style, so it reads as the advertiser's and never as one of ours. Nothing until consent and the SDK are
 * ready, nothing in a build without AdMob, nothing when no ad fills; the ad is destroyed when the row goes.
 */
export function NativeAdRow({ unitId, where }: { unitId: string; where: "library" | "hymns" }) {
  const styles = useThemedStyles(makeStyles);
  const [ad, setAd] = useState<LoadedAd | null>(null);

  useEffect(() => {
    let live = true;
    let loaded: LoadedAd | null = null;
    let unsubscribe: (() => void) | null = null;
    void (async () => {
      if (!(await adsReady()) || !live) return;
      const s = adsSdk();
      if (!s) return;
      try {
        const next = await s.NativeAd.createForAdRequest(unitId);
        if (!live) {
          next.destroy();
          return;
        }
        loaded = next;
        const sub = next.addAdEventListener(s.NativeAdEventType.IMPRESSION, () =>
          logAppEvent("ad_impression", { format: "native", where }),
        );
        unsubscribe = () => sub.remove();
        setAd(next);
      } catch {
        // No fill or a refusal: the row is simply not there.
      }
    })();
    return () => {
      live = false;
      unsubscribe?.();
      loaded?.destroy();
    };
  }, [unitId, where]);

  const s = adsSdk();
  if (!s || !ad) return null;
  const { NativeAdView, NativeAsset, NativeAssetType } = s;
  const line = ad.body || ad.advertiser || "";
  return (
    <NativeAdView nativeAd={ad} style={styles.card}>
      <View style={styles.row}>
        {ad.icon ? (
          <NativeAsset assetType={NativeAssetType.ICON}>
            <Image source={{ uri: ad.icon.url }} style={styles.icon} accessibilityIgnoresInvertColors />
          </NativeAsset>
        ) : null}
        <View style={styles.words}>
          <View style={styles.headRow}>
            <Text style={styles.badge} accessibilityLabel="Advertisement">
              Ad
            </Text>
            <NativeAsset assetType={NativeAssetType.HEADLINE}>
              <Text style={styles.headline} numberOfLines={1}>
                {ad.headline}
              </Text>
            </NativeAsset>
          </View>
          {line ? (
            <NativeAsset assetType={ad.body ? NativeAssetType.BODY : NativeAssetType.ADVERTISER}>
              <Text style={styles.body} numberOfLines={1}>
                {line}
              </Text>
            </NativeAsset>
          ) : null}
        </View>
        {ad.callToAction ? (
          <NativeAsset assetType={NativeAssetType.CALL_TO_ACTION}>
            <Text style={styles.cta} numberOfLines={1}>
              {ad.callToAction}
            </Text>
          </NativeAsset>
        ) : null}
      </View>
    </NativeAdView>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      marginVertical: spacing.sm,
      borderRadius: radii.md,
      borderWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
      backgroundColor: c.surface,
      overflow: "hidden",
    },
    row: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.md,
      minHeight: 64,
      paddingVertical: spacing.md,
      paddingLeft: spacing.md,
      // Room on the right for AdMob's own AdChoices mark in the corner.
      paddingRight: spacing.xl,
    },
    icon: { width: 40, height: 40, borderRadius: radii.sm },
    words: { flex: 1, minWidth: 0, gap: 2 },
    headRow: { flexDirection: "row", alignItems: "center", gap: spacing.xs + 2 },
    badge: {
      fontFamily: fonts.medium,
      fontSize: 11,
      lineHeight: 16,
      color: c.textMuted,
      borderWidth: StyleSheet.hairlineWidth,
      borderColor: c.controlEdge,
      borderRadius: 4,
      paddingHorizontal: 4,
      overflow: "hidden",
    },
    headline: { flexShrink: 1, fontFamily: fonts.medium, fontSize: 15, lineHeight: 20, color: c.text },
    body: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted },
    cta: {
      fontFamily: fonts.medium,
      fontSize: 13,
      lineHeight: 18,
      color: c.accent,
      backgroundColor: c.surfaceAlt,
      borderWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
      borderRadius: radii.sm,
      paddingHorizontal: spacing.md,
      paddingVertical: spacing.sm,
      overflow: "hidden",
      maxWidth: 120,
    },
  });
