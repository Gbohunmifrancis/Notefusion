import React, { useEffect, useState } from "react";
import { StyleSheet, Text, TextInput, View } from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import Constants from "expo-constants";
import { Touchable } from "../Touchable";
import { Button } from "../Button";
import { feedbackApi } from "../../api/endpoints";
import { fonts, radii, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";
import { logAppEvent } from "../../lib/appEvents";
import { VERDICTS, VERDICT_ISSUES, parseAnswered, rememberAnswered, verdictBody, type Verdict, type VerdictIssue } from "../../lib/verdict";

const ANSWERED_KEY = "nf.verdicts";
const appVersion = Constants.expoConfig?.version ?? undefined;

/**
 * "How did this transcription come out?" under a fresh result (`lib/verdict`, the web's `#r-verdict`): Spot on sends at
 * once; Close or Off asks what was off and an optional note, then Send. Asked once per job on this phone. It goes to the
 * people who tune the engine, and the engine tunes itself from the answers.
 */
export function VerdictCard({ jobId }: { jobId: string }) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const [answered, setAnswered] = useState<boolean | null>(null);
  const [verdict, setVerdict] = useState<Verdict | null>(null);
  const [issue, setIssue] = useState<VerdictIssue | null>(null);
  const [note, setNote] = useState("");
  const [sending, setSending] = useState(false);
  const [thanks, setThanks] = useState<string | null>(null);

  useEffect(() => {
    let live = true;
    AsyncStorage.getItem(ANSWERED_KEY)
      .then((raw) => live && setAnswered(parseAnswered(raw).includes(jobId)))
      .catch(() => live && setAnswered(false));
    return () => {
      live = false;
    };
  }, [jobId]);

  const send = async (v: Verdict) => {
    setSending(true);
    try {
      await feedbackApi.submit(verdictBody(jobId, v, issue, note, appVersion));
      const raw = await AsyncStorage.getItem(ANSWERED_KEY).catch(() => null);
      await AsyncStorage.setItem(ANSWERED_KEY, JSON.stringify(rememberAnswered(parseAnswered(raw), jobId))).catch(() => undefined);
      logAppEvent("verdict_sent", { job: jobId, verdict: v, issue: v === 5 ? null : issue });
      setThanks(v === 5 ? "Thank you. Glad it came out right." : "Thank you. It helps us tune the engine.");
    } catch {
      setThanks("That didn't send. Check your connection and try again.");
      setSending(false);
      return;
    }
    setSending(false);
  };

  if (answered !== false) return null;
  if (thanks && !thanks.startsWith("That didn't")) {
    return (
      <View style={styles.card} accessibilityLiveRegion="polite">
        <Text style={styles.thanks}>{thanks}</Text>
      </View>
    );
  }

  return (
    <View style={styles.card} accessibilityRole="none">
      <Text style={styles.question} accessibilityRole="header">How did this transcription come out?</Text>
      <View style={styles.row}>
        {VERDICTS.map((v) => (
          <Touchable
            key={v.value}
            style={[styles.chip, verdict === v.value && styles.chipOn]}
            radius={radii.pill}
            disabled={sending}
            accessibilityState={{ selected: verdict === v.value }}
            onPress={() => {
              setVerdict(v.value);
              if (v.value === 5) void send(5);
            }}
          >
            <Text style={[styles.chipText, verdict === v.value && styles.chipTextOn]}>{v.label}</Text>
          </Touchable>
        ))}
      </View>
      {verdict !== null && verdict !== 5 ? (
        <View style={styles.more}>
          <Text style={styles.hint}>What was off?</Text>
          <View style={styles.wrapRow}>
            {VERDICT_ISSUES.map((i) => (
              <Touchable
                key={i.value}
                style={[styles.chip, issue === i.value && styles.chipOn]}
                radius={radii.pill}
                accessibilityState={{ selected: issue === i.value }}
                onPress={() => setIssue(issue === i.value ? null : i.value)}
              >
                <Text style={[styles.chipText, issue === i.value && styles.chipTextOn]}>{i.label}</Text>
              </Touchable>
            ))}
          </View>
          {/* A label that stays once something is typed (audit L73: the placeholder alone went as the first word did). */}
          <View style={styles.field}>
            <Text style={styles.hint} nativeID="verdict-note-label">
              Anything else? (optional)
            </Text>
            <TextInput
              style={styles.note}
              value={note}
              onChangeText={setNote}
              placeholder="In your own words"
              placeholderTextColor={c.textMuted}
              multiline
              maxLength={2000}
              accessibilityLabel="Anything else? Optional"
              accessibilityLabelledBy="verdict-note-label"
            />
          </View>
          <Button label="Send" size="sm" loading={sending} onPress={() => void send(verdict)} />
          <Text style={styles.small}>It goes to the people who tune the engine.</Text>
        </View>
      ) : null}
      {thanks ? <Text style={styles.small}>{thanks}</Text> : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      marginTop: 20,
      padding: 16,
      borderRadius: radii.md,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.sheetRow,
      gap: 12,
    },
    question: { fontFamily: fonts.semibold, fontSize: 16, color: c.text },
    row: { flexDirection: "row", gap: 8 },
    wrapRow: { flexDirection: "row", flexWrap: "wrap", gap: 8 },
    chip: {
      minHeight: 44,
      paddingHorizontal: 16,
      justifyContent: "center",
      borderRadius: radii.pill,
      borderWidth: 1,
      borderColor: c.border,
    },
    chipOn: { backgroundColor: c.selectedWash, borderColor: c.accent },
    chipText: { fontFamily: fonts.medium, fontSize: 15, color: c.text },
    chipTextOn: { color: c.accent },
    more: { gap: 10 },
    field: { gap: 6 },
    hint: { fontFamily: fonts.medium, fontSize: 14, color: c.textMuted },
    note: {
      minHeight: 64,
      padding: 12,
      borderRadius: radii.md,
      borderWidth: 1,
      borderColor: c.border,
      color: c.text,
      fontFamily: fonts.regular,
      fontSize: 16,
      textAlignVertical: "top",
    },
    small: { fontFamily: fonts.regular, fontSize: 13, color: c.textMuted },
    thanks: { fontFamily: fonts.medium, fontSize: 15, color: c.text },
  });
