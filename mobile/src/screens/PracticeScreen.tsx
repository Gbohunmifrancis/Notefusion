/**
 * PracticeScreen — the daily habit: the practice path's next free solfa drill (hear it, a count-in, sing it, marked
 * note by note, then on to the next — grades, units and milestones on the way), the streak, XP toward the next sol-fa
 * level, the weekly goal, the last seven days and the badges.
 *
 * Every number here is the server's (`GET /api/practice/progress`), read off the takes it has marked; the
 * phone never reports a score. A marked take comes back with what it earned, which is celebrated with one
 * line and a tap — and without motion when the system asks for reduced motion.
 *
 * Two tracks, chosen by style (never by age) on the first visit and changeable any time (`lib/practiceTrack`):
 * Playful — stars and a friendly word instead of the number, a practice buddy, stickers, a confetti burst; and
 * Focused — the exact score and cents, the take's overall tuning, "Replay my take", and less fuss. The server picks
 * each track's drills; XP, levels, streaks and badges are the same on both.
 *
 * One hero, three-drill lessons and the prize track (docs/superpowers/specs/2026-12-18-practice-rewards-and-flow-design.md):
 * a top bar of streak, hearts, XP and grade (`PracticeTopBar`; it opens "Your progress", `PracticeProgress`); the hero
 * (`HeroCard`: today's one thing in words, the drill as a hymn-book line, "Start lesson ▶"), the reward track
 * (`PrizeTrack`: 7 · 14 · 30 · 60 days); then the season's card, the day's quests, the choir's league, the arcade and the
 * modes, each a folded row (`FoldedRow`) that opens in place. A lesson is three drills of the path in a row
 * (lib/practiceLesson): Start lesson plays the drill's tune, the count-in, then listens; once the marks land the result
 * bar rises (`LessonBar`), and Continue starts the next drill's take at once. After the third (or when a free singer's
 * hearts run out) the summary (`LessonSummary`: XP, the streak, the track moving, each prize unwrapped) takes the hero's
 * place, and only on leaving it may the break's ad be offered; never between a lesson's drills. One Doh on screen:
 * Playful's beside the hero's heading.
 *
 * A tab (board a-core/04), reached from the tab bar, Home's streak chip and every practice reminder. A tab stays
 * mounted, so leaving it mid-take stops the take, as leaving the old pushed screen did.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { AccessibilityInfo, Animated, BackHandler, Linking, Platform, RefreshControl, StyleSheet, Text, View, type ScrollView } from "react-native";
import { Icon } from "../components/Icon";
import { useFocusEffect, useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { useReducedMotion } from "react-native-reanimated";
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

import { Screen } from "../components/Screen";
import { Button } from "../components/Button";
import { Card } from "../components/Card";
import { Skeleton } from "../components/Skeleton";
import { Touchable } from "../components/Touchable";
import { TabHeader } from "../components/TabHeader";
import { GradeMarks } from "../components/GradeMarks";
import { TrackPicker } from "../components/practice/TrackPicker";
import { DohTip } from "../components/practice/DohTip";
import { StarGrade } from "../components/practice/StarGrade";
import { Confetti } from "../components/practice/Confetti";
import { Moments, type MomentBatch } from "../components/practice/Moments";
import { Art } from "../components/practice/Art";
import type { ArtName } from "../components/practice/art/svgs";
import { choirApi, practiceApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import type { AxiosError } from "axios";
import { classifySendFailure } from "../lib/sendQueue";
import type { ChoirLeague, Drill, GradeResult, PracticePrize, PracticeProgress, PracticeSeason, PracticeTrack } from "../api/types";
import { fonts, nightFonts, radii, spacing, typography, type Palette } from "../design/theme";
import { useColors, useThemedStyles } from "../lib/theme";
import { leadInFor, noteDueAt, partSeconds } from "../lib/take";
import { synthesizeMelodyWavBase64 } from "../lib/synth";
import { logAnalyticsEvent } from "../lib/analytics";
import { acknowledgeGrade } from "../lib/practiceReward";
import { rememberStreak } from "../lib/practiceReminder";
import {
  allowanceLine,
  canTakeMarked,
  streakSnapshot,
} from "../lib/practiceProgress";
import {
  celebrationFor,
  gradeAnnouncement,
  mascotLine,
  mascotMood,
  playfulRewardLine,
  rewardArt,
  starsFor,
  trackTitle,
  tuningLine,
} from "../lib/practiceTrack";
import { LiveDoh } from "../components/practice/LiveDoh";
import { ProblemNote } from "../components/ProblemNote";
import { onlySettingsCanGrant } from "../lib/micPermission";
import { CostumedArt } from "../components/season/Costume";
import { useSeason } from "../lib/seasonStore";
import { activeSeason, costumeOf, seasonCard, seasonOf, seasonTint, seasonWords, type Costume } from "../lib/season";
import { ModeList } from "../components/practice/ModeList";
import { ChoirLeagueCard } from "../components/practice/ChoirLeagueCard";
import { GameTiles } from "../components/practice/GameTiles";
import { PracticeTopBar } from "../components/practice/PracticeTopBar";
import { OutOfHearts } from "../components/practice/OutOfHearts";
import { useBreakAd, type BreakTake } from "../lib/useBreakAd";
import { marksMayStart, recordTake, refreshHearts, setHearts, useHearts } from "../lib/practiceHearts";
import { QuestsCard } from "../components/practice/QuestsCard";
import { HeroCard } from "../components/practice/HeroCard";
import { LessonBar } from "../components/practice/LessonBar";
import { LessonSummary } from "../components/practice/LessonSummary";
import { PrizeTrack } from "../components/practice/PrizeTrack";
import { FoldedRow } from "../components/practice/FoldedRow";
import { heroLine, lessonAfter, refusedForGood } from "../lib/practiceLesson";
import { useSubscription } from "../lib/subscription";
import { Object3d } from "../components/practice/Object3d";
import { chestJustOpened, type ArcadeKept } from "../lib/practiceArcade";
import { recallAllArcade } from "../lib/arcadeStore";
import type { PracticeGameId } from "../api/types";
import { MarkingBar } from "../components/practice/MarkingBar";
import { MARK_STEP_MS } from "../components/practice/useMarkReveal";
import { hubModes } from "../lib/practiceModes";
import { questsDone } from "../lib/practiceLook";
import { momentsFor, type MomentPiece } from "../lib/practiceMoments";
import type { RootStackParams } from "../navigation/types";
import { useRecorderWatched } from "../lib/micLive";

/** `tune`: the drill played once before its count-in, what the singer matches. */
type Phase = "idle" | "tune" | "leadin" | "singing" | "grading";

/** The lesson running: its drills marked so far, what they earned, and the last take (for the summary's break). */
interface Lesson {
  done: number;
  xp: number;
  scores: number[];
  prizes: PracticePrize[];
  /** A take's prize is held back until the email is verified. */
  waiting: boolean;
  /** The streak when the lesson began, where the summary's track starts moving from. */
  fromStreak: number;
  lastTake: BreakTake | null;
}

/** The folded rows under the reward track. */
type Fold = "season" | "quests" | "league" | "arcade" | "modes";

/** A practice take: the voice at 32 kbps, a third of the upload for the same marks (lib/recordingPreset). */
const RECORDING = { ...RecordingPresets.HIGH_QUALITY, ...PRACTICE_PROFILE };
/** Recording runs on this long after the last note, so a held ending is not cut (the server keeps four). */
const TAIL_SEC = 1;
const TOAST_MS = 3200;
const MIC_REFUSED = "Microphone permission is needed to sing the drill.";
/** A take still not marked after this long: "Still marking — slow connection". */
const SLOW_MARK_MS = 8000;
const MARKING_LINE = { upload: "Listening back…", check: "Checking each note…", slow: "Still marking — slow connection" } as const;
/** The quiet between the drill's tune and its count-in. */
const TUNE_GAP_SEC = 0.4;
/** The next drill could not be read after a take (the lesson's bar says it, with Retry). */
const NEXT_FAILED = "Couldn't get your next drill. Check your connection, then try again.";

export function PracticeScreen() {
  const colors = useColors();
  const nav = useNavigation<NativeStackNavigationProp<RootStackParams>>();
  const insets = useSafeAreaInsets();
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const recorder = useAudioRecorder(RECORDING);
  // Rewarded ads ask whether it records before they show (lib/micLive).
  useRecorderWatched(recorder);

  const [progress, setProgress] = useState<PracticeProgress | null>(null);
  // The hearts every practice screen reads (lib/practiceHearts): kept from each progress read and each marked take.
  useEffect(() => { setHearts(progress?.hearts); }, [progress]);
  const storedHearts = useHearts();
  // The reward moments a marked take earned (components/practice/Moments), and the one on screen now.
  const [moments, setMoments] = useState<MomentBatch | null>(null);
  const [momentPiece, setMomentPiece] = useState<MomentPiece | null>(null);
  const [drill, setDrill] = useState<Drill | null>(null);
  /** The path's drill after a marked take, fetched with the fresh progress: what "Continue" opens. */
  const [next, setNext] = useState<Drill | null>(null);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [offline, setOffline] = useState(false);

  const [phase, setPhase] = useState<Phase>("idle");
  const [elapsed, setElapsed] = useState(0);
  const [error, setError] = useState<string | null>(null);
  /** The microphone was refused for good: only the phone's settings can turn it on now. */
  const [micBlocked, setMicBlocked] = useState(false);
  const [grade, setGrade] = useState<GradeResult | null>(null);
  const breakAd = useBreakAd(setProgress);
  /** The lesson running, or null. */
  const [lesson, setLesson] = useState<Lesson | null>(null);
  /** The lesson as last drawn, for a take's answer that lands after the render that started it. */
  const lessonRef = useRef<Lesson | null>(null);
  lessonRef.current = lesson;
  /** The lesson's summary in the hero's place: after its drills, or early when the hearts ran out. */
  const [summary, setSummary] = useState<"summary" | "outOfHearts" | null>(null);
  /** A summary has been shown this session (until another lesson starts): the hero says "Lesson done". */
  const [lessonDone, setLessonDone] = useState(false);
  /** The next drill could not be read after the last take. */
  const [nextFailed, setNextFailed] = useState(false);
  /** The last take was turned down for good (lib/practiceLesson `refusedForGood`): the bar ends the lesson, no Retry. */
  const [refused, setRefused] = useState(false);
  const { isPro } = useSubscription();
  /** Which folded rows are open (all closed at first). */
  const [folds, setFolds] = useState<Partial<Record<Fold, boolean>>>({});
  /** The result bar's height, so the toast and the page's end sit above it. */
  const [barH, setBarH] = useState(0);
  /** While a take is marked (board s-practice-fun/s2): sending it, the server checking it, or a slow connection's wait. */
  const [marking, setMarking] = useState<"upload" | "check" | "slow">("upload");

  const [picking, setPicking] = useState(false);
  const [savingTrack, setSavingTrack] = useState<PracticeTrack | null>(null);
  const [trackError, setTrackError] = useState<string | null>(null);
  const [burst, setBurst] = useState(0);
  const [takeUri, setTakeUri] = useState<string | null>(null);
  /** A take sung but not marked (no connection, or our fault): kept, so "Send it again" marks it without singing again. */
  const [unsent, setUnsent] = useState<{ uri: string; drill: Drill; leadIn: number } | null>(null);

  /** The reward line, with the level's emblem or the badge's sticker beside it when it is one. */
  const [toast, setToast] = useState<{ line: string; art: ArtName | null } | null>(null);
  /** When the latest take's marks have landed (ms since the epoch): the stats, the unit card and the chest move then. */
  const [landsAt, setLandsAt] = useState(0);
  const toastAnim = useRef(new Animated.Value(0)).current;
  const toastTimer = useRef<ReturnType<typeof setTimeout> | null>(null);

  const leadIn = useRef(0);
  const player = useRef<AudioPlayer | null>(null);
  const audioFile = useRef<File | null>(null);
  const tick = useRef<ReturnType<typeof setInterval> | null>(null);
  /** Ends the wait for the drill's tune: true once heard, false when the take is stopped first. */
  const tuneWait = useRef<((heard: boolean) => void) | null>(null);
  const stopAt = useRef<ReturnType<typeof setTimeout> | null>(null);
  const startedAt = useRef(0);
  const live = useRef(true);
  /** Closed before `sing`'s first await: a second tap during the permission prompt would start a second take. */
  const startingRef = useRef(false);
  /** Which button is getting a take (or the next drill) ready: it shows a spinner until the mic is listening. */
  const [starting, setStarting] = useState<"main" | "again" | null>(null);

  // The drill on screen, read by `load`: a visit that brings a different drill clears the last one's marks.
  const drillRef = useRef<Drill | null>(null);
  const [league, setLeague] = useState<ChoirLeague | null>(null);
  drillRef.current = drill;
  // The progress on screen, read by `load`: a visit after a game or a mode that did the day's last quest says the chest.
  const progressRef = useRef<PracticeProgress | null>(null);
  progressRef.current = progress;
  /** Each quick game's level kept on this phone (the arcade's tiles). */
  const [arcade, setArcade] = useState<Partial<Record<PracticeGameId, ArcadeKept>> | null>(null);
  const scrollRef = useRef<ScrollView | null>(null);
  /** Where the arcade's row sits in the scroll, for "Play the Arcade". */
  const arcadeY = useRef<number | null>(null);

  const load = useCallback(async () => {
    try {
      // The choir's league beside them: none (outside a choir, a lapsed plan, a failed read) is simply no card.
      const [p, d, l] = await Promise.all([practiceApi.progress(), practiceApi.nextDrill(), choirApi.league().catch(() => null)]);
      if (!live.current) return;
      void recallAllArcade(p.track).then((kept) => { if (live.current) setArcade(kept); });
      sayChestRef.current(progressRef.current, p);
      setProgress(p);
      setLeague(l);
      if (drillRef.current?.id !== d.id) {
        setGrade(null);
        setNext(null);
        setNextFailed(false);
        setTakeUri(null);
      }
      setDrill(d);
      setLoadError(null);
      void rememberStreak(streakSnapshot(p));
    } catch (e) {
      if (!live.current) return;
      const err = toApiError(e);
      setLoadError(err.message);
      setOffline(err.code.startsWith("NETWORK_"));
    } finally {
      if (live.current) setLoading(false);
    }
  }, []);

  // Read on every visit; leaving the tab (or the app's back to another tab) mid-take stops the take and any playback.
  const phaseRef = useRef<Phase>("idle");
  phaseRef.current = phase;
  useFocusEffect(
    useCallback(() => {
      void load();
      return () => {
        if (phaseRef.current === "tune" || phaseRef.current === "leadin" || phaseRef.current === "singing") stop();
        else if (phaseRef.current === "idle") cleanup();
      };
      // `stop` and `cleanup` only touch refs and setters.
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [load]),
  );

  useEffect(
    () => () => {
      live.current = false;
      cleanup();
      if (toastTimer.current) clearTimeout(toastTimer.current);
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  );

  function cleanup() {
    if (tick.current) clearInterval(tick.current);
    if (stopAt.current) clearTimeout(stopAt.current);
    tick.current = null;
    stopAt.current = null;
    tuneWait.current?.(false);
    tuneWait.current = null;
    try { player.current?.remove(); } catch { /* already released */ }
    player.current = null;
    try { if (audioFile.current?.exists) audioFile.current.delete(); } catch { /* already gone */ }
    audioFile.current = null;
  }

  /** The take (or game) that did the day's last quest opens its chest: said once, with a burst. */
  function sayChest(before: PracticeProgress | null, after: PracticeProgress) {
    if (!before || !after.quests || !chestJustOpened(before.quests, after.quests)) return;
    showToast(`Chest opened! +${after.quests.chestXp} XP`);
    setBurst((b) => b + 1);
    void logAnalyticsEvent("practice_quest_chest", {});
  }

  // `load` keeps its first render's closures: it says the chest through this, the latest.
  const sayChestRef = useRef(sayChest);
  sayChestRef.current = sayChest;

  /** Scrolls the hub to a card (its place from its layout), a little above it. */
  function scrollToY(y: number | null) {
    if (y == null) return;
    scrollRef.current?.scrollTo({ y: Math.max(0, y - spacing.md), animated: !reduceMotion });
  }

  function showToast(line: string, art: ArtName | null = null) {
    setToast({ line, art });
    if (toastTimer.current) clearTimeout(toastTimer.current);
    toastAnim.setValue(reduceMotion ? 1 : 0);
    if (!reduceMotion) {
      Animated.timing(toastAnim, { toValue: 1, duration: 220, useNativeDriver: true }).start();
    }
    toastTimer.current = setTimeout(() => setToast(null), TOAST_MS);
  }

  /**
   * Saves the track, then loads the drill it offers (each track keeps its own place on the path). The picker closes at
   * once, with the drill card's stand-in until the track's drill is here; a refusal puts both back and reopens it.
   */
  async function chooseTrack(next: PracticeTrack) {
    if (phase !== "idle") return;
    const before = { progress, drill };
    setSavingTrack(next);
    setTrackError(null);
    setPicking(false);
    setProgress((p) => (p ? { ...p, track: next } : p));
    setNext(null);
    setNextFailed(false);
    setGrade(null);
    setTakeUri(null);
    setLesson(null);
    setSummary(null);
    let saved: PracticeProgress | null = null;
    try {
      saved = await practiceApi.setTrack(next);
      const d = await practiceApi.nextDrill();
      if (!live.current) return;
      setProgress(saved);
      setDrill(d);
      void logAnalyticsEvent("practice_track_chosen", { track: next });
    } catch (e) {
      if (!live.current) return;
      if (saved) {
        // The track is saved, only its drill did not come: "No drill yet" offers to try again.
        setProgress(saved);
        setDrill(null);
        return;
      }
      setProgress(before.progress);
      setDrill(before.drill);
      setPicking(true);
      setTrackError(toApiError(e).message);
    } finally {
      if (live.current) setSavingTrack(null);
    }
  }

  /** Focused: plays the singer's own take back, from the recording just marked. */
  function replay() {
    if (!takeUri || phase !== "idle") return;
    cleanup();
    try {
      void setAudioModeAsync({ allowsRecording: false, playsInSilentMode: true });
      player.current = createAudioPlayer({ uri: takeUri });
      player.current.play();
    } catch (e) {
      if (__DEV__) console.warn("[practice] replay failed", e);
      setError("Could not play your take back.");
    }
  }

  /**
   * A take of the drill (`opts.drill`, else the one on screen): with `tune`, the drill is played once first, what the
   * singer matches, then the count-in and the listening, as a lesson's Start and Continue do.
   */
  async function sing(from: "main" | "again" = "main", opts: { drill?: Drill; tune?: boolean } = {}) {
    const drill = opts.drill ?? drillRef.current;
    if (!drill || phase !== "idle" || startingRef.current) return;
    // At zero hearts (or under a practice ad) the microphone stays shut; the out-of-hearts card stands in the card.
    if (!marksMayStart()) return;
    startingRef.current = true;
    setStarting(from);
    cleanup();
    setError(null);
    setRefused(false);
    setGrade(null);
    setTakeUri(null);
    setUnsent(null);
    try {
      const perm = await requestRecordingPermissionsAsync();
      if (!perm.granted) {
        setError(MIC_REFUSED);
        setMicBlocked(onlySettingsCanGrant(perm));
        return;
      }
      if (opts.tune) {
        await setAudioModeAsync({ allowsRecording: false, playsInSilentMode: true });
        const tune = new File(Paths.cache, `notefusion-drill-${Date.now()}.wav`);
        tune.write(synthesizeMelodyWavBase64(drill.notes, drill.tempoBpm), { encoding: "base64" });
        audioFile.current = tune;
        player.current = createAudioPlayer({ uri: tune.uri });
        player.current.play();
        setPhase("tune");
        void logAnalyticsEvent("drill_tune_played", { drill: drill.id });
        const heard = await new Promise<boolean>((resolve) => {
          tuneWait.current = resolve;
          stopAt.current = setTimeout(() => resolve(true), (partSeconds(drill.notes, drill.tempoBpm) + TUNE_GAP_SEC) * 1000);
        });
        tuneWait.current = null;
        if (!heard || !live.current) return;
        cleanup();
      }
      await setAudioModeAsync({ allowsRecording: true, playsInSilentMode: true, shouldRouteThroughEarpiece: false });
      const lead = leadInFor(drill.notes, drill.tempoBpm, drill.timeSignature);
      leadIn.current = lead.seconds;
      const file = new File(Paths.cache, `notefusion-leadin-${Date.now()}.wav`);
      file.write(lead.wavBase64, { encoding: "base64" });
      audioFile.current = file;
      await recorder.prepareToRecordAsync();
      recorder.record();
      startedAt.current = Date.now();
      player.current = createAudioPlayer({ uri: file.uri });
      player.current.play();
      setPhase("leadin");
      setElapsed(0);
      void logAnalyticsEvent("drill_started", { drill: drill.id, level: drill.level });
      tick.current = setInterval(() => {
        const t = (Date.now() - startedAt.current) / 1000;
        setElapsed(t);
        if (t >= leadIn.current) setPhase((p) => (p === "leadin" ? "singing" : p));
      }, 100);
      const total = Math.min(drill.maxTakeSeconds, lead.seconds + partSeconds(drill.notes, drill.tempoBpm) + TAIL_SEC);
      stopAt.current = setTimeout(() => void finish(drill), total * 1000);
    } catch (e) {
      cleanup();
      setPhase("idle");
      if (__DEV__) console.warn("[practice] start failed", e);
      setError("Could not start recording. Please try again.");
    } finally {
      startingRef.current = false;
      if (live.current) setStarting(null);
    }
  }

  async function finish(sung: Drill) {
    cleanup();
    setPhase("grading");
    let uri: string | null = null;
    try {
      await recorder.stop();
      await setAudioModeAsync({ allowsRecording: false, playsInSilentMode: true });
      uri = recorder.uri;
      if (!uri) throw new Error("The recording was lost.");
    } catch (e) {
      if (!live.current) return;
      setPhase("idle");
      setError(toApiError(e).message);
      return;
    }
    await mark(sung, uri, leadIn.current);
  }

  /** "Send it again": the kept take, marked as if it had just been sung. */
  function sendAgain() {
    if (!unsent || phase !== "idle") return;
    setError(null);
    void mark(unsent.drill, unsent.uri, unsent.leadIn);
  }

  /**
   * Sends a take to be marked and shows what it earned. A take that could not be marked for want of a connection,
   * or by our fault, is kept to send again; one the server turned down is not (sending it again would be too).
   */
  async function mark(sung: Drill, uri: string, lead: number) {
    const before = progress;
    setPhase("grading");
    setUnsent(null);
    setMarking("upload");
    // Past this the take is still on its way or being marked: the line says the connection is slow, not that it broke.
    const slow = setTimeout(() => { if (live.current) setMarking("slow"); }, SLOW_MARK_MS);
    try {
      const result = await practiceApi.gradeDrill(uri, sung.id, lead, () => {
        if (live.current) setMarking((m) => (m === "upload" ? "check" : m));
      });
      clearTimeout(slow);
      if (!live.current) return;
      recordTake(result.sessionId, result.hearts);
      setGrade(result);
      setLesson((l) =>
        l
          ? {
              ...l,
              done: l.done + 1,
              xp: l.xp + (result.reward?.xpGained ?? 0),
              scores: [...l.scores, result.score],
              prizes: [...l.prizes, ...(result.reward?.prizes ?? [])],
              waiting: l.waiting || !!result.reward?.prizeWaiting,
              lastTake: {
                score: result.score,
                sessionId: result.sessionId,
                doubleXp: result.doubleXp,
                hearts: result.hearts,
                totalXp: result.reward?.xp ?? null,
              },
            }
          : l,
      );
      setTakeUri(uri);
      setPhase("idle");
      void logAnalyticsEvent("drill_completed", { drill: sung.id, score: result.score, xp: result.reward?.xpGained ?? 0 });
      const moment = acknowledgeGrade(result);
      const how = celebrationFor(sung.track, result.score, result.reward, !!result.milestone);
      // The confetti and the reward line wait for the marks to land and the score to count up (board s-practice-fun/s2).
      const landed = reduceMotion ? 0 : result.notes.length * MARK_STEP_MS + 700;
      setLandsAt(Date.now() + landed);
      // Each line once: a milestone is said by its card, and what the take earned by the toast, or else under the marks.
      const earned = sung.track === "playful" ? playfulRewardLine(result.reward) : moment?.line ?? null;
      const toasted = how !== "quiet" && !result.milestone && !!earned;
      setTimeout(() => {
        if (!live.current) return;
        if (how === "burst") setBurst((b) => b + 1);
        if (toasted && earned) showToast(earned, rewardArt(result.reward));
        const earnedMoments = momentsFor(sung.track, before, result);
        if (earnedMoments.length && !reduceMotion) {
          setMoments({ id: Date.now(), moments: earnedMoments });
          earnedMoments.forEach((m) => void logAnalyticsEvent("practice_moment", { piece: m.piece }));
        }
      }, landed);
      const line = result.milestone?.title ?? earned;
      // Android's live regions already read the toast and the milestone; iOS hears the line here.
      AccessibilityInfo.announceForAccessibility(
        gradeAnnouncement(sung.track === "playful", result, Platform.OS === "ios" ? line : null),
      );
      const [fresh, upcoming] = await Promise.all([
        practiceApi.progress().catch(() => null),
        practiceApi.nextDrill().catch(() => null),
      ]);
      if (!live.current) return;
      if (fresh) {
        // After the take's own reward has had its moment: the chest is its own line.
        setTimeout(() => { if (live.current) sayChest(before, fresh); }, landed + TOAST_MS);
        setProgress(fresh);
        setDrill((d) => (d ? { ...d, allowance: fresh.drills } : d));
      }
      // Kept when it came, so Continue goes on even if the connection drops now; none, and the bar offers Retry.
      setNext(upcoming);
      setNextFailed(!upcoming);
    } catch (e) {
      clearTimeout(slow);
      if (!live.current) return;
      setPhase("idle");
      const err = toApiError(e);
      // Out of hearts (the take refused before it was marked): read them again and show the card, never an error.
      // Should that read fail, the API's own sentence, so the take is never dropped with nothing said.
      if (err.code === "PRACTICE_NO_HEARTS") {
        void refreshHearts().then((p) => { if (!p && live.current) setError(err.message); });
        return;
      }
      // The day's marked drills are spent: say so on the hero ("Done for today") and end the lesson at its summary,
      // never a Retry that sings a whole drill only to be refused again.
      if (err.code === "PRACTICE_DAILY_LIMIT") {
        setProgress((p) => (p ? { ...p, drills: { ...p.drills, used: p.drills.limit } } : p));
        setDrill((d) => (d ? { ...d, allowance: { ...d.allowance, used: d.allowance.limit } } : d));
        if (lessonRef.current) openSummary("summary");
        else setError(err.message);
        return;
      }
      // Turned down for good in any other way (the drill is gone): the API's sentence, and the bar's Done ends the
      // lesson; the next lesson reads a fresh drill.
      if (refusedForGood(err.code)) {
        setError(err.message);
        setRefused(true);
        setNextFailed(true);
        return;
      }
      setError(err.message);
      if (classifySendFailure(err.code, (e as AxiosError)?.response?.status) !== "refused") {
        setUnsent({ uri, drill: sung, leadIn: lead });
      }
    }
  }

  /**
   * On along the path: the drill fetched after the take (or fetched now), its marks cleared; the drill, or null when it
   * could not be read (the error is kept and the drill on screen stays, never a blank hero).
   */
  async function goNext(): Promise<Drill | null> {
    if (phase !== "idle" || startingRef.current) return null;
    startingRef.current = true;
    if (!next) setStarting("main");
    cleanup();
    setError(null);
    setRefused(false);
    try {
      const upcoming = next ?? (await practiceApi.nextDrill());
      if (!live.current) return null;
      setDrill(upcoming);
      drillRef.current = upcoming;
      setNext(null);
      setNextFailed(false);
      setGrade(null);
      setTakeUri(null);
      return upcoming;
    } catch (e) {
      if (live.current) {
        setError(toApiError(e).message);
        setNextFailed(true);
      }
      return null;
    } finally {
      startingRef.current = false;
      if (live.current) setStarting(null);
    }
  }

  function stop() {
    cleanup();
    void recorder.stop().catch(() => undefined);
    void setAudioModeAsync({ allowsRecording: false, playsInSilentMode: true });
    setPhase("idle");
  }

  const onRefresh = async () => {
    setRefreshing(true);
    await load();
    setRefreshing(false);
  };

  const busy = phase !== "idle";
  const due = drill && phase === "singing" ? noteDueAt(drill.notes, drill.tempoBpm, leadIn.current, elapsed) : -1;
  const countdown = Math.max(0, Math.ceil(leadIn.current - elapsed));
  const allowance = progress?.drills ?? drill?.allowance ?? null;
  const left = allowance ? Math.max(0, allowance.limit - allowance.used) : null;
  const limitLine = allowance ? allowanceLine(allowance) : null;
  const hearts = storedHearts ?? progress?.hearts ?? null;
  /** Out of hearts with no take in hand: the out-of-hearts card takes the hero's button's place. */
  const outIdle = !!hearts && !canTakeMarked(hearts, new Date()) && phase === "idle";
  const track = progress?.track ?? null;
  const playful = track === "playful";
  const focused = track === "focused";
  const showPicker = !!progress && (track == null || picking);
  /** Nothing left to mark today: the hero's button is the day's end. */
  const doneForToday = left === 0;
  /** The kept take, while its drill is the one on screen: Retry marks it without singing again. */
  const resendable = !!unsent && !!drill && unsent.drill.id === drill.id && !grade;
  // Doh's mood and line (Playful only): singing along, cheering, encouraging, worried, sleepy or waving.
  const scene = { picking: showPicker, recording: busy, grade, hasDrill: !!drill, drillsLeft: left };
  const buddyMood = progress ? mascotMood(progress, scene) : "wave";
  const buddy = { mood: buddyMood, line: progress ? mascotLine(buddyMood, progress, scene) : "" };
  // His move for the moment (components/practice/LiveDoh): thinking while a take is marked, and for a take just marked
  // with nothing bigger to say (still the day's wave), three stars a celebration and one star a nudge to listen again.
  const liveMood =
    phase === "grading" ? "thinking"
      : grade && phase === "idle" && buddyMood === "wave"
        ? (starsFor(grade.score) === 3 ? "cheer" : starsFor(grade.score) === 1 ? "encourage" : buddyMood)
        : buddyMood;
  /** His doh, for the note he sings when tapped: the drill's own (its first d, brought near C5), else C5. */
  const dohMidi = useMemo(() => {
    const d = drill?.notes.find((n) => n.solfa === "d")?.pitchMidi;
    if (!d) return 72;
    let m = d;
    while (m < 67) m += 12;
    while (m > 78) m -= 12;
    return m;
  }, [drill]);
  // More ways to practise: the live modes in the track's words (a phone has no live pitch meter: no needle promised).
  const modeRows = progress ? hubModes(progress.modes, track, false) : [];
  // The season's path, only while its season is on for the singer: one folded row under the track — the carols' pine
  // card (board d-christmas/03) or the Midnight path's pumpkin one (board j-halloween/03). Doh wears the season's
  // costume in Practice then (the cap, the witch hat), and there is still one Doh on screen. Christmas: on Focused
  // the card's, and on Playful the buddy's, so the card has none. Halloween: on Playful the card's, with Boo beside him,
  // so the buddy steps aside; Focused's card has neither Doh nor Boo.
  const seasonFlag = useSeason();
  const seasonPath = progress?.season ?? null;
  const pathSeason = seasonPath ? seasonOf(seasonPath.season) : null;
  const costume = costumeOf(pathSeason ?? activeSeason(seasonFlag));
  const cardDoh = !!seasonPath && !showPicker && (pathSeason === "halloween" ? playful : !playful);
  // A reward moment's Doh is the one Doh on screen while it cheers.
  const buddyShown = playful && !showPicker && !!drill && !(cardDoh && pathSeason === "halloween") && momentPiece !== "doh";

  // The lesson's bar: up while a lesson runs and its last take was marked, or could not be (or its next drill could
  // not be read), until the summary takes the hero's place.
  const after =
    lesson
      ? lessonAfter({
          done: lesson.done,
          heartsLeft: hearts ? hearts.hearts : null,
          pro: !!hearts?.unlimited,
          marksLeftToday: left ?? Number.MAX_SAFE_INTEGER,
          nextReady: !!next,
          error: nextFailed,
          refused,
        })
      : null;
  const barShown = !!lesson && !summary && phase === "idle" && (!!grade || !!error);
  const barError = grade ? (after === "retry" ? error ?? NEXT_FAILED : null) : error;
  const barLabel = !grade
    ? after === "summary" ? "Done" : "Retry"
    : after === "retry" ? "Retry" : after === "next" ? "Continue" : "See how it went";
  const hero = progress ? heroLine(progress.streak, lessonDone) : null;
  // The waiting line comes from the track; a take that said so counts even when the progress read lagged.
  const prizeTrack = progress?.prizes ? (lesson?.waiting ? { ...progress.prizes, waiting: true } : progress.prizes) : null;
  const barBottom = Math.max(insets.bottom, spacing.sm) + spacing.xs + 64 + spacing.sm;
  const toastBottom = barShown ? barBottom + barH + spacing.sm : Math.max(insets.bottom, spacing.sm) + spacing.xs + 64 + spacing.lg;

  // Android back (audit L56): mid-take it stops the take, which the singer sees end, rather than leaving the tab and
  // throwing it away unseen; with the style picker open over a chosen track it closes the picker. Otherwise it leaves.
  const takeLive = phase === "tune" || phase === "leadin" || phase === "singing";
  const pickerClosable = picking && !!track;
  useFocusEffect(
    useCallback(() => {
      if (!takeLive && !pickerClosable) return undefined;
      const sub = BackHandler.addEventListener("hardwareBackPress", () => {
        if (takeLive) stop();
        else setPicking(false);
        return true;
      });
      return () => sub.remove();
      // `stop` only touches refs and setters.
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [takeLive, pickerClosable]),
  );

  // A take refused for want of hearts mid-lesson (nothing marked, nothing to continue): the summary comes early.
  useEffect(() => {
    if (lesson && !summary && !grade && phase === "idle" && outIdle) openSummary("outOfHearts");
    // `openSummary` only touches setters and refs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [lesson, summary, grade, phase, outIdle]);

  /** Start lesson / Another lesson: a new lesson of three, its first drill's tune, count-in and take at once. */
  async function startLesson() {
    if (busy || startingRef.current || !progress) return;
    setLesson({ done: 0, xp: 0, scores: [], prizes: [], waiting: false, fromStreak: progress.streak.current, lastTake: null });
    setSummary(null);
    setLessonDone(false);
    void logAnalyticsEvent("practice_lesson_started", {});
    // A drill fetched after the last lesson (or one that could not be) is the one to sing now.
    const d = next || nextFailed ? await goNext() : drill;
    if (d) void sing("main", { drill: d, tune: true });
  }

  /** The bar's button: on to the next drill (sung at once), the summary, or Retry. */
  async function onBar() {
    if (busy || startingRef.current || !lesson) return;
    if (!grade) {
      // Turned down for good, or nothing left to mark today: the lesson ends here, never another take.
      if (after === "summary") {
        openSummary("summary");
        return;
      }
      // The take was not marked (or not begun): send the kept one again; with the next drill not read yet, read it and
      // sing what comes; else sing the drill again.
      if (resendable) sendAgain();
      else if (nextFailed) {
        const d = await goNext();
        if (d) void sing("main", { drill: d, tune: true });
      } else void sing("main", { tune: true });
      return;
    }
    if (after === "summary" || after === "outOfHearts") {
      openSummary(after);
      return;
    }
    // "next", or "retry" (no next drill in hand): read it (kept if it came) and sing it straight away.
    const d = await goNext();
    if (d) void sing("main", { drill: d, tune: true });
  }

  /** The summary in the hero's place; the drill already fetched comes onto the hero for another lesson. */
  function openSummary(kind: "summary" | "outOfHearts") {
    setSummary(kind);
    setLessonDone(true);
    setGrade(null);
    setTakeUri(null);
    setError(null);
    setRefused(false);
    setUnsent(null);
    if (next) {
      setDrill(next);
      drillRef.current = next;
      setNext(null);
    }
    scrollRef.current?.scrollTo({ y: 0, animated: !reduceMotion });
    void logAnalyticsEvent("practice_lesson_summary", { drills: lesson?.done ?? 0, kind });
  }

  /**
   * Done on the summary: only here may the break's ad be offered (never between a lesson's drills), counting the
   * lesson's marked takes, so it comes as often as it did between drills (once in three marked takes).
   */
  function closeSummary() {
    const take = summary === "summary" ? lesson?.lastTake ?? null : null;
    breakAd.before(take, () => {
      setSummary(null);
      setLesson(null);
    }, lesson?.done ?? 1);
  }

  // A next drill read only after the summary opened (or the lesson ended) goes onto the hero, so it never shows the
  // drill just sung.
  useEffect(() => {
    if (!next || phase !== "idle" || !(summary || (lessonDone && !lesson))) return;
    setDrill(next);
    drillRef.current = next;
    setNext(null);
  }, [next, phase, summary, lessonDone, lesson]);

  const toggle = (f: Fold) => setFolds((o) => ({ ...o, [f]: !o[f] }));

  /** The hero's one button, while no take runs and the lesson's bar does not lead. */
  const heroAction =
    busy || barShown || outIdle
      ? null
      : {
          label: doneForToday ? "Done for today" : lesson ? "Sing it ▶" : lessonDone ? "Another lesson" : "Start lesson ▶",
          onPress: () => void (lesson ? sing("main", { tune: true }) : startLesson()),
          loading: starting === "main",
          disabled: doneForToday,
        };

  return (
    <View style={styles.flex}>
      <Screen
        scroll
        scrollRef={scrollRef}
        contentStyle={barShown ? { ...styles.screen, paddingBottom: 120 + barH } : styles.screen}
        refreshControl={<RefreshControl refreshing={refreshing} onRefresh={onRefresh} tintColor={colors.accent} colors={[colors.accent]} />}
      >
        <TabHeader title="Practice" quiet>
          {track && !showPicker && !busy ? (
            <Touchable
              onPress={() => { setTrackError(null); setPicking(true); }}
              accessibilityRole="button"
              accessibilityLabel={`Practice style: ${trackTitle(track)}. Change it`}
              radius={10}
              hitSlop={4}
            >
              <View style={styles.trackButton}>
                <Text style={styles.trackButtonText}>{trackTitle(track)}</Text>
                <Icon name="down" size={16} color={colors.textMuted} />
              </View>
            </Touchable>
          ) : null}
        </TabHeader>

        {loading && !progress ? (
          <PracticeSkeleton styles={styles} />
        ) : loadError && !progress ? (
          offline ? (
            <EmptyState
              art="empty-offline"
              title="You're offline"
              body="Practice needs a connection to mark your singing. Check it, then try again."
              onRetry={() => { setLoading(true); void load(); }}
              styles={styles}
            />
          ) : (
            <Card style={styles.card}>
              <Text style={styles.body}>{loadError}</Text>
              <Button label="Try again" icon="retry" variant="secondary" onPress={() => { setLoading(true); void load(); }} />
            </Card>
          )
        ) : progress ? (
          <>
            {/* A refresh that failed with the page already drawn said nothing (audit M18): the page stays, and says
                it is as it was. */}
            {loadError ? (
              <ProblemNote style={styles.refreshNote}>
                {offline ? "You're offline. This is your practice as it last came." : "Couldn't refresh your practice just now."}
              </ProblemNote>
            ) : null}
            <PracticeTopBar
              progress={progress}
              hearts={hearts}
              grade={drill?.grade}
              landsAt={landsAt}
              onOpenProgress={() => {
                if (busy) return;
                nav.navigate("PracticeProgress");
              }}
            />

            {showPicker ? (
              <TrackPicker
                current={track}
                saving={savingTrack}
                error={trackError}
                onPick={(t) => void chooseTrack(t)}
                onCancel={track ? () => setPicking(false) : undefined}
              />
            ) : null}

            {/* ── The hero: today's one thing (its stand-in while a new track's drill comes), or the lesson's summary ── */}
            {savingTrack && !showPicker ? (
              <DrillSkeleton styles={styles} />
            ) : summary && lesson && !showPicker ? (
              <LessonSummary
                xp={lesson.xp}
                scores={lesson.scores}
                playful={playful}
                streak={progress.streak.current}
                fromStreak={lesson.fromStreak}
                track={prizeTrack}
                prizes={lesson.prizes}
                outOfHearts={summary === "outOfHearts" && hearts ? hearts : null}
                lastTake={summary === "summary" ? lesson.lastTake : null}
                pro={isPro}
                onProgress={setProgress}
                onUseIt={() => {
                  void logAnalyticsEvent("practice_prize_use", {});
                  nav.navigate("Tabs", { screen: "Record" });
                }}
                onDone={closeSummary}
              />
            ) : drill && hero && !showPicker ? (
              <HeroCard
                title={hero.title}
                line={hero.line}
                drill={drill}
                due={due}
                doh={buddyShown ? <LiveDoh mood={liveMood} line={buddy.line} size={60} costume={costume} dohMidi={dohMidi} /> : null}
                action={heroAction}
              >
                {phase === "tune" || phase === "leadin" || phase === "singing" ? (
                  <View style={styles.live}>
                    <Text style={styles.liveLabel}>
                      {phase === "tune" ? "Listen to the tune…" : phase === "leadin" ? `Starting note… sing in ${countdown}` : "Sing now"}
                    </Text>
                    <Button label="Stop" variant="secondary" icon="stop" onPress={stop} />
                  </View>
                ) : phase === "grading" ? (
                  <>
                    <Button label={MARKING_LINE[marking]} icon="waiting" loading />
                    <MarkingBar />
                    {/* Marking takes up to a minute and the button shows only its spinner, so the line under it says so. */}
                    <Text style={styles.allowance} accessibilityLiveRegion="polite">
                      {marking === "slow" ? "Your take is safe. On a slow connection it can take up to a minute." : "Marking your take, note by note."}
                    </Text>
                  </>
                ) : null}
                {outIdle && hearts && !lesson ? <OutOfHearts hearts={hearts} onProgress={setProgress} /> : null}
                {grade?.milestone ? (
                  <View style={styles.milestone} accessibilityLiveRegion="polite">
                    <Text style={styles.milestoneTitle}>{grade.milestone.title}</Text>
                    <Text style={styles.meta}>{grade.milestone.description}</Text>
                  </View>
                ) : null}
                {/* The take's note-by-note marks; what it earned is the bar's (and the toast's) to say. */}
                {grade && playful ? <StarGrade grade={grade} notes={drill.notes} showEarned={false} fresh /> : null}
                {grade && !playful ? <GradeMarks grade={grade} notes={drill.notes} showEarned={false} fresh /> : null}
                {grade ? <DohTip coachId={grade.coachId} /> : null}
                {grade && focused ? (
                  <View style={styles.focusRow}>
                    <Text style={styles.focusTuning}>{tuningLine(grade.tuningCents)}</Text>
                    {takeUri ? (
                      <Button label="Replay my take" icon="play" variant="secondary" onPress={replay} disabled={busy} />
                    ) : null}
                  </View>
                ) : null}
                {/* Only once the day's marked takes are all sung (the ceiling is never shown as a rule): good news in a sentence. */}
                {phase === "idle" && limitLine ? <Text style={styles.body}>{limitLine}</Text> : null}
                {/* The day's drills done is not the day's play done (audit L54): the arcade still earns XP. */}
                {doneForToday && phase === "idle" && !barShown ? (
                  <Button
                    label="Play the Arcade"
                    icon="next"
                    variant="text"
                    size="sm"
                    onPress={() => {
                      setFolds((o) => ({ ...o, arcade: true }));
                      scrollToY(arcadeY.current);
                    }}
                    accessibilityLabel="Play the Arcade: quick games that still earn XP today"
                    style={styles.wayOn}
                  />
                ) : null}
                {/* Outside a lesson a problem is said here; inside one, the bar says it with Retry. */}
                {error && !barShown ? <ProblemNote sentence>{error}</ProblemNote> : null}
                {error === MIC_REFUSED && micBlocked ? (
                  <Button
                    label="Open settings"
                    variant="text"
                    size="sm"
                    onPress={() => void Linking.openSettings().catch(() => undefined)}
                    style={styles.settingsLink}
                  />
                ) : null}
              </HeroCard>
            ) : null}
            {!drill && !showPicker && !savingTrack && !summary ? (
              <EmptyState
                art="empty-no-drill"
                title="No drill yet"
                body="Your next drill isn't here yet. Pull down, or try again in a moment."
                onRetry={() => void onRefresh()}
                styles={styles}
              />
            ) : null}

            {/* ── The reward track: the streak's prizes, 7 · 14 · 30 · 60 days (the summary draws its own, moving) ── */}
            {!showPicker && !summary ? <PrizeTrack track={prizeTrack} streak={progress.streak.current} /> : null}

            {/* ── The season's path: a short side-path with its own place, never the main path's ── */}
            {seasonPath && pathSeason && !showPicker ? (
              <FoldedRow title={seasonCard(seasonPath).title} open={!!folds.season} onToggle={() => toggle("season")}>
                <SeasonPathCard
                  season={seasonPath}
                  doh={cardDoh && momentPiece !== "doh"}
                  costume={costume}
                  styles={styles}
                  c={colors}
                  onOpen={() => {
                    if (busy) return;
                    void logAnalyticsEvent(seasonWords(pathSeason).opened, { sung: seasonPath.sung });
                    nav.navigate("SeasonPath", { season: pathSeason, track });
                  }}
                />
              </FoldedRow>
            ) : null}

            {/* ── The day's three quests and the chest they open ── */}
            {progress.quests && progress.quests.quests.length > 0 && !showPicker ? (
              <FoldedRow title={`Today's quests · ${questsDone(progress.quests)}`} open={!!folds.quests} onToggle={() => toggle("quests")}>
                <QuestsCard quests={progress.quests} landsAt={landsAt} />
              </FoldedRow>
            ) : null}

            {/* ── The choir's league this week, for a choir's director and singers ── */}
            {league && league.entries.length > 1 && !showPicker ? (
              <FoldedRow title="Choir league" open={!!folds.league} onToggle={() => toggle("league")}>
                <ChoirLeagueCard league={league} />
              </FoldedRow>
            ) : null}

            {/* ── The arcade: the quick games, tapped not sung, stage after stage with no end (board s-practice-fun/s3) ── */}
            {!showPicker ? (
              <FoldedRow
                title="Arcade"
                meta="Harder each level"
                open={!!folds.arcade}
                onToggle={() => toggle("arcade")}
                onLayoutY={(y) => { arcadeY.current = y; }}
              >
                <GameTiles
                  track={track}
                  kept={arcade}
                  onOpen={(game) => {
                    if (busy) return;
                    void logAnalyticsEvent("practice_game_opened", { game });
                    nav.navigate("PracticeGame", { game, track });
                  }}
                />
              </FoldedRow>
            ) : null}

            {/* ── More ways to practise: the modes the server says are live ── */}
            {modeRows.length > 0 && !showPicker ? (
              <FoldedRow title="More ways to sing" open={!!folds.modes} onToggle={() => toggle("modes")}>
                <ModeList
                  rows={modeRows}
                  onOpen={(mode) => {
                    if (busy) return;
                    void logAnalyticsEvent("practice_mode_opened", { mode });
                    nav.navigate("PracticeMode", { mode, track });
                  }}
                />
              </FoldedRow>
            ) : null}

          </>
        ) : null}
      </Screen>

      {barShown && lesson ? (
        <LessonBar
          grade={grade}
          playful={playful}
          done={lesson.done}
          error={barError}
          buttonLabel={barLabel}
          onPress={() => void onBar()}
          loading={starting === "main"}
          landsAt={landsAt}
          bottom={barBottom}
          onLayout={(e) => setBarH(e.nativeEvent.layout.height)}
        />
      ) : null}
      {breakAd.intro}
      <Confetti burst={burst} reduceMotion={reduceMotion} />
      <Moments batch={moments} reduceMotion={reduceMotion} onPlaying={setMomentPiece} />

      {toast ? (
        <Animated.View
          pointerEvents="none"
          accessibilityLiveRegion="polite"
          style={[
            styles.toast,
            { bottom: toastBottom },
            {
              opacity: toastAnim,
              transform: [{ translateY: reduceMotion ? 0 : toastAnim.interpolate({ inputRange: [0, 1], outputRange: [16, 0] }) }],
            },
          ]}
        >
          {toast.art ? <Art name={toast.art} width={28} /> : <Object3d name="jewel" size={24} />}
          <Text style={styles.toastText}>{toast.line}</Text>
        </Animated.View>
      ) : null}
    </View>
  );
}

type Styles = ReturnType<typeof makeStyles>;

/**
 * The season's card (boards d-christmas/03, j-halloween/03), one compact row since board s-practice-fun/s1: Doh (with
 * `doh`; at Halloween in his witch hat with Boo), until when, the title, how many are sung and what is next, the way
 * in, and six segments for six drills. The carols' card is pine and the Midnight path's pumpkin, each a tint here,
 * never a second accent; candle or moon cream labels it on Night.
 */
function SeasonPathCard({
  season,
  doh,
  costume,
  styles,
  c,
  onOpen,
}: {
  season: PracticeSeason;
  doh: boolean;
  costume: Costume | null;
  styles: Styles;
  c: Palette;
  onOpen: () => void;
}) {
  const card = seasonCard(season);
  const tint = seasonTint(c, card.season);
  const halloween = card.season === "halloween";
  return (
    <View style={[styles.carols, { backgroundColor: tint.soft, borderColor: tint.line }]} accessible={false}>
      <View style={styles.carolsTop}>
        {doh && halloween ? (
          <View style={styles.cardPair}>
            <CostumedArt name="doh-wave" width={48} costume={costume} />
            <Art name="boo" width={22} style={styles.cardBoo} />
          </View>
        ) : doh ? (
          <CostumedArt name="doh-wave" width={52} costume={costume} />
        ) : null}
        <View style={styles.carolsText}>
          <Text style={[styles.carolsEyebrow, { color: tint.label }]} numberOfLines={1}>{card.eyebrow}</Text>
          <Text style={styles.carolsTitle} accessibilityRole="header" numberOfLines={1}>{card.title}</Text>
          <Text style={styles.carolsNext} numberOfLines={1}>{card.sung} · {card.next}</Text>
        </View>
        <Button label={card.action} icon="next" iconPosition="right" variant="secondary" size="sm" onPress={onOpen} />
      </View>
      <View style={styles.carolsBar} accessible accessibilityRole="progressbar" accessibilityLabel={card.label}>
        {card.segments.map((on, i) => (
          <View key={i} style={[styles.carolsSeg, on && { backgroundColor: tint.label }]} />
        ))}
      </View>
    </View>
  );
}

/**
 * The first read's stand-in, drawn where the top bar and the path card will sit, as the Library's rows are: a bare
 * spinner let the hub pop in all at once.
 */
function PracticeSkeleton({ styles }: { styles: Styles }) {
  return (
    <View accessible accessibilityLabel="Loading your practice" accessibilityState={{ busy: true }}>
      {/* The page as it comes (audit M16): the top bar's chips, the unit's path, then the card, so nothing jumps
          down by a path's height when it lands. */}
      <View style={styles.skeletonTopBar}>
        {[64, 40, 88, 72].map((w, i) => (
          <Skeleton key={i} width={w} height={22} radius={radii.sm} />
        ))}
      </View>
      <DrillSkeleton styles={styles} />
    </View>
  );
}

/** The hero's stand-in: the first read's, and a new track's while its drill comes. */
function DrillSkeleton({ styles }: { styles: Styles }) {
  return (
    <Card style={styles.card}>
      <View accessible accessibilityLabel="Loading your drill" accessibilityState={{ busy: true }} style={styles.skeletonCard}>
        <Skeleton width="40%" height={11} radius={radii.sm} />
        <Skeleton width="70%" height={20} radius={radii.sm} />
        <Skeleton height={66} radius={12} />
        <View style={styles.actions}>
          <Skeleton height={48} radius={radii.pill} style={styles.action} />
          <Skeleton height={48} radius={radii.pill} style={styles.actionMain} />
        </View>
      </View>
    </Card>
  );
}

/** "No drill yet" and "You're offline": Doh's picture, a line, and a way to try again. */
function EmptyState({ art, title, body, onRetry, styles }: { art: ArtName; title: string; body: string; onRetry: () => void; styles: Styles }) {
  return (
    <Card style={styles.empty}>
      <Art name={art} width={200} />
      <Text style={styles.emptyTitle} accessibilityRole="header">{title}</Text>
      <Text style={styles.emptyBody}>{body}</Text>
      <Button label="Try again" icon="retry" variant="secondary" onPress={onRetry} />
    </Card>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    refreshNote: { marginBottom: spacing.md },
    skeletonTopBar: { flexDirection: "row", gap: 14, minHeight: 44, alignItems: "center", marginBottom: spacing.md },
    flex: { flex: 1, backgroundColor: c.bg },
    /** Clears the floating tab bar. */
    screen: { paddingBottom: 120 },
    /** The track switch: a quiet raised button beside the avatar. */
    trackButton: {
      flexDirection: "row",
      alignItems: "center",
      gap: 6,
      height: 36,
      paddingHorizontal: spacing.md,
      borderRadius: 10,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    trackButtonText: { fontFamily: fonts.medium, fontSize: 14, color: c.textMuted },

    card: { marginBottom: spacing.md, gap: spacing.sm },
    /** The card's own gap, inside the stand-in's one accessible element. */
    skeletonCard: { gap: spacing.sm },
    // Sentences are 16 px, meta and labels 13, and nothing is under 12 (board m-ux-medium P5c).
    body: { ...typography.body, color: c.textMuted, fontSize: 16, lineHeight: 23 },


    cardTitle: { ...typography.label, color: c.text, fontSize: 16, fontFamily: fonts.bold },
    meta: { fontFamily: fonts.regular, color: c.textMuted, fontSize: 13, lineHeight: 18 },
    milestone: { gap: 2, padding: spacing.sm, borderRadius: radii.sm, borderWidth: 1.5, borderColor: c.border, backgroundColor: c.surfaceAlt },
    milestoneTitle: { ...typography.label, color: c.text, fontFamily: fonts.bold },
    actions: { flexDirection: "row", gap: spacing.sm },
    action: { flex: 1 },
    actionMain: { flex: 2 },
    live: { alignItems: "center", gap: spacing.sm, paddingVertical: spacing.xs },
    liveLabel: { ...typography.label, color: c.textMuted },
    allowance: { ...typography.caption, color: c.textMuted, fontSize: 13, lineHeight: 18 },
    /** Under the problem note, its word lined up with the note's (icon 15 + gap 6, less the button's 12 pad). */
    settingsLink: { alignSelf: "flex-start", marginLeft: 15 + 6 - 12 },
    /** "Play the Arcade" under the day's last drill: its words start where the sentence above does (the 12 px pad out). */
    wayOn: { alignSelf: "flex-start", marginLeft: -12 },
    focusRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, flexWrap: "wrap" },
    focusTuning: { ...typography.label, color: c.textMuted, fontSize: 13 },



    /** The first read's stand-in for the top bar. */

    carols: {
      marginBottom: spacing.md,
      paddingVertical: spacing.md,
      paddingHorizontal: spacing.md,
      gap: spacing.sm,
      borderRadius: radii.lg,
      borderWidth: 1,
      overflow: "hidden",
    },
    carolsTop: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    /** Doh with Boo at his shoulder (Halloween, Playful). */
    cardPair: { width: 48 + 14, height: 52 },
    cardBoo: { position: "absolute", right: 0, top: -4 },
    carolsText: { flex: 1, minWidth: 0, gap: 2 },
    carolsEyebrow: { ...typography.caption, textTransform: "uppercase", letterSpacing: 1, fontSize: 12, fontFamily: fonts.semibold },
    carolsTitle: { ...typography.label, color: c.text, fontSize: 17, fontFamily: fonts.semibold },
    carolsBar: { flexDirection: "row", gap: 6 },
    carolsSeg: { flex: 1, height: 4, borderRadius: 2, backgroundColor: c.surfaceAlt },
    carolsNext: { ...typography.caption, color: c.textMuted, fontSize: 13 },




    empty: { marginBottom: spacing.md, gap: spacing.sm, alignItems: "center", paddingVertical: spacing.lg },
    emptyTitle: { ...typography.heading, color: c.text, textAlign: "center" },
    emptyBody: { ...typography.body, color: c.textMuted, fontSize: 16, lineHeight: 23, textAlign: "center", marginBottom: spacing.xs },
    toast: {
      position: "absolute",
      left: spacing.lg,
      right: spacing.lg,
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.sm,
      paddingVertical: spacing.md,
      paddingHorizontal: spacing.lg,
      borderRadius: radii.pill,
      backgroundColor: c.glass,
      borderWidth: 1,
      borderColor: c.border,
    },
    toastText: { ...typography.label, color: c.text, flex: 1 },
  });
