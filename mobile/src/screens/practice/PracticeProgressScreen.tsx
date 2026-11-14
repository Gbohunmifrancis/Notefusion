/**
 * "Your progress" (board s-practice-fun/s1), pushed from the Practice tab's top line (the streak, the level, the
 * week): the stat cards, this week and the badges, read fresh from the server on every visit. In the account's first
 * week, when no heart is spent, one line above them says when hearts start, on the phone's calendar.
 */

import React, { useCallback, useState } from "react";
import { RefreshControl, StyleSheet, Text, View } from "react-native";
import { useFocusEffect } from "@react-navigation/native";
import { practiceApi } from "../../api/endpoints";
import { toApiError } from "../../api/client";
import type { PracticeProgress } from "../../api/types";
import { Screen } from "../../components/Screen";
import { ModeHeader } from "../../components/practice/ModeHeader";
import { ProgressCards } from "../../components/practice/ProgressCards";
import { Icon } from "../../components/Icon";
import { heartsStartLine } from "../../lib/practiceProgress";
import { setHearts } from "../../lib/practiceHearts";
import { gameColorsFor } from "../../design/gameColors";
import { spacing, typography, type Palette } from "../../design/theme";
import { useColors, useTheme, useThemedStyles } from "../../lib/theme";
import { ModeState } from "./shared";

export function PracticeProgressScreen() {
  const c = useColors();
  const { mode } = useTheme();
  const styles = useThemedStyles(makeStyles);
  const [progress, setProgress] = useState<PracticeProgress | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);

  const load = useCallback(async () => {
    try {
      const p = await practiceApi.progress();
      setProgress(p);
      setHearts(p.hearts);
      setError(null);
    } catch (e) {
      setError(toApiError(e).message);
    } finally {
      setLoading(false);
    }
  }, []);

  useFocusEffect(useCallback(() => { void load(); }, [load]));
  const heartsStart = progress ? heartsStartLine(progress.hearts, new Date()) : null;

  return (
    <View style={styles.flex}>
      <Screen
        scroll
        contentStyle={styles.screen}
        refreshControl={
          <RefreshControl
            refreshing={refreshing}
            onRefresh={async () => { setRefreshing(true); await load(); setRefreshing(false); }}
            tintColor={c.accent}
            colors={[c.accent]}
          />
        }
      >
        <ModeHeader eyebrow="Practice" title="Your progress" />
        <ModeState loading={loading && !progress} error={progress ? null : error} onRetry={() => { setLoading(true); void load(); }} />
        {progress ? (
          <>
            {heartsStart ? (
              <View style={styles.hearts}>
                <Icon name="heart" size={18} color={gameColorsFor(mode).tones.pink.fill} />
                <Text style={styles.heartsText}>{heartsStart}</Text>
              </View>
            ) : null}
            <ProgressCards progress={progress} />
            <Text style={styles.foot}>
              Every marked take and every quick game that counts adds XP, up to {progress.dailyXpCap} a day.
            </Text>
          </>
        ) : null}
      </Screen>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    flex: { flex: 1, backgroundColor: c.bg },
    screen: { paddingBottom: spacing.xxl },
    hearts: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginBottom: spacing.md },
    heartsText: { ...typography.body, color: c.textMuted, fontSize: 15, flexShrink: 1 },
    foot: { ...typography.caption, color: c.textFaint, fontSize: 13, lineHeight: 18, marginTop: spacing.md },
  });
