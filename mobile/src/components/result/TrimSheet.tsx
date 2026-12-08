/**
 * Pro's Trim on the phone: the recording behind this sheet, its clean part picked with two handles (`RangePicker`: whole
 * seconds, at least five; the phone draws no waveform, as the song picker draws none), played from the start of the
 * part to its end, and sent again with only that part read ("Transcribe this part"). The new job is followed here as
 * the Record screen follows one (`useJobPolling`, its own Idempotency-Key) and its result opens when it is done; left
 * early, the server finishes it, files it and pushes as for any job.
 *
 * The recording is the one the phone kept for 24 hours after its job was done (`lib/trimStore`); when it is gone the
 * sheet says so and offers to record or upload again. A free account sees the Pro lock. The rules and words are
 * `lib/trimWindow` (the web's `assets/trim-window.js`, the same tests).
 *
 * Mounted once by the Result screen; anything on it opens it with `openTrim({ jobId })` (the More menu, the weak-result
 * card's `onTrim`).
 */

import React, { useEffect, useRef, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { createAudioPlayer, type AudioPlayer } from "expo-audio";
import { useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";

import { Button } from "../Button";
import { ProblemNote } from "../ProblemNote";
import { RangePicker } from "../RangePicker";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "../Sheet";
import { fonts, nightFonts, spacing, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import { useSubscription } from "../../lib/subscription";
import { useJobPolling } from "../../lib/useJobPolling";
import { followStatus } from "../../lib/playerStatus";
import { aliasTrimTake, trimTakeFor, type TrimTake } from "../../lib/trimStore";
import { availability, isWhole, label, MAX_SECONDS, problem, sendKey, type TrimWin } from "../../lib/trimWindow";
import { defaultRange } from "../../lib/clipRange";
import { logAnalyticsEvent } from "../../lib/analytics";
import type { RootStackParams } from "../../navigation/types";

/** What Trim is opened on: the sheet's job, and whether it came from a link (which has its section picker instead). */
export interface TrimJob {
  jobId?: string | null;
  fromLink?: boolean;
  source?: unknown;
  /**
   * Pay per song: the take a free account unlocked with a credit, which gets one Trim (`access.trimAvailable`): sent as
   * `trimOfJobId`, so the Pro lock is not shown for it. The server decides.
   */
  trimOfJobId?: string | null;
}

let opener: ((job: TrimJob) => void) | null = null;

/** Opens Trim on the Result screen showing (its `TrimSheet`). False when none is mounted. */
export function openTrim(job: TrimJob): boolean {
  if (!opener) return false;
  opener(job);
  return true;
}

type Nav = NativeStackNavigationProp<RootStackParams>;

export function TrimSheet() {
  const styles = useThemedStyles(makeStyles);
  const nav = useNavigation<Nav>();
  const { isPro, known } = useSubscription();
  const [job, setJob] = useState<TrimJob | null>(null);
  const [take, setTake] = useState<TrimTake | null>(null);
  const [duration, setDuration] = useState(0);
  const [win, setWin] = useState<TrimWin | null>(null);
  const [playing, setPlaying] = useState(false);
  const [why, setWhy] = useState<string | null>(null);
  const player = useRef<AudioPlayer | null>(null);
  const winRef = useRef<TrimWin | null>(null);
  winRef.current = win;
  const { state, start, reset } = useJobPolling();
  const sending = state.status !== "idle" && state.status !== "done" && state.status !== "failed";

  useEffect(() => {
    opener = (j) => {
      reset();
      setWhy(null);
      setJob(j);
      setTake(trimTakeFor(j.jobId));
      setDuration(0);
      setWin(null);
    };
    return () => {
      opener = null;
    };
  }, [reset]);

  const visible = !!job;
  const close = () => {
    stopPlayer();
    setJob(null);
  };

  // The kept recording, loaded for its length and the play-the-part button; released when the sheet goes.
  useEffect(() => {
    if (!visible || !take || (known && !isPro && !job?.trimOfJobId)) return;
    const p = createAudioPlayer({ uri: take.fileUri }, { updateInterval: 100 });
    player.current = p;
    let measured = false;
    const stop = followStatus(p, (s) => {
      if (!measured && s.duration > 0) {
        measured = true;
        const r = defaultRange(s.duration, MAX_SECONDS);
        setDuration(s.duration);
        setWin({ start: r.start, end: r.end });
      }
      const w = winRef.current;
      if (s.playing && w && s.currentTime >= w.end) {
        p.pause();
        setPlaying(false);
      } else if (!s.playing) setPlaying(false);
    });
    return () => {
      stop();
      p.remove();
      player.current = null;
    };
  }, [visible, take, known, isPro, job?.trimOfJobId]);

  function stopPlayer() {
    player.current?.pause();
    setPlaying(false);
  }

  async function playPart() {
    const p = player.current;
    if (!p || !win) return;
    if (playing) {
      stopPlayer();
      return;
    }
    await p.seekTo(win.start);
    p.play();
    setPlaying(true);
    void logAnalyticsEvent("trim_play");
  }

  async function send() {
    if (!take || !win || !job) return;
    const bad = problem(win, duration);
    if (bad) {
      setWhy(bad);
      return;
    }
    stopPlayer();
    setWhy(null);
    void logAnalyticsEvent("trim_send", { seconds: Math.round(win.end - win.start) });
    const trimOf = !isPro && job.trimOfJobId ? { trimOfJobId: job.trimOfJobId } : {};
    await start(take.fileUri, take.fileName, { ...take.opts, startSeconds: win.start, endSeconds: win.end, ...trimOf }, sendKey(job.jobId, win));
  }

  // The part's own job: opened when it is done (and its recording kept with it, so it can be trimmed again).
  useEffect(() => {
    if (!job) return;
    if (state.status === "done" && state.result && state.jobId) {
      if (take) aliasTrimTake(state.jobId, take);
      const params = {
        result: state.result,
        sourceJobId: state.jobId,
        fresh: true,
        savedId: state.savedId ?? undefined,
        title: state.savedTitle ?? undefined,
        proFeatures: state.proFeatures ?? undefined,
        access: state.access ?? undefined,
      };
      setJob(null);
      reset();
      nav.push("Result", params);
    } else if (state.status === "failed") {
      if (state.errorCode === "PRO_REQUIRED_TRIM") {
        setJob(null);
        reset();
        nav.navigate("Upgrade");
        return;
      }
      setWhy(state.error || "That part didn't transcribe. Try again, or pick a little more of the recording.");
    }
  }, [state.status, state.result, state.jobId]);

  const again = (pick: boolean) => {
    close();
    void logAnalyticsEvent("trim_again", { pick });
    nav.navigate("Tabs", { screen: "Record", params: pick ? { autoPickAudio: true } : undefined });
  };

  const body = () => {
    if (!job) return null;
    if (known && !isPro && !job.trimOfJobId) {
      return (
        <>
          <SheetTitle>Trim the recording to the clean part with Pro</SheetTitle>
          <SheetMessage>
            Pick where the good part starts and ends, and just that part is transcribed again. No coughs, no count-in, no need
            to sing it twice.
          </SheetMessage>
          <SheetActions style={styles.actions}>
            <Button label="Not now" variant="text" onPress={close} />
            <Button
              label="See Pro"
              icon="pro"
              onPress={() => {
                void logAnalyticsEvent("trim_pro_lock");
                close();
                nav.navigate("Upgrade");
              }}
            />
          </SheetActions>
        </>
      );
    }
    if (availability({ fromLink: job.fromLink, source: job.source }) === "link") {
      return (
        <>
          <SheetTitle>Trim the recording</SheetTitle>
          <SheetMessage>A song from a link has its own picker: paste the link again and choose the part to transcribe.</SheetMessage>
          <SheetActions style={styles.actions}>
            <Button label="OK" onPress={close} />
          </SheetActions>
        </>
      );
    }
    if (!take) {
      return (
        <>
          <SheetTitle>Trim the recording</SheetTitle>
          <SheetMessage>
            This recording isn’t on this phone any more, so it can’t be trimmed. The phone keeps a recording for a day after
            it’s transcribed. Record it again, or upload the file, and pick the clean part once it’s transcribed.
          </SheetMessage>
          <SheetActions style={styles.actions}>
            <Button label="Upload a file" variant="secondary" onPress={() => again(true)} />
            <Button label="Record again" icon="mic" onPress={() => again(false)} />
          </SheetActions>
        </>
      );
    }
    return (
      <>
        <SheetTitle>Trim the recording</SheetTitle>
        <SheetMessage>Drag the two handles to the clean part, play it to check, then transcribe just that part.</SheetMessage>
        {win && duration > 0 ? (
          <>
            <Text style={styles.label} accessibilityLiveRegion="polite">
              {label(win) + (isWhole(win, duration) ? " · all of it" : "")}
            </Text>
            <RangePicker
              duration={duration}
              maxSeconds={MAX_SECONDS}
              value={win}
              disabled={sending}
              onChange={(next) => {
                stopPlayer();
                setWhy(null);
                setWin(next);
              }}
            />
          </>
        ) : (
          <Text style={styles.loading}>Reading your recording…</Text>
        )}
        {why ? <ProblemNote style={styles.why}>{why}</ProblemNote> : null}
        {sending ? (
          <Text style={styles.loading} accessibilityLiveRegion="polite">
            {state.stage === "uploading" ? "Sending the part…" : `Transcribing the part… ${Math.round((state.progress || 0) * 100)}%`}
          </Text>
        ) : null}
        <SheetActions style={styles.actions}>
          <Button
            label={playing ? "Stop" : "Play the part"}
            icon={playing ? "stop" : "play"}
            variant="secondary"
            disabled={!win || sending}
            onPress={() => void playPart()}
          />
          <Button
            label="Transcribe this part"
            icon="trim"
            loading={sending}
            disabled={!win || isWhole(win, duration) || !!problem(win, duration) || sending}
            onPress={() => void send()}
          />
        </SheetActions>
        <Text style={styles.note}>
          {take.opts.separate
            ? "A new sheet of just this part. A song uses one of your song credits; this sheet stays in your library."
            : "A new sheet of just this part; this sheet stays in your library."}
        </Text>
      </>
    );
  };

  return (
    <Sheet visible={visible} onClose={sending ? undefined : close}>
      {body()}
    </Sheet>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    actions: { marginTop: spacing.lg },
    label: { marginTop: spacing.sm, textAlign: "center", fontFamily: nightFonts.mono, fontSize: 16, color: c.text },
    loading: { marginTop: spacing.md, textAlign: "center", fontFamily: fonts.medium, fontSize: 14, color: c.textMuted },
    why: { marginTop: spacing.md },
    note: { marginTop: spacing.md, fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted },
  });
