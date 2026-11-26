import React, { useEffect, useState } from "react";
import { Linking, StyleSheet, Text, View } from "react-native";
import { SafeAreaView } from "react-native-safe-area-context";
import { StatusBar } from "expo-status-bar";
import * as WebBrowser from "expo-web-browser";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { GoogleG } from "../components/night/GoogleG";
import { Icon } from "../components/Icon";
import { NightButton } from "../components/night/NightButton";
import {
  ErrorNote,
  Glow,
  Mark,
  NightLink,
  Wordmark,
  canvasMarkColor,
  useNightStyles,
  useNightText,
} from "../components/night/NightUI";
import { useNight } from "../lib/useNight";
import { useAuth } from "../lib/auth";
import { toApiError } from "../api/client";
import { contactUsUrl, googleFailure } from "../lib/authErrors";
import { tokenStore } from "../lib/tokenStore";
import { guestPreviewStore } from "../lib/guestPreviewStore";
import { GUEST_PREVIEW_TITLE } from "../lib/guestPreview";
import { welcomeChoices } from "../lib/welcomeChoices";
import { googleAuthConfigured, siteUrls } from "../lib/env";
import { nightFonts, type NightPalette } from "../design/theme";
import type { AuthStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<AuthStackParams, "Welcome">;

/**
 * Choose how to come in: Google first, email second, and a sign-in link for
 * people who already have an account. One screen of choices instead of a login
 * page and a register page that each try to be the front door.
 *
 * When this phone last signed in by email (board l-ux-high/04a), "Sign in with email",
 * with the same "Last used" chip Google gets, is the first button and the one primary,
 * Google the quiet one under it (as Login reorders), and creating an account moves
 * into the line under the buttons.
 *
 * "Try it first — hum a tune" (board l-ux-high/07) records thirty seconds as a guest with no
 * account; it is the second button unless email was used last, when it is a link in the line
 * (`lib/welcomeChoices`: never more than two buttons).
 */
export function WelcomeScreen({ navigation }: Props) {
  const { signInWithGoogle } = useAuth();
  const { c, dark } = useNight();
  const styles = useNightStyles(makeStyles);
  const text = useNightText();
  const [googleBusy, setGoogleBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  /** A refusal only we can lift (a deactivated account): the note carries a mail to us. */
  const [contact, setContact] = useState<string | null>(null);
  /** Undefined until the phone has said how it last signed in. */
  const [lastAuthMethod, setLastAuthMethod] = useState<"google" | "email" | null | undefined>(undefined);
  const emailLast = lastAuthMethod === "email";
  const choices = welcomeChoices(googleAuthConfigured, emailLast);
  // The buttons wait, unseen, for that answer (a moment): a "Last used" chip never pops into a label already showing.
  const methodKnown = lastAuthMethod !== undefined;
  // While Google's sheet is open every other way in is held, so a second tap cannot start a second way in under it.

  useEffect(() => {
    tokenStore.getLastAuthMethod().then(setLastAuthMethod, () => setLastAuthMethod(null));
  }, []);

  /**
   * A guest's take. A preview this phone has made and not kept yet opens again instead (one per phone): its sheet
   * when it has one, else Record follows it to the end.
   */
  async function tryFirst() {
    const pending = await guestPreviewStore.read();
    if (pending?.result) navigation.navigate("Result", { result: pending.result, guest: true, title: GUEST_PREVIEW_TITLE });
    else navigation.navigate("GuestRecord");
  }

  async function google() {
    setError(null);
    setGoogleBusy(true);
    try {
      await signInWithGoogle();
    } catch (e) {
      const err = toApiError(e);
      setContact(contactUsUrl(err.code));
      setError(googleFailure(err, emailLast ? "sign in with email" : "create an account with email"));
    } finally {
      setGoogleBusy(false);
    }
  }

  return (
    <View style={styles.root}>
      <StatusBar style={dark ? "light" : "dark"} />
      <Glow y={0.3} radius={320} opacity={dark ? 0.38 : 0.19} />
      <SafeAreaView style={styles.flex} edges={["top", "bottom"]}>
        <View style={styles.brand}>
          <Mark height={110} color={canvasMarkColor(c, dark)} />
          <Wordmark size={34} style={styles.wordmark} />
          <Text style={[text.lead, styles.tagline]}>Hear it. See it. Notate it.</Text>
        </View>

        <View style={[styles.actions, !methodKnown && styles.waiting]} pointerEvents={methodKnown ? "auto" : "none"}>
          {error && (
            <ErrorNote
              message={error}
              action={contact ? { label: "Email us", onPress: () => void Linking.openURL(contact).catch(() => undefined) } : undefined}
            />
          )}
          {choices.blocks.map((block, i) =>
            block === "google" ? (
              <NightButton
                key={block}
                label="Continue with Google"
                icon={<GoogleG size={20} />}
                badge={lastAuthMethod === "google" ? "Last used" : undefined}
                // Quiet under a last email sign-in, which is then the one primary above it.
                variant={i > 0 ? "ghost" : "blue"}
                onPress={google}
                loading={googleBusy}
                style={i > 0 && styles.next}
              />
            ) : block === "email" && emailLast ? (
              <NightButton
                key={block}
                label="Sign in with email"
                // The envelope on the quiet button only: the blue one keeps its disc for Google's G.
                icon={i > 0 ? <Icon name="mail" size={18} color={c.text} /> : undefined}
                badge="Last used"
                variant={i > 0 ? "ghost" : "white"}
                onPress={() => navigation.navigate("Login")}
                disabled={googleBusy}
                style={i > 0 && styles.next}
              />
            ) : block === "email" ? (
              <NightButton
                key={block}
                label="Create an account with email"
                variant={i > 0 ? "ghost" : "white"}
                onPress={() => navigation.navigate("Register")}
                disabled={googleBusy}
                style={i > 0 && styles.next}
              />
            ) : (
              <NightButton
                key={block}
                label="Try it first — hum a tune"
                icon={<Icon name="mic" size={18} color={c.text} />}
                variant="ghost"
                onPress={() => void tryFirst()}
                disabled={googleBusy}
                style={i > 0 && styles.next}
              />
            ),
          )}
          {/* Each link its own 44 px text button (board m-ux-medium P5d); the lead-in stays plain text. */}
          <View style={styles.linkRow}>
            <Text style={text.muted}>{choices.lead}</Text>
            {choices.links.map((link, i) => (
              <React.Fragment key={link}>
                {i > 0 ? <Text style={styles.dot}>·</Text> : null}
                <NightLink
                  label={link === "create" ? "Create an account" : link === "signIn" ? "Sign in" : "Try it first"}
                  onPress={
                    link === "create"
                      ? () => navigation.navigate("Register")
                      : link === "signIn"
                        ? () => navigation.navigate("Login")
                        : () => void tryFirst()
                  }
                  disabled={googleBusy}
                />
              </React.Fragment>
            ))}
          </View>
          <Text style={styles.legal}>By continuing you agree to the</Text>
          <View style={[styles.linkRow, styles.legalRow]}>
            <NightLink legal label="Terms" onPress={() => void WebBrowser.openBrowserAsync(siteUrls.terms)} />
            <Text style={styles.legal}>and the</Text>
            <NightLink legal label="Privacy Policy" onPress={() => void WebBrowser.openBrowserAsync(siteUrls.privacy)} />
          </View>
        </View>
      </SafeAreaView>
    </View>
  );
}

const makeStyles = (c: NightPalette, dark: boolean) =>
  StyleSheet.create({
    root: { flex: 1, backgroundColor: c.bgDeep },
    flex: { flex: 1 },
    brand: { flex: 1, alignItems: "center", justifyContent: "center", paddingBottom: 40 },
    wordmark: { marginTop: 24, color: c.text },
    tagline: { marginTop: 6 },
    // 6 apart, so the 44 px link rows sit close; the buttons keep their 10 (`next`).
    actions: { paddingHorizontal: 22, paddingBottom: 20, gap: 6 },
    /** Laid out but unseen while the last way in is read. */
    waiting: { opacity: 0 },
    next: { marginTop: 4 },
    linkRow: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "center" },
    dot: { fontSize: 14, fontFamily: nightFonts.regular, color: c.dim },
    legal: {
      textAlign: "center",
      fontSize: 13,
      lineHeight: 19,
      fontFamily: nightFonts.regular,
      color: c.faint,
    },
    /** The legal links' row, straight under the sentence they finish. */
    legalRow: { marginTop: -6 },
  });
