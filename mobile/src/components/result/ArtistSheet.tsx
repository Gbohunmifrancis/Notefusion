/**
 * "Who is this song by?": asked once before a song's PDF when nothing says who sang it, so the PDF's header can print
 * "By …" as a published arrangement does (`lib/pdfCredit`). One field on the one bottom sheet, then [Skip] [Add to PDF].
 */

import React from "react";
import { StyleSheet } from "react-native";
import { Button } from "../Button";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "../Sheet";
import { TextField } from "../TextField";
import { spacing } from "../../design/theme";

export function ArtistSheet({
  visible,
  value,
  onChange,
  onAdd,
  onSkip,
  onClose,
  onClosed,
}: {
  visible: boolean;
  value: string;
  onChange: (text: string) => void;
  onAdd: () => void;
  onSkip: () => void;
  /** The scrim, a swipe or Android back: no PDF, and the question stays for next time. */
  onClose: () => void;
  /** The sheet has left the screen: the PDF is made then (the share sheet cannot rise over a modal on iOS). */
  onClosed: () => void;
}) {
  return (
    <Sheet visible={visible} onClose={onClose} onClosed={onClosed} avoidKeyboard>
      <SheetTitle>Who is this song by?</SheetTitle>
      <SheetMessage>{`Shown on the PDF as “By ${value.trim() || "…"}”`}</SheetMessage>
      <TextField
        label="Artist"
        placeholder="The singer or band"
        value={value}
        onChangeText={onChange}
        onSubmitEditing={value.trim() ? onAdd : undefined}
        returnKeyType="done"
        autoCapitalize="words"
        autoFocus
        maxLength={120}
      />
      <SheetActions style={styles.actions}>
        <Button label="Skip" variant="text" onPress={onSkip} />
        <Button label="Add to PDF" onPress={onAdd} disabled={!value.trim()} />
      </SheetActions>
    </Sheet>
  );
}

const styles = StyleSheet.create({
  actions: {
    marginTop: spacing.lg,
  },
});
