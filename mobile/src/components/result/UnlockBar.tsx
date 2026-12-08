/**
 * Unlock this song (pay per song; the web's `#r-unlock`): one bar under a cut sheet's last note. The free part says how
 * much of the song shows; a locked take shows the bar alone, with its title and length. The line says what the unlock
 * gives (`lib/songAccess` `unlockLine`), the button spends a song credit or opens the one song and the pack, and "or get
 * Pro" is the quieter way beside it. A neutral card, blue for the one action; never Pro's gold or a red word.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Button } from "../Button";
import { ProblemNote } from "../ProblemNote";
import type { SongAccessDto } from "../../api/types";
import { creditsNote, unlockHead, unlockLine } from "../../lib/songAccess";
import { fonts, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";

export function UnlockBar({
  access,
  title,
  credits,
  busy,
  problem,
  onUnlock,
  onPro,
}: {
  access: SongAccessDto;
  /** The sheet's title: a locked take's head names it. */
  title: string;
  /** Song credits held to unlock with (0 opens the one song and the pack). */
  credits: number;
  /** A credit being spent. */
  busy?: boolean;
  /** Why the last try did not go through, in the API's plain words. */
  problem?: string | null;
  onUnlock: () => void;
  onPro: () => void;
}) {
  const styles = useThemedStyles(makeStyles);
  const head = unlockHead(access, title);
  const line = unlockLine(access);
  const note = creditsNote(credits);
  return (
    <View style={styles.card} accessibilityRole="summary">
      {head ? (
        <Text style={styles.head} accessibilityRole="header">
          {head}
        </Text>
      ) : null}
      {line ? <Text style={styles.line}>{line}</Text> : null}
      <View style={styles.acts}>
        <Button label="Unlock this song" icon="lock" block loading={busy} onPress={onUnlock} />
        <Button label="or get Pro" variant="text" onPress={onPro} accessibilityLabel="Or get Pro: every song whole" />
      </View>
      {problem ? (
        <ProblemNote center style={styles.problem}>
          {problem}
        </ProblemNote>
      ) : note ? (
        <Text style={styles.note}>{note}</Text>
      ) : null}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    card: {
      marginTop: 16,
      padding: 16,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    head: { fontFamily: fonts.semibold, fontSize: 16, lineHeight: 22, color: c.text },
    line: { fontFamily: fonts.regular, fontSize: 14, lineHeight: 20, color: c.textMuted, marginTop: 4 },
    acts: { gap: 4, marginTop: 12, alignItems: "stretch" },
    note: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 18, color: c.textMuted, marginTop: 6, textAlign: "center" },
    problem: { marginTop: 6 },
  });
