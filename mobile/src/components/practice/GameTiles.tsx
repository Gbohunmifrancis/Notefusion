/**
 * The Practice tab's arcade (the unslopped Practice): the quick games as four neutral cards two by two, each with its
 * 3D object top right — the piano for Which note?, the clef for Staff to solfa (Playful's Note race), the hymn book
 * for Name that hymn, the note for Which scale? — its name and its level kept on this phone ("Level 4", or with the
 * best when higher). No tints or lips: the objects carry the colour. The games never end: each opens at its kept
 * level and climbs stage after stage.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Touchable } from "../Touchable";
import { Object3d, type ObjectName } from "./Object3d";
import type { PracticeGameId, PracticeTrack } from "../../api/types";
import { gameTiles } from "../../lib/practiceGames";
import { startLevel, tileLevelLine, type ArcadeKept } from "../../lib/practiceArcade";
import { fonts, motion, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";

const GAME_OBJECT: Record<PracticeGameId, ObjectName> = { "which-note": "piano", staff: "clef", hymn: "book", "which-scale": "note" };

export function GameTiles({
  track,
  kept,
  onOpen,
}: {
  track: PracticeTrack | null;
  /** Each game's level kept on this phone; null until read. */
  kept: Partial<Record<PracticeGameId, ArcadeKept>> | null;
  onOpen: (game: PracticeGameId) => void;
}) {
  const styles = useThemedStyles(makeStyles);
  return (
    <View style={styles.grid}>
      {gameTiles(track).map((t) => {
        const level = kept?.[t.id];
        return (
          <Touchable
            key={t.id}
            onPress={() => onOpen(t.id)}
            scaleTo={motion.scale.default}
            haptic="light"
            radius={16}
            accessibilityRole="button"
            accessibilityLabel={`${t.title}. ${t.line}${level ? `. Level ${level.level}, best ${level.best}` : ""}`}
            style={styles.cell}
          >
            <View style={styles.card}>
              <Object3d name={GAME_OBJECT[t.id]} size={56} style={styles.object} />
              <Text style={styles.title} numberOfLines={2}>{t.title}</Text>
              <Text style={styles.line} numberOfLines={1}>{level ? tileLevelLine(level) : `Level ${startLevel(track)}`}</Text>
            </View>
          </Touchable>
        );
      })}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    grid: { flexDirection: "row", flexWrap: "wrap", gap: 12, marginTop: 12 },
    /** Two a row on every phone: half the row less half the gap. */
    cell: { width: "47%", flexGrow: 1 },
    card: {
      height: 128,
      padding: 16,
      justifyContent: "flex-end",
      borderRadius: 16,
      borderWidth: 1,
      borderColor: c.border,
      backgroundColor: c.surface,
    },
    object: { position: "absolute", top: 12, right: 12 },
    title: { fontFamily: fonts.medium, fontSize: 15, lineHeight: 20, color: c.text },
    line: { fontFamily: fonts.regular, fontSize: 13, lineHeight: 16, color: c.textMuted, marginTop: 4 },
  });
