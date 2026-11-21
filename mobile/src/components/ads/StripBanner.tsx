import React, { useEffect, useState } from "react";
import { Text, View } from "react-native";
import { adsReady, adsSdk } from "../../lib/ads";
import { collapsibleOnce } from "../../lib/adRules";
import { logAppEvent } from "../../lib/appEvents";
import { fonts, spacing } from "../../design/theme";
import { useColors } from "../../lib/theme";
import { Touchable } from "../Touchable";

/**
 * A full-width anchored banner in a strip of its own (`lib/adRules` `stripBannerUnit` / `hymnBannerUnit` decide
 * whether): the tab bar's strip and the hymn sheet's, under the player. Nothing until consent and the SDK are ready,
 * nothing in a build without AdMob, and gone on this screen when no ad fills. `onHeight` hears the strip's height
 * (0 when nothing shows), so the screen leaves that room and nothing is covered.
 *
 * `onRemove` puts a quiet "Remove ads with Pro" line over the ad (the tap is logged as `remove_ads_tap`), and
 * `collapsible` asks AdMob for a collapsible banner, anchored at its bottom: it opens larger over the screen once and
 * folds to the strip's own size.
 */
export function StripBanner({
  unitId,
  where,
  onHeight,
  background,
  onRemove,
  collapsible = false,
}: {
  unitId: string;
  where: "tab" | "hymn";
  onHeight?: (height: number) => void;
  background: string;
  onRemove?: () => void;
  collapsible?: boolean;
}) {
  const colors = useColors();
  const [ready, setReady] = useState(false);
  const [failed, setFailed] = useState(false);
  // Decided once for this strip's life, so a re-render never turns a plain banner into a collapsible one.
  const [asCollapsible] = useState(() => collapsible && collapsibleOnce());
  useEffect(() => {
    let live = true;
    void adsReady().then((ok) => {
      if (live) setReady(ok);
    });
    return () => {
      live = false;
    };
  }, []);
  const s = adsSdk();
  const showing = !!s && ready && !failed;
  useEffect(() => {
    if (!showing) onHeight?.(0);
  }, [showing, onHeight]);
  useEffect(() => () => onHeight?.(0), [onHeight]);
  if (!s || !showing) return null;
  const { BannerAd, BannerAdSize } = s;
  return (
    <View
      style={{ alignItems: "center", backgroundColor: background }}
      onLayout={(e) => onHeight?.(e.nativeEvent.layout.height)}
    >
      {onRemove ? (
        <Touchable
          onPress={() => {
            logAppEvent("remove_ads_tap", { where });
            onRemove();
          }}
          accessibilityRole="button"
          accessibilityLabel="Remove ads with Pro"
          hitSlop={{ top: 12, bottom: 4, left: 12, right: 12 }}
          style={{ alignSelf: "flex-end", paddingHorizontal: spacing.md, paddingVertical: spacing.xs }}
        >
          <Text style={{ fontFamily: fonts.medium, fontSize: 12, lineHeight: 16, color: colors.textMuted }}>
            Remove ads with Pro
          </Text>
        </Touchable>
      ) : null}
      <BannerAd
        unitId={unitId}
        size={BannerAdSize.ANCHORED_ADAPTIVE_BANNER}
        requestOptions={asCollapsible ? { networkExtras: { collapsible: "bottom" } } : undefined}
        onAdImpression={() =>
          logAppEvent("ad_impression", { format: asCollapsible ? "collapsible" : "banner", where })
        }
        onAdFailedToLoad={() => setFailed(true)}
      />
    </View>
  );
}
