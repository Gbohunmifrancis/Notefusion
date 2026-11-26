import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { Pressable, ScrollView, StyleSheet, Text, TextInput, View } from "react-native";
import Constants from "expo-constants";

import { feedbackApi, type FeedbackCategory, type HeardAboutSource } from "../api/endpoints";
import { Button } from "../components/Button";
import { ProblemNote } from "../components/ProblemNote";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "../components/Sheet";
import { fonts, radii, spacing, typography, type Palette } from "../design/theme";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { logAnalyticsEvent as logEvent } from "./analytics";
import { isDialogShowing } from "./dialog";
import { welcomePaywallHolds } from "./welcomePaywallHold";
import * as haptics from "./haptics";
import { HEARD_ASK_DELAY_MS, HEARD_SKIPPED_KEY, mayAskHeardAbout, resultClosed } from "./heardAbout";
import { navigationRef } from "./notificationLink";
import { useColors, useThemedStyles } from "./theme";

/**
 * Asking users things: "where did you hear about us?" once, and a feedback form whenever they want
 * one. The API decides whether "heard about" is due (GET /api/feedback/prompts) and `lib/heardAbout` when it may
 * rise: after a result has been closed, never over another sheet, never again once skipped. The store rating is
 * not asked here: `lib/rating` asks Google for its own review card, with no question of ours before it.
 */

/** Words only: an icon (or a brand's logo) on each chip would say nothing the word does not. */
const SOURCES: { value: HeardAboutSource; label: string }[] = [
  { value: "friend", label: "Friend or family" },
  { value: "church", label: "Church or choir" },
  { value: "whatsapp", label: "WhatsApp" },
  { value: "instagram", label: "Instagram" },
  { value: "tiktok", label: "TikTok" },
  { value: "youtube", label: "YouTube" },
  { value: "facebook", label: "Facebook" },
  { value: "x", label: "X (Twitter)" },
  { value: "google", label: "Google search" },
  { value: "play_store", label: "Play Store" },
  { value: "other", label: "Somewhere else" },
];

const CATEGORIES: { value: FeedbackCategory; label: string }[] = [
  { value: "bug", label: "Something's broken" },
  { value: "idea", label: "An idea" },
  { value: "accuracy", label: "Transcription accuracy" },
  { value: "payments", label: "Payments" },
  { value: "other", label: "Other" },
];

const appVersion = Constants.expoConfig?.version ?? undefined;

type Sheet = "heard" | "feedback" | null;

interface FeedbackApi {
  /** Opens the feedback form. `screen` says where it was opened from, for the console. */
  openFeedback: (screen: string) => void;
}

const FeedbackContext = createContext<FeedbackApi>({ openFeedback: () => undefined });

export function useFeedback(): FeedbackApi {
  return useContext(FeedbackContext);
}

/** The stack as it stands, or empty before the navigator is up. */
function routesNow(): readonly { name: string; params?: unknown }[] {
  return navigationRef.isReady() ? navigationRef.getRootState()?.routes ?? [] : [];
}

/**
 * Mounted once, around the signed-in app. Asks "where did you hear about us?" once the first result of a session
 * that has not answered it has been closed, and owns the feedback form.
 */
export function FeedbackProvider({ enabled, children }: { enabled: boolean; children: ReactNode }) {
  const [sheet, setSheet] = useState<Sheet>(null);
  const screenRef = useRef("App");
  /** Settled for this session: shown, skipped on this phone before, or already answered. */
  const heardAsked = useRef(false);
  const heardChecking = useRef(false);

  // "Where did you hear about us?" — once a session at most, when a result has just been closed: the person has
  // seen what the app does and is between things. It used to rise four seconds after sign-in over any screen.
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    const ask = async () => {
      if (heardAsked.current || heardChecking.current) return;
      heardChecking.current = true;
      try {
        const skipped = Boolean(await AsyncStorage.getItem(HEARD_SKIPPED_KEY).catch(() => null));
        const due = !skipped && (await feedbackApi.prompts()).askHeardAbout;
        // Skipped here before, or answered: nothing more to ask this session.
        if (!due) {
          heardAsked.current = true;
          return;
        }
        // The screen under the result arrives first; then only on a clear screen (else after the next result).
        await new Promise((r) => setTimeout(r, HEARD_ASK_DELAY_MS));
        if (!live || !mayAskHeardAbout({ asked: heardAsked.current, skipped, due, sheetShowing: isDialogShowing() || welcomePaywallHolds() })) return;
        heardAsked.current = true;
        setSheet((current) => current ?? "heard");
      } catch {
        // No answer: the next result's close asks again.
      } finally {
        heardChecking.current = false;
      }
    };
    let before = routesNow();
    const off = navigationRef.addListener("state", () => {
      const after = routesNow();
      const closed = resultClosed(before, after);
      before = after;
      if (closed) void ask();
    });
    return () => {
      live = false;
      off();
    };
  }, [enabled]);

  const openFeedback = useCallback((screen: string) => {
    screenRef.current = screen;
    setSheet("feedback");
  }, []);

  const value = useMemo(() => ({ openFeedback }), [openFeedback]);
  const close = () => setSheet(null);
  /** Skip, or the sheet put away unanswered: remembered on the phone, so it is not asked here again. */
  const skipHeard = () => {
    void AsyncStorage.setItem(HEARD_SKIPPED_KEY, "1").catch(() => undefined);
    close();
  };

  return (
    <FeedbackContext.Provider value={value}>
      {children}
      <HeardAboutSheet visible={sheet === "heard"} onDone={close} onSkip={skipHeard} />
      <FeedbackSheet visible={sheet === "feedback"} screen={screenRef.current} onDone={close} />
    </FeedbackContext.Provider>
  );
}

/* ── Shared frame ───────────────────────────────────────────────────────────── */

/** The bottom sheet every ask here is drawn on: title, a line, the controls, the action row. */
function Frame({
  visible,
  onDismiss,
  title,
  message,
  children,
}: {
  visible: boolean;
  onDismiss: () => void;
  title: string;
  message?: string;
  children: ReactNode;
}) {
  const styles = useThemedStyles(makeStyles);
  return (
    <Sheet visible={visible} onClose={onDismiss} avoidKeyboard>
      <SheetTitle>{title}</SheetTitle>
      <ScrollView
        style={styles.body}
        keyboardShouldPersistTaps="handled"
        showsVerticalScrollIndicator={false}
        bounces={false}
      >
        {message ? <SheetMessage>{message}</SheetMessage> : null}
        {children}
      </ScrollView>
    </Sheet>
  );
}

/** A chip you tap: 36 px, with a 44 px touch target. */
function Chip({
  label,
  on,
  onPress,
}: {
  label: string;
  on: boolean;
  onPress: () => void;
}) {
  const styles = useThemedStyles(makeStyles);
  return (
    <Pressable
      onPress={() => {
        haptics.play("light");
        onPress();
      }}
      hitSlop={4}
      style={({ pressed }) => [styles.chip, on && styles.chipOn, pressed && styles.chipPressed]}
      accessibilityRole="radio"
      accessibilityState={{ selected: on }}
      accessibilityLabel={label}
    >
      <Text style={[styles.chipText, on && styles.chipTextOn]}>{label}</Text>
    </Pressable>
  );
}

/* ── Where did you hear about us? ───────────────────────────────────────────── */

/** The sources that ask for a word more; every other one is answered by the tap itself. */
const WITH_DETAIL: readonly HeardAboutSource[] = ["other", "friend", "church"];

function HeardAboutSheet({ visible, onDone, onSkip }: { visible: boolean; onDone: () => void; onSkip: () => void }) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const [source, setSource] = useState<HeardAboutSource | null>(null);
  const [detail, setDetail] = useState("");
  const [sending, setSending] = useState(false);
  const wantsDetail = source !== null && WITH_DETAIL.includes(source);

  const submit = (answer: HeardAboutSource) => {
    setSending(true);
    feedbackApi
      .submit({ kind: "heard_about", source: answer, message: detail.trim() || undefined, client: "app", appVersion })
      .catch(() => undefined) // a lost answer is asked again next session; nothing to show the user
      .finally(() => {
        setSending(false);
        void logEvent("heard_about_answered", { source: answer });
        onDone();
      });
  };

  return (
    // Skipping is allowed, and remembered: closing without an answer is not asked again on this phone.
    <Frame visible={visible} onDismiss={onSkip} title="How did you hear about us?" message="One quick question — it helps us reach more choirs.">
      <View style={styles.chips}>
        {SOURCES.map((s) => (
          <Chip
            key={s.value}
            label={s.label}
            on={source === s.value}
            onPress={() => {
              setSource(s.value);
              // One tap answers it, unless this source has a word more to say.
              if (!WITH_DETAIL.includes(s.value) && !sending) submit(s.value);
            }}
          />
        ))}
      </View>
      {wantsDetail ? (
        <TextInput
          value={detail}
          onChangeText={setDetail}
          placeholder={source === "other" ? "Where? (optional)" : "Anything to add? (optional)"}
          placeholderTextColor={c.textFaint}
          maxLength={200}
          style={styles.input}
        />
      ) : null}
      <SheetActions style={styles.actions}>
        <Button label="Skip" variant="text" onPress={onSkip} />
        {wantsDetail && source ? <Button label="Send" onPress={() => submit(source)} loading={sending} /> : null}
      </SheetActions>
    </Frame>
  );
}

/* ── Feedback form ──────────────────────────────────────────────────────────── */

function FeedbackSheet({ visible, screen, onDone }: { visible: boolean; screen: string; onDone: () => void }) {
  const c = useColors();
  const styles = useThemedStyles(makeStyles);
  const [category, setCategory] = useState<FeedbackCategory>("idea");
  const [message, setMessage] = useState("");
  const [state, setState] = useState<"idle" | "sending" | "sent" | "failed">("idle");

  // What was typed stays until it is sent (audit M42): a swipe or a tap on the scrim closed the sheet and the
  // words were gone when it opened again. Only a sent message is cleared.
  useEffect(() => {
    if (visible) setState("idle");
  }, [visible]);

  const submit = () => {
    if (!message.trim()) return;
    setState("sending");
    feedbackApi
      .submit({ kind: "feedback", category, message: message.trim(), client: "app", appVersion, screen })
      .then(() => {
        setState("sent");
        setMessage("");
        void logEvent("feedback_sent", { category });
      })
      .catch(() => setState("failed"));
  };

  if (state === "sent") {
    return (
      <Frame visible={visible} onDismiss={onDone} title="Thanks — we read every one" message="If you asked us something, we'll reply to your account's email.">
        <SheetActions>
          <Button label="Done" variant="secondary" onPress={onDone} />
        </SheetActions>
      </Frame>
    );
  }

  return (
    <Frame visible={visible} onDismiss={onDone} title="Send feedback" message="Tell us what's working, what isn't, or what you'd love to see.">
      <View style={styles.chips}>
        {CATEGORIES.map((cat) => (
          <Chip key={cat.value} label={cat.label} on={category === cat.value} onPress={() => setCategory(cat.value)} />
        ))}
      </View>
      {/* A label that stays once typing starts, as a placeholder does not (audit M42). */}
      <Text style={styles.fieldLabel}>Your message</Text>
      <TextInput
        value={message}
        onChangeText={setMessage}
        accessibilityLabel="Your message"
        placeholder="What happened, or what would help?"
        placeholderTextColor={c.textFaint}
        multiline
        maxLength={2000}
        style={[styles.input, styles.multiline, styles.inputUnderLabel]}
        autoFocus
      />
      {state === "failed" ? <ProblemNote>That didn't send. Check your connection and try again.</ProblemNote> : null}
      <SheetActions style={styles.actions}>
        <Button label="Cancel" variant="text" onPress={onDone} />
        <Button label="Send" onPress={submit} disabled={!message.trim()} loading={state === "sending"} />
      </SheetActions>
    </Frame>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    body: { flexGrow: 0 },
    chips: {
      flexDirection: "row",
      flexWrap: "wrap",
      gap: spacing.sm,
    },
    chip: {
      flexDirection: "row",
      alignItems: "center",
      gap: 6,
      height: 36,
      paddingHorizontal: spacing.md,
      borderRadius: radii.pill,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surfaceAlt,
    },
    chipOn: { borderColor: c.primary, backgroundColor: c.accentSoft },
    chipPressed: { opacity: 0.8 },
    chipText: { fontFamily: fonts.medium, fontSize: 13.5, color: c.text },
    chipTextOn: { color: c.link },
    fieldLabel: { ...typography.label, color: c.text, marginTop: spacing.lg },
    /** Under its label, closer to it than to the chips above. */
    inputUnderLabel: { marginTop: spacing.sm },
    input: {
      ...typography.body,
      fontSize: 16,
      marginTop: spacing.lg,
      paddingHorizontal: spacing.md,
      paddingVertical: spacing.md,
      borderRadius: 12,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surfaceAlt,
      color: c.text,
    },
    multiline: { minHeight: 110, textAlignVertical: "top" },
    actions: { marginTop: spacing.xl },
  });
