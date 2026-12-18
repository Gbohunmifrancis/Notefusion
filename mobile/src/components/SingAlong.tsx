/**
 * SingAlong — record a take of one voice and have it marked note by note.
 *
 * The chorister picks the voice, hears the starting note for a bar and a bar of
 * clicks, sings while the solfa scrolls past, and the server grades the take: every
 * note green (in tune), amber (close), red (wrong) or grey (not sung), with the
 * cents off, plus an overall score and a one-line verdict. The audio is not stored; the server records
 * the mark as part practice (XP, streak) and says what it earned.
 */

import React, { useEffect, useMemo, useRef, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { File, Paths } from "expo-file-system";
import {
  createAudioPlayer,
  RecordingPresets,
  requestRecordingPermissionsAsync,
  setAudioModeAsync,
  useAudioRecorder,
  type AudioPlayer,
} from "expo-audio";
import { PRACTICE_PROFILE } from "../lib/recordingPreset";

import { Button } from "./Button";
import { Touchable } from "./Touchable";
import { transcriptionsApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import type { GradeResult, NoteEvent, TranscriptionPart } from "../api/types";
import { fonts, radii, spacing, typography, type Palette } from "../design/theme";
import { useThemedStyles } from "../lib/theme";
import { leadInFor, noteDueAt, partSeconds, targetFor } from "../lib/take";
import { VOICES, type VoiceName } from "../lib/choir";
import { acknowledgeGrade } from "../lib/practiceReward";
import { toastPrizes } from "../lib/prizeToast";
import { GradeMarks } from "./GradeMarks";
import { ProblemNote } from "./ProblemNote";
import { MarkingBar } from "./practice/MarkingBar";
import { ProPriceTag } from "./result/ProTag";
import { useRecorderWatched } from "../lib/micLive";

interface Props {
  melody: readonly NoteEvent[];
  parts: Partial<Record<VoiceName, TranscriptionPart>> | null;
  tempoBpm: number;
  timeSignature: string;
  isPro: boolean;
  /** Pro's price for a free account's tag ("₦7,500 a month", `lib/price` `monthPrice`); null until the plans load. */
  proPrice?: string | null;
  /** Called when a free account taps in; the caller shows its upgrade dialog. */
  onRequirePro: () => void;
  /** The saved sheet this is, so the practice is recorded against it; absent for an unsaved result. */
  sheetId?: string;
}

type Phase = "idle" | "leadin" | "singing" | "grading" | "done";

/** A practice take: the voice at 32 kbps, a third of the upload for the same marks (lib/recordingPreset). */
const RECORDING = { ...RecordingPresets.HIGH_QUALITY, ...PRACTICE_PROFILE };
/** Recording continues this long after the last note, so a held ending is not cut. */
const TAIL_SEC = 1.0;

export function SingAlong({ melody, parts, tempoBpm, timeSignature, isPro, proPrice = null, onRequirePro, sheetId }: Props) {
  const styles = useThemedStyles(makeStyles);
  const recorder = useAudioRecorder(RECORDING);
  // Rewarded ads ask whether it records before they show (lib/micLive).
  useRecorderWatched(recorder);

  const voices = useMemo(
    () => VOICES.filter((v) => v === "soprano" || parts?.[v]?.notes.length),
    [parts],
  );
  const [voice, setVoice] = useState<VoiceName>("soprano");
  const notes = useMemo<readonly NoteEvent[]>(
    () => (voice === "soprano" ? melody : parts?.[voice]?.notes ?? melody),
    [voice, melody, parts],
  );

  const [phase, setPhase] = useState<Phase>("idle");
  /** From the tap until the microphone is listening: the button's spinner, and no second take meanwhile. */
  const [starting, setStarting] = useState(false);
  const [elapsed, setElapsed] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [grade, setGrade] = useState<GradeResult | null>(null);
  const leadIn = useRef(0);
  const player = useRef<AudioPlayer | null>(null);
  const leadFile = useRef<File | null>(null);
  const tick = useRef<ReturnType<typeof setInterval> | null>(null);
  const stopAt = useRef<ReturnType<typeof setTimeout> | null>(null);
  const startedAt = useRef(0);

  useEffect(() => () => cleanup(), []);

  function cleanup() {
    if (tick.current) clearInterval(tick.current);
    if (stopAt.current) clearTimeout(stopAt.current);
    tick.current = null;
    stopAt.current = null;
    try { player.current?.remove(); } catch { /* already released */ }
    player.current = null;
    // The count-in WAV is written fresh for every take; once its player is gone it has no use.
    try { if (leadFile.current?.exists) leadFile.current.delete(); } catch { /* already gone */ }
    leadFile.current = null;
  }

  async function start() {
    if (!isPro) { onRequirePro(); return; }
    if (notes.length === 0 || starting) return;
    setError(null);
    setGrade(null);
    setStarting(true);
    try {
      const perm = await requestRecordingPermissionsAsync();
      if (!perm.granted) { setError("Microphone permission is needed to record a take."); return; }
      await setAudioModeAsync({ allowsRecording: true, playsInSilentMode: true, shouldRouteThroughEarpiece: false });
      const lead = leadInFor(notes, tempoBpm, timeSignature);
      leadIn.current = lead.seconds;
      const file = new File(Paths.cache, `notefusion-leadin-${Date.now()}.wav`);
      file.write(lead.wavBase64, { encoding: "base64" });
      leadFile.current = file;
      await recorder.prepareToRecordAsync();
      recorder.record();
      startedAt.current = Date.now();
      player.current = createAudioPlayer({ uri: file.uri });
      player.current.play();
      setPhase("leadin");
      setElapsed(0);
      tick.current = setInterval(() => {
        const t = (Date.now() - startedAt.current) / 1000;
        setElapsed(t);
        if (t >= leadIn.current) setPhase((p) => (p === "leadin" ? "singing" : p));
      }, 100);
      const total = lead.seconds + partSeconds(notes, tempoBpm) + TAIL_SEC;
      stopAt.current = setTimeout(() => void finish(), total * 1000);
    } catch (e) {
      cleanup();
      setPhase("idle");
      if (__DEV__) console.warn("[sing-along] start failed", e);
      setError("Could not start recording. Please try again.");
    } finally {
      setStarting(false);
    }
  }

  async function finish() {
    cleanup();
    setPhase("grading");
    try {
      await recorder.stop();
      await setAudioModeAsync({ allowsRecording: false, playsInSilentMode: true });
      const uri = recorder.uri;
      if (!uri) throw new Error("The recording was lost.");
      const result = await transcriptionsApi.grade(uri, "take.m4a", targetFor(notes, tempoBpm, leadIn.current), {
        transcriptionId: sheetId,
        part: voice,
      });
      setGrade(result);
      setPhase("done");
      acknowledgeGrade(result);
      toastPrizes(result.reward?.prizes, isPro);
    } catch (e) {
      setPhase("idle");
      setError(toApiError(e).message);
    }
  }

  function cancel() {
    cleanup();
    void recorder.stop().catch(() => undefined);
    void setAudioModeAsync({ allowsRecording: false, playsInSilentMode: true });
    setPhase("idle");
  }

  const due = phase === "singing" ? noteDueAt(notes, tempoBpm, leadIn.current, elapsed) : -1;
  const countdown = Math.max(0, Math.ceil(leadIn.current - elapsed));

  return (
    <View style={styles.block}>
      <View style={styles.headerRow}>
        <Text style={styles.title} accessibilityRole="header">Sing it</Text>
        {!isPro ? <ProPriceTag price={proPrice} /> : null}
      </View>
      <Text style={styles.hint}>
        Pick your voice, hear the starting note and a count-in, then sing. Every note comes back marked: in tune, close, or off.
      </Text>

      {voices.length > 1 ? (
        <View style={styles.voiceRow}>
          {voices.map((v) => (
            <Touchable
              key={v}
              onPress={() => phase === "idle" || phase === "done" ? setVoice(v) : undefined}
              style={[styles.voiceChip, voice === v && styles.voiceChipOn]}
              radius={radii.pill}
              accessibilityState={{ selected: voice === v }}
              accessibilityLabel={`Sing the ${v === "soprano" ? "tune" : v}`}
            >
              <Text style={[styles.voiceChipText, voice === v && styles.voiceChipTextOn]}>{v === "soprano" ? "Tune" : v[0]!.toUpperCase() + v.slice(1)}</Text>
            </Touchable>
          ))}
        </View>
      ) : null}

      {phase === "idle" || phase === "done" ? (
        <Button
          label={phase === "done" ? "Sing it again" : "Record my take"}
          icon={isPro ? "mic" : "lock"}
          onPress={() => void start()}
          loading={starting}
          disabled={notes.length === 0}
        />
      ) : phase === "grading" ? (
        <>
          <Button label="Marking your take…" icon="waiting" loading />
          <MarkingBar />
        </>
      ) : (
        <View style={styles.live}>
          <Text style={styles.liveLabel}>{phase === "leadin" ? `Starting note… sing in ${countdown}` : "Sing!"}</Text>
          <Text style={styles.liveNote}>
            {due >= 0 ? `${notes[due]!.solfa}${notes[due]!.octaveMark}` : phase === "leadin" ? `${notes[0]?.solfa ?? ""}${notes[0]?.octaveMark ?? ""}` : "·"}
          </Text>
          <Button label="Stop" variant="secondary" icon="stop" onPress={cancel} />
        </View>
      )}

      {error ? <ProblemNote>{error}</ProblemNote> : null}

      {grade ? <GradeMarks grade={grade} notes={notes} /> : null}
    </View>
  );
}

/**
 * In the Result's panel card, as Transpose, Lyrics, SATB and Export are (board n-ux-low Q1g): its title at the panels'
 * 16, its sentence at their 15/22, the voices the Result's own 44 px chips in the selected look.
 */
const makeStyles = (c: Palette) =>
  StyleSheet.create({
    block: {
      marginTop: spacing.lg,
      padding: spacing.lg,
      gap: spacing.sm,
      backgroundColor: c.surface,
      borderRadius: radii.lg,
      borderWidth: 1,
      borderColor: c.border,
    },
    headerRow: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    title: { ...typography.heading, color: c.text, fontSize: 16, flex: 1 },
    hint: { fontFamily: fonts.regular, color: c.textMuted, fontSize: 15, lineHeight: 22 },
    voiceRow: { flexDirection: "row", gap: spacing.sm, flexWrap: "wrap" },
    voiceChip: {
      minHeight: 44,
      justifyContent: "center",
      paddingVertical: spacing.sm,
      paddingHorizontal: 14,
      borderRadius: radii.pill,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    voiceChipOn: { backgroundColor: c.selectedWash, borderColor: c.accent },
    voiceChipText: { fontFamily: fonts.medium, fontSize: 13, color: c.textMuted },
    voiceChipTextOn: { fontFamily: fonts.semibold, color: c.link },
    live: { alignItems: "center", gap: spacing.sm, paddingVertical: spacing.sm },
    liveLabel: { ...typography.label, color: c.textMuted },
    liveNote: { ...typography.hero, color: c.accent },
  });
