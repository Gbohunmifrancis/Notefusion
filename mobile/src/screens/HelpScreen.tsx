import React from "react";
import { StyleSheet, Text, View } from "react-native";
import { Icon } from "../components/Icon";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { Screen } from "../components/Screen";
import { Button } from "../components/Button";
import { Card } from "../components/Card";
import { Touchable } from "../components/Touchable";
import { fonts, spacing, typography, type Palette } from "../design/theme";
import { useFeedback } from "../lib/feedback";
import { openMessenger } from "../lib/intercom";
import { useColors, useThemedStyles } from "../lib/theme";
import type { RootStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<RootStackParams, "Help">;

/** Static answers — every one describes behaviour the app actually has. */
const FAQ: { q: string; a: string }[] = [
  {
    q: "What should I record?",
    a: "A single melodic line — hum, sing, or play a few bars close to the mic. One voice at a time transcribes far better than chords or a full mix.",
  },
  {
    q: "How does transcription work?",
    a: "Your recording is uploaded and analysed for pitch and timing, then labelled as Tonic Solfa and engraved as staff notation. It usually takes a few seconds.",
  },
  {
    q: "What does the confidence score mean?",
    a: "How sure the analysis is about the notes it found. Green is high, amber is worth a review, red means double-check it. Low-confidence notes are outlined so nothing is quietly wrong.",
  },
  {
    q: "Can I change the key afterwards?",
    a: "Yes. Solfa is movable-doh, so picking a new key re-labels the syllables without re-transcribing — the pitches never move, only the names do.",
  },
  {
    q: "How do I get sheet music out?",
    a: "Open a transcription and tap Export MusicXML. The file goes to your share sheet, ready to open in MuseScore, Sibelius, or Finale.",
  },
  {
    q: "How do I delete my account?",
    a: "Profile → Settings → Danger zone. It asks for your password, then removes the account and every saved transcription for good.",
  },
];

// ─── Component ────────────────────────────────────────────────────────────────

/**
 * HelpScreen — the FAQ behind Profile's "Help & support" row: answers to the questions the transcription flow
 * raises, and "Chat with us" (Intercom's Messenger, `lib/intercom`) for anything else.
 */
export function HelpScreen({ navigation }: Props) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const { openFeedback } = useFeedback();

  return (
    <Screen scroll contentStyle={styles.screen}>
      {/* ── Header row ───────────────────────────────────────────────────── */}
      <View style={styles.headerRow}>
        <Touchable
          onPress={() =>
            navigation.canGoBack()
              ? navigation.goBack()
              : navigation.navigate("Tabs", { screen: "Home" })
          }
          accessibilityLabel="Go back"
          hitSlop={8}
          ripple="borderless"
        >
          <View style={styles.backCircle}>
            <Icon name="back" size={20} color={colors.text} />
          </View>
        </Touchable>

        <View style={styles.titleBlock}>
          <Text style={styles.titleLabel}>Support</Text>
          <Text style={styles.titleMain}>FAQ &amp; Help</Text>
        </View>
      </View>

      {/* ── Questions ────────────────────────────────────────────────────── */}
      {FAQ.map((item) => (
        <Card key={item.q} style={styles.card}>
          <View style={styles.qRow}>
            <Text style={styles.question}>{item.q}</Text>
          </View>
          <Text style={styles.answer}>{item.a}</Text>
        </Card>
      ))}

      {/* ── Feedback ─────────────────────────────────────────────────────── */}
      <Card style={styles.card}>
        <Text style={styles.question}>Something not answered here?</Text>
        <Text style={styles.answer}>Chat with a person from NoteFusion, or send us feedback on how a transcription went.</Text>
        <Button label="Chat with us" icon="chat" onPress={openMessenger} />
        <Button label="Send feedback" icon="feedback" variant="secondary" onPress={() => openFeedback("Help")} />
      </Card>

      <Text style={styles.credit}>Pro's crown illustration by Icons8 (icons8.com)</Text>
    </Screen>
  );
}

// ─── Styles ──────────────────────────────────────────────────────────────────

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    screen: {
      paddingBottom: spacing.xxxl,
    },

    // ── Header ──────────────────────────────────────────────────────────────

    headerRow: {
      flexDirection: "row",
      alignItems: "center",
      marginTop: spacing.sm,
      marginBottom: spacing.xl,
    },

    backCircle: {
      width: 40,
      height: 40,
      borderRadius: 20,
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
      alignItems: "center",
      justifyContent: "center",
    },

    titleBlock: {
      flex: 1,
      marginHorizontal: spacing.md,
    },

    titleLabel: {
      ...typography.caption,
      color: c.textFaint,
      textTransform: "uppercase",
      letterSpacing: 1,
      fontSize: 12,
    },

    // A screen's name on the headings' one ladder (audit L14), as Settings and the tabs.
    titleMain: {
      ...typography.pageTitle,
      color: c.text,
      marginTop: 1,
    },

    // ── Question cards ──────────────────────────────────────────────────────

    card: {
      marginBottom: spacing.md,
    },

    qRow: {
      flexDirection: "row",
      alignItems: "center",
      marginBottom: spacing.sm,
    },

    question: {
      ...typography.label,
      color: c.text,
      flex: 1,
      fontSize: 15,
      fontFamily: fonts.bold,
    },

    answer: {
      ...typography.body,
      color: c.textMuted,
      fontSize: 13,
      lineHeight: 20,
    },

    credit: {
      ...typography.caption,
      color: c.textFaint,
      textAlign: "center",
      marginTop: spacing.lg,
    },
  });
