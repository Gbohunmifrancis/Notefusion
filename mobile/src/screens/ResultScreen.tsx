import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  ActivityIndicator,
  Image,
  Linking,
  ScrollView,
  StyleSheet,
  Text,
  View,
} from "react-native";
import { Icon, type IconName } from "../components/Icon";
import { useFocusEffect, usePreventRemove } from "@react-navigation/native";
import { setToastLift } from "../components/Toast";
import type { NativeStackNavigationProp, NativeStackScreenProps } from "@react-navigation/native-stack";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import Svg, { Circle, Ellipse } from "react-native-svg";
import { Screen } from "../components/Screen";
import { KeyboardAvoider } from "../components/KeyboardAvoider";
import { Button } from "../components/Button";
import { Touchable } from "../components/Touchable";
import { TextField } from "../components/TextField";
import { NoteEditor } from "../components/NoteEditor";
import { SingAlong } from "../components/SingAlong";
import { Mark } from "../components/night/NightUI";
import { GuestAccountCard } from "../components/GuestAccountCard";
import { ProblemNote } from "../components/ProblemNote";
import { GUEST_MAX_SECONDS } from "../lib/guestPreview";
import { EXAMPLE_NOTICE, EXAMPLE_SUBTITLE } from "../lib/exampleSheet";
import ScoreView, { type ScoreViewHandle } from "../components/ScoreView";
import { SheetGrid, barOf } from "../components/result/SheetGrid";
import { PlayerDock, DOCK_CLEARANCE } from "../components/result/PlayerDock";
import { RehearseView } from "../components/result/RehearseView";
import { HymnSettingSheet } from "../components/result/HymnSettingSheet";
import { TrimSheet, openTrim } from "../components/result/TrimSheet";
import { availability as trimAvailability } from "../lib/trimWindow";
import { ArtistSheet } from "../components/result/ArtistSheet";
import { artistFor, artistGuess, header as pdfHeader, isSong, titleFor } from "../lib/pdfCredit";
import { PracticeView } from "../components/result/PracticeView";
import { Segmented } from "../components/result/Segmented";
import { DohPicker } from "../components/result/DohPicker";
import { VerdictCard } from "../components/result/VerdictCard";
import { LayoutMenu, type LayoutSamples } from "../components/result/LayoutMenu";
import { ProPriceTag, ProTag } from "../components/result/ProTag";
import { usePractice, type SongBacking } from "../components/result/usePractice";
import { BackingSync } from "../components/result/useBacking";
import type { BackingControlProps } from "../components/result/BackingControl";
import { DohToast } from "../components/doh/DohToast";
import { firstCelebration } from "../lib/dohPrefs";
import { billingApi, libraryApi, transcriptionsApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import type { ChordSymbol, HymnCredit, HymnSetting, KeyAlternative, NoteEvent, Plan, SavedTranscription, SongAccessDto, TranscriptionJob, TranscriptionPart, TranscriptionResult } from "../api/types";
import { chordRows } from "../lib/chordRow";
import { dohChoices, writeInKey } from "../lib/dohChoice";
import { chosenSetting, hymnbookSheet, hymnCreditLine, hymnLabel, hymnOffer, isPiece, type HymnbookSheet } from "../lib/hymnbook";
import { showDialog, type DialogAction } from "../lib/dialog";
import { showToast } from "../lib/toast";
import { limitOffer, monthPrice, type LimitOffer } from "../lib/price";
import { useSubscription } from "../lib/subscription";
import {
  ascendingFlags,
  deriveSolfa,
  divisionsFor,
  dohHeader,
  dohLetter,
  dohPitchClass,
  parseKey,
  partReference,
  referenceDoh,
  renderSolfaLines,
  sameKey,
  syllable,
} from "../lib/solfa";
import { buildMusicXml, resolveKeySignature } from "../lib/musicxml";
import { editSheet } from "../lib/sheetEdit";
import { midiBase64 } from "../lib/midi";
import type { SynthVoice } from "../lib/synth";
import { voicesSource, type VoicesSource } from "../lib/melodySource";
import { onSongClock, type BeatClock } from "../lib/backingClock";
import { apply as moveBars, beats as beatWords, describe as describeBars, METERS, moveClock, shiftNotes } from "../lib/barLine";
import {
  BACKING_WORDS,
  backingCanPlay,
  backingDownloadable,
  backingRows,
  showsBackingRows,
  warnsBeforeTranspose,
} from "../lib/backingSync";
import { useBackingPrefs } from "../lib/backingPrefs";
import { fetchBacking, useBackingFile, type BackingOrigin } from "../lib/backingAudio";
import { useDataSaver } from "../lib/dataSaver";
import { backingLoadsBeforePlay } from "../lib/dataPolicy";
import { hymnRows, lyricsUnderNotes, pitchName, rangeReport, shiftKeyName, VOICES, type VoiceName } from "../lib/choir";
import { stopAudition } from "../lib/audition";
import { sectionOf } from "../lib/clipRange";
import { choosePart, defaultRange, levels, partsOf, practiceTempo, speedsFor, type Balance } from "../lib/practice";
import { logAnalyticsEvent, logExport } from "../lib/analytics";
import { logAppEvent } from "../lib/appEvents";
import { isNetworkCode } from "../lib/reachability";
import { useOfflineLibrary } from "../lib/offlineLibrary";
import { takeOpened } from "../lib/outbox";
import { linkJobStore } from "../lib/linkJobStore";
import { SHARING_STOPPED, takeKind } from "../lib/savedSheet";
import { askToDelete, deleteWithUndo, fileSheets, keepSheetOffline, renameSheet, setChoirSharing, shareSheetLinks } from "../lib/sheetActions";
import { withBusy } from "../lib/busy";
import { transposeLocally } from "../lib/localTranspose";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { rating } from "../lib/rating";
import { exportBacking, exportLeadSheet, exportMidi, exportMusicXml, exportPdf, exportSolfa } from "../lib/export";
import { leadSheetLines } from "../lib/leadSheet";
import type { HeldChange } from "../lib/heldChange";
import { holdWithUndo, type Held } from "../lib/heldChangeRuntime";
import { dohNowLine, HYMNBOOK_IN_LINE, PUBLISHED_IN_LINE, movedLine } from "../lib/undoWords";
import { openingBars } from "../lib/solfaOpening";
import { firstBarOf, firstBarSyllables, firstHymnBar, layoutName, type SolfaLayout } from "../lib/readingLayouts";
import {
  fonts,
  motion,
  radii,
  spacing,
  typography,
  type Palette,
} from "../design/theme";
import { ThemeOverride, useColors, useThemedStyles } from "../lib/theme";
import { accuracyLabel, confidenceLevel, confidenceNote } from "../lib/confidence";
import { FIX_LOCK, weakResultCard } from "../lib/weakResult";
import { WeakResultCard } from "../components/result/WeakResultCard";
import { instrumentsLine, singingLine, startingLyrics, unheardNote, wordLines } from "../lib/songWords";
import * as haptics from "../lib/haptics";
import { PLAYBACK_LOCK_LINE, PLAYBACK_LOCK_WHY, playbackLocked } from "../lib/playbackLock";
import { PRO_LINE } from "../lib/proNudge";
import { extrasOpen, isCut, learnPartOpen, partsToRead, playableNotes, rewardOffered, trimAvailable, unlockLine } from "../lib/songAccess";
import { savedSheetParams } from "../lib/openSheet";
import { UnlockBar } from "../components/result/UnlockBar";
import { PDF_AD_BUTTON, PDF_TARGET, REWARD_BUTTON, REWARD_NOT_YET, REWARD_NO_AD, REWARD_OPENED, hymnBannerUnit, pdfAdUnit, pdfAfterAd, rewardTarget, rewardWait, rewardedUnit } from "../lib/adRules";
import { StripBanner } from "../components/ads/StripBanner";
import { adsInstalled, watchRewardedAd } from "../lib/ads";
import { useAuth } from "../lib/auth";
import { refreshMusicHome, useMusicHome } from "../lib/musicHome";
import { useGrooveFile } from "../lib/grooveAudio";
import { GrooveSheet } from "../components/result/GrooveSheet";
import type { Band } from "../components/result/BackingControl";
import type { SheetGroove } from "../api/types";
import { NOTES_ICON, useAssistantAvailable } from "../lib/assistantAvailable";
import { libraryChanged, onSheetEvent, sheetSaved } from "../lib/sheetEvents";
import type { AuthStackParams, RootStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<RootStackParams, "Result">;

/**
 * The working note list, plus each entry's index in the pristine list from the
 * route params. Held as one value so the two can never drift: a delete removes
 * from both, which is what lets "Revert" still find the right original after one.
 */
interface Draft {
  notes: NoteEvent[];
  origins: number[];
}

const pristine = (notes: NoteEvent[]): Draft => ({
  notes,
  origins: notes.map((_, i) => i),
});

/**
 * Threads a note list the piano handed back onto the draft it was given.
 *
 * `origins` is what lets "Revert" find a note's pristine pitch, so a list corrected on
 * another screen cannot simply replace `notes` — the two halves would drift the moment
 * the piano deleted anything. Correcting a note never moves it in time and deleting one
 * never reorders the rest, so walking both lists by onset recovers the mapping.
 */
function realign(next: NoteEvent[], from: Draft): Draft {
  const last = from.origins.length - 1;
  const origins: number[] = [];
  let j = 0;
  for (const n of next) {
    while (j < last && from.notes[j]!.startBeat < n.startBeat) j++;
    origins.push(from.origins[Math.min(j, last)]!);
    j++;
  }
  return { notes: next, origins };
}

type Parts = NonNullable<TranscriptionResult["parts"]>;

/**
 * Everything another doh, the hymnbook version or a transposition rewrites. Each is shown at once with an Undo toast
 * (board m-ux-medium P1e), and Undo puts back exactly this.
 */
interface SheetState {
  baseline: { notes: NoteEvent[]; key: string; solfaLines: string[] };
  draft: Draft;
  persisted: Draft;
  key: string;
  timeSignature: string;
  tempo: number;
  lyrics: string;
  chords: ChordSymbol[] | null;
  parts: Parts | null;
  partsMusicXml: string;
  preview: VoicesSource | null;
  doubt: KeyAlternative[];
  hymnSource: HymnCredit | null;
  hymnAnswered: boolean;
  /** Semitones from the key the song's backing plays in (0 = its own key); a transposition's Undo puts it back. */
  transposedBy: number;
  /** Beats every note has moved on this screen with the bar line (lib/barLine): the recording's clocks move with them. */
  barMove: number;
}

/**
 * A part's solfa lines for a key. The worker labels the parts it returns; a saved sheet
 * (and a transposed one) comes back with pitches only, so the lines are made here. The
 * octave marks are relative to the soprano's reference doh (`partReference`: the melody's
 * when there is no soprano), as the worker does it, so a bass "d," sits where the tune's "d" does.
 */
function partLines(
  name: VoiceName,
  part: TranscriptionPart,
  reference: readonly NoteEvent[],
  keyText: string,
  timeSignature: string,
): string[] {
  if (part.solfaLines.length > 1) return part.solfaLines;
  const key = parseKey(keyText);
  if (!key || part.notes.length === 0) return [];
  const labelled = labelPart(part.notes, reference, keyText);
  return renderSolfaLines(labelled, `${dohHeader(dohPitchClass(key))} · ${name[0]!.toUpperCase()}${name.slice(1)}`, timeSignature);
}

/** A part's notes, each with its syllable for the key, octave marks from the reference's doh. */
function labelPart(notes: readonly NoteEvent[], reference: readonly NoteEvent[], keyText: string): NoteEvent[] {
  const key = parseKey(keyText);
  if (!key || notes.length === 0) return [...notes];
  const pc = dohPitchClass(key);
  const refDoh = referenceDoh(reference.map((n) => n.pitchMidi), pc, key.mode);
  const flags = ascendingFlags(notes.map((n) => n.pitchMidi), pc);
  return notes.map((n, i) => ({ ...n, ...syllable(n.pitchMidi, pc, refDoh, flags[i]!) }));
}

/** How many bars the tune spans — what the passage loop counts in. */
function barCountOf(notes: readonly NoteEvent[], timeSignature: string): number {
  if (notes.length === 0) return 0;
  const [num, den] = timeSignature.split("/").map(Number);
  const barBeats = num && den ? (num * 4) / den : 4;
  const end = Math.max(...notes.map((n) => n.startBeat + Math.max(0, n.durBeats)));
  return Math.max(1, Math.ceil(end / barBeats - 1e-9));
}

// ─── Component ────────────────────────────────────────────────────────────────

const PROVIDERS: Record<string, string> = { youtube: "YouTube", spotify: "Spotify", apple_music: "Apple Music", instagram: "Instagram", tiktok: "TikTok" };

/** The space between a guest's "Keep this sheet" card and the player above it. */
const KEEP_GAP = 8;

/** Long enough for one full-screen modal to leave before the next is shown (iOS presents one at a time). */
const MODAL_HANDOVER_MS = 400;

/** The player dock's height before it has been laid out: play (44) in 12 px of padding, and its border. */
const DOCK_HEIGHT_GUESS = 70;
/** Save to Library floats this far over the dock, and the sheet's end leaves room for it (48 + 12). */
const SAVE_PILL_GAP = 12;
const SAVE_PILL_ROOM = 48 + SAVE_PILL_GAP;

/** Save to Library floats over the dock: an account's sheet not in the Library yet (never a guest's or the example). */
function offerSaveFor(s: { guest?: boolean; example?: boolean; savedId?: string | null; awaitingSave: boolean }): boolean {
  return !s.guest && !s.example && (!s.savedId || s.awaitingSave);
}

type Panel = "transpose" | "lyrics" | "parts" | "sing" | "export" | "fix";

/** The part a singer practised last on this device; Learn my part opens on it when the sheet has it. */
const PRACTICE_PART_KEY = "nf.practice.part";
type SolfaStyle = SolfaLayout;
/** The way of reading a sheet chosen last on this device; every sheet opens on it. */
const NOTATION_VIEW_KEY = "nf.result.view";

/** Fix a note's phrasings, as chips that fill its box: the ones lib/sheetEdit reads. */
const FIX_EXAMPLES = [
  "make the second m an f",
  "change note 5 to s",
  "move the last d up an octave",
  "change every t to ta",
  "delete note 6",
] as const;
const NOTATION_VIEWS: readonly string[] = ["bars", "grid", "curwen", "hymn", "staff"];

/**
 * ResultScreen — the sheet (night board 04) and, over it, Rehearse (05).
 *
 * Layout (top → bottom):
 *   • Round back / share / save buttons; the sheet's name large, a muted line
 *     under it (artist, section, key) and the song's credit when it has one.
 *   • One row of the numbers that matter — DOH, BPM, TIME. DOH opens the doh picker
 *     (a sheet of the twelve dohs), BPM and TIME their pickers beneath the row.
 *   • One amber row when the model doubted some notes — the way into a review — and
 *     the round actions — transpose, lyrics, SATB, sing, export, more — each opening
 *     its panel below the row. Above the notation, so they are on the first screen
 *     however long the sheet is (board m-ux-medium P1c).
 *   • Solfa | Staff, and the Layout button naming the solfa layout in use (board
 *     n-ux-low Q1a–b). The notation: a bar to a row, a syllable to a beat, the words
 *     beneath, the mark faint behind it. The same note list can be read as the text
 *     grid, as Curwen, as a hymn layout or on the stave. Every syllable opens the editor.
 *   • The player docked over the bottom; its Practise opens Learn my part (Rehearse on a sheet without parts).
 *
 * PRD honesty rule: the SURE figure is always visible and coloured by level, and
 * low-confidence notes are amber with a dotted underline so users double-check.
 *
 * A guest's preview (`guest`, board l-ux-high/07) is the same sheet, only read: × closes it, the figures and the
 * ways to read it stay, the player plays it, and "Keep this sheet" is pinned under the player in place of
 * everything an account brings (save, share, export, parts, edits).
 */
/** The dock's line on a cut sheet (pay per song): its playback is part of what Unlock this song opens. */
const SONG_PLAYBACK_WHY = "Playback comes with the whole song.";

export function ResultScreen({ route, navigation }: Props) {
  const {
    result,
    sourceJobId,
    savedId: initialSavedId,
    title: initialTitle,
    fresh,
    unsaved,
    practise,
    guest,
    example,
    fromLink: savedFromLink,
    writtenSong,
    groove: initialGroove,
    artist: savedArtist,
    transposedBy: savedTransposedBy,
    openedFrom,
    proFeatures,
    access: initialAccess,
    unlockJobId: savedUnlockJobId,
    input: sentInput,
    mode: sentMode,
  } = route.params;

  // Once per screen, for the console's activity feed: how this sheet was reached, by its ids and counts only.
  useEffect(() => {
    logAppEvent("result_opened", {
      source: guest ? "guest" : example ? "example" : openedFrom ?? (fresh ? "fresh" : initialSavedId ? "saved" : "other"),
      job: sourceJobId,
      sheet: initialSavedId,
      notes: result.notes?.length ?? 0,
      parts: Boolean(result.parts),
    });
    // From the route params: fixed for the screen's life.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const { isPro, known, subscription, refresh: refreshSubscription } = useSubscription();
  /** A free account's one four-part harmony, until it is used; the API decides, this mirrors it. Never on the example. */
  const freeHarmony = !isPro && !!subscription?.freeHarmonyAvailable && !example;

  /**
   * Pay per song (`lib/songAccess`, the web's `songCut`/`songUnlocked`): how much of the song this sheet shows its free
   * owner. A cut sheet (the month's free part, or a locked take shown as its bar alone) carries Unlock this song; a song
   * unlocked with a credit opens its extras (parts, Learn my part, MIDI, MusicXML, the backing, fixes) and one Trim. A
   * legacy sheet, Pro, a guest's preview and the example read as they always have.
   */
  const [access, setAccess] = useState<SongAccessDto | undefined>(initialAccess);
  const ownFree = !guest && !example && !isPro;
  const songCut = ownFree && isCut(access);
  const songLocked = songCut && access?.state === "locked";
  const songRough = ownFree && access?.state === "rough";
  const songExtras = ownFree && extrasOpen(access);
  /** The month's free take: its four parts written under the free part, to read and never to hear. */
  const freeTakeParts = ownFree && partsToRead(access);
  const songTrimOnce = ownFree && trimAvailable(access);
  /** The job Unlock this song unlocks: the fresh result's, or the saved sheet's own (`sourceJobId` on its detail read). */
  const unlockJobId = sourceJobId ?? savedUnlockJobId;
  /** Song credits held to unlock with (bought one at a time or five at once). */
  const songCredits = ownFree ? subscription?.songCredits ?? 0 : 0;
  /** Beats every note has moved with the bar line on this screen (lib/barLine): the clocks below move by as many. */
  const [barMove, setBarMove] = useState(0);
  /**
   * What any player here may sound of a set of notes (ruling R20, `lib/songAccess` `playableNotes`): a free part's or a
   * rough sheet's first `freeSeconds` of the recording once an ad has opened its playback, nothing before, all of a
   * whole or legacy sheet. Placed on the recording's own clock, whatever tempo the sheet is now played at.
   */
  const recordingClock = useMemo(
    () => {
      const heard = { tempo: result.tempo, beatOriginSec: result.beatOriginSec ?? 0, beatTimesSec: result.beatTimesSec ?? null };
      return { ...heard, ...moveClock(heard, barMove) };
    },
    [result.tempo, result.beatOriginSec, result.beatTimesSec, barMove],
  );
  const playable = useCallback(
    <T extends NoteEvent>(notes: readonly T[]): readonly T[] => playableNotes(notes, access, recordingClock),
    [access, recordingClock],
  );
  /** Learn my part and Sing it back stay closed on a free part, a rough sheet or a locked take, as on any locked sheet. */
  const partsPracticeOpen = learnPartOpen(access);

  /**
   * What Pro costs where a locked feature asks for it (board n-ux-low Q1h): the region's monthly plan, as the limit
   * sheet reads it. Read once for a free account; until it arrives, or if it fails, the tag says "Pro" alone.
   */
  const [offer, setOffer] = useState<LimitOffer>({});
  useEffect(() => {
    if (!known || isPro || guest) return;
    let live = true;
    void Promise.all([
      billingApi.plans().catch(() => [] as Plan[]),
      billingApi.singlePlans().catch(() => [] as Plan[]),
    ]).then(([pro, single]) => {
      if (live) setOffer(limitOffer(pro, single));
    });
    return () => {
      live = false;
    };
  }, [known, isPro, guest]);
  const proPrice = monthPrice(offer.monthly);

  /**
   * A free account's weekly sheet made after its trial is the sheet alone (lib/playbackLock): the dock's play,
   * Rehearse and Learn my part open the plans instead. The solfa, staff, key, save, share and fixes stay.
   */
  /** Opened by a rewarded ad watched on this screen, once the server confirmed it (Ads/RewardedAds). */
  const [rewardOpened, setRewardOpened] = useState(false);
  const locked = playbackLocked({ guest, example, known, isPro, proFeatures: rewardOpened ? true : proFeatures, access });
  const openPlans = () => navigation.navigate("Upgrade", offer.monthly ? { planId: offer.monthly.id } : undefined);
  /**
   * A tap on locked playback or Learn my part: counted for the console's trial funnel, then the plans. A cut sheet's
   * playback comes with the song: Unlock this song.
   */
  const unlockPlayback = () => {
    void logAnalyticsEvent("locked_playback_tap");
    if (songCut) startUnlock();
    else openPlans();
  };

  const [title, setTitle] = useState(
    initialTitle ?? `${result.key} · ${new Date().toLocaleDateString()}`,
  );
  const [committedTitle, setCommittedTitle] = useState(initialTitle);
  const [savedId, setSavedId] = useState<string | undefined>(initialSavedId);

  /**
   * "Watch an ad to play it" (lib/adRules): offered beside banner ads on a locked sheet. Watched to its end, AdMob tells
   * the server (signed, with this account and the sheet), which unlocks it; the phone asks the server until it says so.
   */
  const { user } = useAuth();
  /** Notes is open to this account (lib/assistantAvailable): More offers "Ask Notes about this sheet". */
  const notes = useAssistantAvailable(guest || example ? null : user?.id);
  const notesOn = notes.available && !notes.comingSoon;
  const adUnit = guest || example || !adsInstalled() ? null : rewardedUnit(
    { showAds: subscription?.showAds, rewardedUnitId: subscription?.adRewardedUnitId },
    // Pay per song: never on a locked take (nothing to play) or a whole one; on a free part or a rough sheet it opens
    // the first seconds only (lib/songAccess `rewardOffered`).
    { locked: locked && rewardOffered(access) },
  );
  /** The ad before a PDF download (lib/adRules `pdfAdUnit`): a hymn's or a transcription's, for the accounts shown ads. */
  const pdfAd = guest || !user || !adsInstalled() ? null : pdfAdUnit(
    { showAds: subscription?.showAds, rewardedUnitId: subscription?.adRewardedUnitId },
  );
  const [watchingAd, setWatchingAd] = useState(false);
  const watchAdForPlayback = async () => {
    const target = rewardTarget({ savedId, jobId: sourceJobId });
    if (!adUnit || !user || !target || watchingAd) return;
    setWatchingAd(true);
    logAppEvent("rewarded_ad_tap", { target });
    try {
      const outcome = await watchRewardedAd(adUnit, user.id, target);
      logAppEvent("rewarded_ad_result", { outcome });
      if (outcome === "failed") {
        showToast(REWARD_NO_AD);
        return;
      }
      if (outcome !== "earned") return;
      // AdMob tells the server (signed) a moment after the ad closes, sometimes far behind: about a minute of asking.
      // A pay-per-song sheet is open when its access says so (`playbackOpen`, the free part only); a legacy one by
      // `proFeatures`, as before (lib/playbackLock).
      let opened: SongAccessDto | undefined;
      // The saved sheet that said so: handed to the offline library, so its copy does not reopen with playback shut.
      let openedSheet: SavedTranscription | undefined;
      const isOpen = (pf: boolean | undefined, a: SongAccessDto | undefined) => {
        if (a && a.state !== "legacy") {
          if (a.playbackOpen) opened = a;
          return a.playbackOpen;
        }
        return pf === true;
      };
      const open = await rewardWait(() =>
        savedId
          ? libraryApi.get(savedId).then((t) => {
              const yes = isOpen(t.proFeatures, t.access);
              if (yes) openedSheet = t;
              return yes;
            })
          : sourceJobId
            ? transcriptionsApi.getJob(sourceJobId).then((j) => isOpen(j.proFeatures, j.access))
            : Promise.resolve(false),
      );
      if (open) {
        if (openedSheet) sheetSaved(openedSheet);
        else libraryChanged();
        if (opened) setAccess(opened);
        else setRewardOpened(true);
        showToast(REWARD_OPENED);
        return;
      }
      showToast(REWARD_NOT_YET);
    } finally {
      setWatchingAd(false);
    }
  };
  // ── Unlock this song (pay per song; the web's #r-unlock) ───────────────────────────────────────────────────────
  // A song credit unlocks the take at once; with none, Upgrade opens on the one song (and the five-song pack beside
  // it) bought for this job, and the payment unlocks it as it lands. Either way the sheet is opened again, whole.
  const [unlocking, setUnlocking] = useState(false);
  const [unlockProblem, setUnlockProblem] = useState<string | null>(null);
  /** The plans were opened for this song: each return to the screen reads the job once, until it is whole. */
  const unlockAsked = useRef(false);

  // Once per screen, when the bar is on it.
  const unlockShown = useRef(false);
  useEffect(() => {
    if (!songCut || unlockShown.current) return;
    unlockShown.current = true;
    void logAnalyticsEvent("unlock_shown", { state: access?.state ?? "legacy" });
  }, [songCut, access?.state]);

  function startUnlock() {
    void logAnalyticsEvent("unlock_tap", { with: songCredits > 0 ? "credit" : "buy" });
    setUnlockProblem(null);
    // A sheet with no job behind it (an older server's): Pro is the way.
    if (!unlockJobId) {
      openPlans();
      return;
    }
    if (songCredits > 0) void spendCredit(unlockJobId);
    else openUnlockPlans(unlockJobId);
  }

  /** The bar's quieter way: Pro, which reads every song whole. */
  function unlockWithPro() {
    void logAnalyticsEvent("unlock_pro_tap");
    openPlans();
  }

  function openUnlockPlans(jobId: string) {
    unlockAsked.current = true;
    navigation.navigate("Upgrade", { unlockJobId: jobId, unlockLine: unlockLine(access) ?? undefined });
  }

  async function spendCredit(jobId: string) {
    if (unlocking) return;
    setUnlocking(true);
    try {
      const job = await transcriptionsApi.unlockSong(jobId);
      void logAnalyticsEvent("unlock_credit");
      haptics.play("success");
      showToast("Unlocked: the whole song.");
      void refreshSubscription(false);
      await openWhole(jobId, job);
    } catch (e) {
      const err = toApiError(e);
      // The credits were spent meanwhile (the website, another phone): buy it instead.
      if (err.code === "BILLING_NO_SONG_CREDITS") {
        void refreshSubscription(false);
        openUnlockPlans(jobId);
        return;
      }
      // A store's 30-second preview stood in for the song: there is no whole song to unlock.
      if (err.code === "TRANS_PREVIEW_NOT_UNLOCKABLE") {
        showDialog({
          title: "This song can't be unlocked",
          message: err.message,
          icon: "problem",
          actions: [
            { label: "Not now", style: "cancel" },
            { label: "Record or upload it", onPress: () => navigation.navigate("Tabs", { screen: "Record" }) },
          ],
        });
        return;
      }
      setUnlockProblem(err.message);
    } finally {
      setUnlocking(false);
    }
  }

  /**
   * The song unlocked: its sheet opened again, whole, in this one's place. `job` is the unlock's own answer when there is
   * one; a sheet opened from the Library is read again from it.
   */
  async function openWhole(jobId: string, job?: TranscriptionJob) {
    unlockAsked.current = false;
    // The phone's copies follow the unlock: the saved sheet re-read is handed to the offline library (`sheetSaved`, so
    // the next open from the Library or Home is the whole sheet, offline too), and the list is read again (its rows'
    // `access` moves their signatures, lib/sheetCache `rowSignature`).
    libraryChanged();
    try {
      if (savedId) {
        const sheet = await libraryApi
          .get(savedId)
          .then(sheetSaved)
          .catch((e) => {
            if (!sourceJobId) throw e;
            return null;
          });
        if (sheet && !sourceJobId) {
          navigation.replace("Result", savedSheetParams(sheet));
          return;
        }
      }
      const j = job?.result ? job : await transcriptionsApi.getJob(jobId);
      if (!j.result) return;
      navigation.replace("Result", {
        result: j.result,
        sourceJobId: jobId,
        savedId,
        title: committedTitle ?? initialTitle,
        proFeatures: j.proFeatures,
        access: j.access,
        writtenSong: j.writtenSong === true || writtenSong || undefined,
        unsaved: awaitingSave || undefined,
        input: sentInput,
        mode: sentMode,
      });
    } catch {
      showDialog({
        title: "Your song is unlocked",
        message: "Open it again from your Library to see the whole sheet.",
        icon: "about",
      });
    }
  }

  // Back from the plans opened for this song: once it is paid for (the job reads whole), it opens whole.
  useFocusEffect(
    useCallback(() => {
      const jobId = unlockJobId;
      if (!unlockAsked.current || !jobId) return;
      let live = true;
      transcriptionsApi
        .getJob(jobId)
        .then((j) => {
          if (live && j.access?.state === "whole") void openWhole(jobId, j);
        })
        .catch(() => undefined);
      return () => {
        live = false;
      };
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [unlockJobId]),
  );

  /**
   * Opened straight from its finished job, which the server filed as it finished (option A, board 12): every choice
   * made here is saved to that copy as it is made, and Save to Library is what puts it in the Library (`keep`).
   */
  const autoSaved = !!fresh && !!initialSavedId;
  /**
   * Filed by the server but not saved by its owner yet (a fresh result, or one reopened from Home's recent results):
   * it stays out of the Library until Save to Library keeps it (`keep`, which marks it opened, as a rename does).
   */
  const [awaitingSave, setAwaitingSave] = useState(!!initialSavedId && (!!fresh || !!unsaved));
  /**
   * Set when a saved sheet was transposed, or given another doh, on the phone while offline: the screen then shows
   * notes the server does not have, so note corrections and parts are not saved from it (they would store moved
   * pitches under the old key). Opening the sheet again, or transposing it online, clears it.
   */
  const movedOffline = useRef(false);
  function blockedByLocalTranspose(): boolean {
    if (!movedOffline.current) return false;
    showDialog({
      title: "Changed on this phone only",
      message: "This sheet was changed while you were offline, so changes to it here aren't saved. Open it again from your Library to edit it.",
      icon: "offline",
    });
    return true;
  }
  /** A change that could not be saved, said plainly, with Try again beside OK rather than OK alone. */
  function failedWithRetry(title: string, e: unknown, retry: () => void) {
    showDialog({
      title,
      message: toApiError(e).message,
      icon: "problem",
      tone: "danger",
      actions: [
        { label: "OK", style: "cancel" },
        { label: "Try again", onPress: retry },
      ],
    });
  }
  /** Which saved sheets are kept on the phone ("Keep offline", or keep-all in Settings). */
  const offlineCopies = useOfflineLibrary();
  const [saving, setSaving] = useState(false);
  /** The player dock's height, so Save to Library floats 12 px over it. */
  const [dockHeight, setDockHeight] = useState(DOCK_HEIGHT_GUESS);
  const [renaming, setRenaming] = useState(false);
  const [exportingType, setExportingType] = useState<"musicxml" | "solfa" | "leadsheet" | "midi" | "pdf" | "backing" | null>(null);
  const scoreRef = useRef<ScoreViewHandle>(null);
  /** The acknowledgement for a linked song; null for a recording. */
  const provider = result.source ? (PROVIDERS[result.source.provider] ?? result.source.provider) : null;
  const credit = result.source
    ? `${result.source.title}${result.source.artist ? ` — ${result.source.artist}` : ""} (${provider})`
    : null;
  /** "1:05–1:35 of 3:33" when a section of the song was chosen; null for the whole song or a recording. */
  const section = result.source ? sectionOf(result.source) : null;

  // ── Key override (F-03) ────────────────────────────────────────────────────
  // Solfa is movable-do, so a key change re-labels the existing notes — it
  // never re-transcribes. The syllables update locally the instant the user
  // taps, and the choice is persisted only for transcriptions already saved.
  const [key, setKey] = useState(result.key);
  const [pickingKey, setPickingKey] = useState(false);
  const [rekeying, setRekeying] = useState(false);
  /**
   * When the worker was unsure of the doh: the other keys the voice fits nearly as well, each with
   * the notes written in its scale. Asked once, on the sheet as it came back; answering, re-keying,
   * transposing or correcting a note puts the question away.
   */
  const [doubt, setDoubt] = useState<KeyAlternative[]>(() =>
    dohChoices(result.key, result.notes, result.keyAlternatives, (k) => {
      const parsed = parseKey(k);
      return parsed ? dohPitchClass(parsed) : null;
    }),
  );

  /**
   * "Is this Amazing Grace? Use the hymnbook version." The worker recognised a hymn we hold; the match
   * carries its published score in the key that was sung. Asked once, before saving; taking it makes the
   * sheet the hymnbook version, and `hymnSource` then credits it (on a saved sheet, from the library).
   */
  const [hymnAnswered, setHymnAnswered] = useState(false);
  /** "Which hymn is it?" is open: the hymns sung to the matched tune. */
  const [pickingHymn, setPickingHymn] = useState(false);
  /** Which question above the sheet is opened out; both start folded to one row. */
  const [openQuestion, setOpenQuestion] = useState<"hymn" | "doh" | null>(null);

  // ── Transpose for my choir ────────────────────────────────────────────────
  // The one edit that moves the notes. After it, the *baseline* the corrections are
  // judged against is the transposed sheet, not the worker's — otherwise every note
  // would count as a correction and "Discard" would silently undo the transposition.
  const [baseline, setBaseline] = useState<{ notes: NoteEvent[]; key: string; solfaLines: string[] }>({
    notes: result.notes,
    key: result.key,
    solfaLines: result.solfaLines,
  });
  const [semitones, setSemitones] = useState(0);
  const [transposing, setTransposing] = useState(false);
  const [parts, setParts] = useState<Parts | null>(result.parts ?? null);
  const [partsMusicXml, setPartsMusicXml] = useState(result.partsMusicXml ?? "");
  const [harmonising, setHarmonising] = useState(false);
  /** The chords heard under the tune (chords mode, songs with accompaniment); transposed with it. */
  const [chords, setChords] = useState<ChordSymbol[] | null>(result.chords?.length ? result.chords : null);

  // ── Rehearsal mix ─────────────────────────────────────────────────────────
  const [voiceOn, setVoiceOn] = useState<Record<VoiceName, boolean>>({ soprano: true, alto: true, tenor: true, bass: true });

  // ── Learn my part ─────────────────────────────────────────────────────────
  // While it is open the player sounds every part at the practice levels and the practice speed
  // (lib/practice.ts); closing it gives the player back to the mix above.
  const [practising, setPractising] = useState(false);
  const [practicePart, setPracticePart] = useState<VoiceName>("soprano");
  const [practiceBalance, setPracticeBalance] = useState<Balance>("balance");
  const [practiceSpeed, setPracticeSpeed] = useState(1);
  /** The loop starts on its default the first time only; Rehearse's speed comes back on close. */
  const practiceSeen = useRef(false);
  const rateBeforePractice = useRef(1);

  // ── Lyrics & sharing ─────────────────────────────────────────────────────
  // A song's heard words (the worker's Whisper, `result.words`) start the lyrics when none were typed (lib/songWords).
  const startLyrics = useMemo(() => startingLyrics(result.lyrics, result.words), [result.lyrics, result.words]);
  const [lyrics, setLyrics] = useState(startLyrics);
  /** The words the stave prints: the Lyrics box's once typing pauses, so the engraver is not asked to redraw on every key. */
  const [staveWords, setStaveWords] = useState(startLyrics);
  useEffect(() => {
    const t = setTimeout(() => setStaveWords(lyrics), 600);
    return () => clearTimeout(t);
  }, [lyrics]);
  /** "Fix a note" (lib/sheetEdit): the words typed, what the last one did (or why not), and each change to undo. */
  const [fixText, setFixText] = useState("");
  const [fixSaid, setFixSaid] = useState<string | null>(null);
  const [fixUndo, setFixUndo] = useState<{ draft: Draft; said: string }[]>([]);
  const committedLyrics = useRef(startLyrics);
  const [shareToken, setShareToken] = useState<string | null>(result.shareToken ?? null);
  const [sharing, setSharing] = useState(false);
  const [tempo, setTempo] = useState(result.tempo);
  const [pickingTempo, setPickingTempo] = useState(false);
  const [timeSignature, setTimeSignature] = useState(result.timeSignature);
  const [pickingMeter, setPickingMeter] = useState(false);

  // Solfa is the product's headline output; the stave is the familiar cross-check.
  // Both read from the same `view.notes`, so a key change relabels one and
  // re-places the other from the identical data.
  const [notationView, setNotationView] = useState<"solfa" | "staff">("solfa");

  // ── Tap-to-correct (F-07) ──────────────────────────────────────────────────
  // The note list is the source of truth for both notation views and for
  // playback, so a correction lives here and everything downstream re-derives
  // from it. Route params keep the pristine list, which is what makes discarding
  // free — nothing has to be re-fetched to get back to the model's version.
  const [draft, setDraft] = useState<Draft>(() => pristine(result.notes));
  /** Index being edited; `null` closes the sheet. */
  const [editing, setEditing] = useState<number | null>(null);
  /** Frozen when a guided review starts, so fixing a note doesn't reshuffle the path. */
  const [reviewQueue, setReviewQueue] = useState<number[] | null>(null);
  /** Last draft the server acknowledged — the rollback target if a correction fails to save. */
  const persisted = useRef<Draft>(draft);
  // ── The song's backing (boards o-backing O1–O3) ───────────────────────────
  /**
   * The band with the voice taken out, played quietly under the solfa: a fresh job's while the server holds it, an
   * upload's kept with its sheet, never a pasted link's once the sheet is closed. Its clock is fixed with the screen:
   * the tempo it was heard at, its beat 0 and its beat times, as they came.
   */
  const fromLink = savedFromLink ?? !!result.source;
  /** There is a backing to play and a way to it: sent inline, the job's (fresh), or kept with an upload's sheet. */
  const backingAvailable =
    !!result.backingAudioBase64 || (!!result.hasBacking && (!!sourceJobId || (!!initialSavedId && !fromLink)));
  const songClock = useMemo<BeatClock | null>(
    () => {
      if (!backingAvailable) return null;
      const heard = { tempo: result.tempo, beatOriginSec: result.beatOriginSec ?? 0, beatTimesSec: result.beatTimesSec ?? null };
      return { ...heard, ...moveClock(heard, barMove) };
    },
    // From the route params, fixed for the screen's life, and moved only with the bar line.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [barMove],
  );
  /** Semitones from the song's key; the backing plays only at 0. A transposition made on this phone counts too. */
  const [transposedBy, setTransposedBy] = useState(savedTransposedBy ?? 0);
  const [hymnSource, setHymnSource] = useState<HymnCredit | null>(result.hymn ?? null);
  /**
   * The clock the solfa is rendered on: the song's, so a song with its own beat times has the piano where the band
   * plays each beat (lib/backingClock `onSongClock`; the notes as written when there are none). A hymnbook version is
   * the book's notes, not the take's, so it keeps its own even beats.
   */
  const timingClock = hymnSource ? null : songClock;
  /**
   * The melody as the player plays it: on the timing clock (the same notes, unbent, on every other sheet). A recipe, not
   * the audio: the player makes it in slices and keeps it (lib/melodyAudio), so no tap waits for the piano.
   */
  function renderMelody(notes: readonly NoteEvent[], bpm: number, clock: BeatClock | null = timingClock): VoicesSource | null {
    // Pay per song: a free part's or a rough sheet's playback is its first seconds of the recording only (R20).
    return voicesSource([{ notes: onSongClock(playable(notes), clock), gain: 1 }], bpm);
  }

  /**
   * What the player plays; re-made when the notes change. Always the phone's piano, never the server's
   * `audioPreviewBase64`: that is the old additive voice, and the piano must not change underfoot between the first
   * play and the first edit. A recipe: the player makes the audio without holding the screen (lib/melodyAudio).
   */
  const [preview, setPreview] = useState<VoicesSource | null>(() => renderMelody(result.notes, result.tempo));

  // Counts deletions as well as pitch changes: both are corrections the exported
  // score doesn't know about, and both are what "Discard" would undo. Zero means
  // the list is byte-for-byte the model's, even if the user has been busy.
  const correctedCount = useMemo(
    () =>
      draft.notes.filter((n, i) => n !== baseline.notes[draft.origins[i]]).length +
      (baseline.notes.length - draft.notes.length),
    [draft, baseline.notes],
  );
  const edited = correctedCount > 0;
  const hymnAsk = edited
    ? null
    : hymnOffer(result.hymnMatch, { saved: !!savedId && !autoSaved, answered: hymnAnswered || !!hymnSource, hasParts: !!parts });

  /** How the tune starts in each doh on offer: the rewrite a tap on it makes (board m-ux-medium P1e). */
  const dohPreviews = useMemo(
    () =>
      doubt.map((choice) => ({
        choice,
        opening: openingBars(
          deriveSolfa(writeInKey(baseline.notes, choice), choice.key, timeSignature, result.chromaticSpelling ?? "direction").notes,
          timeSignature,
        ),
      })),
    [doubt, baseline.notes, timeSignature, result.chromaticSpelling],
  );

  const [solfaStyle, setSolfaStyle] = useState<SolfaStyle>("bars");
  /** The Layout menu (board n-ux-low Q1b) is open. */
  const [choosingLayout, setChoosingLayout] = useState(false);
  /** A reading chosen on this visit, which the remembered one arriving late must not undo. */
  const viewChosen = useRef(false);
  /**
   * The remembered reading has been looked up (audit L66). Until then the notation holds its place blank: drawn as
   * Solfa first, a Staff reader's sheet flipped to the stave a moment later. The read takes milliseconds.
   */
  const [viewRead, setViewRead] = useState(false);
  useEffect(() => {
    let live = true;
    AsyncStorage.getItem(NOTATION_VIEW_KEY)
      .then((v) => {
        if (!live || viewChosen.current || !v || !NOTATION_VIEWS.includes(v)) return;
        if (v === "staff") setNotationView("staff");
        else setSolfaStyle(v as SolfaStyle);
      })
      .catch(() => undefined)
      .finally(() => {
        if (live) setViewRead(true);
      });
    return () => {
      live = false;
    };
  }, []);
  const hasLyrics = lyrics.trim().length > 0;
  useEffect(() => {
    if (!hasLyrics && solfaStyle === "hymn") setSolfaStyle("grid");
  }, [hasLyrics, solfaStyle]);

  // The server already labelled the original key, so trust its output until
  // the user actually overrides — that keeps the fresh-transcription path
  // byte-identical to what the worker produced.
  const view = useMemo(() => {
    const derived = deriveSolfa(
      draft.notes,
      key,
      timeSignature,
      result.chromaticSpelling ?? "direction",
    );
    if (key === baseline.key && timeSignature === result.timeSignature && !edited) {
      return {
        notes: baseline.notes,
        solfaLines: baseline.solfaLines,
        curwenLines: derived.curwenLines,
      };
    }
    return derived;
  }, [
    draft.notes,
    edited,
    key,
    baseline,
    result.timeSignature,
    timeSignature,
    result.chromaticSpelling,
  ]);

  const hymn = useMemo(
    () => (hasLyrics ? hymnRows(view.notes, lyrics, timeSignature, 4, divisionsFor(view.notes)) : []),
    [hasLyrics, view.notes, lyrics, timeSignature],
  );

  /** Each layout's sample in the Layout menu: the tune's own first bar as that layout writes it. */
  const layoutSamples = useMemo<LayoutSamples>(() => {
    const bar = (solfa: string | null) => (solfa ? { solfa } : null);
    return {
      bars: bar(firstBarSyllables(view.notes, timeSignature)),
      grid: bar(firstBarOf(view.solfaLines)),
      curwen: bar(firstBarOf(view.curwenLines)),
      hymn: hasLyrics ? firstHymnBar(hymn) : null,
    };
  }, [view, timeSignature, hasLyrics, hymn]);

  /** "Use the hymnbook version?": the take's opening and the hymnbook's, each in its own meter. */
  const hymnPreview = useMemo(() => {
    if (hymnAsk !== "version" || !result.hymnMatch) return null;
    const sheet = hymnbookSheet(result.hymnMatch, tempo);
    if (!sheet) return null;
    const book = deriveSolfa(sheet.notes, sheet.key, sheet.timeSignature, result.chromaticSpelling ?? "direction").notes;
    return {
      yours: openingBars(view.notes, timeSignature),
      yoursMeter: timeSignature,
      book: openingBars(book, sheet.timeSignature),
      bookMeter: sheet.timeSignature,
    };
  }, [hymnAsk, result.hymnMatch, result.chromaticSpelling, tempo, view.notes, timeSignature]);

  /** The parts' solfa lines, labelled for the current key. */
  const partsView = useMemo(() => {
    if (!parts) return null;
    const out: { name: VoiceName; part: TranscriptionPart; lines: string[] }[] = [];
    const reference = partReference(parts, view.notes);
    for (const name of VOICES) {
      const part = parts[name];
      if (part) out.push({ name, part, lines: partLines(name, part, reference, key, timeSignature) });
    }
    return out.length > 0 ? out : null;
  }, [parts, view.notes, key, timeSignature]);

  const barCount = useMemo(() => barCountOf(view.notes, timeSignature), [view.notes, timeSignature]);
  const hasParts = !!partsView;

  /** The syllable each note carries, for the sheet and for Rehearse's line of words. */
  const lyricsUnder = useMemo(
    () => (hasLyrics ? lyricsUnderNotes(view.notes, lyrics) : null),
    [hasLyrics, view.notes, lyrics],
  );

  // ── Layout state for the sheet's surfaces ───────────────────────────────────
  // One panel under the action row at a time; parts heard from a choir open on
  // arrival, since they are half of what was transcribed.
  const [panel, setPanel] = useState<Panel | null>(result.parts && !guest ? "parts" : null);
  const [naming, setNaming] = useState(false);
  const [rehearsing, setRehearsing] = useState(false);
  /** A guest's "Keep this sheet" card, pinned under the player: its height lifts the dock and the sheet's end. */
  const [keepHeight, setKeepHeight] = useState(0);

  // The rehearsal mix: the tune plus whichever parts are switched on, re-rendered when
  // any of them changes. Without parts the player keeps the melody preview above.
  useEffect(() => {
    if (!hasParts || !parts || freeTakeParts) return;
    if (practising) {
      // My part at its own level, the others by the balance; slower is the notes played slower.
      const lv = levels(partsOf(parts), practicePart, practiceBalance);
      const mix: SynthVoice[] = partsOf(parts)
        .filter((v) => lv[v]! > 0)
        .map((v) => ({
          notes: onSongClock(playable(v === "soprano" ? partReference(parts, view.notes) : parts[v]!.notes), timingClock),
          gain: (v === "soprano" ? 1 : 0.8) * lv[v]!,
        }));
      setPreview(voicesSource(mix, practiceTempo(tempo, practiceSpeed)));
      return;
    }
    // The tune is the soprano: the parts' own when written (a man's tune sits an octave up there,
    // over the alto, tenor and bass written for it), the melody otherwise.
    const voices: SynthVoice[] = [{ notes: onSongClock(playable(voiceOn.soprano ? partReference(parts, view.notes) : []), timingClock), gain: 1 }];
    for (const name of VOICES) {
      if (name === "soprano" || !voiceOn[name] || !parts[name]) continue;
      voices.push({ notes: onSongClock(playable(parts[name].notes), timingClock), gain: 0.8 });
    }
    setPreview(voicesSource(voices, tempo));
  }, [hasParts, parts, freeTakeParts, voiceOn, view.notes, tempo, practising, practicePart, practiceBalance, practiceSpeed, timingClock, playable]);

  // The cut follows the access: an ad that opens a free part's or rough sheet's playback (or an unlock) remakes the
  // tune's recipe from the notes now on screen. The parts' mix above remakes itself on `playable`.
  const playKey = `${access?.state ?? ""}:${access?.playbackOpen ? 1 : 0}:${access?.freeSeconds ?? ""}`;
  const playKeySeen = useRef(playKey);
  useEffect(() => {
    if (playKeySeen.current === playKey) return;
    playKeySeen.current = playKey;
    if (!hasParts || freeTakeParts) setPreview(renderMelody(view.notes, tempo));
    // Only when the access moves: every edit sets its own recipe.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [playKey]);

  const activeSolfaLines = useMemo(() => {
    return solfaStyle === "curwen" && view.curwenLines.length > 0
      ? view.curwenLines
      : view.solfaLines;
  }, [solfaStyle, view.curwenLines, view.solfaLines]);

  // The chords, with each root's syllable read in the key on screen: a key override relabels the
  // solfa under a chord exactly as it relabels the tune (the letter name stays — the sound did not move).
  const chordView = useMemo(() => {
    if (!chords) return null;
    const parsed = parseKey(key);
    const dohPc = parsed ? dohPitchClass(parsed) : null;
    return chords.map((ch) => ({
      ...ch,
      solfa: dohPc === null ? ch.solfa : syllable(60 + ch.root, dohPc, 60).solfa,
    }));
  }, [chords, key]);

  /** One chord line per grid solfa line, character-aligned with the bars below. Grid layout only. */
  const chordLines = useMemo(
    () => (chordView && solfaStyle === "grid" ? chordRows(chordView, view.solfaLines, timeSignature, divisionsFor(view.notes)) : null),
    [chordView, solfaStyle, view.solfaLines, timeSignature],
  );

  const lowCount = useMemo(
    () => view.notes.filter((n) => n.conf < 0.5).length,
    [view.notes],
  );

  // The backing's switch and balance (per phone), what the dock says about it, and its file.
  const backingPrefs = useBackingPrefs();
  const dataSaver = useDataSaver();
  /**
   * The banner under the player on a hymn opened from the Hymns tab (lib/adRules `hymnBannerUnit`): never on the
   * person's own sheets. Its height lifts the dock, the Save button and the sheet's end, so it covers nothing.
   */
  const hymnAdUnit = guest || example ? null : hymnBannerUnit(
    { showAds: subscription?.showAds, bannerUnitId: subscription?.adHymnBannerUnitId ?? subscription?.adBannerUnitId },
    { openedFrom, dataSaver },
  );
  const [hymnAdRoom, setHymnAdRoom] = useState(0);
  const adRoom = hymnAdUnit ? hymnAdRoom : 0;
  /** Play was pressed on this screen: on Data saver that is when the backing is fetched. */
  const [playedOnce, setPlayedOnce] = useState(false);
  const backingFacts = {
    available: backingAvailable,
    gone: false,
    fromLink,
    reopened: !!initialSavedId && !fresh,
    transposedBy,
    hymnbook: !!hymnSource,
    originalKey: shiftKeyName(key, -transposedBy),
  };
  const wantBacking =
    backingPrefs.on && backingCanPlay(backingRows(backingFacts)) && (backingLoadsBeforePlay(dataSaver) || playedOnce);
  const backingOrigin = useMemo<BackingOrigin | null>(
    () =>
      backingAvailable
        ? {
            jobId: sourceJobId,
            savedId: initialSavedId,
            savedKeepsIt: !fromLink,
            inlineBase64: result.backingAudioBase64 || undefined,
          }
        : null,
    // From the route params: fixed for the screen's life.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [],
  );
  const backingFile = useBackingFile(backingOrigin, wantBacking);
  const rows = backingRows({ ...backingFacts, gone: backingFile.state === "gone" });
  /** Export's "Download backing track": the account's own sheet that keeps one, never a guest's preview or the example. */
  const canDownloadBacking =
    !guest && !example && backingDownloadable({ ...backingFacts, gone: backingFile.state === "gone", writtenSong: !!writtenSong });
  const retryBacking = backingFile.retry;

  // ── The practice groove (Write a song's grooves) ─────────────────────────
  /** A loop made for this saved sheet, played in the backing's place (lib/groove); null when it keeps none. */
  const [groove, setGroove] = useState<SheetGroove | null>(initialGroove ?? null);
  /** Bumped when a new groove is made, so its new file is fetched. */
  const [grooveVersion, setGrooveVersion] = useState(0);
  const [band, setBand] = useState<Band>(initialGroove ? "groove" : "backing");
  const [grooveOpen, setGrooveOpen] = useState(false);
  const musicHome = useMusicHome(guest || example ? null : user?.id);
  const grooveMeterFits = timeSignature === "4/4" || timeSignature === "3/4";
  const grooveBand = band === "groove" && !!groove && grooveMeterFits;
  const grooveFile = useGrooveFile(
    savedId,
    groove ? String(grooveVersion) : null,
    // As the backing: on Data saver it is fetched on the first Play.
    grooveBand && backingPrefs.on && (backingLoadsBeforePlay(dataSaver) || playedOnce),
  );
  /** Without the song's own clock the groove keeps the sheet's tempo from its first bar line. */
  const grooveClock = useMemo<BeatClock>(() => timingClock ?? { tempo, beatOriginSec: 0 }, [timingClock, tempo]);
  const onGrooveMade = useCallback((g: SheetGroove) => {
    setGroove(g);
    setGrooveVersion((v) => v + 1);
    setBand("groove");
    backingPrefs.setOn(true);
    setGrooveOpen(false);
    showToast("Your groove is ready. Press play.");
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const song: SongBacking | null = useMemo(
    () =>
      grooveBand && groove
        ? {
            clock: grooveClock,
            uri: grooveFile.uri,
            active: backingPrefs.on,
            balance: backingPrefs.balance,
            groove: { meter: timeSignature, bars: groove.bars, grooveBpm: groove.bpm },
            onPlay: () => setPlayedOnce(true),
          }
        : timingClock
        ? {
            clock: timingClock,
            uri: backingFile.uri,
            active: backingPrefs.on && backingCanPlay(rows),
            balance: backingPrefs.balance,
            onPlay: () => {
              setPlayedOnce(true);
              retryBacking();
            },
          }
        : null,
    [
      timingClock,
      backingFile.uri,
      backingPrefs.on,
      backingPrefs.balance,
      rows.kind,
      retryBacking,
      grooveBand,
      groove,
      grooveClock,
      grooveFile.uri,
      timeSignature,
    ],
  );

  // One player for the dock and Rehearse; the note it reports drives the sheet's
  // highlight and the stave's cursor.
  const practice = usePractice(
    preview,
    view.notes,
    practising ? practiceTempo(tempo, practiceSpeed) : tempo,
    timeSignature,
    barCount,
    song,
  );

  /** The parts Learn my part offers, each labelled from the soprano's doh, as the parts panel is. */
  const practiceParts = useMemo(() => {
    if (!parts) return null;
    const reference = partReference(parts, view.notes);
    const out: Partial<Record<VoiceName, NoteEvent[]>> = {};
    for (const v of partsOf(parts)) out[v] = labelPart(v === "soprano" ? reference : parts[v]!.notes, reference, key);
    return out;
  }, [parts, view.notes, key]);

  async function openPractice() {
    // A free part, a rough sheet or a locked take has no Learn my part: its way on is the unlock, or Pro.
    if (!partsPracticeOpen) {
      if (songCut) startUnlock();
      else openPlans();
      return;
    }
    let remembered: string | null = null;
    try {
      remembered = await AsyncStorage.getItem(PRACTICE_PART_KEY);
    } catch {
      // unreadable: the tune is the default
    }
    setPracticePart(choosePart(parts ? partsOf(parts) : ["soprano"], remembered));
    if (!practiceSeen.current) {
      practiceSeen.current = true;
      const range = defaultRange(barCount);
      practice.setLoopFrom(range.from);
      practice.setLoopTo(range.to);
    }
    rateBeforePractice.current = practice.rate;
    practice.pause();
    practice.setRate(1);
    practice.setLoopOn(true);
    setPractising(true);
    void logAnalyticsEvent("practice_started");
  }

  function closePractice() {
    practice.pause();
    practice.setLoopOn(false);
    practice.setRate(rateBeforePractice.current);
    setPractising(false);
  }

  // The lock can land after the sheet opened (billing answered late, fail-open until then): what plays stops.
  useEffect(() => {
    if (!locked) return;
    if (practising) closePractice();
    else practice.pause();
    setRehearsing(false);
    // Only when the lock turns on.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [locked]);

  function choosePracticePart(v: VoiceName) {
    setPracticePart(v);
    AsyncStorage.setItem(PRACTICE_PART_KEY, v).catch(() => undefined);
    void logAnalyticsEvent("practice_part", { part: v });
  }

  /** Marking a take is Pro, as Sing is; practising is free. */
  function practiceUpsell() {
    // A guest's preview is in the signed-out stack, which has no Upgrade (audit L75: the tap went nowhere): the way on
    // is an account, as the card pinned under the sheet offers, once Learn my part has gone.
    if (guest) {
      showDialog({
        title: "Marking your singing is Pro",
        message: "Keep practising here. Create a free account to keep this sheet; with Pro, sing your part back and see every note marked.",
        icon: "pro",
        tone: "premium",
        actions: [
          { label: "Not now", style: "cancel" },
          {
            label: "Create a free account",
            onPress: () => {
              closePractice();
              setTimeout(
                () => (navigation as unknown as NativeStackNavigationProp<AuthStackParams>).navigate("Register"),
                MODAL_HANDOVER_MS,
              );
            },
          },
        ],
      });
      return;
    }
    showDialog({
      title: "Marking your singing is Pro",
      message: "Keep practising free. With Pro, sing your part back and see every note marked: in tune, close, or off.",
      icon: "pro",
      tone: "premium",
      actions: [
        { label: "Not now", style: "cancel" },
        { label: "See Pro plans", onPress: () => navigation.navigate("Upgrade") },
      ],
    });
  }
  /** Note the player is sounding, −1 when stopped. */
  const playingNote = practice.currentNoteIndex;

  /** null parks the cursor off the page, which is what "not playing" should look like. */
  const cursorBeat = view.notes[playingNote]?.startBeat ?? null;

  /**
   * The score as it stands now, for export. `result.musicXml` is the worker's
   * engraving of the *original* transcription, so it knows nothing about a
   * correction or a key override — this is generated from the same note list the
   * stave draws, which is what lets the export claim to match the screen. The
   * words are the Lyrics box's, laid one syllable a note as the solfa grid lays
   * them, so a corrected word is the one printed under the staff.
   */
  const scoreXml = useMemo(
    () =>
      buildMusicXml(
        view.notes,
        resolveKeySignature(key),
        timeSignature,
        { title: committedTitle || title, lyrics: true, words: lyrics },
      ) ?? "",
    [view.notes, key, timeSignature, committedTitle, title, lyrics],
  );

  // A corrected note is the user's, not the model's, so the headline figure has
  // to move with it — the same mean over the note confidences that the worker
  // reports, rounded the same way, so a corrected result stays comparable.
  const overallConfidence = useMemo(
    () =>
      edited
        ? Math.round(
            (draft.notes.reduce((sum, n) => sum + n.conf, 0) /
              draft.notes.length) *
              1000,
          ) / 1000
        : hymnSource
          ? 1 // the hymnbook version: published notes, nothing in doubt
          : result.overallConfidence,
    [draft.notes, edited, result.overallConfidence, hymnSource],
  );

  // ── Shown at once, sent after its Undo (board m-ux-medium P1e) ──────────────
  /** The sheet as it stands, for an Undo to put back. */
  function sheetState(): SheetState {
    return {
      baseline,
      draft,
      persisted: persisted.current,
      key,
      timeSignature,
      tempo,
      lyrics,
      chords,
      parts,
      partsMusicXml,
      preview,
      doubt,
      hymnSource,
      hymnAnswered,
      transposedBy,
      barMove,
    };
  }

  function applySheet(next: SheetState) {
    setBaseline(next.baseline);
    setDraft(next.draft);
    persisted.current = next.persisted;
    setKey(next.key);
    setTimeSignature(next.timeSignature);
    setTempo(next.tempo);
    setLyrics(next.lyrics);
    setChords(next.chords);
    setParts(next.parts);
    setPartsMusicXml(next.partsMusicXml);
    setPreview(next.preview);
    setDoubt(next.doubt);
    setHymnSource(next.hymnSource);
    setHymnAnswered(next.hymnAnswered);
    setTransposedBy(next.transposedBy);
    setBarMove(next.barMove);
  }

  /** The change still held behind its Undo toast, if any. */
  const held = useRef<Held | null>(null);
  function hold(message: string, change: HeldChange, icon: IconName) {
    held.current = holdWithUndo(message, change, icon);
  }
  /**
   * A change still held is sent before anything else on the sheet changes or is saved: its Undo would otherwise take
   * the later edit with it, and its write would land on top of it.
   */
  function settleHeld() {
    held.current?.settle();
    held.current = null;
  }
  // Leaving the screen sends it: an Undo can only put back a sheet that is still open.
  useEffect(() => () => settleHeld(), []);

  /**
   * A change Notes applied to this sheet while this screen was behind it ("Ask Notes about this sheet"), taken in when
   * it is back in front, so the sheet shows it and a later edit here never puts the old notes back. Notes changes only
   * notes (Fix a note's phrases), so only while the key and meter are this screen's; a change held on this phone only
   * (`movedOffline`) is left alone. Read through a ref, so the focus listener always sees the sheet as it is now.
   */
  const changedBehind = useRef<NoteEvent[] | null>(null);
  const takeChangedBehind = useRef(() => {});
  takeChangedBehind.current = () => {
    const notes = changedBehind.current;
    changedBehind.current = null;
    if (!notes?.length || movedOffline.current) return;
    const now = draft.notes;
    const same = notes.length === now.length && notes.every((n, i) =>
      n.pitchMidi === now[i]!.pitchMidi && n.startBeat === now[i]!.startBeat && n.durBeats === now[i]!.durBeats);
    if (same) return;
    settleHeld();
    const next = realign(deriveSolfa(notes, key, timeSignature, result.chromaticSpelling ?? "direction").notes, draft);
    persisted.current = next;
    setFixUndo([]);
    setFixSaid(null);
    setDraft(next);
    setPreview(renderMelody(next.notes, tempo));
    // A sheet corrected by hand is not asked which doh or which hymn it is: either answer would undo the correction.
    setDoubt([]);
    setHymnAnswered(true);
  };
  useEffect(() => {
    const offEvents = onSheetEvent((e) => {
      if (e.type === "saved" && e.sheet.id === savedId && !navigation.isFocused()) {
        changedBehind.current =
          e.sheet.key === key && e.sheet.timeSignature === timeSignature ? e.sheet.notes ?? null : null;
      }
    });
    const offFocus = navigation.addListener("focus", () => takeChangedBehind.current());
    return () => {
      offEvents();
      offFocus();
    };
  }, [savedId, navigation, key, timeSignature]);

  /**
   * Keeps a sheet the server filed (Save to Library on a fresh result): marks it opened, so it joins the Library, under
   * the name typed if there is one. Its changes were saved as they were made. Resolves to its id, or null.
   */
  async function keep(): Promise<string | null> {
    const id = savedId;
    if (!id) return null;
    settleHeld();
    setSaving(true);
    try {
      const named = title.trim();
      if (named && named !== committedTitle) {
        const kept = await renameSheet(id, named);
        if (kept) setCommittedTitle(kept);
      }
      await libraryApi.markOpened(id);
      setAwaitingSave(false);
      haptics.play("success");
      logAppEvent("sheet_saved", { sheet: id, filed: true, parts: Boolean(parts) });
      // The third save may bring Google's review card, a moment after this toast.
      void rating.recordSave();
      showToast("Saved to your Library", savedNext());
      return id;
    } catch (e) {
      failedWithRetry("Could not save", e, () => void keep());
      return null;
    } finally {
      setSaving(false);
    }
  }

  /**
   * The saved toast's one action, a step on rather than back (audit L70): Practise, as the dock's opens it, wherever the
   * dock would play it. Renaming stays a tap on the title.
   */
  function savedNext() {
    return preview && !locked ? { action: { label: "Practise", onPress: practiseNow } } : undefined;
  }

  /**
   * Saves the sheet to the Library. Resolves to its id, or null when it could not be saved (and the dialog said why).
   * `offerNext`: saved by the one tap on Save to Library, under the title shown, so the toast offers the next step
   * (Practise).
   */
  async function save({ offerNext = false }: { offerNext?: boolean } = {}): Promise<string | null> {
    settleHeld();
    setSaving(true);
    try {
      const saved = await libraryApi.save({
        title: title.trim() || `${key} transcription`,
        key,
        tempoBpm: tempo,
        timeSignature,
        musicXml: scoreXml || result.musicXml,
        notes: view.notes,
        overallConfidence,
        sourceJobId,
        lyrics: lyrics.trim(),
        parts: parts ?? undefined,
        partsMusicXml: partsMusicXml || undefined,
        chords: chords ?? undefined,
        hymnSlug: hymnSource?.slug ?? null,
        transposedBy,
      });
      committedLyrics.current = lyrics.trim();
      setSavedId(saved.id);
      setCommittedTitle(saved.title);
      // Corrections rode along in the payload, so the server is now level with
      // the draft and a later edit only has to send the difference.
      persisted.current = draft;
      // Fired here rather than from the button's press-in: the success pattern
      // means "it happened", and on press-in nothing has happened yet.
      haptics.play("success");
      logAppEvent("sheet_saved", { sheet: saved.id, parts: Boolean(parts) });
      // The third save may bring Google's review card, a moment after this toast.
      void rating.recordSave();
      showToast(
        "Saved to your Library",
        offerNext ? savedNext() : undefined,
      );
      return saved.id;
    } catch (e) {
      failedWithRetry("Could not save", e, () => void save({ offerNext }));
      return null;
    } finally {
      setSaving(false);
    }
  }

  async function applyKey(next: string) {
    settleHeld();
    setPickingKey(false);
    setDoubt([]);
    if (sameKey(next, key)) return;

    const previous = key;
    setKey(next); // re-label immediately — no round-trip needed to read solfa
    logAppEvent("key_changed", { from: previous, to: next, saved: Boolean(savedId) });

    if (!savedId) return; // unsaved: the key travels with the save payload
    setRekeying(true);
    try {
      await libraryApi.updateKey(savedId, next);
    } catch (e) {
      if (isNetworkCode(toApiError(e).code)) {
        // Offline: solfa is movable-do, so reading it in another doh needs nothing from the server.
        // The relabel stays on screen; the saved sheet keeps its key until this is done online.
        showDialog({
          title: "You're offline",
          message: `Showing it with doh in ${next} for now. The saved sheet stays in ${previous} — change the key again when you're online to keep it.`,
          icon: "offline",
        });
        return;
      }
      setKey(previous); // the label would otherwise disagree with the server
      failedWithRetry("Could not change key", e, () => void applyKey(next));
    } finally {
      setRekeying(false);
    }
  }

  /**
   * The answer to "which doh is it?". Another doh brings its own pitches — a note the singer left
   * between two scale tones is written as that key's tone — so it is the sheet as heard in that key,
   * not a correction: the baseline moves with it, as it does for a transposition. Shown at once with
   * "Doh is D now · Undo"; a saved sheet is written when the toast leaves, so Undo sends nothing.
   */
  function chooseDoh(choice: KeyAlternative | null) {
    if (!choice) {
      setDoubt([]);
      return;
    }
    settleHeld();
    const before = sheetState();
    const relabelled = deriveSolfa(
      writeInKey(baseline.notes, choice), choice.key, timeSignature, result.chromaticSpelling ?? "direction");
    applySheet({
      ...before,
      baseline: { notes: relabelled.notes, key: choice.key, solfaLines: relabelled.solfaLines },
      draft: pristine(relabelled.notes),
      persisted: pristine(relabelled.notes),
      key: choice.key,
      preview: renderMelody(relabelled.notes, tempo),
      doubt: [],
    });
    haptics.play("success");
    const id = savedId;
    hold(
      dohNowLine(dohLetter(choice.key)),
      {
        commit: async () => {
          if (!id) return; // unsaved: the key and notes travel with the save payload
          setRekeying(true);
          try {
            await libraryApi.updateNotes(id, relabelled.notes);
            await libraryApi.updateKey(id, choice.key);
          } catch (e) {
            if (isNetworkCode(toApiError(e).code)) {
              // Offline, as a re-key: the doh stays on screen, and the saved sheet keeps its own until this is done
              // online. Its notes are now ones the server does not have, so edits here are not saved from it.
              movedOffline.current = true;
              showDialog({
                title: "You're offline",
                message: `Showing it with doh in ${dohLetter(choice.key)} for now. The saved sheet stays with doh in ${dohLetter(before.key)} until you choose again online.`,
                icon: "offline",
              });
              return;
            }
            applySheet(before);
            failedWithRetry("Could not change the doh", e, () => chooseDoh(choice));
          } finally {
            setRekeying(false);
          }
        },
        undo: () => applySheet(before),
      },
      "solfa",
    );
  }

  /**
   * The answer to "Use the hymnbook version?". Yes swaps the sheet for the hymn's published score — its
   * notes, rhythm, time signature and pickup, already in the key that was sung, at the pace it was sung,
   * with the first verse under it when no words were typed. Like another doh, it is the sheet, not a
   * correction: the baseline moves with it. What was read against the old beats (the chords) goes.
   * Shown at once with "Hymnbook version in · Undo"; Undo puts back the take as heard, its chords and the question.
   */
  function chooseHymnbook(take: boolean, setting?: HymnSetting) {
    logAppEvent("hymnbook_answered", { take, hymn: setting?.slug ?? result.hymnMatch?.slug });
    const sheet = take && result.hymnMatch ? hymnbookSheet(result.hymnMatch, tempo, setting) : null;
    if (!sheet) {
      setHymnAnswered(true);
      return;
    }
    settleHeld();
    const before = sheetState();
    const relabelled = deriveSolfa(sheet.notes, sheet.key, sheet.timeSignature, result.chromaticSpelling ?? "direction");
    applySheet({
      ...before,
      baseline: { notes: relabelled.notes, key: sheet.key, solfaLines: relabelled.solfaLines },
      draft: pristine(relabelled.notes),
      persisted: pristine(relabelled.notes),
      key: sheet.key,
      timeSignature: sheet.timeSignature,
      tempo: sheet.tempo,
      lyrics: !lyrics.trim() && sheet.lyrics ? sheet.lyrics : lyrics,
      chords: null,
      // The hymnbook's notes keep their own even beats (they are not the take's), as `timingClock` will say.
      preview: renderMelody(relabelled.notes, sheet.tempo, null),
      doubt: [],
      hymnSource: sheet.hymn,
      hymnAnswered: true,
    });
    haptics.play("success");
    // On a sheet already in the Library (filed as its job finished) the swap is saved when the toast leaves: the
    // hymnbook version replaces the filed copy, as a Save of the same job does.
    const id = savedId;
    hold(
      isPiece(result.hymnMatch!) ? PUBLISHED_IN_LINE : HYMNBOOK_IN_LINE,
      {
        commit: () => (id ? saveHymnbook(sheet, relabelled.notes) : undefined),
        undo: () => applySheet(before),
      },
      "hymns",
    );
  }

  async function saveHymnbook(sheet: HymnbookSheet, notes: NoteEvent[]) {
    const name = committedTitle || title;
    const words = (lyrics.trim() || sheet.lyrics || "").trim();
    try {
      const saved = await libraryApi.save({
        title: name.trim() || `${sheet.key} transcription`,
        key: sheet.key,
        tempoBpm: sheet.tempo,
        timeSignature: sheet.timeSignature,
        musicXml:
          buildMusicXml(notes, resolveKeySignature(sheet.key), sheet.timeSignature, { title: name, lyrics: true, words }) ??
          result.hymnMatch?.musicXml ??
          result.musicXml,
        notes,
        overallConfidence: 1,
        sourceJobId,
        lyrics: words,
        hymnSlug: sheet.hymn.slug,
      });
      committedLyrics.current = saved.lyrics ?? "";
      setSavedId(saved.id);
      setCommittedTitle(saved.title);
      logAppEvent("sheet_saved", { sheet: saved.id, hymnbook: true, hymn: sheet.hymn.slug });
    } catch (e) {
      failedWithRetry("Could not save", e, () => void saveHymnbook(sheet, notes));
    }
  }

  async function handleTempoChange(nextTempo: number) {
    if (nextTempo < 20 || nextTempo > 300 || nextTempo === tempo) return;
    settleHeld();
    const previous = tempo;
    setTempo(nextTempo);
    setPreview(renderMelody(view.notes, nextTempo));
    if (!savedId) return;
    try {
      await libraryApi.updateTempo(savedId, nextTempo);
    } catch (e) {
      setTempo(previous);
      failedWithRetry("Could not change tempo", e, () => void handleTempoChange(nextTempo));
    }
  }

  /**
   * Move the bar line (lib/barLine, free for everyone): the bar line `later` beats later (negative: earlier), or the sheet
   * in `meter` with its pickup kept. No note changes: every note, part note and chord moves by the same beats, so the
   * solfa, the staff and the PDF bar again from them, and the backing's clock moves with them. Kept on the saved (or
   * filed) sheet at once (PUT /api/library/{id}/bar-line); a failure puts the sheet back as it was.
   */
  async function handleBarLine(later: number, meter?: string) {
    if (songCut) return;
    const out = moveBars({ notes: view.notes, timeSignature, tempo, parts: parts as Parts | null, chords }, later, meter);
    if (!out.changed) return;
    settleHeld();
    const before = sheetState();
    const d = out.move;
    // The unedited notes keep their one-to-one link to the heard ones (a correction is a note that is not its baseline).
    const moved = new Map<NoteEvent, NoteEvent>();
    const baseNotes = shiftNotes(before.baseline.notes, d);
    before.baseline.notes.forEach((n, i) => moved.set(n, baseNotes[i]!));
    const carry = (dr: Draft): Draft => ({ notes: dr.notes.map((n) => moved.get(n) ?? shiftNotes([n], d)[0]!), origins: dr.origins });
    const draftAfter = carry(before.draft);
    const after: SheetState = {
      ...before,
      baseline: {
        ...before.baseline,
        notes: baseNotes,
        solfaLines: deriveSolfa(baseNotes, before.baseline.key, out.timeSignature, result.chromaticSpelling ?? "direction").solfaLines,
      },
      draft: draftAfter,
      persisted: carry(before.persisted),
      timeSignature: out.timeSignature,
      parts: out.parts ?? null,
      // The engraved parts score had the old bar lines; their stave and solfa are drawn from the notes.
      partsMusicXml: d !== 0 || out.timeSignature !== before.timeSignature ? "" : before.partsMusicXml,
      chords: out.chords ?? null,
      barMove: before.barMove + d,
    };
    applySheet(after);
    // The preview plays on the clock moved with the notes (the state above lands on the next render).
    const heard = { tempo: result.tempo, beatOriginSec: result.beatOriginSec ?? 0, beatTimesSec: result.beatTimesSec ?? null };
    const clock = hymnSource || !backingAvailable ? null : { ...heard, ...moveClock(heard, after.barMove) };
    setPreview(renderMelody(draftAfter.notes, tempo, clock));
    void logAnalyticsEvent("bar_line_move", {
      how: meter ? `to ${out.timeSignature}` : `${later > 0 ? "later" : "earlier"} ${beatWords(Math.abs(later))}`,
      saved: Boolean(savedId),
    });
    if (!savedId) return;
    const notesNow = deriveSolfa(draftAfter.notes, key, out.timeSignature, result.chromaticSpelling ?? "direction").notes;
    const musicXml =
      buildMusicXml(notesNow, resolveKeySignature(key), out.timeSignature, { title: committedTitle || title, lyrics: true, words: lyrics }) ?? null;
    try {
      await libraryApi.moveBarLine(savedId, { timeSignature: out.timeSignature, moveBeats: d, musicXml });
    } catch (e) {
      applySheet(before);
      failedWithRetry("Could not move the bar line", e, () => void handleBarLine(later, meter));
    }
  }

  // ── Tap-to-correct handlers (F-07) ─────────────────────────────────────────

  /** A free tap on any chip. Prev/Next then walk the whole list. */
  function openNote(index: number) {
    if (!requireFixPro("note")) return;
    settleHeld();
    setReviewQueue(null);
    setEditing(index);
  }

  /** "Review them" — a pre-filled path through the notes the model doubted. */
  function startReview() {
    const flagged = view.notes
      .map((n, i) => (n.conf < 0.5 ? i : -1))
      .filter((i) => i >= 0);
    if (flagged.length === 0) return;
    if (!requireFixPro("review")) return;
    settleHeld();
    setReviewQueue(flagged);
    setEditing(flagged[0]);
  }


  /** ±1 for a semitone, ±12 for an octave. Clamped to the range the server also enforces. */
  function transpose(index: number, semitones: number) {
    setDraft((d) => ({
      ...d,
      notes: d.notes.map((n, i) =>
        i === index
          ? {
              ...n,
              pitchMidi: Math.min(127, Math.max(0, n.pitchMidi + semitones)),
              // The user is the source for this note now, so it stops being flagged
              // and the review queue empties as they work.
              conf: 1,
            }
          : n,
      ),
    }));
  }

  function revertNote(index: number) {
    setDraft((d) => ({
      ...d,
      notes: d.notes.map((n, i) =>
        i === index ? baseline.notes[d.origins[i]] : n,
      ),
    }));
  }

  function deleteNote(index: number) {
    if (draft.notes.length === 1) {
      showDialog({
        title: "Can't delete this note",
        message:
          "A sheet needs at least one note. Correct its pitch instead.",
        icon: "problem",
      });
      return;
    }

    showDialog({
      title: "Delete this note?",
      message:
        "It leaves the solfa, the stave and the playback. The notes around it keep their timing, and a rest takes its place.",
      icon: "delete",
      tone: "danger",
      actions: [
        {
          label: "Delete",
          style: "destructive",
          onPress: () => {
            const wasLast = index === draft.notes.length - 1;
            setDraft((d) => ({
              notes: d.notes.filter((_, i) => i !== index),
              origins: d.origins.filter((_, i) => i !== index),
            }));
            // Every later index shifts down by one, so the frozen review path has
            // to shift with it or Prev/Next would land on the wrong notes.
            setReviewQueue((q) =>
              q === null
                ? null
                : q.filter((i) => i !== index).map((i) => (i > index ? i - 1 : i)),
            );
            // Stay on the same slot — now the following note — unless there is no
            // following note.
            setEditing(wasLast ? index - 1 : index);
          },
        },
        { label: "Cancel", style: "cancel" },
      ],
    });
  }

  /**
   * Persists a corrected list for a transcription that is already in the library.
   * Called once when the sheet closes rather than on every nudge, and it reverts
   * the display on failure so the screen never disagrees with the server.
   */
  async function commitNotes(target: Draft) {
    if (!savedId) return; // unsaved: corrections travel with the save payload
    if (blockedByLocalTranspose()) return;
    if (target.notes === persisted.current.notes) return;

    const rollback = persisted.current;
    persisted.current = target;
    try {
      await libraryApi.updateNotes(savedId, target.notes);
    } catch (e) {
      persisted.current = rollback;
      setDraft(rollback);
      setPreview(renderMelody(rollback.notes, tempo));
      // Try again puts the corrections back on screen and sends them once more.
      failedWithRetry("Could not save your corrections", e, () => {
        setDraft(target);
        setPreview(renderMelody(target.notes, tempo));
        void commitNotes(target);
      });
    }
  }

  function closeEditor() {
    setEditing(null);
    setReviewQueue(null);
    stopAudition();
    // Synthesising walks every sample on the JS thread, so it happens once here
    // rather than on each nudge, which would jank the stepper.
    // At the tempo chosen, not the one heard: a fix must not undo a tempo change.
    if (draft.notes !== result.notes)
      setPreview(renderMelody(draft.notes, tempo));
    void commitNotes(draft);
  }

  /**
   * "Fix a note", said in words ("make the second m an f"): made on the notes as the sheet shows them, kept like any
   * correction (a saved sheet's notes at once, `commitNotes`; a fresh one's with Save), and undone newest first. A
   * sheet corrected by hand is not asked which doh or which hymn it is: either answer would undo the correction.
   */
  function fixNote() {
    if (!requireFixPro("words")) return;
    if (blockedByLocalTranspose()) return;
    const parsed = parseKey(key);
    const out = editSheet(view.notes, {
      dohPc: parsed ? dohPitchClass(parsed) : null,
      timeSignature,
      label: (notes) => deriveSolfa(notes, key, timeSignature, result.chromaticSpelling ?? "direction").notes,
    }, fixText);
    if (out.error !== undefined) {
      setFixSaid(out.error);
      logAppEvent("fix_note_not_followed");
      return;
    }
    settleHeld();
    const before = draft;
    const next: Draft = { notes: out.notes, origins: out.from.map((k) => before.origins[k]!) };
    setFixUndo((u) => [...u, { draft: before, said: out.said }]);
    setDraft(next);
    setPreview(renderMelody(next.notes, tempo));
    setDoubt([]);
    setHymnAnswered(true);
    setFixText("");
    setFixSaid(out.said);
    haptics.play("success");
    logAppEvent("fix_note", { saved: Boolean(savedId) });
    void commitNotes(next);
  }

  function undoFix() {
    const last = fixUndo[fixUndo.length - 1];
    if (!last || blockedByLocalTranspose()) return;
    if (!requireFixPro("undo")) return;
    setFixUndo((u) => u.slice(0, -1));
    setDraft(last.draft);
    setPreview(renderMelody(last.draft.notes, tempo));
    setFixSaid("Undone: " + last.said.charAt(0).toLowerCase() + last.said.slice(1));
    logAppEvent("fix_note_undone");
    void commitNotes(last.draft);
  }

  /** "Finish review" on the last flagged note: the walk is over, and a toast says so rather than a greyed-out Next. */
  function finishReview() {
    const count = reviewQueue?.length ?? 0;
    closeEditor();
    showToast(count === 1 ? "The flagged note is checked" : `All ${count} flagged notes checked`);
  }

  function discardCorrections() {
    settleHeld();
    const original = pristine(baseline.notes);
    setFixUndo([]);
    setFixSaid(null);
    setDraft(original);
    setPreview(renderMelody(baseline.notes, tempo));
    void commitNotes(original);
  }

  /** Every fix made by hand goes at once and cannot be brought back, so it asks first, as a delete does. */
  function confirmDiscard() {
    showDialog({
      title: correctedCount === 1 ? "Discard your correction?" : `Discard ${correctedCount} corrections?`,
      message: "The notes go back to how they were heard. This can't be undone.",
      icon: "retry",
      actions: [
        { label: "Keep them", style: "cancel" },
        { label: "Discard", style: "destructive", onPress: discardCorrections },
      ],
    });
  }

  /**
   * Four-part harmony, only when asked: a hummed or sung line is one voice, and alto, tenor
   * and bass under it are an arrangement, not a transcription. A saved sheet keeps them.
   */
  async function writeParts() {
    if (harmonising || view.notes.length === 0) return;
    if (savedId && blockedByLocalTranspose()) return;
    settleHeld();
    setHarmonising(true);
    try {
      // A song unlocked with a credit writes its parts as its own (the server reads them from that job; pay per song).
      const written = await transcriptionsApi.harmonise({
        key,
        tempoBpm: Math.round(tempo),
        timeSignature,
        notes: view.notes,
        // So does the month's free take: its parts are written under the free part the server holds, to read.
        ...((songExtras || freeTakeParts) && unlockJobId ? { jobId: unlockJobId } : {}),
      });
      if (!written.parts) {
        showDialog({ title: "Nothing to harmonise yet", message: "The tune needs a few notes before parts can be written under it.", icon: "about" });
        return;
      }
      // A saved sheet keeps its parts on the server first: showing them before they are kept would
      // let them vanish when the sheet is reopened.
      // A cut sheet keeps no parts (the server refuses them): the free take's are written again when it is opened.
      if (savedId && !freeTakeParts) {
        try {
          await libraryApi.setParts(savedId, written.parts, written.partsMusicXml ?? null);
        } catch (e) {
          showDialog({
            title: "Parts written, not saved",
            message: `The parts could not be kept with this saved sheet: ${toApiError(e).message}`,
            icon: "problem",
            tone: "danger",
            actions: [
              { label: "OK", style: "cancel" },
              { label: "Try again", onPress: () => void writeParts() },
            ],
          });
          return;
        }
      }
      setParts(written.parts as Parts);
      setPartsMusicXml(written.partsMusicXml ?? "");
      haptics.play("success");
      // The free one is spent: re-read so the next sheet offers the plans instead (an unlocked song spends none).
      if (!isPro && !songExtras && !freeTakeParts) void refreshSubscription(false);
    } catch (e) {
      failedWithRetry("Could not write the parts", e, () => void writeParts());
    } finally {
      setHarmonising(false);
    }
  }

  /**
   * Transpose for my choir. Saved sheets move on the server (the library row is the
   * source of truth); an unsaved result goes through the stateless endpoint so the
   * engraving is respelled by the same code. Either way the solfa reads as before.
   */
  async function applyTranspose(by: number = semitones) {
    if (by === 0) return;
    settleHeld();
    setTransposing(true);
    const before = sheetState();
    try {
      const moved = savedId
        ? await libraryApi.transpose(savedId, by).then((s) => ({
            key: s.key,
            notes: s.notes ?? [],
            musicXml: s.musicXml ?? "",
            parts: s.parts ?? null,
            partsMusicXml: s.partsMusicXml ?? null,
            chords: s.chords ?? null,
            transposedBy: s.transposedBy,
          }))
        : await transcriptionsApi.transpose({
            key,
            semitones: by,
            notes: view.notes,
            musicXml: scoreXml || result.musicXml,
            parts,
            partsMusicXml: partsMusicXml || null,
            chords,
          });
      const relabelled = deriveSolfa(moved.notes, moved.key, timeSignature, result.chromaticSpelling ?? "direction");
      const notes = relabelled.notes;
      const after: SheetState = {
        ...before,
        baseline: { notes, key: moved.key, solfaLines: relabelled.solfaLines },
        draft: pristine(notes),
        persisted: pristine(notes),
        key: moved.key,
        parts: (moved.parts as Parts | null) ?? null,
        partsMusicXml: moved.partsMusicXml ?? "",
        chords: moved.chords?.length ? moved.chords : null,
        preview: renderMelody(notes, tempo),
        doubt: [],
        // The server's count when it keeps one; else this move added to the last.
        transposedBy: "transposedBy" in moved && typeof moved.transposedBy === "number" ? moved.transposedBy : before.transposedBy + by,
      };
      applySheet(after);
      setSemitones(0);
      // The server moved the saved sheet and the screen now shows exactly that.
      movedOffline.current = false;
      haptics.play("success");
      logAppEvent("sheet_transposed", { by, to: moved.key, saved: Boolean(savedId) });
      // The one edit that moves the notes: its Undo moves them back, on the saved sheet too.
      const id = savedId;
      hold(
        movedLine(by, moved.key),
        {
          commit: () => undefined, // already moved where it is kept
          undo: () => {
            applySheet(before);
            if (!id) return;
            libraryApi.transpose(id, -by).catch((e) => {
              applySheet(after);
              showDialog({ title: "Could not move it back", message: toApiError(e).message, icon: "problem", tone: "danger" });
            });
          },
        },
        "transpose",
      );
    } catch (e) {
      if (isNetworkCode(toApiError(e).code)) {
        transposeOffline(by);
        return;
      }
      failedWithRetry("Could not transpose", e, () => void applyTranspose(by));
    } finally {
      setTransposing(false);
    }
  }

  /**
   * "Transpose for my choir" with no connection: every note, part and chord moved on the phone
   * (lib/localTranspose), so a saved copy can be sung from in another key offline. The view only —
   * the saved sheet is moved when this is done online.
   */
  function transposeOffline(by: number) {
    if (savedId) movedOffline.current = true;
    const moved = transposeLocally({ key, notes: view.notes, parts: parts as Parts | null, chords }, by);
    const relabelled = deriveSolfa(moved.notes, moved.key, timeSignature, result.chromaticSpelling ?? "direction");
    setBaseline({ notes: relabelled.notes, key: moved.key, solfaLines: relabelled.solfaLines });
    setDraft(pristine(relabelled.notes));
    persisted.current = pristine(relabelled.notes);
    setKey(moved.key);
    setParts((moved.parts as Parts | null) ?? null);
    // The engraved parts score was in the old key; the stave is drawn from the notes either way.
    setPartsMusicXml("");
    setChords(moved.chords?.length ? moved.chords : null);
    setPreview(renderMelody(relabelled.notes, tempo));
    setSemitones(0);
    setDoubt([]);
    // Moved on the phone only, but moved all the same: the song's backing sits out until it is back.
    setTransposedBy((t) => t + by);
    void logAnalyticsEvent("offline_transpose", { semitones: by });
    showDialog({
      title: "Transposed on this phone",
      message: savedId
        ? `You're offline, so this is shown in ${moved.key} for now; the saved sheet is unchanged. Transpose again when you're online to keep it.`
        : `You're offline, so this was moved on the phone, to ${moved.key}.`,
      icon: "offline",
    });
  }

  /** Lyrics are saved when the field loses focus, so typing never races the server. */
  async function commitLyrics() {
    const next = lyrics.trim();
    if (!savedId || next === committedLyrics.current) return;
    settleHeld();
    const previous = committedLyrics.current;
    committedLyrics.current = next;
    try {
      await libraryApi.updateLyrics(savedId, next);
    } catch (e) {
      committedLyrics.current = previous;
      failedWithRetry("Could not save the lyrics", e, () => void commitLyrics());
    }
  }

  /** The public link: made once, then handed to the OS share sheet. */
  /**
   * A share link points at a sheet in the Library, so an unsaved sheet is saved first, then shared: one tap, where
   * it used to stop at "Save it first".
   */
  async function shareLink() {
    if (sharing) return;
    setSharing(true);
    // A filed sheet still waiting for Save is kept first too (audit M28): shared, it went on leaving Home after a day.
    const id = savedId ? (awaitingSave ? await keep() : savedId) : await save();
    if (!id) {
      setSharing(false);
      return;
    }
    const tokens = await shareSheetLinks([{ id, title: committedTitle || title.trim() || `${key} transcription` }]);
    if (tokens) setShareToken(tokens.get(id) ?? null);
    setSharing(false);
  }

  /** Share on a sheet already shared (board n-ux-low Q1c): its link once more, or the link taken down. */
  function openShared() {
    showDialog({
      kind: "options",
      title: "Shared with a link",
      message: "Anyone with the link can open this sheet, with playback.",
      actions: [
        { label: "Share the link again", icon: "link", onPress: () => void shareLink() },
        { label: "Stop sharing", icon: "link-off", onPress: () => void stopSharing() },
        { label: "Cancel", style: "cancel" },
      ],
    });
  }

  async function stopSharing() {
    if (!savedId) return;
    setSharing(true);
    try {
      await libraryApi.unshare(savedId);
      logAppEvent("sheet_unshared", { from: "link" });
      setShareToken(null);
      showToast(SHARING_STOPPED);
    } catch (e) {
      failedWithRetry("Could not stop sharing", e, () => void stopSharing());
    } finally {
      setSharing(false);
    }
  }

  /** Set synchronously: the field's blur and the Rename tap that caused it would otherwise rename twice. */
  const renamingRef = useRef(false);

  async function rename() {
    if (!savedId || renamingRef.current) return;
    settleHeld();
    renamingRef.current = true;
    setRenaming(true);
    // Shown at once: the server's name replaces it when it answers, or the old one comes back if it refuses.
    const before = committedTitle;
    setCommittedTitle(title.trim());
    const kept = await renameSheet(savedId, title);
    setCommittedTitle(kept ?? before);
    // A name given is a sheet kept: the server counts a rename as opened.
    if (kept) setAwaitingSave(false);
    renamingRef.current = false;
    setRenaming(false);
  }

  /** A saved sheet's typed name is kept when the field is submitted or left, not only on Rename. */
  function commitTitle() {
    const next = title.trim();
    if (!savedId || !next || next === committedTitle) return;
    void rename();
  }

  /** Return on the name: a saved sheet keeps it, an unsaved one is saved under it, as its Save to Library does. */
  function submitTitle() {
    if (savedId && awaitingSave) void keep();
    else if (savedId) commitTitle();
    else if (title.trim() && !saving) void save();
  }

  // Back can take the screen away before a focused field reports its blur: leaving saves the lyrics and a typed
  // name as the blur would have. Read through a ref, so the listener always sees what was typed last.
  const commitOnLeave = useRef(() => {});
  commitOnLeave.current = () => {
    void commitLyrics();
    commitTitle();
  };
  useEffect(() => navigation.addListener("beforeRemove", () => commitOnLeave.current()), [navigation]);

  // A sheet that is not in the Library keeps its changes only on this screen (a saved one keeps each as it is made),
  // so Back asks before it takes corrections, words, a new key or tempo, a transposition or parts away with it.
  const firstTitle = useRef(title);
  const unsavedChanges =
    (!savedId || awaitingSave) &&
    !guest &&
    !example &&
    (edited ||
      baseline.notes !== result.notes ||
      key !== result.key ||
      tempo !== result.tempo ||
      timeSignature !== result.timeSignature ||
      lyrics.trim() !== startLyrics.trim() ||
      parts !== (result.parts ?? null) ||
      title !== firstTitle.current);
  usePreventRemove(unsavedChanges, ({ data }) => {
    // A filed sheet not yet kept (`awaitingSave`) has every change saved to it as made (audit L71: it was told they
    // went when it left): leaving loses nothing, the sheet just stays out of the Library, on Home for a day.
    if (awaitingSave) {
      showDialog({
        title: "Save it to your Library?",
        message: "Your changes are kept on this sheet, but it isn't in your Library yet. Until you save it, it waits on Home for a day.",
        icon: "save",
        actions: [
          {
            label: "Save to Library",
            onPress: () =>
              void keep().then((id) => {
                if (id) navigation.dispatch(data.action);
              }),
          },
          { label: "Leave for now", onPress: () => navigation.dispatch(data.action) },
          { label: "Keep editing", style: "cancel" },
        ],
      });
      return;
    }
    showDialog({
      title: "Keep your changes?",
      message: "This sheet isn't in your Library yet, so what you changed here goes when you leave.",
      icon: "save",
      actions: [
        {
          label: "Save to Library",
          onPress: () =>
            void save().then((id) => {
              if (id) navigation.dispatch(data.action);
            }),
        },
        { label: "Leave without saving", style: "destructive", onPress: () => navigation.dispatch(data.action) },
        { label: "Keep editing", style: "cancel" },
      ],
    });
  });

  // A toast (an Undo after a doh or hymnbook change) rose where the floating Save to Library sits, over it (audit M34):
  // while the pill shows, toasts sit above it. The toast's own place is 84 px over the safe area (the tab bar's).
  const pillShown = offerSaveFor({ guest, example, savedId, awaitingSave }) && !naming;
  const toastLift = pillShown ? 10 + (preview ? dockHeight + SAVE_PILL_GAP : 0) + SAVE_PILL_ROOM - 84 : 0;
  useFocusEffect(
    React.useCallback(() => {
      setToastLift(toastLift);
      return () => setToastLift(0);
    }, [toastLift]),
  );

  // Leaving a fresh sheet untouched used to say nothing: it was never in the Library and left Home after a day. Now
  // the toast (drawn above the navigator, so it outlives this screen) says where it is and saves it with one tap.
  const leavingUnsaved = useRef({ id: null as string | null, quiet: false });
  leavingUnsaved.current = { id: awaitingSave ? savedId ?? null : null, quiet: Boolean(unsavedChanges || guest || example) };
  useEffect(
    () =>
      navigation.addListener("beforeRemove", () => {
        const { id, quiet } = leavingUnsaved.current;
        if (!id || quiet) return;
        setToastLift(0); // shown on the screen underneath, which has no pill to clear
        showToast("Not saved. It stays on Home for a day.", {
          action: {
            label: "Save",
            onPress: () =>
              void libraryApi
                .markOpened(id)
                .then(() => {
                  logAppEvent("sheet_saved", { sheet: id, filed: true, via: "leave_toast" });
                  showToast("Saved to your Library");
                })
                .catch(() => showToast("Couldn't save it. Open it from Home to try again.")),
          },
        });
      }),
    [navigation],
  );

  // ── Export (MusicXML) ──────────────────────────────────────────────────────
  // Exports `scoreXml`, engraved here from the live note list, rather than the
  // worker's `result.musicXml` — the two are identical until the first
  // correction or key override, and after that only this one is the score on
  // screen. No success alert: the OS share sheet is its own confirmation, and it
  // has already closed by the time this resolves.
  async function handleExportSolfa() {
    setExportingType("solfa");
    try {
      const outcome = await exportSolfa(activeSolfaLines, title, {
        key,
        tempo,
        timeSignature,
      });
      if (outcome.ok) void logExport("solfa");
      else {
        showDialog({
          title: "Could not share solfa",
          message: outcome.message,
          icon: "problem",
          tone: "danger",
        });
      }
    } finally {
      setExportingType(null);
    }
  }

  // The lead sheet as text (lib/leadSheet): chords over the solfa, the words under it, a line a syllable, from
  // the notes on screen, so a key change or a fixed note is in it. Free like the solfa share: text a choir
  // leader pastes into WhatsApp.
  async function handleExportLeadSheet() {
    setExportingType("leadsheet");
    try {
      const lines = leadSheetLines({ notes: view.notes, lyrics, chords: chordView, timeSignature, key });
      const outcome = await exportLeadSheet(lines, title, {
        key,
        tempo,
        timeSignature,
      });
      if (outcome.ok) void logExport("leadsheet");
      else {
        showDialog({
          title: "Could not share lead sheet",
          message: outcome.message,
          icon: "problem",
          tone: "danger",
        });
      }
    } finally {
      setExportingType(null);
    }
  }

  /**
   * MusicXML and MIDI are Pro. The solfa and lead sheet shares stay free, they are text a choir leader pastes
   * into WhatsApp, and so does the PDF, with a NoteFusion mark (`handleExportPdf`); the other two
   * files open the upgrade sheet.
   */
  function requirePro(what: "files" | "backing" = "files"): boolean {
    // Pay per song: a song unlocked with a credit has them; a cut sheet's come with the song.
    if (isPro || songExtras) return true;
    if (songCut) {
      startUnlock();
      return false;
    }
    showDialog({
      title: what === "backing" ? "The backing track is a Pro feature" : "MusicXML and MIDI are Pro features",
      message:
        what === "backing"
          ? "Upgrade to download this song's backing as an MP3 to sing or record over, along with MusicXML, MIDI and the PDF without the NoteFusion mark."
          : "The PDF is free. Upgrade to download this sheet as MusicXML or MIDI, get the PDF without the NoteFusion mark, transcribe full songs from a link, and skip the queue.",
      icon: "pro",
      tone: "premium",
      actions: [
        { label: "Not now", style: "cancel" },
        { label: "See Pro plans", onPress: () => navigation.navigate("Upgrade") },
      ],
    });
    return false;
  }

  /**
   * Fixing notes by hand (a tapped note, Edit notes, Fix a note in words and its Undo) is Pro's: a free account sees the
   * Pro lock and the way to Upgrade, and the server refuses its change (PRO_REQUIRED_FIX_NOTES) anyway. The doh question,
   * the hymnbook version, Transpose, the key, lyrics and the rest stay free.
   */
  function requireFixPro(via: string): boolean {
    // Pay per song: a song unlocked with a credit is fixed by hand too; a cut sheet's fixes come with the song.
    if (isPro || songExtras) return true;
    if (songCut) {
      startUnlock();
      return false;
    }
    logAppEvent("fix_note_pro_lock", { via });
    showDialog({
      title: FIX_LOCK.title,
      message: FIX_LOCK.text,
      icon: "pro",
      tone: "premium",
      actions: [
        { label: "Not now", style: "cancel" },
        {
          label: "See Pro plans",
          onPress: () => {
            logAppEvent("fix_note_pro_tap", { via });
            openPlans();
          },
        },
      ],
    });
    return false;
  }

  // ── PDF from the solfa view ───────────────────────────────────────────────
  // The PDF is made from the engraved stave. With Staff not open, Download PDF used to stop at "Open the Staff view
  // first"; now it opens Staff and makes the PDF as soon as the stave has drawn.
  /** Counts the stave's draws (ScoreView `onRendered`): a change runs the PDF that was waiting for one. */
  const [staffDraws, setStaffDraws] = useState(0);
  const pdfWhenDrawn = useRef(false);
  const pdfWait = useRef<ReturnType<typeof setTimeout> | null>(null);
  /**
   * The PDF row says "Drawing the staff…" while the stave it needs is drawn (audit L66: a spinner alone, for up to
   * 20 s), and the reader is put back on Solfa when it is done: Staff was opened for the PDF, not chosen.
   */
  const [drawingForPdf, setDrawingForPdf] = useState(false);
  const pdfFromSolfa = useRef(false);
  /** This download's ad was watched: the staff drawing first and calling back does not ask for a second. */
  const pdfAdWatched = useRef(false);
  /**
   * Who the song is by, for the PDF's "By …" (`lib/pdfCredit`): the saved sheet's, else what was typed when asked.
   * Asked once a sheet: Add or Skip, and the question is not put again while this sheet is open.
   */
  const pdfArtist = useRef<string | null>(savedArtist ?? null);
  const pdfArtistAsked = useRef(false);
  /** The "Who is this song by?" field while it is on screen; null when it is not. */
  const [askingArtist, setAskingArtist] = useState<string | null>(null);
  /** Add or Skip was tapped: the PDF is made once the sheet has gone. */
  const pdfAfterArtist = useRef(false);
  function answerArtist(add: boolean) {
    const name = add ? (askingArtist ?? "").trim() : "";
    pdfArtistAsked.current = true;
    if (name) {
      pdfArtist.current = name;
      logAppEvent("pdf_artist", { added: true });
      // Kept with the sheet, so its next PDF says it too; a failure never holds the PDF up.
      if (savedId) libraryApi.setArtist(savedId, name).catch(() => undefined);
    } else {
      logAppEvent("pdf_artist", { added: false });
    }
    pdfAfterArtist.current = true;
    setAskingArtist(null);
  }
  function artistSheetClosed() {
    // Dismissed: no PDF this time, and the question waits for the next tap (an ad watched for it is not asked again).
    if (!pdfAfterArtist.current) return;
    pdfAfterArtist.current = false;
    void handleExportPdf();
  }
  function backFromPdf() {
    pdfAdWatched.current = false;
    setDrawingForPdf(false);
    if (!pdfFromSolfa.current) return;
    pdfFromSolfa.current = false;
    // Not chooseView: the reading the reader keeps on this device stays the one they chose.
    setNotationView("solfa");
  }
  useEffect(() => () => {
    if (pdfWait.current) clearTimeout(pdfWait.current);
  }, []);
  useEffect(() => {
    if (!pdfWhenDrawn.current || staffDraws === 0) return;
    pdfWhenDrawn.current = false;
    if (pdfWait.current) clearTimeout(pdfWait.current);
    void handleExportPdf();
    // Runs on a draw alone.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [staffDraws]);

  function pdfAfterStaffDraws() {
    pdfWhenDrawn.current = true;
    pdfFromSolfa.current = notationView === "solfa";
    setDrawingForPdf(true);
    setExportingType("pdf");
    setNotationView("staff");
    if (pdfWait.current) clearTimeout(pdfWait.current);
    pdfWait.current = setTimeout(() => {
      if (!pdfWhenDrawn.current) return;
      pdfWhenDrawn.current = false;
      setExportingType(null);
      backFromPdf();
      showDialog({ title: "Not ready yet", message: "The staff is still drawing. Try again in a moment.", icon: "clock" });
    }, 20_000);
  }

  /** Free accounts get the PDF with a NoteFusion mark; it was the most-tapped locked button. */
  async function handleExportPdf() {
    // Pay per song: no PDF of a cut sheet (it comes with the song) or a rough one (Pro's), as the web's pdfLocked.
    if (songCut) {
      void logAnalyticsEvent("locked_pdf_tap");
      startUnlock();
      return;
    }
    if (songRough) {
      void logAnalyticsEvent("locked_pdf_tap");
      openPlans();
      return;
    }
    // A free account shown ads watches one first (lib/adRules): to its end and the PDF follows; closed early, it does not.
    if (pdfAd && user && !pdfAdWatched.current) {
      setExportingType("pdf");
      practice.pause(); // the sheet does not play under the ad
      logAppEvent("pdf_ad_tap", { from: openedFrom ?? "sheet" });
      const outcome = await watchRewardedAd(pdfAd, user.id, PDF_TARGET);
      logAppEvent("pdf_ad_result", { outcome });
      const after = pdfAfterAd(outcome);
      if (!after.download) {
        setExportingType(null);
        if (after.line) showToast(after.line);
        return;
      }
      pdfAdWatched.current = true;
    }
    // A song is printed as an arrangement is: "By …" top right. Nothing says who it is by? Asked once, before the PDF.
    const songSheet = { artist: pdfArtist.current, fromLink, hasBacking: result.hasBacking };
    // The hymnbook version carries the hymn's own credit, never an arranger's header.
    const song = !hymnSource && isSong({ result, sheet: songSheet });
    const artist = artistFor({ result, sheet: songSheet });
    // A visitor's preview has no sheet to keep the answer on, and no question sheet: its PDF goes without "By".
    if (song && !artist && !pdfArtistAsked.current && !guest) {
      setExportingType(null);
      setAskingArtist(artistGuess({ title: committedTitle || title, result }));
      return;
    }
    if (!scoreRef.current) {
      pdfAfterStaffDraws();
      return;
    }
    setExportingType("pdf");
    try {
      let svg: string | undefined;
      try {
        svg = await scoreRef.current?.getSvg();
      } catch {
        // Not drawn yet, or the engraver was slow to answer: it was dropped silently with the spinner.
        showDialog({ title: "Not ready yet", message: "The staff is still drawing. Try again in a moment.", icon: "clock" });
        return;
      }
      if (!svg) {
        showDialog({
          title: "Open the Staff view first",
          message: "The PDF is made from the engraved stave. Switch to Staff, wait for it to draw, then export.",
          icon: "about",
        });
        return;
      }
      const pdfTitle = song ? titleFor({ title: committedTitle || title, result, artist }) : committedTitle || title;
      const head = song ? pdfHeader({ title: pdfTitle, artist, song }) : null;
      const outcome = await exportPdf(svg, {
        title: pdfTitle,
        header: head ? { left: head.left, right: head.right } : null,
        artist,
        credit: hymnSource
          ? hymnCreditLine(hymnSource)
          : credit ? `Lead vocal transcribed from “${credit}” with NoteFusion` : null,
        key,
        tempoBpm: tempo,
        timeSignature,
        solfaLines: activeSolfaLines,
        hymn: hasLyrics ? hymn : undefined,
        parts: freeTakeParts ? undefined : partsView?.filter((p) => p.name !== "soprano").map((p) => ({ name: p.name, lines: p.lines })),
        watermark: !isPro,
      });
      if (outcome.ok) void logExport("pdf");
      else showDialog({ title: "Could not export PDF", message: outcome.message, icon: "problem", tone: "danger" });
    } finally {
      setExportingType(null);
      backFromPdf();
    }
  }

  /**
   * The MIDI is made here from the sheet on screen, as the MusicXML is: the notes as corrected and transposed, at the
   * tempo, meter and key chosen, one track per part when there are parts (the tune is the soprano's). The worker's
   * `midiBase64` was the recording as first heard and knew none of that.
   */
  async function handleExportMidi() {
    if (!requirePro()) return;
    setExportingType("midi");
    try {
      const signature = resolveKeySignature(key);
      const tracks = parts
        ? partsOf(parts).map((v) => ({
            name: v.charAt(0).toUpperCase() + v.slice(1),
            notes: v === "soprano" ? partReference(parts, view.notes) : parts[v]!.notes,
          }))
        : [{ name: "Tune", notes: view.notes }];
      const midi = midiBase64({
        tempoBpm: tempo,
        timeSignature,
        fifths: signature.fifths,
        minor: signature.mode === "minor",
        tracks,
      });
      const outcome = await exportMidi(midi, committedTitle || title);
      if (outcome.ok) void logExport("midi");
      else {
        showDialog({
          title: "Could not export MIDI",
          message: outcome.message,
          icon: "problem",
          tone: "danger",
        });
      }
    } finally {
      setExportingType(null);
    }
  }

  /**
   * The song's backing (the band with the voice taken out) as an MP3 to sing or record over: Pro's, and only one the
   * sheet keeps (`backingDownloadable`). A free account's tap is counted apart, so the console can say how many wanted it.
   */
  async function handleExportBacking() {
    if (!isPro && !songExtras) void logAnalyticsEvent("locked_backing_download_tap");
    if (!requirePro("backing")) return;
    setExportingType("backing");
    try {
      const outcome = await exportBacking(
        backingFile.state === "ready" ? backingFile.uri : null,
        () => (backingOrigin ? fetchBacking(backingOrigin) : Promise.resolve(null)),
        committedTitle || title,
      );
      if (outcome.ok) void logExport("backing");
      else {
        showDialog({
          title: "Could not download the backing",
          message: outcome.message,
          icon: "problem",
          tone: "danger",
        });
      }
    } finally {
      setExportingType(null);
    }
  }

  async function exportScore() {
    if (!requirePro()) return;
    setExportingType("musicxml");
    try {
      const outcome = await exportMusicXml(scoreXml, title);
      if (outcome.ok) void logExport("musicxml");
      else {
        showDialog({
          title: "Could not export",
          message: outcome.message,
          icon: "problem",
          tone: "danger",
        });
      }
    } finally {
      setExportingType(null);
    }
  }


  const hasScore = scoreXml.length > 0;
  /** A sheet not in the Library (deleted and opened again, or from before option A): one tap saves it as titled. */
  const offerSave = offerSaveFor({ guest, example, savedId, awaitingSave });

  const insets = useSafeAreaInsets();
  /**
   * The song's backing on the dock and in Rehearse: one setting, the switch and the balance remembered on the phone.
   * Shown once the remembered choice is read, so a switch left off never appears on and folds away.
   */
  /** The bands this sheet can play: the song's backing (when it has one to say anything about) and its groove. */
  const bands: Band[] = [
    ...(showsBackingRows(rows) ? (["backing"] as const) : []),
    ...(groove && grooveMeterFits ? (["groove"] as const) : []),
  ];
  const backingControl: BackingControlProps | undefined =
    backingPrefs.ready && bands.length
      ? {
          rows,
          on: backingPrefs.on,
          onToggle: backingPrefs.setOn,
          balance: backingPrefs.balance,
          onBalance: backingPrefs.setBalance,
          onBack: () => void applyTranspose(-transposedBy),
          backBusy: transposing,
          band: grooveBand ? "groove" : "backing",
          bands,
          onBand: (b: Band) => {
            if (practice.isPlaying) practice.pause();
            setBand(b);
          },
        }
      : undefined;
  /** The sheet's end leaves room for the taller dock, as tall as it is laid out (DOCK_CLEARANCE + 101 with the balance). */
  const backingClearance = backingControl ? Math.max(0, dockHeight - DOCK_HEIGHT_GUESS) : 0;

  const shownTitle = committedTitle || title;
  const doh = dohLetter(key);
  const confNote = confidenceNote(overallConfidence, lowCount > 0);
  const subtitle = [result.source ? result.source.artist || provider : null, section, key]
    .filter(Boolean)
    .join(" · ");
  /** The first doubtful note, named in the amber row so the ear knows where to go. */
  const firstLow = view.notes.find((n) => n.conf < 0.5);
  /** "Use the hymnbook version?" is on screen: its answer rewrites every note. */
  const askingHymnbook = hymnAsk === "version" && !!result.hymnMatch && !guest;
  /** "Which doh is it?" is on screen: its answer rewrites the pitches. */
  const askingDoh = doubt.length > 0 && !edited && !parts && hymnAsk !== "version" && !guest;
  /**
   * One question at a time: the hymnbook's, then the doh's, then the notes to check. The first two rewrite the notes
   * the last points at, so the amber row (and the first-open toast's Check) waits until they are answered.
   */
  const asking = askingHymnbook || askingDoh;
  const showCheck = lowCount > 0 && !!firstLow && !guest && !asking;
  /**
   * The weak-result card (lib/weakResult): a sheet under the clear line, the account's own (never a guest's preview, the
   * example, a hymn from the book or a choir's sheet), once the plan is known and no question is open. It takes the
   * plain note's place: it says what in the recording held the sheet back and the way to fix it.
   */
  const weak =
    !guest && !example && !openedFrom && known && !asking
      ? weakResultCard({
          confidence: overallConfidence,
          pro: isPro,
          input: sentInput ?? (result.source || savedFromLink ? "link" : null),
          mode: sentMode ?? null,
          linked: !!result.source || !!savedFromLink,
          preview: !!result.source?.preview,
          separated: !!result.separated,
          instruments: !!result.instruments,
        })
      : null;
  const weakKey = weak ? `${sourceJobId ?? initialSavedId ?? ""}|${weak.cause}|${weak.proButton ? "free" : "pro"}` : null;
  useEffect(() => {
    if (!weak || !weakKey) return;
    void logAnalyticsEvent("weak_result_shown", { cause: weak.cause, pro: !weak.proButton });
    // Once a sheet, cause and plan: the key says all three.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [weakKey]);
  /** The plain note under the figures, unless a question comes first, the amber row already says "check them" or the card says more. */
  const shownConfNote = weak || asking || (showCheck && confidenceLevel(overallConfidence) === "check") ? null : confNote;

  /** Practise this tune: Learn my part when the sheet has parts, else Rehearse's loop for the tune alone. */
  function practiseNow() {
    if (locked) {
      unlockPlayback();
      return;
    }
    if (parts) void openPractice();
    else setRehearsing(true);
  }

  /**
   * Learn my part's Rehearse row: the dock's Practise opens Learn my part on a sheet with parts, so Rehearse is
   * reached from there. Opened once Learn my part has gone, as iOS shows one modal at a time.
   */
  function rehearseFromPractice() {
    closePractice();
    setTimeout(() => setRehearsing(true), MODAL_HANDOVER_MS);
  }

  // Home's "Practise this tune" opens the sheet straight on its practice.
  useEffect(() => {
    // A locked sheet does not throw the plans at someone who only opened it: its dock says what is Pro.
    if (practise && !locked) practiseNow();
    // Once, on arrival.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // ── Doh's first-open toast (board c-practice/8b) ─────────────────────────
  // Only on a sheet opened straight from its finished job, once per job: Doh cheers with the headline numbers and
  // offers to practise it — or, when some notes are worth a listen, says so and offers to check them. Leaves after
  // 5 s or on any touch, and takes the player dock's place, so it never covers the solfa.
  /** Doh's cheer, or his note check when some notes are worth a listen. */
  const [celebrate, setCelebrate] = useState<{ doubtful: boolean } | null>(null);
  const [celebrating, setCelebrating] = useState(false);
  // Opened from its job (the record screen, a push, the Library): its take in the send queue is finished with.
  useEffect(() => {
    if (sourceJobId) {
      takeOpened(sourceJobId);
      void linkJobStore.forget(sourceJobId);
    }
    // Once, on arrival.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  useEffect(() => {
    if (!fresh || !sourceJobId || result.notes.length === 0) return;
    let live = true;
    void firstCelebration(sourceJobId).then((first) => {
      if (!live || !first) return;
      // Saving is the owner's own tap (Save to Library), so the toast celebrates the result, never a save.
      setCelebrate({ doubtful: !asking && result.notes.some((n) => n.conf < 0.5) });
      setCelebrating(true);
    });
    return () => {
      live = false;
    };
    // Once, on arrival.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  const endCelebration = () => setCelebrating(false);
  /** A touch that began on the toast is the toast's own: it reaches the toast first, then bubbles to the screen. */
  const touchOnToast = useRef(false);
  function touchedSheet() {
    if (touchOnToast.current) touchOnToast.current = false;
    else endCelebration();
  }

  function goBack() {
    if (navigation.canGoBack()) navigation.goBack();
    else navigation.navigate("Tabs", { screen: "Home" });
  }

  /** The DOH figure opens the doh picker (board n-ux-low Q1a); Transpose has a panel of its own. */
  function openDohPicker() {
    setPickingKey(true);
    setPickingTempo(false);
    setPickingMeter(false);
  }

  function togglePanel(next: Panel) {
    setPanel((p) => (p === next ? null : next));
  }

  /** Solfa | Staff and the Layout menu: the way of reading chosen is the one every sheet opens on, on this device. */
  function chooseView(next: SolfaStyle | "staff") {
    viewChosen.current = true;
    setViewRead(true);
    AsyncStorage.setItem(NOTATION_VIEW_KEY, next).catch(() => undefined);
    if (next === "staff") {
      setNotationView("staff");
    } else {
      setNotationView("solfa");
      setSolfaStyle(next);
    }
  }

  /** This sheet as the Library lists it (its folder, whether the choir has it), and every folder's name. */
  async function libraryRow(id: string, retry: () => void) {
    let all: Awaited<ReturnType<typeof libraryApi.list>>;
    try {
      all = await withBusy("Opening…", () => libraryApi.list());
    } catch (e) {
      failedWithRetry("Could not read your Library", e, retry);
      return null;
    }
    const folders = [...new Set(all.map((t) => t.folder).filter((f): f is string => !!f))].sort((a, b) => a.localeCompare(b));
    return { row: all.find((t) => t.id === id) ?? null, folders };
  }

  async function moveToFolder(id: string) {
    const read = await libraryRow(id, () => void moveToFolder(id));
    if (!read) return;
    const target = { id, title: shownTitle || "This sheet" };
    const current = read.row?.folder ?? null;
    showDialog({
      kind: "options",
      title: target.title,
      message: read.folders.length ? "Move to a folder" : "No folders yet. Make one in the Library: select a sheet, then Move.",
      actions: [
        ...read.folders.map((f) => ({
          label: f,
          icon: "folder" as const,
          selected: current === f,
          onPress: () => void fileSheets([target], f),
        })),
        ...(current ? [{ label: "Take out of folder", icon: "folder-out" as const, onPress: () => void fileSheets([target], null) }] : []),
        { label: "Cancel", style: "cancel" as const },
      ],
    });
  }

  async function shareWithChoir(id: string, choir: string) {
    const read = await libraryRow(id, () => void shareWithChoir(id, choir));
    if (!read) return;
    const shared = !!read.row?.sharedWithChoir;
    const target = { id, title: shownTitle || "This sheet" };
    if (!shared) {
      void setChoirSharing([target], true);
      return;
    }
    showDialog({
      kind: "options",
      title: target.title,
      message: `Already in ${choir}'s library`,
      actions: [
        { label: "Take out of choir library", icon: "choir", onPress: () => void setChoirSharing([target], false) },
        { label: "Cancel", style: "cancel" },
      ],
    });
  }

  function openOptions() {
    const actions: DialogAction[] = [
      {
        // Straight to the notes that need it when the model flagged some,
        // otherwise to the first note — the sheet itself is the other way in.
        // Their own glyphs (audit L65): the pencil is the title's Rename, the lyrics glyph is Lyrics.
        label: "Edit notes",
        icon: "music",
        onPress: () => (lowCount > 0 ? startReview() : openNote(0)),
      },
      { label: "Fix a note in words", icon: "chat", onPress: () => requireFixPro("words") && setPanel("fix") },
    ];
    // Move the bar line (free): the Time picker, where the meter is changed too.
    if (!guest && !songCut && view.notes.length) {
      actions.push({
        label: "Move the bar line",
        icon: "rhythm",
        onPress: () => {
          setPickingMeter(true);
          setPickingKey(false);
          setPickingTempo(false);
        },
      });
    }
    // Trim (Pro; the sheet shows the lock to a free account): an upload's or a take's clean part, transcribed again from the
    // recording the phone kept (lib/trimStore). A link has its own section picker.
    // Pay per song: a song unlocked with a credit gets one Trim (`trimOfJobId`); a cut sheet's comes with the song.
    if (!guest && trimAvailability({ fromLink: savedFromLink, source: result.source }) === "ok") {
      actions.push({
        label: "Trim the recording",
        icon: "trim",
        onPress: () =>
          songCut
            ? startUnlock()
            : openTrim({
                jobId: sourceJobId ?? (songTrimOnce ? unlockJobId : undefined),
                fromLink: savedFromLink,
                source: result.source,
                trimOfJobId: songTrimOnce ? unlockJobId : undefined,
              }),
      });
    }
    // Practice groove (Write a song's grooves): a loop to rehearse over, made for this saved sheet while it is on.
    if (!guest && !example && savedId && musicHome?.enabled) {
      actions.push({ label: groove ? "Practice groove · new feel" : "Practice groove", icon: "rhythm", onPress: () => setGrooveOpen(true) });
    }
    // Notes: a new conversation about this sheet as the Library has it (a fresh result's filed copy too), a change
    // still held behind its Undo sent first.
    if (notesOn && savedId) {
      const id = savedId;
      actions.push({
        label: "Ask Notes about this sheet",
        icon: NOTES_ICON,
        onPress: () => {
          settleHeld();
          navigation.navigate("Assistant", { sheetId: id });
        },
      });
    }
    if (edited) {
      actions.push({
        label: "Discard corrections",
        icon: "retry",
        onPress: confirmDiscard,
      });
    }
    // The Library's and Home's sheet actions, here too (audit M29): Move to folder and, in a choir, its library. Only a
    // sheet in the Library (not one still waiting for Save); the folder list and the choir state are read on the tap.
    if (savedId && !awaitingSave) {
      const id = savedId;
      actions.push({ label: "Move to folder", icon: "folder", onPress: () => void moveToFolder(id) });
      const choir = subscription?.choirName;
      if (choir) actions.push({ label: `Share with ${choir}`, icon: "choir", onPress: () => void shareWithChoir(id, choir) });
    }
    // Keep offline and Delete from Library are for a sheet in the Library (audit M28): a fresh one waiting for Save
    // was offered "Delete from Library" though it was never in it.
    if (savedId && !awaitingSave) {
      const kept = offlineCopies.keepAll || offlineCopies.pinned.has(savedId);
      actions.push({
        label: offlineCopies.keepAll ? "Kept offline (all sheets)" : kept ? "Don't keep offline" : "Keep offline",
        icon: kept ? "kept" : "keep-offline",
        onPress: offlineCopies.keepAll ? undefined : () => void keepSheetOffline(savedId, !kept),
      });
      actions.push({
        label: "Delete from Library",
        style: "destructive",
        icon: "delete",
        // A red row never deletes at once: it asks, as every other delete in the app does.
        onPress: () => confirmDeleteSheet(savedId),
      });
    }
    actions.push({ label: "Cancel", style: "cancel" });

    showDialog({
      kind: "options",
      // The thing acted on is the title (board 7c).
      title: shownTitle || "Sheet options",
      actions,
    });
  }

  /**
   * The same delete as the Library's and Home's (lib/sheetActions, audit M27): one question, then the screen closes
   * and the delete is held behind '"…" deleted · Undo' (the toast is above the navigator), sent when it leaves. It
   * used to say "This cannot be undone" and delete at once, where the lists offered Undo for the same sheet.
   */
  function confirmDeleteSheet(id: string) {
    const target = { id, title: shownTitle || "This sheet" };
    askToDelete(
      [target],
      () => {
        settleHeld();
        leavingUnsaved.current.quiet = true; // gone, not "not saved"
        deleteWithUndo(
          [target],
          // Undone: nothing was sent, so the sheet is simply still there; the Library reads it again on its next visit.
          () => showToast(`“${target.title}” is back in your Library`),
          // Refused: deleteSheets has said why; the sheet stays.
          () => undefined,
        );
        if (navigation.canGoBack()) {
          navigation.goBack();
        } else {
          navigation.navigate("Tabs", { screen: "Library" });
        }
      },
      { undoable: true },
    );
  }

  /**
   * Transpose for my choir: the one edit that moves the notes. Re-keying, the key's other door, is the doh picker's
   * (a re-label: the notes never move, only the syllables above them).
   */
  const transposeControls = (
    <View style={styles.panel}>
      <Text style={styles.panelEyebrow} accessibilityRole="header">Transpose for my choir</Text>
      <Text style={styles.panelHint}>
        Moves every note so the parts sit in your singers' range. The solfa reads exactly as before — only Doh moves.
      </Text>
      <View style={styles.transposeRow}>
        <Touchable
          style={styles.roundStep}
          radius={radii.pill}
          onPress={() => setSemitones((s) => Math.max(-12, s - 1))}
          disabled={semitones <= -12}
          accessibilityLabel="A semitone lower"
        >
          <Icon name="minus" size={18} color={colors.text} />
        </Touchable>
        <View style={styles.transposeReadout}>
          <Text style={styles.transposeValue}>{semitones > 0 ? `+${semitones}` : semitones}</Text>
          <Text style={styles.transposeUnit}>
            {Math.abs(semitones) === 1 ? "semitone" : "semitones"} · {semitones === 0 ? key : `${key} → ${shiftKeyName(key, semitones)}`}
          </Text>
        </View>
        <Touchable
          style={styles.roundStep}
          radius={radii.pill}
          onPress={() => setSemitones((s) => Math.min(12, s + 1))}
          disabled={semitones >= 12}
          accessibilityLabel="A semitone higher"
        >
          <Icon name="add" size={18} color={colors.text} />
        </Touchable>
      </View>
      {rangeReport(view.notes, parts, semitones).map((r) => (
        <View key={r.voice} style={styles.rangeRow}>
          <Text style={styles.rangeVoice}>{r.voice}</Text>
          <Text style={styles.rangeSpan}>
            {pitchName(r.low)} – {pitchName(r.high)}
          </Text>
          <Text
            style={[
              styles.rangeStatus,
              { color: r.status === "ok" ? colors.successText : colors.warningText },
            ]}
          >
            {r.status === "ok"
              ? "comfortable"
              : r.status === "wide"
                ? "too wide"
                : `${r.overBy} ${r.overBy === 1 ? "semitone" : "semitones"} too ${r.status}`}
          </Text>
        </View>
      ))}
      <Button
        label={semitones === 0 ? "Transpose" : `Transpose to ${shiftKeyName(key, semitones)}`}
        icon="transpose"
        onPress={() => void applyTranspose()}
        loading={transposing}
        disabled={semitones === 0}
        style={styles.panelButton}
      />
      {/* The song's backing cannot move with the notes (board o-backing O3/3): said before, only where there is one. */}
      {warnsBeforeTranspose(rows, transposedBy, semitones) ? (
        <View style={styles.backingWarning}>
          <Icon name="song" size={16} color={colors.textFaint} style={styles.backingWarningIcon} />
          <Text style={styles.backingWarningText}>{BACKING_WORDS.beforeTranspose}</Text>
        </View>
      ) : null}
    </View>
  );

  const nothingToShow = solfaStyle === "bars" ? view.notes.length === 0 : activeSolfaLines.length === 0;
  /** No notes were heard (the editor never deletes the last one): why, and the way to another take. */
  const emptySheet = (
    <View style={styles.emptySheet}>
      <Text style={styles.panelHint}>
        No notes were heard in this recording, so there is nothing to read yet. Hum or sing a little closer to the
        phone and record it again.
      </Text>
      {guest ? null : (
        <Button
          label="Record again"
          icon="mic"
          variant="secondary"
          onPress={() => navigation.navigate("Tabs", { screen: "Record" })}
        />
      )}
    </View>
  );

  // A locked take (pay per song): nothing of it shows until it is unlocked, so the screen is its bar alone, under its title.
  if (songLocked && access) {
    return (
      <Screen contentStyle={styles.screen}>
        <ScrollView
          contentContainerStyle={[styles.content, { paddingBottom: spacing.xl + insets.bottom }]}
          showsVerticalScrollIndicator={false}
        >
          <View style={styles.topBar}>
            <IconButton icon="back" label="Go back" onPress={goBack} />
          </View>
          <Text style={styles.title} accessibilityRole="header">
            {shownTitle}
          </Text>
          <UnlockBar
            access={access}
            title={shownTitle}
            credits={songCredits}
            busy={unlocking}
            problem={unlockProblem}
            onUnlock={startUnlock}
            onPro={unlockWithPro}
          />
        </ScrollView>
      </Screen>
    );
  }

  return (
    // Any touch on the sheet sends Doh's toast away; the touch still does what it was for.
    <Screen contentStyle={styles.screen} onTouchStart={celebrating ? touchedSheet : undefined}>
      <KeyboardAvoider>
        <ScrollView
          contentContainerStyle={[
            styles.content,
            {
              paddingBottom:
                (preview ? DOCK_CLEARANCE + backingClearance : spacing.xl) +
                insets.bottom +
                (guest ? keepHeight + KEEP_GAP : 0) +
                (offerSave ? SAVE_PILL_ROOM : 0) +
                adRoom,
            },
          ]}
          keyboardShouldPersistTaps="handled"
          showsVerticalScrollIndicator={false}
        >
          {/* ── Top bar ──────────────────────────────────────────────────── */}
          {/* A guest's preview (board l-ux-high/07) is only read: × closes it, and nothing saves or shares. */}
          <View style={styles.topBar}>
            <IconButton icon={guest ? "close" : "back"} label={guest ? "Close" : "Go back"} onPress={goBack} />
            {guest || example ? null : (
              <View style={styles.topActions}>
                {/* The link's one home (board n-ux-low Q1c): a shared sheet's Share offers it again or stops it. */}
                <IconButton
                  icon="share"
                  label={shareToken ? "Shared with a link" : "Share link"}
                  onPress={shareToken ? openShared : () => void shareLink()}
                  busy={sharing}
                />
                {/* The pencil names the sheet; an unsaved one is saved by the Save to Library pill over the dock. */}
                <IconButton
                  icon="rename"
                  label={savedId ? "Rename" : "Name this sheet"}
                  onPress={() => setNaming((n) => !n)}
                  active={naming}
                />
              </View>
            )}
          </View>

          {/* ── Title ───────────────────────────────────────────────────── */}
          {guest || example ? (
            <Text style={styles.title} accessibilityRole="header">
              {shownTitle}
            </Text>
          ) : (
            <Touchable
              onPress={() => setNaming((n) => !n)}
              ripple={false}
              scaleTo={motion.scale.row}
              haptic="none"
              style={styles.titleRow}
              // The sheet's heading, as a guest's title is (audit L63): a screen reader's heading jump lands here, and
              // a double tap still names it (the hint says so; the top bar's pencil is the plain Rename button).
              accessibilityRole="header"
              accessibilityLabel={shownTitle}
              accessibilityHint={savedId ? "Rename" : "Name and save"}
              // Save and Play sit after every note in reading order (they float over the dock): the title, read first,
              // offers them as actions so a screen reader need not swipe past the whole sheet (audit M33).
              accessibilityActions={[
                ...(offerSave ? [{ name: "save", label: "Save to Library" }] : []),
                ...(preview && !locked ? [{ name: "play", label: "Play the tune" }] : []),
              ]}
              onAccessibilityAction={(e) => {
                if (e.nativeEvent.actionName === "save") void (awaitingSave ? keep() : save({ offerNext: true }));
                else if (e.nativeEvent.actionName === "play") void practice.togglePlay();
              }}
            >
              <Text style={[styles.title, styles.titleInRow]}>{shownTitle}</Text>
              {/* The pencil says the name can be changed, as the top bar's does. */}
              <Icon name="rename" size={18} color={colors.textMuted} style={styles.titlePencil} />
            </Touchable>
          )}
          {/* What the take was; "saved" is said once, by the toast (board n-ux-low Q1c). */}
          {guest ? (
            <Text style={styles.subtitle}>{`${takeKind(result)} · ${key}`}</Text>
          ) : example ? (
            <Text style={styles.subtitle}>{EXAMPLE_SUBTITLE}</Text>
          ) : autoSaved && !result.source ? (
            <Text style={styles.subtitle}>{takeKind(result)}</Text>
          ) : subtitle ? (
            <Text style={styles.subtitle}>{subtitle}</Text>
          ) : null}

          {naming ? (
            <View style={styles.panel}>
              {savedId && !awaitingSave ? null : <Text style={styles.panelHint}>Give this sheet a name so you can find it later.</Text>}
              <TextField
                label="Title"
                // Opened by the pencil or the title to type a name (audit L72): the keyboard comes with it.
                autoFocus
                value={title}
                onChangeText={setTitle}
                onBlur={commitTitle}
                onSubmitEditing={submitTitle}
                returnKeyType="done"
                autoCapitalize="sentences"
                placeholder="Name this sheet…"
              />
              {savedId && awaitingSave ? (
                <Button label="Save to Library" icon="save" onPress={() => void keep()} loading={saving} disabled={!title.trim()} />
              ) : savedId ? (
                <Button
                  label="Rename"
                  variant="secondary"
                  onPress={rename}
                  loading={renaming}
                  disabled={!title.trim() || title.trim() === committedTitle}
                />
              ) : (
                <Button
                  label="Save to Library"
                  icon="save"
                  onPress={save}
                  loading={saving}
                  disabled={!title.trim()}
                />
              )}
            </View>
          ) : null}

          {/* ── Song credit: a linked song is acknowledged by title and artist ─── */}
          {result.source ? (
            <View style={styles.credit}>
              {result.source.thumbnailUrl ? (
                <Image source={{ uri: result.source.thumbnailUrl }} style={styles.creditThumb} />
              ) : (
                <View style={[styles.creditThumb, styles.creditThumbEmpty]}>
                  <Icon name="song" size={18} color={colors.textMuted} />
                </View>
              )}
              <View style={styles.creditBody}>
                <Text style={styles.creditTitle} numberOfLines={1}>{result.source.title}</Text>
                <Text style={styles.creditLine} numberOfLines={1}>Lead vocal, transcribed with NoteFusion</Text>
              </View>
            </View>
          ) : null}
          {/* The link is its own small button under the sentence (audit L62): a link inside a line of text is a
              target a few letters wide, and a screen reader reads it as part of the sentence. */}
          {hymnSource ? (
            <View>
              <Text style={styles.notice}>{hymnCreditLine(hymnSource)}</Text>
              {hymnSource.url ? (
                <Button
                  label={isPiece(hymnSource) ? "Read about it" : "See the hymn"}
                  variant="text"
                  size="sm"
                  icon="chevron"
                  iconPosition="right"
                  onPress={() => Linking.openURL(hymnSource.url).catch(() => undefined)}
                  style={styles.problemAction}
                />
              ) : null}
            </View>
          ) : null}
          {/* What the preview is; the way to keep it is the card pinned at the bottom alone (audit L74). */}
          {guest ? (
            <Text style={styles.notice}>Free preview: the first {GUEST_MAX_SECONDS} seconds.</Text>
          ) : example ? (
            <Text style={styles.notice}>{EXAMPLE_NOTICE}</Text>
          ) : result.source?.preview && result.source.notice ? (
            // A problem is the amber sign and plain words; blue is kept for information (board n-ux-low Q1d).
            <ProblemNote sentence={15} style={styles.problem}>{result.source.notice}</ProblemNote>
          ) : result.truncated && !songCut ? (
            // A trial or bought one (`proFeatures`) was read for Pro's six minutes, as Pro's is; so is every pay-per-song take.
            section || isPro || proFeatures === true || (!!access && access.state !== "legacy") ? (
              <ProblemNote sentence={15} style={styles.problem}>
                {section
                  ? "Only the first part of the section you chose fit; the rest was left out."
                  : "The first six minutes of the song were transcribed."}
              </ProblemNote>
            ) : (
              <View>
                <ProblemNote sentence={15} style={styles.problem}>
                  {/* The week's free one is read for its first minute; a link's free preview is a minute too. */}
                  {result.source ? "Free preview: the first minute." : "The free one transcribes the first minute."}
                </ProblemNote>
                <Button
                  label="Whole song with Pro"
                  variant="text"
                  size="sm"
                  icon="chevron"
                  iconPosition="right"
                  onPress={() => navigation.navigate("Upgrade")}
                  style={styles.problemAction}
                />
              </View>
            )
          ) : null}

          {/* ── The numbers that matter ─────────────────────────────────── */}
          <View style={styles.stats}>
            {/* A guest's figures are read, not changed: no pickers behind them. */}
            <Stat
              value={doh}
              caption={rekeying ? "Saving" : "Doh"}
              onPress={guest ? undefined : openDohPicker}
              active={pickingKey}
              accessibilityLabel={`Key ${key}, doh is ${doh}.${guest ? "" : " Change key"}`}
            />
            <Stat
              value={String(tempo)}
              caption="BPM"
              onPress={guest ? undefined : () => {
                setPickingTempo((p) => !p);
                setPickingKey(false);
                setPickingMeter(false);
              }}
              active={pickingTempo}
              accessibilityLabel={`Tempo ${tempo} BPM.${guest ? "" : " Change tempo"}`}
            />
            <Stat
              value={timeSignature}
              caption="Time"
              onPress={guest ? undefined : () => {
                setPickingMeter((p) => !p);
                setPickingKey(false);
                setPickingTempo(false);
              }}
              active={pickingMeter}
              accessibilityLabel={`Time signature ${timeSignature}.${guest ? "" : " Change meter"}`}
            />
          </View>

          {/* Every result says how sure it is: the level and the number (lib/confidence `accuracyLabel`). */}
          <AccuracyBadge conf={overallConfidence} />
          {/* A song says how melodic it is, and what was rapped and left out of the notes (lib/songWords). */}
          {instrumentsLine(result) ?? singingLine(result.singing) ? (
            <Text style={styles.notice}>{instrumentsLine(result) ?? singingLine(result.singing)}</Text>
          ) : null}

          {/* What to do about it, only when there is something to do. The doubtful notes are tinted on the sheet, so
              a middling one points at them. */}
          {shownConfNote ? <ProblemNote sentence={15} style={styles.problem}>{shownConfNote}</ProblemNote> : null}
          {/* A cut sheet has Unlock this song under it instead. */}
          {weak && !songCut ? (
            <WeakResultCard
              card={weak}
              onPro={() => {
                void logAnalyticsEvent("weak_result_pro_tap", { cause: weak.cause });
                openPlans();
              }}
              onFix={() => {
                void logAnalyticsEvent("weak_result_fix_tap", { cause: weak.cause });
                if (lowCount > 0) startReview();
                else openNote(0);
              }}
              onTips={() => void logAnalyticsEvent("weak_result_tips_tap", { cause: weak.cause })}
              onTrim={guest || example ? undefined : () => {
                void logAnalyticsEvent("weak_result_trim_tap", { cause: weak.cause });
                openTrim({
                  jobId: sourceJobId ?? (songTrimOnce ? unlockJobId : undefined),
                  fromLink: savedFromLink,
                  source: result.source,
                  trimOfJobId: songTrimOnce ? unlockJobId : undefined,
                });
              }}
            />
          ) : null}
          {/* A sheet too unsure to cost anything says so (audit M36): the free one, or a bought one, was handed back. */}
          {result.notCounted && !guest ? (
            <Text style={styles.notice}>This one didn't count: it was too hard to hear, so your transcription was handed back.</Text>
          ) : null}

          {/* The two questions start as one row each (board: audit H10): opened, they show their previews and choices.
              Fully drawn, they pushed the sheet itself below the fold on a 360 × 640 phone. */}
          {hymnAsk && result.hymnMatch && !guest && openQuestion !== "hymn" ? (
            <QuestionRow
              icon="hymns"
              question={isPiece(result.hymnMatch) ? "Is this the piece?" : "Is this a hymn?"}
              detail={chosenSetting(result.hymnMatch)?.title ?? result.hymnMatch.title}
              onPress={() => setOpenQuestion("hymn")}
            />
          ) : null}
          {hymnAsk && result.hymnMatch && !guest && openQuestion === "hymn" ? (
            <View style={styles.panel}>
              <Text style={styles.panelEyebrow} accessibilityRole="header">{isPiece(result.hymnMatch) ? "Is this the piece?" : "Is this a hymn?"}</Text>
              {hymnAsk === "version" && chosenSetting(result.hymnMatch) ? (
                // The page's printed words named the hymn: offered as itself, sung to the matched tune.
                <View>
                  <Text style={styles.panelHint}>
                    This page is <Text style={styles.hymnName}>{chosenSetting(result.hymnMatch)!.title}</Text>, sung
                    to {result.hymnMatch.title}. Use the hymnbook version, with its words? Its notes and bar lines come
                    from the published score.
                  </Text>
                  <Button
                    label="See the hymn"
                    variant="text"
                    size="sm"
                    icon="chevron"
                    iconPosition="right"
                    onPress={() => Linking.openURL(chosenSetting(result.hymnMatch)!.url).catch(() => undefined)}
                    style={styles.panelLink}
                  />
                </View>
              ) : (
                <View>
                  <Text style={styles.panelHint}>
                    This sounds like{" "}
                    <Text style={styles.hymnName}>
                      {hymnAsk === "version" ? hymnLabel(result.hymnMatch) : result.hymnMatch.title}
                    </Text>
                    {hymnAsk === "version"
                      ? `. Use the ${isPiece(result.hymnMatch) ? "published" : "hymnbook"} version? Its notes, rhythm and bar lines come from the published score, in the key you sang.`
                      : "."}
                  </Text>
                  {result.hymnMatch.url ? (
                    <Button
                      label={isPiece(result.hymnMatch) ? "Read about it" : "See the hymn"}
                      variant="text"
                      size="sm"
                      icon="chevron"
                      iconPosition="right"
                      onPress={() => Linking.openURL(result.hymnMatch!.url).catch(() => undefined)}
                      style={styles.panelLink}
                    />
                  ) : null}
                </View>
              )}
              {/* Both openings, bar lines and meter as each writes them, so the swap is seen before it is made. */}
              {hymnPreview ? (
                <View style={styles.compare}>
                  <Text style={styles.compareLabel}>Yours · {hymnPreview.yoursMeter}</Text>
                  <Text style={styles.compareLine}>{hymnPreview.yours}</Text>
                  <Text style={[styles.compareLabel, styles.compareGap]}>{isPiece(result.hymnMatch) ? "Published" : "Hymnbook"} · {hymnPreview.bookMeter}</Text>
                  <Text style={[styles.compareLine, styles.compareBook]}>{hymnPreview.book}</Text>
                </View>
              ) : null}
              <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.chipScroll}>
                {hymnAsk === "version" && result.hymnMatch.settings?.length ? (
                  <Touchable
                    style={styles.chip}
                    radius={radii.pill}
                    onPress={() => setPickingHymn(true)}
                    accessibilityLabel={`Which hymn is it? ${result.hymnMatch.settingsTotal ?? result.hymnMatch.settings.length} are sung to this tune`}
                  >
                    <Text style={styles.chipText}>{chosenSetting(result.hymnMatch) ? "Not this hymn?" : "Which hymn is it?"}</Text>
                  </Touchable>
                ) : null}
                {/* An action, so a button (audit L65): the selected chip's wash said "already chosen". */}
                {hymnAsk === "version" ? (
                  <Button
                    label={isPiece(result.hymnMatch) ? "Use the published" : "Use the hymnbook"}
                    size="sm"
                    style={styles.chipRowButton}
                    onPress={() => chooseHymnbook(true, chosenSetting(result.hymnMatch) ?? undefined)}
                    accessibilityLabel={`Use the ${isPiece(result.hymnMatch) ? "published" : "hymnbook"} version of ${chosenSetting(result.hymnMatch)?.title ?? result.hymnMatch.title}`}
                  />
                ) : null}
                <Touchable
                  style={styles.chip}
                  radius={radii.pill}
                  onPress={() => chooseHymnbook(false)}
                  accessibilityLabel={hymnAsk === "version" ? "Keep your own version" : "Dismiss"}
                >
                  <Text style={styles.chipText}>{hymnAsk === "version" ? "Keep mine" : "Dismiss"}</Text>
                </Touchable>
              </ScrollView>
              {result.hymnMatch.settings?.length ? (
                <HymnSettingSheet
                  match={result.hymnMatch}
                  jobId={sourceJobId}
                  visible={pickingHymn}
                  onClose={() => setPickingHymn(false)}
                  onPick={(setting) => {
                    setPickingHymn(false);
                    chooseHymnbook(true, setting);
                  }}
                />
              ) : null}
            </View>
          ) : null}

          {askingDoh && openQuestion !== "doh" ? (
            <QuestionRow
              icon="doh"
              question="Which doh is it?"
              detail={`${dohPreviews.length + 1} fit your tune`}
              onPress={() => setOpenQuestion("doh")}
            />
          ) : null}
          {askingDoh && openQuestion === "doh" ? (
            <View style={styles.panel}>
              <Text style={styles.panelEyebrow} accessibilityRole="header">Which doh is it?</Text>
              <Text style={styles.panelHint}>
                Your tune fits more than one doh. Here is how it starts in each; tap the one you sang in.
              </Text>
              {/* Each row is the rewrite a tap makes, of the first eight notes; the one shown is "Now". */}
              <DohChoiceRow
                letter={doh}
                opening={openingBars(view.notes, timeSignature)}
                now
                disabled={rekeying}
                onPress={() => chooseDoh(null)}
              />
              {dohPreviews.map(({ choice, opening }) => (
                <DohChoiceRow
                  key={choice.key}
                  letter={dohLetter(choice.key)}
                  opening={opening}
                  disabled={rekeying}
                  onPress={() => chooseDoh(choice)}
                />
              ))}
            </View>
          ) : null}

          {/* ── Tempo picker (F-07) ────────────────────────────────────────── */}
          {pickingTempo ? (
            <View style={styles.panel}>
              <Text style={styles.panelHint}>
                How fast it plays, and the tempo written on the sheet: 20 to 300 beats a minute.{savedId ? " Saved with the sheet." : ""}
              </Text>
              <View style={styles.stepperRow}>
                {[-5, -1].map((d) => (
                  <Touchable
                    key={d}
                    onPress={() => handleTempoChange(Math.max(20, tempo + d))}
                    style={styles.stepPill}
                    radius={radii.pill}
                    accessibilityLabel={`Decrease tempo by ${-d} BPM`}
                  >
                    <Text style={styles.stepText}>{d}</Text>
                  </Touchable>
                ))}
                <Text style={styles.stepValue}>{tempo}</Text>
                {[1, 5].map((d) => (
                  <Touchable
                    key={d}
                    onPress={() => handleTempoChange(Math.min(300, tempo + d))}
                    style={styles.stepPill}
                    radius={radii.pill}
                    accessibilityLabel={`Increase tempo by ${d} BPM`}
                  >
                    <Text style={styles.stepText}>+{d}</Text>
                  </Touchable>
                ))}
              </View>
            </View>
          ) : null}

          {/* ── Meter picker ────────────────────────────────────────────────── */}
          {pickingMeter ? (
            <View style={styles.panel}>
              <Text style={styles.panelHint}>
                Where bar 1 starts and how many beats in a bar. The bar lines move in the solfa, on the staff and in the
                PDF; the notes stay as they are.
              </Text>
              <Text style={[styles.panelHint, styles.panelHintStrong]} accessibilityLiveRegion="polite">
                {describeBars(view.notes, timeSignature)}
              </Text>
              {/* Two by two, each a whole half of the row: every target at least 48 px tall on a 360 px phone. */}
              <View style={styles.barMoves}>
                {([[-1, "1 beat earlier"], [1, "1 beat later"], [-0.5, "½ beat earlier"], [0.5, "½ beat later"]] as const).map(
                  ([later, words]) => (
                    <Touchable
                      key={later}
                      onPress={() => void handleBarLine(later)}
                      style={[styles.stepPill, styles.barMove]}
                      radius={radii.pill}
                      accessibilityLabel={`Move the bar line ${words}`}
                    >
                      <Text style={styles.barMoveText}>{words}</Text>
                    </Touchable>
                  ),
                )}
              </View>
              <Text style={styles.panelHint}>Beats in a bar</Text>
              <View style={styles.meterRow}>
                {METERS.map((m) => (
                  <Touchable
                    key={m}
                    onPress={() => void handleBarLine(0, m)}
                    style={[styles.chip, styles.meterChip, timeSignature === m && styles.chipOn]}
                    radius={radii.pill}
                    accessibilityState={{ selected: timeSignature === m }}
                    accessibilityLabel={`Set meter to ${m}`}
                  >
                    <Text style={[styles.chipText, timeSignature === m && styles.chipTextOn]}>{m}</Text>
                  </Touchable>
                ))}
              </View>
            </View>
          ) : null}

          {/* One amber row when the model doubted some notes. Tapping opens the piano on
              the flagged piece: a doubtful note is a *pitch* question, and the fastest
              answer to one is pressing the key and hearing it. */}
          {showCheck && firstLow ? (
            <Touchable
              style={styles.check}
              onPress={startReview}
              scaleTo={motion.scale.row}
              radius={radii.md}
              accessibilityLabel={`Review ${lowCount} low-confidence notes`}
            >
              <Icon name="problem" size={18} color={colors.warning} />
              <Text style={styles.checkText} numberOfLines={1}>
                <Text style={styles.checkStrong}>
                  {lowCount} note{lowCount > 1 ? "s" : ""} to check
                </Text>
                {` · ${firstLow.solfa}${firstLow.octaveMark} in bar ${barOf(firstLow, timeSignature)}`}
              </Text>
              <Icon name="chevron" size={16} color={colors.textFaint} />
            </Touchable>
          ) : null}

          {/* ── Actions (none on a guest's preview: an account is what they come with) ── */}
          {guest ? null : (
            <View style={styles.actions}>
              <Action icon="transpose" label="Transpose" active={panel === "transpose"} onPress={() => togglePanel("transpose")} />
              <Action icon="lyrics" label="Lyrics" active={panel === "lyrics"} onPress={() => togglePanel("lyrics")} />
              {/* One name each (audit M30): "Parts" for the four voices (it was SATB here and "Four-part harmony" in its
                  panel), and "Sing back" for a take marked note by note, apart from the dock's Practise (Learn my part). */}
              {/* A cut sheet's parts come with the song: Unlock this song. */}
              <Action icon="parts" label="Parts" active={panel === "parts"} onPress={() => (songCut && !freeTakeParts ? startUnlock() : togglePanel("parts"))} />
              <Action icon="sing" label="Sing back" active={panel === "sing"} onPress={() => togglePanel("sing")} />
              {/* The example: no Export and no ⋯ (board n-ux-low Q4j). */}
              {example ? null : (
                <Action icon="export" label="Export" active={panel === "export"} onPress={() => togglePanel("export")} />
              )}
              {example ? null : <Action icon="more" label="More" onPress={openOptions} accessibilityLabel="Sheet options" />}
            </View>
          )}

          {/* ── A locked sheet: what Pro adds to it, one line under the actions (lib/proNudge) ── */}
          {/* A cut sheet has Unlock this song under it instead (pay per song). */}
          {locked && !guest && !example && !songCut ? (
            <View style={styles.proLine}>
              <Text style={styles.proLineText}>{PRO_LINE}</Text>
              <Button label="See Pro" size="sm" onPress={() => { void logAnalyticsEvent("pro_line_tap"); unlockPlayback(); }} accessibilityLabel="See Pro plans" />
            </View>
          ) : null}

          {panel === "transpose" ? transposeControls : null}

          {/* ── Lyrics: the words under the solfa ──────────────────────────── */}
          {panel === "lyrics" ? (
            <View style={styles.panel}>
              {/* The words the worker heard in a song, the rapped ones marked, and what it did not catch. */}
              {wordLines(result.words).length ? (
                <View style={styles.wordsHeard} accessibilityLabel="Words we heard">
                  <Text style={styles.panelHint}>Words we heard. The sung ones are under the notes; check them against the song.</Text>
                  {wordLines(result.words).map((l, i) => (
                    <Text key={i} style={styles.wordLine}>
                      <Text style={styles.wordTime}>{l.time}  </Text>
                      {l.text}
                      {l.rapped ? <Text style={styles.wordTime}>  · Rapped</Text> : null}
                    </Text>
                  ))}
                </View>
              ) : null}
              {unheardNote(result.words) ? <Text style={styles.panelHint}>{unheardNote(result.words)}</Text> : null}
              <TextField
                label="Lyrics"
                value={lyrics}
                onChangeText={setLyrics}
                onBlur={() => void commitLyrics()}
                placeholder="A-ma-zing grace, how sweet the sound…"
                autoCapitalize="sentences"
                multiline
                numberOfLines={3}
              />
              <Text style={styles.panelHint}>
                Split syllables with hyphens (a-ma-zing); each syllable goes under the next note. Use grace_ to hold a syllable over two notes.
              </Text>
            </View>
          ) : null}

          {/* ── Voices: SATB under the tune ──────────────────────────────────── */}
          {panel === "parts" ? (
            <View style={styles.panel}>
              <View style={styles.panelHeader}>
                <Text style={styles.panelTitle} accessibilityRole="header">
                  {result.partsSource === "heard" ? "The four parts, as sung" : "Parts"}
                </Text>
                {!isPro && !partsView && !freeHarmony && !songExtras && !freeTakeParts ? <ProPriceTag price={proPrice} /> : null}
              </View>
              {partsView && freeTakeParts ? (
                <Text style={styles.panelHint}>Hear the parts and learn yours when you unlock this song.</Text>
              ) : partsView && locked ? (
                <>
                  <Button
                    label="Learn my part"
                    variant="secondary"
                    icon="lock"
                    onPress={unlockPlayback}
                    style={styles.panelButton}
                    accessibilityLabel={`Learn my part. ${PLAYBACK_LOCK_LINE} See Pro plans`}
                  />
                  <Text style={styles.panelHint}>{PLAYBACK_LOCK_LINE}</Text>
                </>
              ) : partsView ? (
                <Button
                  label="Learn my part"
                  icon="learn-part"
                  onPress={() => void openPractice()}
                  style={styles.panelButton}
                />
              ) : null}
              {partsView ? (
                partsView.map(({ name, lines }) => (
                  <View key={name} style={styles.voice}>
                    <Text style={styles.voiceName}>{name.charAt(0).toUpperCase() + name.slice(1)}</Text>
                    <ScrollView horizontal showsHorizontalScrollIndicator={false}>
                      <Text style={styles.voiceLines}>{lines.slice(1).join("\n")}</Text>
                    </ScrollView>
                  </View>
                ))
              ) : isPro || songExtras || freeTakeParts || (freeHarmony && !songRough) ? (
                <>
                  <Text style={styles.panelHint}>
                    {freeTakeParts
                      ? "Your free take comes with its four parts: alto, tenor and bass written under it the way a hymn arranger would, to read. Hear them when you unlock this song."
                      : freeHarmony && !isPro && !songExtras
                      ? "Try it once, free: alto, tenor and bass written under this tune the way a hymn arranger would. Pro writes parts for every sheet."
                      : "The sheet shows the voice we heard. When you want a choir arrangement, alto, tenor and bass are written under it the way a hymn arranger would."}
                  </Text>
                  <Button
                    label={freeHarmony && !songExtras && !freeTakeParts ? "Write alto, tenor and bass · 1 free" : "Write alto, tenor and bass"}
                    variant="secondary"
                    icon="parts"
                    loading={harmonising}
                    onPress={() => void writeParts()}
                    style={styles.panelButton}
                  />
                </>
              ) : (
                <>
                  <Text style={styles.panelHint}>
                    Alto, tenor and bass, written under this tune the way a hymn arranger would — ready for your choir.
                  </Text>
                  {/* A quiet row with Pro's crown and its price, no longer blue: blue is for information. */}
                  <Touchable
                    onPress={() => navigation.navigate("Upgrade", offer.monthly ? { planId: offer.monthly.id } : undefined)}
                    style={styles.proRow}
                    radius={radii.md}
                    scaleTo={motion.scale.row}
                    accessibilityLabel={`Write alto, tenor and bass. With Pro${proPrice ? `, ${proPrice}` : ""}`}
                  >
                    <View style={styles.proRowTile}>
                      <Icon name="pro" size={18} color={colors.premium} />
                    </View>
                    <View style={styles.proRowText}>
                      <Text style={styles.proRowTitle}>Write alto, tenor and bass</Text>
                      <Text style={styles.proRowLine}>{proPrice ? `With Pro, ${proPrice}` : "With Pro"}</Text>
                    </View>
                    <Icon name="chevron" size={16} color={colors.textFaint} />
                  </Touchable>
                </>
              )}
            </View>
          ) : null}

          {/* ── Sing it: a take, marked note by note ────────────────────────── */}
          {panel === "sing" ? (
            view.notes.length > 0 ? (
              <SingAlong
                melody={view.notes}
                parts={isPro ? parts : null}
                tempoBpm={tempo}
                timeSignature={timeSignature}
                isPro={isPro}
                proPrice={proPrice}
                // Marking a take is what Pro adds here, so the practice words, not the downloads'.
                onRequirePro={practiceUpsell}
                sheetId={savedId}
              />
            ) : (
              <Text style={styles.panelHint}>There are no notes to sing: none were heard in this recording.</Text>
            )
          ) : null}

          {/* ── Export & Share ─────────────────────────────────────────────────── */}
          {/* ── Fix a note, said in words (lib/sheetEdit; the web's sheet-edit.js) ── */}
          {panel === "fix" ? (
            <View style={styles.panel}>
              <TextField
                label="The change to make"
                value={fixText}
                onChangeText={setFixText}
                onSubmitEditing={fixNote}
                placeholder="make the second m an f"
                autoCapitalize="none"
                autoCorrect={false}
                returnKeyType="done"
                maxLength={120}
              />
              {/* The ways it can be said, as chips that fill the box (audit L72: quoted in a sentence, none could be
                  tapped): one is changed to the note meant rather than typed out. */}
              <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.chipScroll}>
                {FIX_EXAMPLES.map((phrase) => (
                  <Touchable
                    key={phrase}
                    style={styles.chip}
                    radius={radii.pill}
                    onPress={() => setFixText(phrase)}
                    accessibilityLabel={`Start from “${phrase}”`}
                  >
                    <Text style={styles.chipText}>{phrase}</Text>
                  </Touchable>
                ))}
              </ScrollView>
              <Text style={styles.panelHint}>Tap one to start from it. Bars are counted as the staff numbers them.</Text>
              {fixSaid ? <Text style={[styles.panelHint, styles.panelHintStrong]} accessibilityLiveRegion="polite">{fixSaid}</Text> : null}
              <View style={styles.fixActions}>
                <Button label="Change it" size="sm" onPress={fixNote} disabled={!fixText.trim()} />
                {fixUndo.length > 0 ? <Button label="Undo" icon="restart" size="sm" variant="secondary" onPress={undoFix} /> : null}
              </View>
            </View>
          ) : null}

          {panel === "export" ? (
            <View style={styles.panel}>
              <Text style={styles.panelHint}>
                {isPro
                  ? "Share the solfa or the lead sheet to your choir group, or download the sheet as PDF, MusicXML or MIDI."
                  : (
                    <>
                      {pdfAd
                        ? "The solfa and the lead sheet as text are free, and the PDF after a short ad; the PDF carries a NoteFusion mark. MusicXML, MIDI and an unmarked PDF with no ad come with Pro"
                        : "The solfa and the lead sheet as text and the PDF are free; the PDF carries a NoteFusion mark. MusicXML, MIDI and an unmarked PDF come with Pro"}
                      {/* The price said once, here; the rows keep their short PRO tag. */}
                      {proPrice ? (
                        <>
                          , <Text style={styles.panelHintStrong}>{proPrice}</Text>
                        </>
                      ) : null}
                      .
                    </>
                  )}
              </Text>
              <ExportRow
                icon="solfa"
                label="Share Tonic Solfa text"
                onPress={() => void handleExportSolfa()}
                busy={exportingType === "solfa"}
              />
              <ExportRow
                icon="solfa"
                label="Share lead sheet text"
                onPress={() => void handleExportLeadSheet()}
                busy={exportingType === "leadsheet"}
              />
              <ExportRow
                icon="pdf"
                label={drawingForPdf ? "Drawing the staff…" : isPro ? "Download PDF" : pdfAd ? PDF_AD_BUTTON : "Download PDF (free, marked)"}
                onPress={() => void handleExportPdf()}
                busy={exportingType === "pdf"}
                disabled={!hasScore}
              />
              <ExportRow
                icon="midi"
                label="Download MIDI"
                pro={!isPro && !songExtras}
                onPress={() => void handleExportMidi()}
                busy={exportingType === "midi"}
                disabled={(isPro || songExtras) && view.notes.length === 0}
              />
              <ExportRow
                icon="musicxml"
                label="Download MusicXML"
                pro={!isPro && !songExtras}
                onPress={() => void exportScore()}
                busy={exportingType === "musicxml"}
                disabled={!hasScore}
                last={!canDownloadBacking}
              />
              {canDownloadBacking ? (
                <ExportRow
                  icon="song"
                  label="Download backing track (MP3)"
                  pro={!isPro && !songExtras}
                  onPress={() => void handleExportBacking()}
                  busy={exportingType === "backing"}
                  last
                />
              ) : null}
            </View>
          ) : null}

          {/* ── How to read it: Solfa | Staff, and the solfa's layout (board n-ux-low Q1a–b) ── */}
          <View style={styles.readingRow}>
            <Segmented
              segments={[
                { id: "solfa", label: "Solfa", icon: "solfa", accessibilityLabel: "Show tonic solfa" },
                { id: "staff", label: "Staff", icon: "staff", accessibilityLabel: "Show staff notation" },
              ]}
              value={notationView}
              onChange={(v) => chooseView(v === "staff" ? "staff" : solfaStyle)}
            />
            {notationView === "solfa" ? (
              <Touchable
                onPress={() => setChoosingLayout(true)}
                style={styles.layoutPill}
                radius={radii.pill}
                accessibilityLabel={`Layout: ${layoutName(solfaStyle)}. Change the layout`}
              >
                <Text style={styles.layoutPillText}>{layoutName(solfaStyle)}</Text>
                <Icon name="down" size={14} color={colors.textMuted} />
              </Touchable>
            ) : null}
          </View>

          {/* ── The notation, from the same note data whichever way it is read ── */}
          <View style={styles.notation}>
            {!viewRead ? (
              // The remembered reading is still being looked up: its place, held blank, so the sheet never flips.
              <View style={styles.notationHold} />
            ) : null}
            {viewRead && notationView === "solfa" ? (
              // The mark, faint behind the solfa — the board's watermark.
              <View pointerEvents="none" style={styles.watermark}>
                <Mark height={200} color={colors.text} />
              </View>
            ) : null}
            {!viewRead ? null : notationView === "solfa" ? (
              nothingToShow ? (
                emptySheet
              ) : solfaStyle === "bars" ? (
                <>
                  <SheetGrid
                    notes={view.notes}
                    lyrics={lyricsUnder}
                    chords={chordView}
                    timeSignature={timeSignature}
                    barCount={barCount}
                    playingNote={playingNote}
                    onSelectNote={guest ? undefined : openNote}
                  />
                  {guest ? null : <Text style={styles.gridHint}>Tap a syllable to fix it.</Text>}
                </>
              ) : solfaStyle === "hymn" ? (
                <ScrollView horizontal showsHorizontalScrollIndicator={false}>
                  <View>
                    <Text style={styles.solfaHeader}>{activeSolfaLines[0]}</Text>
                    {hymn.map((bars, r) => (
                      <View key={r} style={styles.hymnRow}>
                        {bars.map((bar, b) => (
                          <View key={b} style={styles.hymnBar}>
                            {bar.map((cell, c) => (
                              <View key={c} style={styles.hymnCell}>
                                <Text style={styles.hymnSolfa}>{cell.solfa}</Text>
                                <Text style={styles.hymnLyric} numberOfLines={1}>{cell.lyric}</Text>
                              </View>
                            ))}
                          </View>
                        ))}
                      </View>
                    ))}
                  </View>
                </ScrollView>
              ) : (
                activeSolfaLines.map((line, i) => (
                  <View key={i} style={styles.solfaLineWrap}>
                    {activeSolfaLines.length > 1 && (
                      <Text style={styles.solfaLineNum}>{i + 1}</Text>
                    )}
                    {/* A line scrolls sideways as the Hymn layout's do, and is never wrapped (audit M35): wrapped at
                        360 px it broke mid-bar, and the chords above lost the syllables they sit on. */}
                    <ScrollView horizontal showsHorizontalScrollIndicator={false} style={styles.solfaLineColumn}>
                      <View>
                        {/* The chords over the bar, in the same monospaced face so each symbol sits
                            on the syllable it belongs to (lib/chordRow). */}
                        {chordLines?.[i]?.trim() ? (
                          <Text style={styles.chordLine}>{chordLines[i]}</Text>
                        ) : null}
                        <Text style={[styles.solfaLine, i === 0 && styles.solfaHeader]}>{line}</Text>
                      </View>
                    </ScrollView>
                  </View>
                ))
              )
            ) : view.notes.length === 0 ? (
              emptySheet
            ) : (
              <View>
                <ScoreView
                  ref={scoreRef}
                  notes={view.notes}
                  words={staveWords}
                  timeSignature={timeSignature}
                  musicalKey={key}
                  bars={barCount}
                  cursorBeat={cursorBeat}
                  onSelectNote={guest ? undefined : openNote}
                  onRendered={() => setStaffDraws((n) => n + 1)}
                  accessibilityLabel={`Staff notation, ${barCount} bar${barCount === 1 ? "" : "s"}, doh is ${doh}. Switch the view to Solfa to hear it note by note.`}
                />
                {/* What the ring means, under the stave, only when there is a ringed note. */}
                {lowCount > 0 ? (
                  <View style={styles.ringLegend}>
                    <Svg width={24} height={24}>
                      <Circle cx={12} cy={12} r={10} fill="none" stroke={colors.warning} strokeWidth={1.6} strokeDasharray="2.4 2.6" />
                      <Ellipse cx={12} cy={12} rx={5.6} ry={4} transform="rotate(-22 12 12)" fill={colors.warning} />
                    </Svg>
                    <Text style={styles.ringLegendText}>
                      {guest ? "Ringed notes are worth a listen." : "Ringed notes are worth a listen. Tap one to hear and fix it."}
                    </Text>
                  </View>
                ) : null}
                {/* A free account reads its weekly sheet on screen with the preview mark; the download is the Pro half.
                    A trial's or a bought one is handed over whole (`proFeatures`), so it carries no mark (audit L71). */}
                {!isPro && (guest || proFeatures === false) ? (
                  <View pointerEvents="none" style={styles.previewMark}>
                    <Text style={styles.previewMarkText}>NoteFusion preview</Text>
                  </View>
                ) : null}
              </View>
            )}
          </View>

          {/* ── Chords: the progression heard, symbol over its solfa ───────── */}
          {chordView ? (
            <View style={styles.chordsBlock}>
              <Text style={styles.eyebrow} accessibilityRole="header">Chords</Text>
              <Text style={styles.panelHint}>
                As heard under the tune. The letter is the chord; the syllable beneath is its root in this key.
              </Text>
              <View style={styles.chordChips}>
                {chordView.map((ch, i) => (
                  <View key={`${ch.startBeat}-${i}`} style={styles.chordChip} accessibilityLabel={`${ch.symbol}, ${ch.solfa}`}>
                    <Text style={styles.chordChipSymbol}>{ch.symbol}</Text>
                    <Text style={styles.chordChipSolfa}>{ch.solfa}</Text>
                  </View>
                ))}
              </View>
            </View>
          ) : null}

          {/* ── Unlock this song (pay per song): one bar under a cut sheet's last note ── */}
          {songCut && access ? (
            <UnlockBar
              access={access}
              title={shownTitle}
              credits={songCredits}
              busy={unlocking}
              problem={unlockProblem}
              onUnlock={startUnlock}
              onPro={unlockWithPro}
            />
          ) : null}

          {/* "How did this transcription come out?": the engine tunes itself from the answers (lib/verdict). */}
          {sourceJobId && !guest && !example ? <VerdictCard jobId={sourceJobId} /> : null}
        </ScrollView>
      </KeyboardAvoider>

      {/* ── Playback: hear the tune; Rehearse to loop, slow down and mute parts ─
          Doh's first-open toast takes the dock's place for its few seconds, so it never covers the solfa. */}
      {preview && !celebrate && (!guest || keepHeight > 0) ? (
        <PlayerDock
          practice={practice}
          onPractise={practiseNow}
          lift={guest ? keepHeight + KEEP_GAP : adRoom}
          onHeight={setDockHeight}
          backing={backingControl}
          // Why, then what opens it, at Pro's price once known (audit L69). Pro, not the one-song purchase: a bought
          // song is handed over whole only to the transcription it pays for, so it would not open this sheet; the
          // plans the tap opens list it beside Pro for the next one.
          locked={
            locked
              ? {
                  // Pay per song: a cut sheet's playback comes with the song.
                  line: songCut ? SONG_PLAYBACK_WHY : PLAYBACK_LOCK_WHY,
                  hint: songCut ? "Unlock this song" : proPrice ? `Play it with Pro, ${proPrice}` : "Play it with Pro",
                  accessibilityLabel: songCut
                    ? `${SONG_PLAYBACK_WHY} Unlock this song`
                    : `${PLAYBACK_LOCK_WHY} ${PLAYBACK_LOCK_LINE} See Pro plans`,
                  onUnlock: unlockPlayback,
                  watch: adUnit
                    ? { label: REWARD_BUTTON, busy: watchingAd, onPress: () => void watchAdForPlayback() }
                    : undefined,
                }
              : undefined
          }
          quiet={offerSave && !naming}
        />
      ) : null}
      {/* The band's own player, only on a sheet whose backing is on the phone. */}
      {practice.backingSync ? <BackingSync {...practice.backingSync} /> : null}

      {/* ── Not in the Library: Save to Library is the screen's one primary, over the dock where the thumb is ── */}
      {/* Not while the name panel is open: it has its own Save to Library, and two were on screen (audit M26). */}
      {offerSave && !naming ? (
        <View
          pointerEvents="box-none"
          style={[styles.savePill, { bottom: insets.bottom + 10 + adRoom + (preview ? dockHeight + SAVE_PILL_GAP : 0) }]}
        >
          <Button
            label="Save to Library"
            icon="save"
            onPress={() => void (awaitingSave ? keep() : save({ offerNext: true }))}
            loading={saving}
          />
        </View>
      ) : null}

      {/* ── A guest's preview: what an account adds, and the two ways to one (board l-ux-high/07) ── */}
      {/* A preview with no notes heard has nothing to keep (audit L74: the guest was left with no way on). This phone's
          one preview is spent by it (the server counts a finished one, notes or none), so the way to another take is
          the account, said as such, never a recorder that would refuse it. What follows the trial is said too. */}
      {guest ? (
        <GuestAccountCard
          title={view.notes.length === 0 ? "Record it again" : "Keep this sheet"}
          message={
            view.notes.length === 0
              ? `Create a free account to record it again. Your first transcription has everything Pro has, then one is free each week.`
              : `Save it to your Library, hear it in four parts and share it with your choir. Your first transcription has everything Pro has, then one is free each week.`
          }
          primary={view.notes.length === 0 ? "Create a free account" : "Create a free account to keep it"}
          style={[styles.keepCard, { bottom: insets.bottom + 10 }]}
          onLayout={(e) => setKeepHeight(Math.round(e.nativeEvent.layout.height))}
        />
      ) : null}

      <RehearseView
        visible={rehearsing && !locked}
        onClose={() => setRehearsing(false)}
        practice={practice}
        notes={view.notes}
        lyricsUnder={lyricsUnder}
        timeSignature={timeSignature}
        barCount={barCount}
        title={shownTitle}
        subtitle={subtitle}
        thumbnailUrl={result.source?.thumbnailUrl}
        doh={doh}
        voices={hasParts && !freeTakeParts ? VOICES.filter((v) => v === "soprano" || parts?.[v]).map((v) => ({ name: v, on: voiceOn[v] })) : undefined}
        onToggleVoice={(v) => setVoiceOn((s) => ({ ...s, [v]: !s[v] }))}
        backing={backingControl}
      />

      {/* ── Learn my part: my part loud, a few bars looped and slowed, sung back and marked ── */}
      {practising && !locked && partsPracticeOpen && parts && practiceParts ? (
        <PracticeView
          onClose={closePractice}
          onRehearse={rehearseFromPractice}
          practice={practice}
          names={partsOf(parts)}
          part={practicePart}
          onPart={choosePracticePart}
          balance={practiceBalance}
          onBalance={(b) => {
            setPracticeBalance(b);
            void logAnalyticsEvent("practice_balance", { balance: b });
          }}
          speed={practiceSpeed}
          speeds={speedsFor(tempo)}
          onSpeed={(sp) => {
            setPracticeSpeed(sp);
            void logAnalyticsEvent("practice_speed", { speed: sp });
          }}
          partNotes={practiceParts[practicePart] ?? []}
          tempo={tempo}
          timeSignature={timeSignature}
          barCount={barCount}
          isPro={isPro}
          onRequirePro={practiceUpsell}
          sheetId={savedId}
        />
      ) : null}

      {/* ── Trim (Pro): the recording's clean part, transcribed again ──────── */}
      {guest || example ? null : <TrimSheet />}

      {/* ── Practice groove: a loop made for this sheet, played in the backing's place ── */}
      {!guest && !example && savedId ? (
        <GrooveSheet
          visible={grooveOpen}
          onClose={() => setGrooveOpen(false)}
          savedId={savedId}
          meter={timeSignature}
          home={musicHome}
          current={groove}
          onMade={onGrooveMade}
          onUpgrade={() => {
            setGrooveOpen(false);
            navigation.navigate("Upgrade");
          }}
          onRefreshHome={() => void refreshMusicHome(user?.id)}
        />
      ) : null}

      {/* ── "Who is this song by?", before a song's PDF ───────────────────── */}
      {guest ? null : (
        <ArtistSheet
          visible={askingArtist !== null}
          value={askingArtist ?? ""}
          onChange={setAskingArtist}
          onAdd={() => answerArtist(true)}
          onSkip={() => answerArtist(false)}
          onClose={() => setAskingArtist(null)}
          onClosed={artistSheetClosed}
        />
      )}

      {/* ── Which doh? and the Layout menu (board n-ux-low Q1a–b) ──────────── */}
      {guest ? null : (
        <DohPicker
          visible={pickingKey}
          currentKey={key}
          disabled={rekeying}
          onChoose={(k) => void applyKey(k)}
          onClose={() => setPickingKey(false)}
        />
      )}
      <LayoutMenu
        visible={choosingLayout}
        current={solfaStyle}
        hasLyrics={hasLyrics}
        samples={layoutSamples}
        onChoose={(layout) => {
          setChoosingLayout(false);
          chooseView(layout);
        }}
        onClose={() => setChoosingLayout(false)}
      />

      {/* ── Tap-to-correct sheet (F-07) ─────────────────────────────────── */}
      <NoteEditor
        index={editing}
        notes={view.notes}
        tempoBpm={result.tempo}
        edited={
          editing !== null &&
          draft.notes[editing] !== baseline.notes[draft.origins[editing]]
        }
        reviewQueue={reviewQueue}
        onNavigate={setEditing}
        onTranspose={transpose}
        onRevert={revertNote}
        onDelete={deleteNote}
        onClose={closeEditor}
        onFinishReview={finishReview}
      />

      {/* ── Doh's first-open toast, where the player docks ─────────────────── */}
      {celebrate ? (
        <DohToast
          visible={celebrating}
          pose={celebrate.doubtful ? "encourage" : "cheer-notes"}
          title={celebrate.doubtful ? "Done. A few notes are worth a listen." : `Here it is! Doh is ${doh}.`}
          body={
            celebrate.doubtful
              ? "They're marked in amber."
              : locked
                ? `${view.notes.length} notes, in solfa and on the staff.`
                : `${view.notes.length} notes. Sing it back once?`
          }
          // On a locked sheet Practise would be the plans, and Doh never sells: he only cheers.
          action={celebrate.doubtful ? "Check" : locked ? undefined : "Practise"}
          bottom={insets.bottom + 10}
          onTouched={() => {
            touchOnToast.current = true;
          }}
          onAction={() => {
            endCelebration();
            if (celebrate.doubtful) startReview();
            else practiseNow();
          }}
          onHide={endCelebration}
          onGone={() => setCelebrate(null)}
        />
      ) : null}
      {hymnAdUnit ? (
        <View pointerEvents="box-none" style={{ position: "absolute", left: 0, right: 0, bottom: 0, paddingBottom: insets.bottom, backgroundColor: colors.bg }}>
          <StripBanner
            unitId={hymnAdUnit}
            where="hymn"
            onHeight={setHymnAdRoom}
            background={colors.bg}
            onRemove={() => navigation.navigate("Upgrade")}
          />
        </View>
      ) : null}
    </Screen>
  );
}

// ─── Small pieces ─────────────────────────────────────────────────────────────

/** A guest's preview in the signed-out stack, on the night canvas as every first-run screen is. */
export function GuestPreviewScreen(props: Props) {
  return (
    <ThemeOverride mode="dark">
      <ResultScreen {...props} />
    </ThemeOverride>
  );
}

/** The board's 40px round icon button: surface fill, hairline border. */
function IconButton({
  icon,
  label,
  onPress,
  busy,
  tint,
  active,
  filled,
}: {
  icon: IconName;
  label: string;
  onPress: () => void;
  busy?: boolean;
  tint?: string;
  active?: boolean;
  /** The selected treatment (a saved sheet's bookmark). */
  filled?: boolean;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <Touchable
      onPress={onPress}
      disabled={busy}
      style={[styles.iconBtn, active && styles.iconBtnActive]}
      radius={20}
      hitSlop={6}
      accessibilityRole="button"
      accessibilityLabel={label}
    >
      {busy ? <ActivityIndicator size="small" color={colors.text} /> : <Icon name={icon} size={20} filled={filled} color={tint ?? colors.text} />}
    </Touchable>
  );
}

/** A question about the sheet, folded to one row until it is tapped open (the hymn match, which doh). */
function QuestionRow({ icon, question, detail, onPress }: { icon: IconName; question: string; detail: string; onPress: () => void }) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <Touchable
      style={styles.check}
      onPress={onPress}
      scaleTo={motion.scale.row}
      radius={radii.md}
      accessibilityRole="button"
      accessibilityLabel={`${question} ${detail}`}
      accessibilityHint="Opens the choices"
    >
      <Icon name={icon} size={18} color={colors.icon} />
      <Text style={styles.checkText} numberOfLines={1}>
        <Text style={styles.questionStrong}>{question}</Text>
        {` · ${detail}`}
      </Text>
      <Icon name="down" size={16} color={colors.textFaint} />
    </Touchable>
  );
}

/** One figure in the stats row: big value, tiny uppercase caption. */
/** The result's accuracy: a tinted dot, the level in words and the percent, e.g. "Accuracy: High · 92%". */
function AccuracyBadge({ conf }: { conf: number }) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const { level, words, percent } = accuracyLabel(conf);
  const tint = level === "clear" ? colors.success : level === "check" ? colors.warning : colors.textMuted;
  // The words in the text tones (≥4.5:1); the fill tones stay on the dot (audit M31: as words they were ~3:1 in Day).
  const wordTint = level === "clear" ? colors.successText : level === "check" ? colors.warningText : colors.textMuted;
  return (
    <View
      style={styles.accuracy}
      accessible
      accessibilityRole="text"
      accessibilityLabel={`Accuracy ${percent} percent, ${words.toLowerCase()}.`}
    >
      <View style={[styles.accuracyDot, { backgroundColor: tint }]} />
      <Text style={styles.accuracyText}>
        Accuracy: <Text style={[styles.accuracyWords, { color: wordTint }]}>{words}</Text> · {percent}%
      </Text>
    </View>
  );
}

function Stat({
  value,
  caption,
  onPress,
  active,
  accessibilityLabel,
}: {
  value: string;
  caption: string;
  onPress?: () => void;
  active?: boolean;
  accessibilityLabel: string;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const body = (
    <>
      <Text
        style={[styles.statValue, !!onPress && styles.statValueTappable, active && styles.statValueActive]}
        numberOfLines={1}
        adjustsFontSizeToFit
      >
        {value}
      </Text>
      <View style={styles.statCaptionRow}>
        <Text style={[styles.statCaption, active && styles.statCaptionActive]}>{caption}</Text>
        {/* A small chevron says the figure opens something (up while it is open), with the line under the figure;
            a pill would box the sheet's three biggest figures. */}
        {onPress ? (
          <Icon
            name="chevron"
            size={12}
            color={active ? colors.accent : colors.textMuted}
            style={active ? styles.chevronUp : styles.chevronDown}
          />
        ) : null}
      </View>
    </>
  );
  // Only the stats that change something get a touch target, so a read-only one
  // doesn't advertise an affordance it doesn't have.
  return onPress ? (
    <Touchable
      style={styles.stat}
      onPress={onPress}
      ripple={false}
      accessibilityRole="button"
      accessibilityState={{ expanded: !!active }}
      accessibilityLabel={accessibilityLabel}
    >
      {body}
    </Touchable>
  ) : (
    <View style={styles.stat} accessible accessibilityLabel={accessibilityLabel}>
      {body}
    </View>
  );
}

/** One answer to "Which doh is it?": the doh, how the tune starts in it, and "Now" on the one shown. */
function DohChoiceRow({
  letter,
  opening,
  now = false,
  disabled,
  onPress,
}: {
  letter: string;
  opening: string | null;
  now?: boolean;
  disabled?: boolean;
  onPress: () => void;
}) {
  const styles = useThemedStyles(makeStyles);
  return (
    <Touchable
      onPress={onPress}
      disabled={disabled}
      style={[styles.dohRow, now && styles.dohRowOn]}
      radius={radii.md}
      scaleTo={motion.scale.row}
      accessibilityRole="button"
      accessibilityState={{ selected: now }}
      accessibilityLabel={`${now ? `Keep doh as ${letter}` : `Doh is ${letter}`}${opening ? `. It starts ${opening}` : ""}`}
    >
      <View style={styles.dohRowText}>
        <Text style={styles.dohRowName}>Doh is {letter}</Text>
        {opening ? (
          <Text style={styles.dohRowOpening} numberOfLines={1}>
            {opening}
          </Text>
        ) : null}
      </View>
      {now ? <Text style={styles.nowPill}>Now</Text> : null}
    </Touchable>
  );
}

/** A round action with its name beneath. */
function Action({
  icon,
  label,
  onPress,
  active,
  accessibilityLabel,
}: {
  icon: IconName;
  label: string;
  onPress: () => void;
  active?: boolean;
  accessibilityLabel?: string;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <Touchable
      onPress={onPress}
      style={styles.action}
      ripple={false}
      accessibilityRole="button"
      accessibilityState={active === undefined ? undefined : { expanded: active }}
      accessibilityLabel={accessibilityLabel ?? label}
    >
      <View style={[styles.actionCircle, active && styles.actionCircleOn]}>
        <Icon name={icon} size={22} color={active ? colors.link : colors.text} />
      </View>
      <Text style={[styles.actionLabel, active && styles.actionLabelOn]} numberOfLines={1}>
        {label}
      </Text>
    </Touchable>
  );
}

/** A row in the export panel: icon, name, and a spinner, PRO tag or chevron at the end. */
function ExportRow({
  icon,
  label,
  onPress,
  busy,
  disabled,
  pro,
  last,
}: {
  icon: IconName;
  label: string;
  onPress: () => void;
  busy?: boolean;
  disabled?: boolean;
  pro?: boolean;
  last?: boolean;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  return (
    <Touchable
      onPress={onPress}
      disabled={disabled || busy}
      style={[styles.exportRow, !last && styles.exportRowRule, disabled && styles.disabled]}
      scaleTo={motion.scale.row}
      accessibilityRole="button"
      accessibilityState={{ disabled: !!disabled, busy: !!busy }}
      accessibilityLabel={pro ? `${label}, Pro` : label}
    >
      <Icon name={pro ? "lock" : icon} size={20} color={pro ? colors.textMuted : colors.icon} />
      <Text style={styles.exportLabel}>{label}</Text>
      {busy ? (
        <ActivityIndicator size="small" color={colors.textMuted} />
      ) : pro ? (
        <ProTag />
      ) : (
        <Icon name="chevron" size={16} color={colors.textFaint} />
      )}
    </Touchable>
  );
}

// ─── Styles ──────────────────────────────────────────────────────────────────

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    /**
     * The ScrollView takes the gutter so the dock can sit over the full width. Gaps and corners are on the scale
     * (spacing 4 8 12 16 24 32, radii 8 14 20 28; board n-ux-low Q1g), the gutter Screen's 16.
     */
    screen: { paddingHorizontal: 0, paddingBottom: 0 },
    content: { paddingHorizontal: spacing.lg },
    /** A guest's "Keep this sheet", pinned where the player docks (the player sits on it), at the dock's width. */
    /** Save to Library: 16 px from the edge, 12 px over the dock. */
    savePill: { position: "absolute", right: 16 },
    keepCard: {
      position: "absolute",
      left: spacing.lg,
      right: spacing.lg,
      shadowColor: "#000000",
      shadowOffset: { width: 0, height: 14 },
      shadowOpacity: 0.35,
      shadowRadius: 24,
      elevation: 12,
    },

    // ── Top bar & title ───────────────────────────────────────────────────────
    topBar: {
      flexDirection: "row",
      alignItems: "center",
      justifyContent: "space-between",
      marginTop: 6,
    },
    topActions: { flexDirection: "row", gap: spacing.sm },
    iconBtn: {
      width: 40,
      height: 40,
      borderRadius: 20,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
      alignItems: "center",
      justifyContent: "center",
    },
    iconBtnActive: { borderColor: c.accentGlow },
    title: {
      fontFamily: fonts.semibold,
      fontSize: 32,
      lineHeight: 36,
      letterSpacing: -1.2,
      color: c.text,
      marginTop: 16,
    },
    titleRow: { flexDirection: "row", alignItems: "flex-end", marginTop: 16 },
    titleInRow: { marginTop: 0, flexShrink: 1 },
    /** Centred on the last line of the 36 px title. */
    titlePencil: { marginLeft: 8, marginBottom: 9 },
    // Sentences that explain are 15/22 and captions 12 at least (board m-ux-medium P1h); 15, not 16, so the solfa
    // stays the biggest thing on the sheet.
    subtitle: { fontFamily: fonts.regular, fontSize: 15, lineHeight: 22, color: c.textMuted, marginTop: 6 },

    credit: { flexDirection: "row", alignItems: "center", gap: spacing.md, marginTop: spacing.lg },
    creditThumb: { width: 36, height: 36, borderRadius: 10, backgroundColor: c.surfaceAlt },
    creditThumbEmpty: { alignItems: "center", justifyContent: "center" },
    creditBody: { flex: 1, minWidth: 0 },
    creditTitle: { fontFamily: fonts.medium, fontSize: 13.5, color: c.text },
    creditLine: { fontFamily: fonts.regular, fontSize: 12, color: c.textFaint, marginTop: 2 },
    /** A name in a sentence, no longer a link (its link is the button under it, audit L62): italic, in ink. */
    hymnName: { fontFamily: fonts.medium, fontStyle: "italic", color: c.text },
    /** A panel's link, a text button under its sentence: flush with the words, less the button's own 12 px. */
    panelLink: { alignSelf: "flex-start", marginLeft: -12 },
    notice: {
      fontFamily: fonts.regular,
      fontSize: 15,
      lineHeight: 22,
      color: c.noticeText,
      backgroundColor: c.accentSoft,
      borderRadius: radii.md,
      paddingVertical: spacing.sm,
      paddingHorizontal: spacing.md,
      marginTop: spacing.lg,
      overflow: "hidden",
    },
    /** A problem under the title or the figures: ProblemNote at the sentence size (board n-ux-low Q1d). */
    problem: { marginTop: spacing.lg },
    /** A line of text, not a pill (audit L64): bordered and filled it looked like the chips that can be tapped. */
    accuracy: {
      flexDirection: "row",
      alignItems: "center",
      alignSelf: "flex-start",
      marginTop: spacing.md,
      paddingVertical: 6,
    },
    accuracyDot: { width: 8, height: 8, borderRadius: 4, marginRight: 8 },
    accuracyText: { fontFamily: fonts.regular, fontSize: 14, lineHeight: 20, color: c.textMuted },
    accuracyWords: { fontFamily: fonts.semibold },
    /** Its one way on, a text button under the words: their 15 + 8 px in, less the button's own 12. */
    problemAction: { alignSelf: "flex-start", marginLeft: 11 },

    // ── Stats row ─────────────────────────────────────────────────────────────
    stats: {
      flexDirection: "row",
      justifyContent: "space-between",
      marginTop: spacing.lg,
      paddingVertical: 16,
      borderTopWidth: 1,
      borderBottomWidth: 1,
      borderColor: c.border,
    },
    stat: { minWidth: 56 },
    statValue: {
      fontFamily: fonts.medium,
      fontSize: 30,
      lineHeight: 34,
      letterSpacing: -1.2,
      color: c.text,
    },
    /** A figure that opens a picker is underlined in the control edge (audit L64: the 12 px chevron alone was too
     *  quiet a sign), accent while its picker is open. */
    statValueTappable: { alignSelf: "flex-start", borderBottomWidth: 2, borderColor: c.controlEdge },
    statValueActive: { borderColor: c.accent },
    statCaptionRow: { flexDirection: "row", alignItems: "center", gap: 3, marginTop: 6 },
    statCaption: {
      fontFamily: fonts.medium,
      fontSize: 12,
      letterSpacing: 1.5,
      textTransform: "uppercase",
      color: c.textMuted,
    },
    chevronDown: { transform: [{ rotate: "90deg" }] },
    chevronUp: { transform: [{ rotate: "-90deg" }] },
    statCaptionActive: { color: c.accent },

    // ── Panels (pickers, lyrics, parts, export, the name) ────────────────────
    panel: {
      marginTop: spacing.lg,
      padding: spacing.lg,
      gap: spacing.sm,
      backgroundColor: c.surface,
      borderRadius: radii.lg,
      borderWidth: 1,
      borderColor: c.border,
    },
    panelHeader: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    panelTitle: { ...typography.heading, fontSize: 16, color: c.text, flex: 1 },
    panelEyebrow: {
      fontFamily: fonts.medium,
      fontSize: 12,
      letterSpacing: 1.7,
      textTransform: "uppercase",
      color: c.textMuted,
    },
    panelHint: { fontFamily: fonts.regular, fontSize: 15, lineHeight: 22, color: c.textMuted },
    /** A song's heard words (lib/songWords), one line each, above the lyrics box. */
    wordsHeard: { gap: 4, marginBottom: spacing.sm },
    wordLine: { fontFamily: fonts.regular, fontSize: 15, lineHeight: 22, color: c.text },
    wordTime: { fontFamily: fonts.regular, fontSize: 13, color: c.textMuted },
    /** A word a hint leans on (Pro's price in Export's sentence). */
    panelHintStrong: { fontFamily: fonts.semibold, color: c.text },
    fixActions: { flexDirection: "row", gap: spacing.sm, flexWrap: "wrap" },
    panelButton: { marginTop: spacing.xs },
    /** Under Transpose's button, over a hairline: the song's backing will sit out (board o-backing O3/3). */
    backingWarning: {
      flexDirection: "row",
      alignItems: "flex-start",
      gap: 8,
      paddingTop: 8,
      borderTopWidth: 1,
      borderTopColor: c.border,
    },
    backingWarningIcon: { marginTop: 1 },
    backingWarningText: { flex: 1, fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted },
    eyebrow: {
      fontFamily: fonts.medium,
      fontSize: 12,
      letterSpacing: 1.7,
      textTransform: "uppercase",
      color: c.textMuted,
      marginBottom: spacing.xs,
    },

    /** Chips are 44 px tall and 8 px apart: big enough to hit (board l-ux-high 05a). */
    chipScroll: { gap: spacing.sm, paddingRight: spacing.md },
    /** A 40 px button among the 44 px chips, centred on their row. */
    chipRowButton: { alignSelf: "center" },
    chip: {
      minHeight: 44,
      justifyContent: "center",
      paddingVertical: 8,
      paddingHorizontal: 14,
      borderRadius: radii.pill,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    /** Selected takes one look on this screen (key, doh and meter chips, reading chips, actions): wash, line, blue words. */
    chipOn: { backgroundColor: c.selectedWash, borderColor: c.accent },
    chipText: { fontFamily: fonts.medium, fontSize: 13, color: c.textMuted },
    chipTextOn: { fontFamily: fonts.semibold, color: c.link },

    // ── Which doh is it? and the hymnbook version: seen before they are taken ──
    dohRow: {
      minHeight: 60,
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.md,
      paddingVertical: spacing.sm,
      paddingHorizontal: 14,
      borderRadius: radii.md,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1.5,
      borderColor: c.border,
    },
    dohRowOn: { backgroundColor: c.selectedWash, borderColor: c.accent },
    dohRowText: { flex: 1, minWidth: 0 },
    dohRowName: { fontFamily: fonts.semibold, fontSize: 15, color: c.text },
    dohRowOpening: { fontFamily: typography.mono.fontFamily, fontSize: 14, letterSpacing: 0.3, color: c.accent, marginTop: 3 },
    nowPill: {
      fontFamily: fonts.semibold,
      fontSize: 12,
      color: c.link,
      backgroundColor: c.accentSoft,
      borderRadius: radii.pill,
      paddingVertical: 4,
      paddingHorizontal: 9,
      overflow: "hidden",
    },
    compare: {
      gap: 2,
      marginTop: 2,
      marginBottom: 4,
      paddingVertical: 10,
      paddingHorizontal: 12,
      borderRadius: radii.md,
      backgroundColor: c.surfaceAlt,
    },
    compareLabel: { fontFamily: fonts.medium, fontSize: 12, color: c.textMuted },
    compareGap: { marginTop: 6 },
    compareLine: { fontFamily: typography.mono.fontFamily, fontSize: 14, letterSpacing: 0.3, color: c.text },
    compareBook: { color: c.accent },

    transposeRow: { flexDirection: "row", alignItems: "center", gap: spacing.md, marginVertical: spacing.xs },
    // 48 dp, Android's target (audit M32: transpose's −/+ were 40 with no slop, tempo's steps 40 tall).
    roundStep: {
      width: 48,
      height: 48,
      borderRadius: 24,
      alignItems: "center",
      justifyContent: "center",
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    transposeReadout: { flex: 1, alignItems: "center" },
    transposeValue: { fontFamily: typography.mono.fontFamily, fontSize: 28, color: c.text },
    transposeUnit: { ...typography.caption, color: c.textMuted, marginTop: 2, textAlign: "center" },
    rangeRow: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingVertical: 2 },
    rangeVoice: { ...typography.caption, color: c.textMuted, width: 64, textTransform: "capitalize" },
    rangeSpan: { fontFamily: typography.mono.fontFamily, color: c.text, fontSize: 13, width: 84 },
    rangeStatus: { ...typography.caption, flex: 1, fontFamily: fonts.semibold },

    stepperRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm },
    stepPill: {
      minWidth: 48,
      height: 48,
      borderRadius: radii.pill,
      alignItems: "center",
      justifyContent: "center",
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
    },
    stepText: { fontFamily: typography.mono.fontFamily, fontSize: 13, color: c.text },
    stepValue: { flex: 1, textAlign: "center", fontFamily: typography.mono.fontFamily, fontSize: 24, color: c.text },
    meterRow: { flexDirection: "row", gap: spacing.sm, flexWrap: "wrap" },
    meterChip: { flexGrow: 1, alignItems: "center" },
    barMoves: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
    barMove: { flexBasis: "45%", flexGrow: 1, paddingHorizontal: spacing.sm },
    barMoveText: { fontFamily: fonts.semibold, fontSize: 14, color: c.text },

    // ── Notation ──────────────────────────────────────────────────────────────
    /** Solfa | Staff on the left, the Layout button on the right. */
    readingRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, marginTop: spacing.lg },
    /** The Layout button: a quiet 44 px pill naming the solfa layout in use. */
    layoutPill: {
      height: 44,
      flexDirection: "row",
      alignItems: "center",
      gap: 6,
      paddingHorizontal: 14,
      borderRadius: radii.pill,
      backgroundColor: c.surfaceAlt,
    },
    layoutPillText: { fontFamily: fonts.semibold, fontSize: 15, color: c.text },

    notation: { marginTop: 10, minHeight: 120, position: "relative" },
    /** The notation's place while the remembered reading is looked up: about a short sheet's height. */
    notationHold: { minHeight: 240 },
    watermark: { position: "absolute", right: -30, top: 30, opacity: 0.05 },
    gridHint: { fontFamily: fonts.regular, fontSize: 13, color: c.textFaint, marginTop: spacing.sm },

    solfaLineWrap: { flexDirection: "row", alignItems: "flex-start", marginBottom: spacing.md },
    /** Optional line-number prefix for multi-line results. */
    solfaLineNum: {
      fontFamily: typography.mono.fontFamily,
      color: c.textFaint,
      fontSize: 12,
      marginRight: spacing.sm,
      marginTop: 5,
      width: 14,
      textAlign: "right",
    },
    /** Holds a chord line over its solfa line. */
    solfaLineColumn: { flex: 1 },
    solfaLine: {
      fontFamily: typography.mono.fontFamily,
      color: c.text,
      fontSize: 16,
      lineHeight: 26,
      letterSpacing: 1,
    },
    /** The "Doh is F" line that heads every text layout. */
    solfaHeader: {
      fontFamily: typography.mono.fontFamily,
      color: c.accent,
      fontSize: 13,
      lineHeight: 22,
      letterSpacing: 1,
    },
    /** Same face, size and tracking as `solfaLine`: the alignment is character for character. */
    chordLine: {
      fontFamily: typography.mono.fontFamily,
      color: c.accent,
      fontSize: 16,
      lineHeight: 20,
      letterSpacing: 1,
    },
    /** No notes heard: the sentence, then Record again under it. */
    emptySheet: { gap: spacing.md, alignItems: "flex-start" },
    hymnRow: { flexDirection: "row", marginBottom: spacing.sm },
    hymnBar: { flexDirection: "row", borderLeftWidth: 1, borderLeftColor: c.border, paddingHorizontal: 4 },
    hymnCell: { minWidth: 34, alignItems: "center", marginRight: 2 },
    hymnSolfa: { fontFamily: typography.mono.fontFamily, color: c.text, fontSize: 15 },
    // The words people sing from: 14 at least, as anything read in the hand (was 10). The bar scrolls sideways, so a
    // longer word widens its cell rather than being cut.
    hymnLyric: { fontFamily: fonts.regular, color: c.textMuted, fontSize: 14, lineHeight: 20, minHeight: 20 },
    previewMark: {
      position: "absolute",
      right: spacing.sm,
      bottom: spacing.sm,
      backgroundColor: c.accentSoft,
      borderRadius: radii.pill,
      paddingVertical: 4,
      paddingHorizontal: spacing.sm,
      opacity: 0.9,
    },
    previewMarkText: { ...typography.caption, color: c.accent, fontFamily: fonts.semibold },
    ringLegend: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginTop: 10 },
    ringLegendText: { flex: 1, fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted },

    // ── The amber row ─────────────────────────────────────────────────────────
    check: {
      flexDirection: "row",
      alignItems: "center",
      justifyContent: "space-between",
      gap: spacing.sm,
      marginTop: spacing.lg,
      paddingVertical: 12,
      paddingHorizontal: 14,
      borderRadius: radii.md,
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
    },
    checkText: { flex: 1, fontFamily: fonts.regular, fontSize: 15, color: c.textMuted },
    checkStrong: { fontFamily: fonts.semibold, color: c.warningText },
    questionStrong: { fontFamily: fonts.semibold, color: c.text },

    // ── Actions ───────────────────────────────────────────────────────────────
    actions: { flexDirection: "row", justifyContent: "space-between", marginTop: spacing.lg },
    proLine: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.md,
      marginTop: spacing.lg,
      paddingVertical: 10,
      paddingLeft: 14,
      paddingRight: 10,
      borderRadius: 14,
      backgroundColor: c.accentSoft,
      borderWidth: 1,
      borderColor: c.accent + "52",
    },
    proLineText: { flex: 1, minWidth: 0, fontFamily: fonts.medium, fontSize: 14, lineHeight: 19, color: c.text },
    action: { alignItems: "center", gap: 6, flex: 1 },
    actionCircle: {
      width: 48,
      height: 48,
      borderRadius: 24,
      backgroundColor: c.surfaceAlt,
      borderWidth: 1,
      borderColor: c.border,
      alignItems: "center",
      justifyContent: "center",
    },
    actionCircleOn: { backgroundColor: c.selectedWash, borderColor: c.accent },
    actionLabel: { fontFamily: fonts.regular, fontSize: 12, color: c.textMuted },
    actionLabelOn: { color: c.link },

    // ── Parts ─────────────────────────────────────────────────────────────────
    voice: { paddingTop: spacing.sm, borderTopWidth: 1, borderTopColor: c.border },
    voiceName: { ...typography.caption, color: c.textMuted, marginBottom: 4 },
    voiceLines: { fontFamily: typography.mono.fontFamily, fontSize: 14, color: c.text, lineHeight: 22 },
    /** A locked SATB: a quiet 56 px row with Pro's crown and its price (board n-ux-low Q1h). */
    proRow: {
      minHeight: 56,
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.md,
      paddingVertical: 6,
      paddingHorizontal: spacing.md,
      borderRadius: radii.md,
      backgroundColor: c.surfaceAlt,
    },
    proRowTile: {
      width: 36,
      height: 36,
      borderRadius: 10,
      alignItems: "center",
      justifyContent: "center",
      backgroundColor: c.premiumSoft,
    },
    proRowText: { flex: 1, minWidth: 0 },
    proRowTitle: { fontFamily: fonts.semibold, fontSize: 15, color: c.text },
    proRowLine: { fontFamily: fonts.regular, fontSize: 14, color: c.textMuted, marginTop: 2 },

    // ── Export ────────────────────────────────────────────────────────────────
    exportRow: { flexDirection: "row", alignItems: "center", gap: spacing.md, paddingVertical: 13 },
    exportRowRule: { borderBottomWidth: 1, borderBottomColor: c.border },
    exportLabel: { flex: 1, fontFamily: fonts.medium, fontSize: 14.5, color: c.text },
    disabled: { opacity: 0.4 },

    // ── Chords ────────────────────────────────────────────────────────────────
    chordsBlock: { marginTop: spacing.xl, gap: spacing.xs },
    /** Read, not tapped: no box or border, so nothing here looks like a button. */
    chordChips: { flexDirection: "row", flexWrap: "wrap", rowGap: 2, columnGap: 14, marginTop: spacing.xs },
    chordChip: {
      alignItems: "center",
      minWidth: 30,
      paddingVertical: 4,
    },
    chordChipSymbol: { fontFamily: fonts.semibold, fontSize: 14, color: c.text },
    chordChipSolfa: { fontFamily: typography.mono.fontFamily, color: c.accent, fontSize: 13, marginTop: 1 },
  });
