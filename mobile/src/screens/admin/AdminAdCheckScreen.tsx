import React, { useCallback, useEffect, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { useNavigation } from "@react-navigation/native";
import { AdminBackBar, AdminPage, PageTitle } from "../../components/admin/AdminChrome";
import { DefRows, GroupLabel, LoadState, Panel, WarnNote } from "../../components/admin/AdminUI";
import { Button } from "../../components/Button";
import { adminApi } from "../../api/endpoints";
import { toApiError } from "../../api/client";
import type { AdsCheck } from "../../api/types";
import { adErrorLine } from "../../lib/adRules";
import { adsReady, adsSdk } from "../../lib/ads";
import { fonts, type AdminPalette } from "../../design/theme";
import { useAdminStyles } from "../../lib/theme";

type Load = { state: "loading" } | { state: "loaded" } | { state: "failed"; line: string };

const LOAD_TIMEOUT_MS = 20_000;

/**
 * More › Ad check: an admin is never shown ads (Ads/AppAds), so this is where one sees whether they work at all. Google's
 * own test banner and test rewarded ad prove this build, consent and the SDK; our banner unit then proves AdMob serves
 * this app, and says why when it does not. Nothing here is counted as an ad shown (no `ad_impression`).
 */
export function AdminAdCheckScreen() {
  const s = useAdminStyles(makeStyles);
  const nav = useNavigation();
  const sdk = adsSdk();
  const [server, setServer] = useState<AdsCheck | null>(null);
  const [serverError, setServerError] = useState<string | null>(null);
  const [ready, setReady] = useState<boolean | null>(null);
  const [consent, setConsent] = useState<string>("…");
  const [testBanner, setTestBanner] = useState<Load>({ state: "loading" });
  const [ourBanner, setOurBanner] = useState<Load>({ state: "loading" });
  const [rewarded, setRewarded] = useState<string | null>(null);
  const [playing, setPlaying] = useState(false);

  const read = useCallback(() => {
    setServerError(null);
    adminApi
      .adsCheck()
      .then(setServer)
      .catch((e) => setServerError(toApiError(e).message));
  }, []);

  useEffect(() => {
    read();
    let live = true;
    void adsReady().then(async (ok) => {
      if (!live) return;
      setReady(ok);
      try {
        const info = await adsSdk()?.AdsConsent.getConsentInfo();
        if (live && info) setConsent(`${info.status.toLowerCase().replace(/_/g, " ")}${info.canRequestAds ? "" : " · ads not allowed"}`);
      } catch {
        if (live) setConsent("unknown");
      }
    });
    return () => {
      live = false;
    };
  }, [read]);

  const playTestRewarded = useCallback(() => {
    const ads = adsSdk();
    if (!ads) return;
    setPlaying(true);
    setRewarded(null);
    const ad = ads.RewardedAd.createForAdRequest(ads.TestIds.REWARDED);
    const off: (() => void)[] = [];
    let settled = false;
    const done = (line: string) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      off.forEach((u) => u());
      setRewarded(line);
      setPlaying(false);
    };
    const timer = setTimeout(() => done("Nothing came within 20 seconds."), LOAD_TIMEOUT_MS);
    off.push(
      ad.addAdEventListener(ads.RewardedAdEventType.LOADED, () => {
        clearTimeout(timer);
        ad.show().catch((e: { code?: string }) => done(adErrorLine(e?.code)));
      }),
      ad.addAdEventListener(ads.AdEventType.CLOSED, () => done("Shown and closed: ads play on this phone.")),
      ad.addAdEventListener(ads.AdEventType.ERROR, (e?: { code?: string }) => done(adErrorLine(e?.code))),
    );
    try {
      ad.load();
    } catch {
      done(adErrorLine(null));
    }
  }, []);

  const banner = (unitId: string, set: (l: Load) => void) => {
    if (!sdk || !ready) return null;
    const { BannerAd, BannerAdSize } = sdk;
    return (
      <View style={s.banner}>
        <BannerAd
          unitId={unitId}
          size={BannerAdSize.LARGE_ANCHORED_ADAPTIVE_BANNER}
          onAdLoaded={() => set({ state: "loaded" })}
          onAdFailedToLoad={(e) => set({ state: "failed", line: adErrorLine(e?.code) })}
        />
      </View>
    );
  };

  const said = (l: Load) =>
    l.state === "loaded" ? "Loaded" : l.state === "failed" ? l.line : ready === false ? "Not requested" : "Loading…";
  const tone = (l: Load) => (l.state === "loaded" ? "ok" : l.state === "failed" ? "warn" : undefined);

  const shown7 = server?.impressions.reduce((n, i) => n + i.last7Days, 0) ?? 0;
  const shown24 = server?.impressions.reduce((n, i) => n + i.last24Hours, 0) ?? 0;

  return (
    <AdminPage header={<AdminBackBar label="More" onBack={() => nav.goBack()} />}>
      <PageTitle title="Ad check" sub="Admins never see ads in the app. This page shows them here, so you can see they work." />

      <GroupLabel>This phone</GroupLabel>
      <Panel>
        <DefRows
          rows={[
            { term: "AdMob in this build", value: sdk ? "Yes" : "No: a store build with ads is needed", tone: sdk ? "ok" : "warn" },
            { term: "Consent", value: consent },
            {
              term: "Ads ready",
              value: ready === null ? "Starting…" : ready ? "Yes" : "No: consent refused or the SDK failed to start",
              tone: ready ? "ok" : ready === false ? "warn" : undefined,
            },
          ]}
        />
      </Panel>

      {!sdk ? <WarnNote style={s.gap}>This build carries no AdMob, so no ad can show on it.</WarnNote> : null}

      <GroupLabel>Google's test banner</GroupLabel>
      <Panel hint="Google's own test ad, always filled. If it shows, this build, consent and the SDK work.">
        <DefRows rows={[{ term: "Result", value: said(testBanner), tone: tone(testBanner) }]} />
        {sdk ? banner(sdk.TestIds.ADAPTIVE_BANNER, setTestBanner) : null}
      </Panel>

      <GroupLabel>Our banner unit</GroupLabel>
      <Panel hint="The unit free accounts are shown under a running transcription. Don't tap it: AdMob counts taps on your own ads as invalid.">
        <DefRows
          rows={[
            { term: "Unit", value: server?.bannerUnitId ?? (server ? "None set on the server" : "…"), mono: true },
            { term: "Result", value: server?.bannerUnitId ? said(ourBanner) : "Not requested", tone: tone(ourBanner) },
          ]}
        />
        {server?.bannerUnitId ? banner(server.bannerUnitId, setOurBanner) : null}
      </Panel>

      <GroupLabel>Full-screen test ad</GroupLabel>
      <Panel hint="Google's test rewarded video, the kind that opens a locked sheet. Nothing is granted.">
        {rewarded ? <Text style={s.line}>{rewarded}</Text> : null}
        <Button
          label="Play Google's test ad"
          variant="secondary"
          size="sm"
          loading={playing}
          disabled={!sdk || !ready}
          onPress={playTestRewarded}
        />
      </Panel>

      <GroupLabel>The server</GroupLabel>
      {server ? (
        <Panel>
          <DefRows
            rows={[
              { term: "Ads switched on", value: server.enabled ? "Yes" : "No (ADS_ENABLED)", tone: server.enabled ? "ok" : "warn" },
              { term: "Unlock rewarded unit", value: server.rewardedUnitId ?? "None", mono: true },
              { term: "Practice rewarded unit", value: server.practiceRewardedUnitId ?? "None", mono: true },
              { term: "Fast lane rewarded unit", value: server.fastLaneRewardedUnitId ?? "None", mono: true },
              { term: "Ads shown, last 24 h", value: String(shown24) },
              { term: "Ads shown, last 7 days", value: String(shown7) },
              ...server.impressions.map((i) => ({ term: `· ${i.format}, 7 days`, value: String(i.last7Days) })),
              { term: "Accounts shown one, 7 days", value: String(server.accountsShownLast7Days) },
            ]}
          />
        </Panel>
      ) : (
        <LoadState loading={!serverError} error={serverError} onRetry={read} />
      )}
      <Text style={s.foot}>"Ads shown" counts what free accounts' phones reported. Nothing on this page adds to it.</Text>
    </AdminPage>
  );
}

const makeStyles = (a: AdminPalette) =>
  StyleSheet.create({
    gap: { marginTop: 14 },
    banner: { alignItems: "center", marginTop: 12 },
    line: { fontFamily: fonts.regular, fontSize: 14, lineHeight: 20, color: a.text, marginBottom: 12 },
    foot: { fontFamily: fonts.regular, fontSize: 12.5, lineHeight: 18, color: a.faint, textAlign: "center", marginTop: 16, paddingHorizontal: 12 },
  });
