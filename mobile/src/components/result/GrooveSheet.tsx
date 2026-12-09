import React, { useEffect, useRef, useState } from "react";
import { StyleSheet, Text, TextInput, View } from "react-native";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "../Sheet";
import { Button } from "../Button";
import { Chip } from "../Chip";
import { ProblemNote } from "../ProblemNote";
import { libraryApi, musicApi } from "../../api/endpoints";
import { toApiError } from "../../api/client";
import type { MusicHome, SheetGroove } from "../../api/types";
import { logAppEvent } from "../../lib/appEvents";
import { CUSTOM, LIMITS, grooveFailureWords, grooveFits, grooveLine, grooveLocked, validateFeel } from "../../lib/writeSong";
import { spacing, typography, radii, type Palette } from "../../design/theme";
import { useColors, useThemedStyles } from "../../lib/theme";

/** A groove being made is read this often while the sheet is open. */
const READ_EVERY_MS = 4000;

/**
 * "Practice groove" from Result › More (the web's groove tile, mirrored; rules in lib/writeSong): a percussion loop in a
 * feel, fitted to the sheet's tempo in whole bars by the worker, played under the sheet in the backing's place
 * (components/result/useBacking with `wrapSec`). Pick a feel (or describe one), Make it, and the sheet follows the
 * groove until it is ready; then it plays under the sheet with the band switch. A free account past its one try sees Pro.
 */
export function GrooveSheet({
  visible,
  onClose,
  savedId,
  meter,
  home,
  current,
  onMade,
  onUpgrade,
  onRefreshHome,
}: {
  visible: boolean;
  onClose: () => void;
  savedId: string;
  meter: string;
  home: MusicHome | null;
  /** The groove the sheet keeps now, if any. */
  current: SheetGroove | null;
  /** A new groove is ready: the sheet reads it again and plays it. */
  onMade: (groove: SheetGroove) => void;
  onUpgrade: () => void;
  onRefreshHome: () => void;
}) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const [feel, setFeel] = useState("");
  const [feelText, setFeelText] = useState("");
  const [errors, setErrors] = useState<{ feel?: string; feelText?: string }>({});
  const [making, setMaking] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [sending, setSending] = useState(false);
  const live = useRef(true);
  // The sheet's callbacks change with every render of Result: the reading below follows the newest without restarting.
  const told = useRef({ onMade, onRefreshHome });
  told.current = { onMade, onRefreshHome };
  useEffect(
    () => () => {
      live.current = false;
    },
    [],
  );

  useEffect(() => {
    if (!feel && home?.grooveFeels?.length) setFeel(home.grooveFeels[0]!.id);
  }, [home, feel]);

  // The groove being made, read until it is ready or failed.
  useEffect(() => {
    if (!making) return;
    let done = false;
    const read = async () => {
      try {
        const g = await musicApi.groove(making);
        if (done || !live.current) return;
        if (g.stage === "ready") {
          done = true;
          setMaking(null);
          logAppEvent("groove_ready");
          told.current.onRefreshHome();
          const sheet = await libraryApi.get(savedId);
          if (live.current && sheet.groove) told.current.onMade(sheet.groove);
        } else if (g.stage === "failed") {
          done = true;
          setMaking(null);
          setProblem(grooveFailureWords(g.error));
          logAppEvent("groove_failed", { code: g.error ?? "" });
          told.current.onRefreshHome();
        }
      } catch {
        // Not answered: asked again on the next tick.
      }
    };
    void read();
    const timer = setInterval(() => void read(), READ_EVERY_MS);
    return () => {
      done = true;
      clearInterval(timer);
    };
  }, [making, savedId]);

  async function make() {
    if (sending || making) return;
    const check = validateFeel({ feel, feelText });
    setErrors(check.errors);
    setProblem(null);
    if (!check.ok) return;
    setSending(true);
    try {
      const asked = await libraryApi.askGroove(savedId, {
        feel,
        feelText: feel === CUSTOM ? feelText.trim() : null,
      });
      if (!live.current) return;
      logAppEvent("groove_sent", { feel });
      setMaking(asked.id);
      onRefreshHome();
    } catch (e) {
      if (live.current) setProblem(toApiError(e).message);
    } finally {
      if (live.current) setSending(false);
    }
  }

  const feels = [...(home?.grooveFeels ?? []), { id: CUSTOM, name: "Something else" }];
  let body: React.ReactNode;
  if (!home || !home.enabled) {
    body = (
      <>
        <SheetTitle>Practice grooves are coming soon</SheetTitle>
        <SheetMessage>A drum and percussion loop that keeps time with this sheet, to rehearse over.</SheetMessage>
        <SheetActions style={styles.actions}>
          <Button label="Close" variant="text" onPress={onClose} />
        </SheetActions>
      </>
    );
  } else if (!grooveFits(meter)) {
    body = (
      <>
        <SheetTitle>Practice groove</SheetTitle>
        <SheetMessage>Grooves are made for sheets in 4/4 or 3/4. Change the beats in a bar to use one.</SheetMessage>
        <SheetActions style={styles.actions}>
          <Button label="Close" variant="text" onPress={onClose} />
        </SheetActions>
      </>
    );
  } else if (grooveLocked(home) && !making) {
    body = (
      <>
        <SheetTitle>Practice grooves are part of Pro</SheetTitle>
        <SheetMessage>
          A drum and percussion loop that keeps time with this sheet, to rehearse over. Pro members make{" "}
          {home.groovesPerMonth} a month.
        </SheetMessage>
        <SheetActions style={styles.actions}>
          <Button label="Not now" variant="text" onPress={onClose} />
          <Button
            label="See Pro"
            icon="pro"
            onPress={() => {
              logAppEvent("groove_pro_lock");
              onUpgrade();
            }}
          />
        </SheetActions>
      </>
    );
  } else if (making) {
    body = (
      <>
        <SheetTitle>Making your groove</SheetTitle>
        <SheetMessage>It takes a minute or two. It starts playing under the sheet when it's ready.</SheetMessage>
        <SheetActions style={styles.actions}>
          <Button label="Close" variant="text" onPress={onClose} />
        </SheetActions>
      </>
    );
  } else {
    body = (
      <>
        <SheetTitle>Practice groove</SheetTitle>
        <SheetMessage>
          {current ? "This sheet has a groove. Make a new one in another feel. " : ""}
          {grooveLine(home)}
        </SheetMessage>
        <View style={styles.chips} accessibilityRole="radiogroup" accessibilityLabel="Feel">
          {feels.map((f) => (
            <Chip key={f.id} label={f.name} selected={feel === f.id} onPress={() => setFeel(f.id)} />
          ))}
        </View>
        {errors.feel ? <ProblemNote>{errors.feel}</ProblemNote> : null}
        {feel === CUSTOM ? (
          <>
            <TextInput
              value={feelText}
              onChangeText={setFeelText}
              accessibilityLabel="Describe the feel"
              placeholder="Slow highlife with shakers"
              placeholderTextColor={colors.textFaint}
              maxLength={LIMITS.FEEL_TEXT_MAX}
              style={styles.input}
            />
            {errors.feelText ? <ProblemNote>{errors.feelText}</ProblemNote> : null}
          </>
        ) : null}
        {problem ? <ProblemNote>{problem}</ProblemNote> : null}
        <SheetActions style={styles.actions}>
          <Button label="Not now" variant="text" onPress={onClose} />
          <Button label="Make it" icon="rhythm" loading={sending} onPress={() => void make()} />
        </SheetActions>
      </>
    );
  }

  return (
    <Sheet visible={visible} onClose={onClose} avoidKeyboard>
      {body}
    </Sheet>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    chips: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm, marginTop: spacing.md },
    input: {
      ...typography.body,
      fontSize: 16,
      marginTop: spacing.md,
      paddingHorizontal: spacing.md,
      paddingVertical: spacing.md,
      borderRadius: radii.md,
      borderWidth: 1,
      borderColor: c.controlEdge,
      backgroundColor: c.surface,
      color: c.text,
    },
    actions: { marginTop: spacing.xl },
    hint: { ...typography.caption, color: c.textMuted },
  });
