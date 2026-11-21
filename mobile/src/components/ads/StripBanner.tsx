import React, { useEffect, useState } from "react";
import { View } from "react-native";
import { adsReady, adsSdk } from "../../lib/ads";
import { logAppEvent } from "../../lib/appEvents";

/**
 * A full-width anchored banner in a strip of its own (`lib/adRules` `stripBannerUnit` / `hymnBannerUnit` decide
 * whether): the tab bar's strip and the hymn sheet's, under the player. Nothing until consent and the SDK are ready,
 * nothing in a build without AdMob, and gone on this screen when no ad fills. `onHeight` hears the strip's height
 * (0 when nothing shows), so the screen leaves that room and nothing is covered.
 */
export function StripBanner({
  unitId,
  where,
  onHeight,
  background,
}: {
  unitId: string;
  where: "tab" | "hymn";
  onHeight?: (height: number) => void;
  background: string;
}) {
  const [ready, setReady] = useState(false);
  const [failed, setFailed] = useState(false);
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
      <BannerAd
        unitId={unitId}
        size={BannerAdSize.ANCHORED_ADAPTIVE_BANNER}
        onAdImpression={() => logAppEvent("ad_impression", { format: "banner", where })}
        onAdFailedToLoad={() => setFailed(true)}
      />
    </View>
  );
}
