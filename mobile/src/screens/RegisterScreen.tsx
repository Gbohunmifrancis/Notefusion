import React, { useEffect, useRef, useState } from "react";
import { AccessibilityInfo, StyleSheet, Text, TextInput, View } from "react-native";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { NightButton } from "../components/night/NightButton";
import { NightField } from "../components/night/NightField";
import { BackButton, ErrorNote, NightLink, NightScreen, StepBar, useNightStyles, useNightText } from "../components/night/NightUI";
import { useNight } from "../lib/useNight";
import { useAuth } from "../lib/auth";
import { toApiError } from "../api/client";
import { referralApi } from "../api/endpoints";
import { normaliseReferralCode } from "../lib/referralCode";
import { pendingReferralStore } from "../lib/pendingReferralStore";
import { NOT_AN_EMAIL, emailFieldError, looksLikeEmail } from "../lib/authErrors";
import { MIN_PASSWORD, passwordStrength } from "../lib/passwordStrength";
import { nightFonts, type NightPalette } from "../design/theme";
import type { AuthStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<AuthStackParams, "Register">;

/**
 * Step one of two: name, email and a password, then the emailed code. There is
 * no "confirm password" field — the eye in the field shows what was typed, which
 * catches a typo without making everyone type it twice.
 */
export function RegisterScreen({ navigation, route }: Props) {
  const { signUp } = useAuth();
  const { c, dark } = useNight();
  const styles = useNightStyles(makeStyles);
  const text = useNightText();
  const nameRef = useRef<TextInput>(null);
  const emailRef = useRef<TextInput>(null);
  const passwordRef = useRef<TextInput>(null);

  const [fullName, setFullName] = useState("");
  const [email, setEmail] = useState(route.params?.email ?? "");
  const [password, setPassword] = useState("");
  /** A singer's referral code, from an invite link (`ref` param) or the pending store it was kept in. */
  const [referralCode, setReferralCode] = useState(route.params?.ref ?? "");
  /** The first name behind the code, once the server has named them; null while the code is not one. */
  const [invitedBy, setInvitedBy] = useState<string | null>(null);
  const [nameTouched, setNameTouched] = useState(false);
  const [emailTouched, setEmailTouched] = useState(false);
  /** The button was tapped with something missing: every field says what it needs, touched or not. */
  const [tried, setTried] = useState(false);
  const [error, setError] = useState<string | null>(null);
  /** The server refused the address itself (a throwaway inbox): said on the Email field, not above the button. */
  const [emailError, setEmailError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  // Any name the server takes (it asks only that there is one): a one-letter name no longer leaves the button
  // greyed out with nothing said.
  const nameOk = fullName.trim().length > 0;
  const emailOk = looksLikeEmail(email);
  const pwOk = password.length >= MIN_PASSWORD;
  const canSubmit = nameOk && emailOk && pwOk;
  const strength = passwordStrength(password);

  // The meter's sentence is said when its bars change, not as a live region: while the password is short the hint
  // counts down ("7 more characters", "6 more…"), and a live region read it out over every keystroke.
  const spokenScore = useRef(strength.score);
  useEffect(() => {
    if (strength.score === spokenScore.current) return;
    spokenScore.current = strength.score;
    if (strength.score > 0) AccessibilityInfo.announceForAccessibility(strength.hint);
  }, [strength.score, strength.hint]);

  // A referral link opened before this screen: the code waits in the pending store (the param
  // covers the link that routed here directly). Either way it is only the field's starting
  // value — the singer can still clear it.
  const routeRef = route.params?.ref;
  useEffect(() => {
    if (routeRef) return;
    let live = true;
    void pendingReferralStore.read().then((pending) => {
      if (live && pending) setReferralCode(pending.code);
    });
    return () => {
      live = false;
    };
  }, [routeRef]);

  // The code, checked against the server as it is typed: a real one says who invited this
  // singer, so the field is not a leap of faith. A wrong one says nothing at all.
  useEffect(() => {
    const code = normaliseReferralCode(referralCode);
    if (!code) {
      setInvitedBy(null);
      return;
    }
    let live = true;
    referralApi.validate(code).then(
      (v) => {
        if (live) setInvitedBy(v.valid ? v.referrerFirstName : null);
      },
      () => {
        if (live) setInvitedBy(null);
      },
    );
    return () => {
      live = false;
    };
  }, [referralCode]);

  async function submit() {
    if (!canSubmit) {
      // Never a grey button that says nothing: each field with a problem says so, and the first one takes the cursor.
      setTried(true);
      setNameTouched(true);
      setEmailTouched(true);
      if (!nameOk) nameRef.current?.focus();
      else if (!emailOk) emailRef.current?.focus();
      else passwordRef.current?.focus();
      return;
    }
    setError(null);
    setEmailError(null);
    setBusy(true);
    try {
      // No session yet: registration mails a code, and VerifyEmail is what signs in.
      // An unknown code signs up exactly as if none had been given; a real one is what
      // pays the singer who shared it a free week of Pro.
      const registered = await signUp(
        fullName.trim(),
        email.trim(),
        password,
        normaliseReferralCode(referralCode) ?? undefined,
      );
      navigation.navigate("VerifyEmail", { email: registered, fromSignUp: true, sentAt: Date.now() });
    } catch (e) {
      const err = toApiError(e);
      const onEmail = emailFieldError(err);
      if (onEmail) setEmailError(onEmail);
      else setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <NightScreen
      // Only the back button: the step is said by the button it leads to (StepBar, board n-ux-low Q3d).
      header={navigation.canGoBack() ? <BackButton onPress={() => navigation.goBack()} /> : <View style={styles.side} />}
    >
      <Text style={[text.h1, styles.title]} accessibilityRole="header">
        Create your{"\n"}account
      </Text>
      {/* What a free account is (FreeTrial, then FreeTier): a trial with everything Pro has, then one hummed or recorded tune a week, the sheet alone. */}
      <Text style={[text.lead, styles.lead]}>
        Your first transcription has everything Pro has. After that, one hummed or recorded tune free every week.
      </Text>

      <View style={styles.form}>
        <NightField
          ref={nameRef}
          label="Your name"
          autoFocus
          value={fullName}
          onChangeText={setFullName}
          onBlur={() => setNameTouched(true)}
          autoCapitalize="words"
          // The server's caps (100 for a name, an address's 254): a longer one would come back as a refusal that
          // cannot say which field, so the field stops there instead.
          maxLength={100}
          autoComplete="name"
          textContentType="name"
          returnKeyType="next"
          onSubmitEditing={() => emailRef.current?.focus()}
          submitBehavior="submit"
          // Said once the field is left empty, as the email's problem is: the button waits for a name.
          error={nameTouched && !nameOk ? "Type your name to continue." : undefined}
        />
        <NightField
          ref={emailRef}
          label="Email"
          value={email}
          onChangeText={(t) => {
            setEmail(t);
            setError(null);
            setEmailError(null);
          }}
          onBlur={() => setEmailTouched(true)}
          keyboardType="email-address"
          autoCapitalize="none"
          maxLength={254}
          autoComplete="email"
          textContentType="emailAddress"
          returnKeyType="next"
          onSubmitEditing={() => passwordRef.current?.focus()}
          submitBehavior="submit"
          // Only once they have left the field: "enter a valid email" while someone
          // is still typing the address is nagging, not help.
          error={
            emailError ??
            (emailTouched && email.length > 0 && !emailOk
              ? NOT_AN_EMAIL
              : tried && email.trim().length === 0
                ? "Type your email to continue."
                : undefined)
          }
        />
        <NightField
          ref={passwordRef}
          label="Password"
          value={password}
          onChangeText={setPassword}
          secure
          autoCapitalize="none"
          autoComplete="new-password"
          textContentType="newPassword"
          returnKeyType="go"
          onSubmitEditing={submit}
          error={tried && !pwOk ? `Use at least ${MIN_PASSWORD} characters.` : undefined}
        />
        <NightField
          label="Referral code (optional)"
          value={referralCode}
          onChangeText={(t) => {
            setReferralCode(t);
            setError(null);
          }}
          autoCapitalize="characters"
          autoCorrect={false}
          // Nine, not eight: a singer pastes "k7pq-2mzd" with its dash, and the field
          // normalises it rather than cutting the last letter off.
          maxLength={9}
          returnKeyType="go"
          onSubmitEditing={submit}
          submitBehavior="submit"
        />
        {invitedBy ? (
          <Text style={styles.hint}>{invitedBy} invited you. They get a free week of Pro once your first transcription is done.</Text>
        ) : null}
      </View>

      <View style={styles.meter} accessible accessibilityLabel={strength.hint}>
        <View style={styles.bars}>
          {[0, 1, 2, 3].map((i) => (
            <View key={i} style={[styles.bar, i < strength.score && { backgroundColor: c[strength.tone] }]} />
          ))}
        </View>
        <Text style={styles.hint}>{strength.hint}</Text>
      </View>

      {error && (
        <View style={styles.error}>
          <ErrorNote message={error} />
        </View>
      )}

      {/* Says what the tap does: the next step is the code it mails, and the bar above says how much is left. */}
      <View style={styles.submit}>
        <StepBar step={1} of={2} next="a code by email next" />
        <NightButton label="Email me a code" variant="blue" onPress={submit} loading={busy} />
      </View>

      {/* The link its own 44 px text button (board m-ux-medium P5d); "Already have one?" stays plain text. */}
      <View style={styles.footer}>
        <Text style={text.muted}>Already have one?</Text>
        <NightLink label="Sign in" onPress={() => navigation.navigate("Login", { email: email.trim() })} />
      </View>
    </NightScreen>
  );
}

const makeStyles = (c: NightPalette, dark: boolean) =>
  StyleSheet.create({
    side: { width: 40 },
    title: { marginTop: 26 },
    lead: { marginTop: 8 },
    form: { marginTop: 28, gap: 12 },
    meter: { marginTop: 12 },
    bars: { flexDirection: "row", gap: 5 },
    bar: { flex: 1, height: 4, borderRadius: 2, backgroundColor: dark ? "rgba(255, 255, 255, 0.12)" : "rgba(15, 23, 42, 0.10)" },
    hint: { marginTop: 8, fontSize: 14, fontFamily: nightFonts.regular, color: c.muted },
    error: { marginTop: 18 },
    submit: { marginTop: 24 },
    footer: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "center", marginTop: 12 },
  });
