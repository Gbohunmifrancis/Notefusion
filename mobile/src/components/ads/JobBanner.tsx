import React, { useEffect, useState } from "react";
import { View } from "react-native";
import { adsReady, adsSdk } from "../../lib/ads";
import { logAppEvent } from "../../lib/appEvents";
import { spacing } from "../../design/theme";

/**
 * The banner under a running transcription (`lib/adRules` `bannerUnit` decides whether): nothing until consent and
 * the SDK are ready, nothing in a build without AdMob, and gone for good on this screen when no ad fills.
 */
export function JobBanner({ unitId, where }: { unitId: string; where: "record" | "link" }) {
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
  if (!s || !ready || failed) return null;
  const { BannerAd, BannerAdSize } = s;
  return (
    <View style={{ alignItems: "center", marginTop: spacing.lg }}>
      <BannerAd
        unitId={unitId}
        size={BannerAdSize.LARGE_ANCHORED_ADAPTIVE_BANNER}
        onAdImpression={() => logAppEvent("ad_impression", { format: "banner", where })}
        onAdFailedToLoad={() => setFailed(true)}
      />
    </View>
  );
}
