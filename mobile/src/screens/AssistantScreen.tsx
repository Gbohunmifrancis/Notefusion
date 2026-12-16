/**
 * AssistantScreen — Notes, the music assistant, on the phone: the web's Notes view (`web-site/assets/assistant-view.js`)
 * in the shape the old in-app support chat had. Its own header ("Notes", the credits line under it), then:
 *
 *   • a new conversation (opened from Profile): the first visit's "What Notes can do" (once, `nf.notes.intro`) and the
 *     past conversations to open or delete; about a saved sheet (Result › More), its questions to start from;
 *   • a conversation: each message, and Notes' answer as text with bar chips that open the sheet's Result, pictures with
 *     their credit, sources opened in the browser only when https, and a change it offers as a card (what each step
 *     would do, made on the sheet here through Fix a note) with Apply and Not now; the turn's stage while it runs;
 *   • the message box with a page (a photo or PDF, staff or tonic solfa), or what takes its place
 *     (`lib/assistantScreen`): switched off or paused on the account (the API's sentence and Chat with us), out of
 *     credits (a free account: Notes is part of Pro and the app's Upgrade; a Pro member: when they come back), or the
 *     day's limit. The phone sells nothing here and never says where to buy.
 *
 * A page from Record › Sheet music (`page`) is sent at once in a new conversation with "Read this page and check it.".
 * The conversation is told, not polled (`lib/assistantStream`): its stream is open only while a turn is being answered
 * and the screen is in front, and its `ready` reads the thread (the one read on opening and on coming back). Apply
 * reads the sheet afresh, makes the change, saves the notes as the Result's Fix a note saves them
 * (`PUT /api/library/{id}/notes`, notes only), and only then tells the API it was applied.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  ActivityIndicator,
  BackHandler,
  FlatList,
  Image,
  KeyboardAvoidingView,
  Platform,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { useFocusEffect } from "@react-navigation/native";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import * as WebBrowser from "expo-web-browser";

import { toApiError } from "../api/client";
import { assistantApi, libraryApi } from "../api/endpoints";
import type {
  AssistantAnswer,
  AssistantConversation,
  AssistantHome,
  AssistantPicture,
  AssistantProposal,
  AssistantThread,
  AssistantTurn,
  NoteEvent,
} from "../api/types";
import { Button } from "../components/Button";
import { Icon } from "../components/Icon";
import { Screen } from "../components/Screen";
import { Touchable } from "../components/Touchable";
import { fonts, radii, spacing, typography, type Palette } from "../design/theme";
import * as answers from "../lib/assistantAnswer";
import { logAppEvent } from "../lib/appEvents";
import {
  creditsLine,
  asChange,
  failedLine,
  https,
  pageRefused,
  pictureCredit,
  proposalPreview,
  segments,
  sheetBars,
  source,
  stageLine,
  unreported,
  waiting,
} from "../lib/assistantAnswer";
import { NOTES_ICON, assistantWentOff } from "../lib/assistantAvailable";
import { COMING_SOON_LINE, COMING_SOON_PILL, LANDING_WAIT_MS, OFF_LINE, notesScreen, readForCheck, type CheckRead, type PendingCheck } from "../lib/assistantScreen";
import { watchConversation } from "../lib/assistantStream";
import { useAuth } from "../lib/auth";
import { withBusy } from "../lib/busy";
import { useDataSaver } from "../lib/dataSaver";
import { loadsImages } from "../lib/dataPolicy";
import { showDialog } from "../lib/dialog";
import * as haptics from "../lib/haptics";
import { tooLarge, tooLargeLine } from "../lib/importFile";
import { savedSheetParams } from "../lib/openSheet";
import { isUnopened } from "../lib/savedSheet";
import * as fixANote from "../lib/sheetEdit";
import type { SheetContext } from "../lib/sheetEdit";
import { askPageNotation, pickSheetPage, type SheetPage } from "../lib/sheetPage";
import { deriveSolfa, dohPitchClass, parseKey } from "../lib/solfa";
import { useColors, useThemedStyles } from "../lib/theme";
import { showToast } from "../lib/toast";
import { openMessenger } from "../lib/intercom";
import type { ResultParams, RootStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<RootStackParams, "Assistant">;

const INTRO_KEY = "nf.notes.intro";
/** What a page from Record › Sheet music is sent with. */
const PAGE_ASK = "Read this page and check it.";
const CAN_DO = [
  "Check a sheet bar by bar, and suggest a fix you can apply.",
  "Read a photo or PDF of a page of music, and check it with you.",
  "Tell a hymn's story, with pictures and sources.",
];
const SHEET_QUESTIONS = [
  "Is anything on this sheet likely wrong?",
  "Which bars are hardest to sing?",
  "What's the story of this song?",
];
const NOT_CHECKED = "Couldn't check whether your last message was sent. Check your connection, then try again.";

type Page = SheetPage & { notation: "staff" | "solfa" };

/** A saved sheet as Notes reads it: labelled as the Result labels it (`resultFromSaved`), for chips and changes. */
interface NotesSheet {
  id: string;
  title: string;
  key: string;
  timeSignature: string;
  notes: NoteEvent[];
}
type SheetEntry = { state: "loading" } | { state: "failed" } | { state: "ready"; sheet: NotesSheet };

async function readSheet(id: string): Promise<NotesSheet> {
  const s = await libraryApi.get(id);
  return {
    id,
    title: s.title,
    key: s.key,
    timeSignature: s.timeSignature,
    notes: deriveSolfa(s.notes ?? [], s.key, s.timeSignature).notes,
  };
}

/** The sheet as the Result's Fix a note makes a change on it (`ResultScreen.fixNote`). */
function contextFor(s: NotesSheet): SheetContext {
  const parsed = parseKey(s.key);
  return {
    dohPc: parsed ? dohPitchClass(parsed) : null,
    timeSignature: s.timeSignature,
    label: (notes) => deriveSolfa(notes, s.key, s.timeSignature).notes,
  };
}

function sizeOf(bytes: number): string {
  return bytes >= 1048576 ? (bytes / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(bytes / 1024)) + " KB";
}

function withConversation(home: AssistantHome | null, c: AssistantConversation): AssistantHome | null {
  if (!home) return home;
  const list = home.conversations ?? [];
  return list.some((x) => x.id === c.id)
    ? { ...home, conversations: list.map((x) => (x.id === c.id ? c : x)) }
    : { ...home, conversations: [c, ...list] };
}

/** Sources and pictures' pages open in the browser, and only an https address does. */
function openWeb(url: string | null): void {
  const href = https(url);
  if (href) void WebBrowser.openBrowserAsync(href).catch(() => undefined);
}

export function AssistantScreen({ navigation, route }: Props) {
  const params = route.params;
  const startPage = params?.page ?? null;
  /** "Ask Notes about this sheet": the sheet a new conversation here is about. */
  const draftSheetId = params?.sheetId ?? null;
  /** Opened from Profile, on the conversations: one opened or started here goes back to them. */
  const listInstance = !draftSheetId && !params?.conversationId && !startPage;
  const { user } = useAuth();
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const dataSaver = useDataSaver();

  const [home, setHome] = useState<AssistantHome | null>(null);
  const [homeError, setHomeError] = useState<string | null>(null);
  const [off, setOff] = useState(false);
  const [introSeen, setIntroSeen] = useState(true);
  const [convId, setConvId] = useState<string | null>(params?.conversationId ?? null);
  const [thread, setThread] = useState<AssistantThread | null>(null);
  const [threadError, setThreadError] = useState<string | null>(null);
  const [sheets, setSheets] = useState<Record<string, SheetEntry>>({});
  const [decided, setDecided] = useState<Record<string, "applied" | "dismissed">>({});
  const [busyCard, setBusyCard] = useState<Record<string, boolean>>({});
  const [cardError, setCardError] = useState<Record<string, string>>({});
  const [text, setText] = useState(startPage ? PAGE_ASK : "");
  const [page, setPage] = useState<Page | null>(startPage);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const alive = useRef(true);
  const convRef = useRef<string | null>(convId);
  const threadRef = useRef<AssistantThread | null>(null);
  const readSeq = useRef(0);
  const homeSeq = useRef(0);
  const watching = useRef<{ id: string; stop: () => void } | null>(null);
  const sheetAsked = useRef(new Set<string>());
  /**
   * A message whose send failed or went unanswered: looked for in every read of its thread until one shows it, or one
   * 30 s after the failure still does not (`readForCheck`); until then Try again reads first and sends only if it is not
   * there. Its timer is that last read.
   */
  const pendingCheck = useRef<PendingCheck | null>(null);
  const checkTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** The box as it stands, for reads that settle a check (a stream's callback holds an older render). */
  const boxNow = useRef<{ text: string; page: Page | null }>({ text: "", page: null });
  boxNow.current = { text, page };
  /** One thread read at a time; any asked for meanwhile become one more read after it (as the web's). */
  const reading = useRef(false);
  const readAgain = useRef(false);
  /** The changes this screen decided, for reads that find one applied here still "offered" (its report lost). */
  const decidedRef = useRef<Record<string, "applied" | "dismissed">>({});
  const reporting = useRef(new Set<string>());
  const introWritten = useRef(false);
  const autoSent = useRef(false);
  const list = useRef<FlatList<AssistantTurn>>(null);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      if (checkTimer.current) clearTimeout(checkTimer.current);
    };
  }, []);

  // ── Reading ──────────────────────────────────────────────────────────────

  const goOff = useCallback(() => {
    stopListening();
    setOff(true);
    assistantWentOff(user?.id);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [user?.id]);

  const loadHome = useCallback(async () => {
    const seq = ++homeSeq.current;
    try {
      const next = await assistantApi.home();
      if (!alive.current || seq !== homeSeq.current) return;
      setHome(next);
      setHomeError(null);
    } catch (e) {
      if (!alive.current || seq !== homeSeq.current) return;
      const err = toApiError(e);
      if (err.code === "ASSISTANT_OFF") goOff();
      else setHomeError(err.message);
    }
  }, [goOff]);

  useEffect(() => {
    void loadHome();
    AsyncStorage.getItem(INTRO_KEY)
      .then((v) => { if (!v && alive.current) setIntroSeen(false); })
      .catch(() => undefined);
  }, [loadHome]);

  /** A sheet a conversation or a change is about, read once for the chips and the cards. */
  function wantSheet(id: string | null | undefined) {
    if (!id || sheetAsked.current.has(id)) return;
    sheetAsked.current.add(id);
    setSheets((s) => ({ ...s, [id]: { state: "loading" } }));
    readSheet(id).then(
      (sheet) => { if (alive.current) setSheets((s) => ({ ...s, [id]: { state: "ready", sheet } })); },
      () => { if (alive.current) setSheets((s) => ({ ...s, [id]: { state: "failed" } })); },
    );
  }
  function keepSheet(sheet: NotesSheet) {
    sheetAsked.current.add(sheet.id);
    setSheets((s) => ({ ...s, [sheet.id]: { state: "ready", sheet } }));
  }
  useEffect(() => wantSheet(draftSheetId), [draftSheetId]);

  function applyThread(t: AssistantThread) {
    threadRef.current = t;
    setThread(t);
    setThreadError(null);
    setHome((h) => withConversation(h, t.conversation));
    wantSheet(t.conversation.sheetId);
    for (const turn of t.turns) for (const p of turn.answer?.proposals ?? []) wantSheet(p.sheetId);
  }

  /**
   * The thread read again: an answer that came in reads the credits again; nothing waiting, and the stream closes. One
   * read at a time (a turn's every stage asks for one): any asked for while one is on its way become one more read of
   * the open conversation after it.
   */
  async function readThread(id: string) {
    if (reading.current) {
      readAgain.current = true;
      return;
    }
    reading.current = true;
    try {
      await readOnce(id);
    } finally {
      reading.current = false;
      if (readAgain.current) {
        readAgain.current = false;
        const next = convRef.current;
        if (next && alive.current) void readThread(next);
      }
    }
  }

  async function readOnce(id: string) {
    const seq = ++readSeq.current;
    const startedAt = Date.now();
    try {
      const t = await assistantApi.thread(id);
      if (!alive.current || seq !== readSeq.current || convRef.current !== id) return;
      const before = (threadRef.current?.turns ?? []).filter(waiting).map((x) => x.id);
      applyThread(t);
      const now = t.turns.filter(waiting).map((x) => x.id);
      if (before.some((x) => !now.includes(x))) void loadHome();
      if (now.length) listen(id);
      else stopListening();
      reportLost(t.turns);
      const check = pendingCheck.current;
      if (check?.id === id) settleCheck(check, t.turns, startedAt);
    } catch (e) {
      if (!alive.current || seq !== readSeq.current || convRef.current !== id) return;
      const err = toApiError(e);
      if (err.code === "ASSISTANT_OFF") {
        goOff();
      } else if (err.code === "ASSISTANT_NOT_FOUND") {
        stopListening();
        setHome((h) => (h ? { ...h, conversations: h.conversations.filter((c) => c.id !== id) } : h));
        leaveConversation();
        setError("That conversation isn't there any more.");
      } else if (!threadRef.current) {
        setThreadError(err.message);
      }
    }
  }

  // ── Listening: only while a turn is being answered and the screen is in front ─

  function listen(id: string) {
    if (watching.current?.id === id) return;
    stopListening();
    if (!alive.current || !navigation.isFocused()) return;
    watching.current = { id, stop: watchConversation(id, () => void readThread(id)) };
  }
  function stopListening() {
    const w = watching.current;
    watching.current = null;
    w?.stop();
  }

  // In front: the conversation's stream opens and its `ready` reads the thread (once on opening, once on coming back
  // from a sheet); it closes again after that read when nothing is being answered. Behind another screen, it is closed.
  // Back from another screen (a sheet, Upgrade, the support chat), the credits are read again too.
  const focusedBefore = useRef(false);
  useFocusEffect(
    useCallback(() => {
      const id = convRef.current;
      if (id) listen(id);
      if (focusedBefore.current) void loadHome();
      focusedBefore.current = true;
      return () => stopListening();
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, []),
  );

  // ── Where the screen stands ──────────────────────────────────────────────

  /** Leaving a conversation leaves its unsent message too: the box, its page and a send still being checked. */
  function clearDraft() {
    clearCheck();
    setText("");
    setPage(null);
  }

  function openConversation(id: string) {
    stopListening();
    clearDraft();
    convRef.current = id;
    threadRef.current = null;
    setConvId(id);
    setThread(null);
    setThreadError(null);
    setError(null);
    listen(id);
  }

  /** Back to the conversations (opened from Profile), or out of Notes (opened on a sheet, a page or a conversation). */
  function leaveConversation() {
    if (!listInstance) {
      if (navigation.canGoBack()) navigation.goBack();
      return;
    }
    stopListening();
    clearDraft();
    convRef.current = null;
    threadRef.current = null;
    setConvId(null);
    setThread(null);
    setThreadError(null);
    setError(null);
    void loadHome();
  }

  function back() {
    if (listInstance && convRef.current) leaveConversation();
    else navigation.goBack();
  }

  // Android back from a conversation opened on the list returns to the list first.
  useFocusEffect(
    useCallback(() => {
      if (!listInstance || !convId) return undefined;
      const sub = BackHandler.addEventListener("hardwareBackPress", () => {
        leaveConversation();
        return true;
      });
      return () => sub.remove();
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [listInstance, convId]),
  );

  const conversation =
    (thread && thread.conversation.id === convId ? thread.conversation : null) ??
    home?.conversations.find((c) => c.id === convId) ??
    null;
  const sheetId = convId ? conversation?.sheetId ?? null : draftSheetId;
  const sheetEntry = sheetId ? sheets[sheetId] : undefined;
  const sheet = sheetEntry?.state === "ready" ? sheetEntry.sheet : null;

  const { body, box } = notesScreen(
    { home, off, homeFailed: !!homeError, conversationId: convId, sheetId: draftSheetId, introSeen, arrivingWithPage: !!startPage },
    answers,
  );

  // "What Notes can do" is shown once: the visit that shows it marks it seen for the next.
  const introShown = body.kind === "draft" && body.intro;
  useEffect(() => {
    if (!introShown || introWritten.current) return;
    introWritten.current = true;
    AsyncStorage.setItem(INTRO_KEY, "1").catch(() => undefined);
  }, [introShown]);

  // A pause that runs out while the screen is open: the home read again then, and the box comes back.
  const pausedUntil = box.kind === "paused" ? box.until?.getTime() ?? null : null;
  useEffect(() => {
    if (pausedUntil === null) return;
    const t = setTimeout(() => void loadHome(), Math.max(0, pausedUntil - Date.now()) + 1000);
    return () => clearTimeout(t);
  }, [pausedUntil, loadHome]);

  // ── Sending ──────────────────────────────────────────────────────────────

  function clearCheck() {
    pendingCheck.current = null;
    if (checkTimer.current) clearTimeout(checkTimer.current);
    checkTimer.current = null;
  }

  /** A send that failed or went unanswered: looked for now, and in a read 30 s after if no read settles it before. */
  function startCheck(check: PendingCheck) {
    clearCheck();
    pendingCheck.current = check;
    checkTimer.current = setTimeout(() => {
      checkTimer.current = null;
      if (alive.current && pendingCheck.current === check && convRef.current === check.id) void readThread(check.id);
    }, LANDING_WAIT_MS + 1000);
  }

  /**
   * A read of `check`'s thread, begun at `readAt`, put to it (`readForCheck`): there, it is shown and goes no more (the box
   * emptied when it still holds it, no Try again); surely not taken, the check is done; not yet known, it stays.
   */
  function settleCheck(check: PendingCheck, turns: AssistantTurn[], readAt: number): CheckRead<AssistantTurn> {
    const r = readForCheck(check, turns, readAt);
    if (r.kind !== "notYet" && pendingCheck.current === check) clearCheck();
    if (r.kind === "landed") {
      const d = boxNow.current;
      if (d.text.trim() === check.text && !!d.page === check.withPage) {
        setText("");
        setPage(null);
      }
      setError(null);
      void loadHome();
    }
    return r;
  }

  /**
   * The thread read now to see whether `check`'s message was taken after all (`settleCheck`). Throws when the thread
   * cannot be read; null when the screen has moved on from its conversation.
   */
  async function readCheckNow(check: PendingCheck): Promise<CheckRead<AssistantTurn> | null> {
    const startedAt = Date.now();
    const t = await assistantApi.thread(check.id);
    if (!alive.current || convRef.current !== check.id) return null;
    readSeq.current++;
    applyThread(t);
    if (t.turns.some(waiting)) listen(check.id);
    reportLost(t.turns);
    return settleCheck(check, t.turns, startedAt);
  }

  async function send() {
    if (sending) return;
    const words = text.trim();
    const withPage = page;
    if (!words && !withPage) {
      setError("Write a message first, or add a page.");
      return;
    }
    setSending(true);
    setError(null);
    try {
      // A message whose answer never came may have been taken: looked for first, and sent again only if not there.
      const check = pendingCheck.current;
      if (check) {
        let r: CheckRead<AssistantTurn> | null;
        try {
          r = await readCheckNow(check);
        } catch {
          setError(NOT_CHECKED);
          return;
        }
        if (!r) return; // left its conversation meanwhile
        // It went (shown, and the box emptied of it): done, unless the box held another message, which goes now.
        if (r.kind === "landed" && check.text === words && check.withPage === !!withPage) return;
      }

      let id = convRef.current;
      if (!id) {
        const c = await assistantApi.start(draftSheetId);
        if (!alive.current) return;
        id = c.id;
        convRef.current = c.id;
        threadRef.current = { conversation: c, turns: [] };
        setConvId(c.id);
        setThread(threadRef.current);
        setHome((h) => withConversation(h, c));
      }
      const before = (threadRef.current?.turns ?? []).map((t) => t.id);
      let turn: AssistantTurn;
      try {
        turn = await assistantApi.send(id, words, withPage, withPage?.notation);
      } catch (e) {
        const code = toApiError(e).code;
        // Refused outright: nothing was taken. Anything else (no answer, a lost one, the server's own failure) may have
        // been: the thread is read before Try again is offered.
        if (alive.current && convRef.current === id && code !== "ASSISTANT_BLOCKED" && code !== "ASSISTANT_PAUSED" && code !== "ASSISTANT_OFF") {
          const check: PendingCheck = { id, before, text: words, withPage: !!withPage, failedAt: Date.now() };
          startCheck(check);
          try {
            if ((await readCheckNow(check))?.kind === "landed") return;
          } catch {
            // Not known yet: the check stays, and the next read or Try again looks again first.
          }
        }
        throw e;
      }
      if (!alive.current) return;
      clearCheck();
      // A read begun before the send must not put the thread back without its turn.
      readSeq.current++;
      const t = threadRef.current?.conversation.id === id ? threadRef.current : null;
      if (t) applyThread({ ...t, turns: t.turns.some((x) => x.id === turn.id) ? t.turns : [...t.turns, turn] });
      setText("");
      setPage(null);
      listen(id);
      void loadHome();
    } catch (e) {
      if (!alive.current) return;
      const err = toApiError(e);
      if (err.code === "ASSISTANT_OFF") {
        goOff();
      } else if (err.code === "ASSISTANT_BLOCKED" || err.code === "ASSISTANT_PAUSED") {
        // Switched off or paused since the home was read: the box gives way to its sentence, and the home says until when.
        setHome((h) => h && {
          ...h,
          restriction: { blocked: err.code === "ASSISTANT_BLOCKED", paused: err.code === "ASSISTANT_PAUSED", pausedUntilUtc: null },
        });
        void loadHome();
      } else {
        // A page is transcribed on the transcription's allowance: its refusal in Notes' words, never an offer to buy.
        setError((withPage && pageRefused(err.code)) || err.message || "That didn't send. Please try again.");
        if (err.code === "ASSISTANT_NO_CREDITS" || err.code === "ASSISTANT_DAILY_LIMIT") void loadHome();
      }
    } finally {
      if (alive.current) setSending(false);
    }
  }

  // A page from Record › Sheet music goes as soon as the home says the box is open (else the box's place says why).
  useEffect(() => {
    if (!startPage || autoSent.current || !home || box.kind !== "box") return;
    autoSent.current = true;
    void send();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [home, box.kind]);

  function addPage() {
    showDialog({
      title: "Add a page",
      message: "Choose a photo or a PDF of printed music.",
      choices: [
        { label: "Photo from your gallery", icon: "image", onPress: () => void attach("photo") },
        { label: "PDF file", icon: "pdf", onPress: () => void attach("pdf") },
      ],
      actions: [{ label: "Cancel", style: "cancel" }],
    });
  }
  async function attach(from: "photo" | "pdf") {
    try {
      const picked = await pickSheetPage(from);
      if (!picked) return;
      if (tooLarge(picked.size)) {
        setError(tooLargeLine(picked.name));
        return;
      }
      const notation = await askPageNotation();
      if (!notation) return;
      setError(null);
      setPage({ ...picked, notation });
    } catch {
      setError("Could not open that page. Please try again.");
    }
  }

  // ── Conversations ────────────────────────────────────────────────────────

  function askDelete(id: string) {
    showDialog({
      title: "Delete this conversation?",
      message: "What was said in it, and any page sent in it, goes for good. The credits it used stay used.",
      actions: [
        { label: "Cancel", style: "cancel" },
        { label: "Delete", style: "destructive", onPress: () => void remove(id) },
      ],
    });
  }
  async function remove(id: string) {
    try {
      await withBusy("Deleting…", () => assistantApi.remove(id));
      if (!alive.current) return;
      setHome((h) => (h ? { ...h, conversations: h.conversations.filter((c) => c.id !== id) } : h));
      if (convRef.current === id) leaveConversation();
      showToast("Conversation deleted");
    } catch (e) {
      const err = toApiError(e);
      if (err.code === "ASSISTANT_OFF") goOff();
      else showDialog({ title: "Could not delete", message: err.message, icon: "problem", tone: "danger" });
    }
  }

  /** A bar chip, or "About …": the sheet's Result; the Result this was opened from when it is that sheet. */
  async function openSheet(id: string) {
    const routes = navigation.getState().routes;
    const below = routes[routes.length - 2];
    if (below?.name === "Result" && (below.params as ResultParams | undefined)?.savedId === id) {
      navigation.goBack();
      return;
    }
    try {
      const full = await withBusy("Opening…", () => libraryApi.get(id));
      if (alive.current) navigation.navigate("Result", { ...savedSheetParams(full), unsaved: isUnopened(full) });
    } catch (e) {
      showDialog({ title: "Could not open", message: toApiError(e).message, icon: "problem", tone: "danger" });
    }
  }

  // ── A change Notes offers ────────────────────────────────────────────────

  function markDecided(id: string, how: "applied" | "dismissed") {
    decidedRef.current = { ...decidedRef.current, [id]: how };
    setDecided(decidedRef.current);
  }

  /** Changes applied here whose `applied` the API never had (the thread still says offered): told again, once at a time. */
  function reportLost(turns: AssistantTurn[]) {
    for (const id of unreported(turns, decidedRef.current)) {
      if (reporting.current.has(id)) continue;
      reporting.current.add(id);
      assistantApi.decide(id, true).catch(() => undefined).finally(() => reporting.current.delete(id));
    }
  }

  function cardBusy(id: string, on: boolean) {
    setBusyCard((b) => ({ ...b, [id]: on }));
  }
  function cardSays(id: string, line: string | null) {
    setCardError((m) => {
      const next = { ...m };
      if (line) next[id] = line;
      else delete next[id];
      return next;
    });
  }

  /**
   * Apply: the sheet read again right before (it may have changed since the card was drawn: Fix a note, Transpose, the
   * website), the change made on it as it is now, its notes saved as the Result's Fix a note saves them, and only then
   * the API told it was applied.
   */
  async function apply(p: AssistantProposal) {
    if (busyCard[p.id]) return;
    cardBusy(p.id, true);
    cardSays(p.id, null);
    let applied = false;
    try {
      let fresh: NotesSheet;
      try {
        fresh = await readSheet(p.sheetId);
      } catch (e) {
        cardSays(p.id, "Couldn't read the sheet just now. " + toApiError(e).message);
        return;
      }
      if (!alive.current) return;
      keepSheet(fresh);
      const preview = proposalPreview(fresh.notes, contextFor(fresh), p.edits, fixANote);
      if (!preview.ok) return; // the card is drawn again from the fresh sheet, as one that does not apply
      try {
        await libraryApi.updateNotes(p.sheetId, preview.notes);
      } catch (e) {
        cardSays(p.id, "Couldn't change the sheet. " + toApiError(e).message);
        return;
      }
      applied = true;
      if (!alive.current) return;
      keepSheet({ ...fresh, notes: preview.notes });
      markDecided(p.id, "applied");
      haptics.play("success");
      // The sheet has changed whatever this answers; a lost answer is sent again by the next read of the thread that still
      // says offered (`reportLost`), so Apply is never offered again on the changed sheet.
      reporting.current.add(p.id);
      await assistantApi.decide(p.id, true).catch(() => undefined);
      reporting.current.delete(p.id);
    } finally {
      if (alive.current) {
        cardBusy(p.id, false);
        if (applied && convRef.current) void readThread(convRef.current);
      }
    }
  }

  async function notNow(p: AssistantProposal) {
    if (busyCard[p.id]) return;
    cardBusy(p.id, true);
    cardSays(p.id, null);
    try {
      await assistantApi.decide(p.id, false);
      if (alive.current) markDecided(p.id, "dismissed");
    } catch (e) {
      if (alive.current) cardSays(p.id, toApiError(e).message);
    } finally {
      if (alive.current) cardBusy(p.id, false);
    }
  }

  // ── Drawing ──────────────────────────────────────────────────────────────

  const turns = thread?.conversation.id === convId ? thread.turns : [];
  useEffect(() => {
    if (turns.length) requestAnimationFrame(() => list.current?.scrollToEnd({ animated: false }));
  }, [turns.length]);

  const fillBox = (q: string) => setText(q);
  /** What the turns are drawn from beyond themselves: they are drawn again when it changes, not on every keystroke. */
  const drawnFrom = useMemo(
    () => [sheets, decided, busyCard, cardError, dataSaver, box.kind, sheet],
    [sheets, decided, busyCard, cardError, dataSaver, box.kind, sheet],
  );
  const renderTurn = useCallback(
    ({ item }: { item: AssistantTurn }) => turnView(item),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [drawnFrom, sheetId, colors, styles],
  );

  function proposalCard(p: AssistantProposal) {
    const status = decided[p.id] ?? p.status;
    const edits = (p.edits ?? []).map(String);
    const phrases = (
      <View style={styles.fixList}>
        {edits.map((e, i) => <Text key={i} style={styles.fixPhrase}>{e}</Text>)}
      </View>
    );
    const head = (
      <>
        <View style={styles.fixEyebrow}>
          <Icon name="switch" size={14} color={colors.textMuted} />
          <Text style={styles.fixEyebrowText}>Suggested change</Text>
        </View>
        {p.reason ? <Text style={styles.fixReason}>{p.reason}</Text> : null}
      </>
    );
    if (status === "applied" || status === "dismissed") {
      return (
        <View key={p.id} style={[styles.fix, styles.fixDone]}>
          {head}
          {phrases}
          <View style={styles.fixState}>
            {status === "applied" ? <Icon name="check" size={16} color={colors.success} /> : null}
            <Text style={styles.fixNote}>{status === "applied" ? "Applied to the sheet." : "Dismissed."}</Text>
          </View>
        </View>
      );
    }
    const entry = sheets[p.sheetId];
    let content: React.ReactNode;
    let applicable = false;
    let needsPro = false;
    if (!entry || entry.state === "loading") {
      content = (
        <>
          {phrases}
          <Text style={styles.fixNote}>Checking it against the sheet…</Text>
        </>
      );
    } else if (entry.state === "failed") {
      content = (
        <>
          {phrases}
          <Text style={styles.fixNote}>That sheet couldn't be opened here, so this can't be applied.</Text>
        </>
      );
    } else {
      const preview = proposalPreview(entry.sheet.notes, contextFor(entry.sheet), edits, fixANote);
      if (!preview.ok) {
        // Why, in Fix a note's words (its first sentence; the examples after it are for typing a fix by hand).
        const why = String(preview.error || "").replace(/^([\s\S]*?[.!?])\s[\s\S]*$/, "$1");
        content = (
          <>
            {phrases}
            <Text style={styles.fixNote}>This doesn't fit the sheet as it is now, so it can't be applied.</Text>
            {why ? (
              <Text style={styles.fixWhy}>{(edits.length > 1 ? "“" + edits[preview.failed] + "”: " : "") + why}</Text>
            ) : null}
          </>
        );
      } else {
        // Fixing notes is Pro's (the API refuses a free account's change, PRO_REQUIRED_FIX_NOTES): the card says so
        // and offers Upgrade in Apply's place, rather than an Apply that fails.
        needsPro = home?.credits?.pro === false;
        applicable = !needsPro;
        content = (
          <>
            <View style={styles.fixList}>
              {preview.said.map((line, i) => <Text key={i} style={styles.fixChange}>{asChange(line)}</Text>)}
            </View>
            {applicable ? null : <Text style={styles.fixNote}>Applying a change to the notes is part of Pro.</Text>}
          </>
        );
      }
    }
    const busy = !!busyCard[p.id];
    return (
      <View key={p.id} style={styles.fix}>
        {head}
        {content}
        {cardError[p.id] ? <Text style={styles.fixError}>{cardError[p.id]}</Text> : null}
        <View style={styles.fixActs}>
          {applicable ? <Button label="Apply" size="sm" onPress={() => void apply(p)} loading={busy} disabled={busy} /> : null}
          {needsPro ? (
            <Button
              label="See Pro"
              icon="pro"
              size="sm"
              onPress={() => {
                logAppEvent("notes_fix_pro_tap");
                navigation.navigate("Upgrade");
              }}
            />
          ) : null}
          <Button label="Not now" variant="text" size="sm" onPress={() => void notNow(p)} disabled={busy} />
        </View>
      </View>
    );
  }

  function picture(p: AssistantPicture, key: React.Key) {
    const src = https(p.thumbUrl);
    if (!src) return null;
    const pageUrl = https(p.filePage);
    const open = pageUrl ? () => openWeb(pageUrl) : undefined;
    return (
      <View key={key} style={styles.pic}>
        {/* A picture is decoration on data saver: its credit stays, and opens its page. */}
        {loadsImages(dataSaver) ? (
          <Touchable onPress={open} disabled={!open} radius={radii.sm} accessibilityLabel="Open the picture's page on Wikimedia Commons">
            <Image
              source={{ uri: src }}
              style={styles.picImage}
              resizeMode="cover"
              accessibilityLabel={p.author ? "Picture by " + String(p.author).trim() : "A picture from Wikimedia Commons"}
            />
          </Touchable>
        ) : null}
        <Text style={styles.picCredit} onPress={open}>{pictureCredit(p)}</Text>
      </View>
    );
  }

  function answer(a: AssistantAnswer) {
    const bars = sheet ? sheetBars(sheet.notes, sheet.timeSignature, fixANote) : { last: 0, pickup: false };
    const paragraphs = String(a.answer || "").split(/\n{2,}/).filter((para) => para.trim());
    const links = (a.sources ?? []).map(source).filter((l): l is { href: string; label: string } => !!l);
    const follows = (a.followUps ?? []).filter((q) => q && String(q).trim()).map(String);
    return (
      <>
        {paragraphs.map((para, i) => (
          <Text key={i} style={styles.answerText}>
            {segments(para, a.bars ?? [], bars.last, bars.pickup).map((piece, k) =>
              piece.bar === undefined ? (
                piece.text
              ) : (
                <Text
                  key={k}
                  style={styles.bar}
                  accessibilityRole="button"
                  accessibilityLabel={piece.bar === 0 ? "Show the pickup bar on the sheet" : `Show bar ${piece.bar} on the sheet`}
                  onPress={() => sheetId && void openSheet(sheetId)}
                >
                  {piece.text}
                </Text>
              ),
            )}
          </Text>
        ))}
        {(a.pictures ?? []).map((p, i) => picture(p, p.id || i))}
        {(a.proposals ?? []).map((p) => proposalCard(p))}
        {links.length ? (
          <View style={styles.sources}>
            <Text style={styles.sourcesLabel}>Sources</Text>
            {links.map((l, i) => {
              const href = https(l.href);
              return (
                <Text
                  key={i}
                  style={href ? styles.sourceLink : styles.sourcePlain}
                  accessibilityRole={href ? "link" : undefined}
                  onPress={href ? () => openWeb(href) : undefined}
                >
                  {l.label}
                </Text>
              );
            })}
          </View>
        ) : null}
        {follows.length && box.kind === "box" ? questions(follows) : null}
      </>
    );
  }

  function questions(list: string[]) {
    return (
      <View style={styles.follows}>
        {list.map((q, i) => (
          <Touchable key={i} onPress={() => fillBox(q)} style={styles.follow} radius={radii.md} accessibilityLabel={q}>
            <Text style={styles.followText}>{q}</Text>
          </Touchable>
        ))}
      </View>
    );
  }

  function turnView(t: AssistantTurn) {
    return (
      <View style={styles.turn}>
        {t.text || t.pageJobId ? (
          <View style={styles.ask}>
            {t.text ? <Text style={styles.askText}>{t.text}</Text> : null}
            {t.pageJobId ? (
              <View style={styles.pageSent}>
                <Icon name="music" size={14} color="#fff" />
                <Text style={styles.pageSentText}>Page sent</Text>
              </View>
            ) : null}
          </View>
        ) : null}
        <View style={styles.reply}>
          <View style={styles.who}>
            <Icon name={NOTES_ICON} size={14} color={colors.textMuted} />
            <Text style={styles.whoText}>Notes</Text>
          </View>
          {waiting(t) ? (
            <View style={styles.stage}>
              <ActivityIndicator size="small" color={colors.textMuted} />
              <Text style={styles.stageText} accessibilityLiveRegion="polite">{stageLine(t)}</Text>
            </View>
          ) : t.status !== "answered" || !t.answer ? (
            <Text style={styles.failed}>{failedLine(t)}</Text>
          ) : (
            answer(t.answer)
          )}
        </View>
      </View>
    );
  }

  function aboutSheet() {
    if (!sheetId) return null;
    const title = sheet?.title || "a saved sheet";
    return (
      <Touchable
        onPress={() => void openSheet(sheetId)}
        style={styles.about}
        radius={radii.pill}
        accessibilityLabel={"Open the sheet this is about" + (sheet?.title ? ": " + sheet.title : "")}
      >
        <Icon name="music" size={14} color={colors.accent} />
        <Text style={styles.aboutText} numberOfLines={1}>About {title}</Text>
      </Touchable>
    );
  }

  function intro() {
    const credits = home?.credits;
    return (
      <View style={styles.card}>
        <View style={styles.cardHead}>
          <Icon name={NOTES_ICON} size={18} color={colors.text} />
          <Text style={styles.cardTitle}>What Notes can do</Text>
        </View>
        {CAN_DO.map((line) => (
          <View key={line} style={styles.canDo}>
            <Text style={styles.bullet}>•</Text>
            <Text style={styles.canDoText}>{line}</Text>
          </View>
        ))}
        {credits && !credits.pro && !home?.comingSoon ? (
          <Text style={styles.cardNote}>Your {credits.allowance} free credits are a one-time taste.</Text>
        ) : null}
      </View>
    );
  }

  function sheetCard() {
    return (
      <View style={styles.card}>
        <Text style={styles.cardTitle}>Ask about this sheet</Text>
        {aboutSheet()}
        {box.kind === "box" ? questions(SHEET_QUESTIONS) : null}
      </View>
    );
  }

  function draft() {
    if (body.kind !== "draft") return null;
    const convs = home?.conversations ?? [];
    return (
      <ScrollView contentContainerStyle={styles.draft} keyboardShouldPersistTaps="handled">
        {body.intro ? intro() : null}
        {body.sheet ? sheetCard() : null}
        {body.conversations && convs.length ? (
          <View style={styles.convs}>
            <Text style={styles.convsLabel}>Your conversations</Text>
            {convs.map((c) => (
              <View key={c.id} style={styles.conv}>
                <Touchable onPress={() => openConversation(c.id)} style={styles.convOpen} radius={radii.sm} accessibilityLabel={c.title || "New conversation"}>
                  <Text style={styles.convTitle} numberOfLines={2}>{c.title || "New conversation"}</Text>
                </Touchable>
                <Touchable
                  onPress={() => askDelete(c.id)}
                  style={styles.iconBtn}
                  radius={20}
                  ripple="borderless"
                  accessibilityLabel={"Delete " + (c.title || "this conversation")}
                >
                  <Icon name="delete" size={18} color={colors.textMuted} />
                </Touchable>
              </View>
            ))}
          </View>
        ) : body.conversations && !body.intro ? (
          <Text style={styles.hint}>Your conversations with Notes will be listed here.</Text>
        ) : null}
      </ScrollView>
    );
  }

  function threadHead() {
    return (
      <View style={styles.threadHead}>
        <View style={styles.threadHeadText}>
          <Text style={styles.threadTitle} numberOfLines={2}>{conversation?.title || "New conversation"}</Text>
          {aboutSheet()}
        </View>
        {convId ? (
          <Touchable onPress={() => askDelete(convId)} style={styles.iconBtn} radius={20} ripple="borderless" accessibilityLabel="Delete this conversation">
            <Icon name="delete" size={18} color={colors.textMuted} />
          </Touchable>
        ) : null}
      </View>
    );
  }

  function bodyView() {
    switch (body.kind) {
      case "off":
        return <View style={styles.center}><Text style={styles.centerText}>{OFF_LINE}</Text></View>;
      case "comingSoon":
        // Only "What Notes can do", dimmed under a frosted veil that takes taps, with the pill and the line over it.
        return (
          <View style={styles.soon}>
            <View style={styles.soonCard} pointerEvents="none" importantForAccessibility="no-hide-descendants">{intro()}</View>
            <View style={styles.soonVeil} />
            <View style={styles.soonOver}>
              <View style={styles.soonPill}><Text style={styles.soonPillText}>{COMING_SOON_PILL}</Text></View>
              <Text style={styles.soonLine}>{COMING_SOON_LINE}</Text>
            </View>
          </View>
        );
      case "loading":
        return <View style={styles.center}><ActivityIndicator color={colors.textMuted} /></View>;
      case "failed":
        return (
          <View style={styles.center}>
            <Text style={styles.centerText}>{homeError}</Text>
            <Button label="Try again" icon="retry" variant="secondary" size="sm" onPress={() => void loadHome()} />
          </View>
        );
      case "draft":
        return draft();
      case "thread":
        return (
          <FlatList
            ref={list}
            data={turns}
            keyExtractor={(t) => t.id}
            extraData={drawnFrom}
            contentContainerStyle={styles.listContent}
            keyboardShouldPersistTaps="handled"
            ListHeaderComponent={threadHead()}
            ListEmptyComponent={
              !thread ? (
                threadError ? (
                  <View style={styles.center}>
                    <Text style={styles.centerText}>{threadError}</Text>
                    <Button label="Try again" icon="retry" variant="secondary" size="sm" onPress={() => convId && void readThread(convId)} />
                  </View>
                ) : (
                  <View style={styles.center}><ActivityIndicator color={colors.textMuted} /></View>
                )
              ) : sheetId && box.kind === "box" ? (
                questions(SHEET_QUESTIONS)
              ) : null
            }
            renderItem={renderTurn}
          />
        );
    }
  }

  function boxView() {
    switch (box.kind) {
      case "none":
        return null;
      case "upsell":
        return (
          <View style={styles.out}>
            <Text style={styles.outTitle}>{box.title}</Text>
            <Text style={styles.outText}>{box.line}</Text>
            <Button label="See Pro" icon="pro" onPress={() => navigation.navigate("Upgrade")} />
          </View>
        );
      case "usedUp":
        return <View style={styles.out}><Text style={styles.outText}>{box.line}</Text></View>;
      case "blocked":
      case "paused":
        return (
          <View style={styles.out}>
            <Text style={styles.outText}>{box.text}</Text>
            {box.kind === "paused" && box.when ? <Text style={styles.outText}>{box.when}</Text> : null}
            <Button label="Chat with us" icon="chat" variant="secondary" onPress={openMessenger} />
          </View>
        );
      case "box":
      case "dayLimit":
        return null; // the composer, drawn inline below (a TextInput must not be remounted on every keystroke)
    }
  }

  const composing = box.kind === "box" || box.kind === "dayLimit";
  const creditsText = home ? creditsLine(home.credits) : homeError ?? "";
  return (
    <Screen edges={["top", "bottom"]} contentStyle={styles.screen}>
      <View style={styles.header}>
        <Touchable onPress={back} accessibilityLabel="Go back" hitSlop={8} ripple="borderless">
          <View style={styles.back}>
            <Icon name="back" size={20} color={colors.text} />
          </View>
        </Touchable>
        <View style={styles.titles}>
          <Text style={styles.title}>Notes</Text>
          {creditsText && !off && body.kind !== "comingSoon" ? <Text style={styles.subtitle}>{creditsText}</Text> : null}
        </View>
      </View>

      <KeyboardAvoidingView style={styles.body} behavior={Platform.OS === "ios" ? "padding" : undefined} keyboardVerticalOffset={8}>
        <View style={styles.body}>{bodyView()}</View>
        {boxView()}
        {composing ? (
          <View style={styles.compose}>
            {error ? <Text style={styles.error}>{error}</Text> : null}
            {box.kind === "dayLimit" ? <Text style={styles.note}>{box.line}</Text> : null}
            {page ? (
              <View style={styles.pageRow}>
                <Icon name="import" size={18} color={colors.textMuted} />
                <Text style={styles.pageName} numberOfLines={1}>
                  {page.name}
                  {page.size ? " · " + sizeOf(page.size) : ""}
                  {" · "}
                  {page.notation === "solfa" ? "Tonic solfa" : "Staff"}
                </Text>
                <Touchable onPress={() => setPage(null)} disabled={sending} hitSlop={8} ripple="borderless" accessibilityLabel="Remove the page">
                  <Icon name="close" size={18} color={colors.textMuted} />
                </Touchable>
              </View>
            ) : null}
            <View style={styles.composer}>
              {page ? null : (
                <Touchable onPress={addPage} disabled={sending} style={styles.attach} radius={22} accessibilityLabel="Add a page">
                  <Icon name="import" size={20} color={colors.text} />
                </Touchable>
              )}
              <TextInput
                value={text}
                onChangeText={setText}
                placeholder="Ask Notes about music…"
                placeholderTextColor={colors.textMuted}
                style={styles.input}
                multiline
                maxLength={2000}
                editable={!sending}
                accessibilityLabel="Message to Notes"
              />
              <Button
                label="Send"
                icon="send"
                size="md"
                onPress={() => void send()}
                loading={sending}
                disabled={box.kind === "dayLimit" || (!text.trim() && !page)}
              />
            </View>
          </View>
        ) : null}
      </KeyboardAvoidingView>
    </Screen>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, paddingHorizontal: 0 },
    header: { flexDirection: "row", alignItems: "center", gap: spacing.md, paddingHorizontal: spacing.lg, paddingBottom: spacing.md, borderBottomWidth: StyleSheet.hairlineWidth, borderBottomColor: c.border },
    back: { width: 40, height: 40, borderRadius: 20, alignItems: "center", justifyContent: "center", backgroundColor: c.surfaceAlt },
    titles: { flex: 1 },
    title: { ...typography.pageTitle, color: c.text },
    subtitle: { ...typography.caption, color: c.textMuted },
    body: { flex: 1 },
    center: { flexGrow: 1, alignItems: "center", justifyContent: "center", gap: spacing.md, padding: spacing.xl },
    centerText: { ...typography.body, color: c.textMuted, textAlign: "center" },
    draft: { padding: spacing.lg, gap: spacing.lg },
    soon: { flex: 1 },
    soonCard: { padding: spacing.lg, opacity: 0.45 },
    soonVeil: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, backgroundColor: c.bg + "99" },
    soonOver: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, alignItems: "center", justifyContent: "center", gap: spacing.md, padding: spacing.xl },
    soonPill: { paddingHorizontal: spacing.md, paddingVertical: 6, borderRadius: radii.pill, backgroundColor: c.accentSoft },
    soonPillText: { ...typography.label, color: c.accent },
    soonLine: { ...typography.body, color: c.text, textAlign: "center" },
    card: { padding: spacing.lg, gap: spacing.sm, borderRadius: radii.md, backgroundColor: c.surface, borderWidth: StyleSheet.hairlineWidth, borderColor: c.border },
    cardHead: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    cardTitle: { ...typography.heading, color: c.text },
    cardNote: { ...typography.caption, color: c.textMuted },
    canDo: { flexDirection: "row", gap: spacing.sm },
    bullet: { ...typography.body, color: c.textMuted },
    canDoText: { ...typography.body, color: c.text, flex: 1 },
    convs: { gap: spacing.xs },
    convsLabel: { ...typography.groupTitle, color: c.textMuted, marginBottom: spacing.xs },
    conv: { flexDirection: "row", alignItems: "center", gap: spacing.sm, borderRadius: radii.sm, backgroundColor: c.surface, paddingRight: spacing.xs },
    convOpen: { flex: 1, minHeight: 48, justifyContent: "center", paddingHorizontal: spacing.md, paddingVertical: spacing.sm },
    convTitle: { ...typography.body, color: c.text },
    iconBtn: { width: 44, height: 44, alignItems: "center", justifyContent: "center" },
    hint: { ...typography.body, color: c.textMuted, textAlign: "center", marginTop: spacing.xl },
    listContent: { padding: spacing.lg, gap: spacing.lg, flexGrow: 1 },
    threadHead: { flexDirection: "row", alignItems: "flex-start", gap: spacing.sm },
    threadHeadText: { flex: 1, gap: spacing.xs },
    threadTitle: { ...typography.heading, color: c.text },
    about: { flexDirection: "row", alignItems: "center", gap: 6, alignSelf: "flex-start", minHeight: 36, paddingHorizontal: spacing.md, borderRadius: radii.pill, backgroundColor: c.accentSoft },
    aboutText: { ...typography.label, color: c.accent, flexShrink: 1 },
    turn: { gap: spacing.sm },
    ask: { alignSelf: "flex-end", maxWidth: "84%", gap: spacing.xs, paddingHorizontal: spacing.md, paddingVertical: spacing.sm, borderRadius: radii.lg, borderBottomRightRadius: 4, backgroundColor: c.accent },
    askText: { ...typography.body, color: "#fff" },
    pageSent: { flexDirection: "row", alignItems: "center", gap: 6 },
    pageSentText: { ...typography.caption, color: "#fff" },
    reply: { gap: spacing.sm },
    who: { flexDirection: "row", alignItems: "center", gap: 6 },
    whoText: { ...typography.caption, color: c.textMuted },
    stage: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    stageText: { ...typography.body, color: c.textMuted },
    failed: { ...typography.body, color: c.textMuted },
    answerText: { ...typography.body, color: c.text },
    bar: { fontFamily: fonts.semibold, color: c.accent, backgroundColor: c.accentSoft },
    pic: { gap: spacing.xs },
    picImage: { width: "100%", aspectRatio: 4 / 3, borderRadius: radii.sm, backgroundColor: c.surfaceAlt },
    picCredit: { ...typography.caption, color: c.textMuted },
    sources: { gap: spacing.xs },
    sourcesLabel: { ...typography.caption, color: c.textMuted },
    sourceLink: { ...typography.label, color: c.accent, textDecorationLine: "underline", paddingVertical: 4 },
    sourcePlain: { ...typography.label, color: c.textMuted, paddingVertical: 4 },
    follows: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
    follow: { minHeight: 44, justifyContent: "center", paddingHorizontal: spacing.md, paddingVertical: spacing.sm, borderRadius: radii.md, borderWidth: 1, borderColor: c.border },
    followText: { ...typography.label, color: c.text },
    fix: { gap: spacing.sm, padding: spacing.md, borderRadius: radii.md, borderWidth: 1, borderColor: c.border, backgroundColor: c.surface },
    fixDone: { opacity: 0.85 },
    fixEyebrow: { flexDirection: "row", alignItems: "center", gap: 6 },
    fixEyebrowText: { ...typography.caption, color: c.textMuted },
    fixReason: { ...typography.body, color: c.text },
    fixList: { gap: 4 },
    fixPhrase: { ...typography.label, color: c.textMuted },
    fixChange: { ...typography.label, color: c.text },
    fixNote: { ...typography.caption, color: c.textMuted },
    fixWhy: { ...typography.caption, color: c.textMuted },
    fixError: { ...typography.caption, color: c.warningText },
    fixState: { flexDirection: "row", alignItems: "center", gap: 6 },
    fixActs: { flexDirection: "row", alignItems: "center", gap: spacing.sm },
    out: { gap: spacing.sm, padding: spacing.lg, borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: c.border },
    outTitle: { ...typography.heading, color: c.text },
    outText: { ...typography.body, color: c.text },
    compose: { borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: c.border, paddingTop: spacing.sm },
    error: { ...typography.caption, color: c.warningText, paddingHorizontal: spacing.lg, paddingBottom: spacing.xs },
    note: { ...typography.caption, color: c.textMuted, paddingHorizontal: spacing.lg, paddingBottom: spacing.xs },
    pageRow: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginHorizontal: spacing.md, paddingHorizontal: spacing.md, minHeight: 44, borderRadius: radii.md, backgroundColor: c.surfaceAlt },
    pageName: { ...typography.label, color: c.text, flex: 1 },
    composer: { flexDirection: "row", alignItems: "flex-end", gap: spacing.sm, padding: spacing.md },
    attach: { width: 44, height: 44, borderRadius: 22, alignItems: "center", justifyContent: "center", backgroundColor: c.surfaceAlt },
    input: { flex: 1, minHeight: 44, maxHeight: 140, paddingHorizontal: spacing.md, paddingVertical: 10, borderRadius: radii.md, borderWidth: 1, borderColor: c.border, color: c.text, fontFamily: fonts.regular, fontSize: 16 },
  });
