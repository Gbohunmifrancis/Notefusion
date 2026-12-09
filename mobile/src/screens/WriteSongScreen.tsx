import React, { useCallback, useEffect, useRef, useState } from "react";
import { ActivityIndicator, AppState, StyleSheet, Text, TextInput, View } from "react-native";
import { useFocusEffect } from "@react-navigation/native";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { createAudioPlayer, type AudioPlayer } from "expo-audio";
import { File, Paths } from "expo-file-system";
import { Screen } from "../components/Screen";
import { Button } from "../components/Button";
import { Card } from "../components/Card";
import { Chip } from "../components/Chip";
import { Icon } from "../components/Icon";
import { ProblemNote } from "../components/ProblemNote";
import { Touchable } from "../components/Touchable";
import { libraryApi, musicApi } from "../api/endpoints";
import { toApiError } from "../api/client";
import type { MusicHome, MusicSong } from "../api/types";
import { withBusy } from "../lib/busy";
import { showDialog } from "../lib/dialog";
import { logAppEvent } from "../lib/appEvents";
import { savedSheetParams } from "../lib/openSheet";
import { isUnopened } from "../lib/savedSheet";
import { followStatus } from "../lib/playerStatus";
import { useColors, useThemedStyles } from "../lib/theme";
import {
  CHOICES,
  CUSTOM,
  EMPTY_FORM,
  LIMITS,
  STAGES,
  allowanceLine,
  canSend,
  failureWords,
  freshSongId,
  gate,
  requestBody,
  resetsOn,
  runningSong,
  stageWords,
  validate,
  type FormErrors,
  type SongForm,
} from "../lib/writeSong";
import { fonts, radii, spacing, typography, type Palette } from "../design/theme";
import type { RootStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<RootStackParams, "WriteSong">;

const ABOUT =
  "Describe a song, or bring your own words, and NoteFusion writes it, sings it over a band and turns it into a Tonic Solfa sheet you can learn, play and share with your choir.";
const WORDS: Record<string, Record<string, string>> = {
  voice: { female: "Female", male: "Male" },
  pace: { slow: "Slow", medium: "Medium", lively: "Lively" },
  length: { short: "Short", full: "Full song" },
  meter: { "4/4": "4 beats", "3/4": "3 beats" },
};
/** A song on its way is read this often while the screen is in front (the web's stream, kept simple on the phone). */
const READ_EVERY_MS = 5000;

/**
 * Write a song (the web's /app?view=write, mirrored; the rules are lib/writeSong): describe a song or bring its words,
 * pick a style, a voice, the pace, the length and the beats in a bar, and NoteFusion writes it, has it sung over a band
 * and reads it into a sheet, which opens in Result when it is ready. Switched off it says Coming soon; a free account
 * past its one try sees what it is and Pro. A send whose answer was lost is looked for among the account's songs before
 * the button comes back, so a second tap never asks for a second song.
 */
export function WriteSongScreen({ navigation }: Props) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);

  const [home, setHome] = useState<MusicHome | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [form, setForm] = useState<SongForm>(EMPTY_FORM);
  const [errors, setErrors] = useState<FormErrors>({});
  const [alert, setAlert] = useState<string | null>(null);
  const [sending, setSending] = useState(false);
  const [songs, setSongs] = useState<MusicSong[]>([]);
  const [following, setFollowing] = useState<MusicSong | null>(null);
  const [showWords, setShowWords] = useState(false);

  const mounted = useRef(true);
  useEffect(
    () => () => {
      mounted.current = false;
    },
    [],
  );
  const followingRef = useRef<MusicSong | null>(null);
  followingRef.current = following;
  const lockedTold = useRef(false);

  const loadSongs = useCallback(async () => {
    try {
      const list = await musicApi.songs();
      if (!mounted.current) return;
      setSongs(list);
      const running = runningSong(list);
      if (running && followingRef.current?.id !== running.id) setFollowing(running);
    } catch {
      // The list is a nicety: the form stands without it.
    }
  }, []);

  const loadHome = useCallback(async () => {
    try {
      const h = await musicApi.home();
      if (!mounted.current) return;
      setHome(h);
      setLoadError(null);
      setForm((f) => {
        const langs = h.languages?.length ? h.languages : [{ id: "en", name: "English" }];
        const language = langs.some((l) => l.id === f.language) ? f.language : langs[0]!.id;
        const style = f.style || h.presets?.[0]?.id || CUSTOM;
        return { ...f, language, style };
      });
      if (h.enabled && h.signedIn) void loadSongs();
    } catch (e) {
      if (mounted.current) setLoadError(toApiError(e).message);
    } finally {
      if (mounted.current) setLoading(false);
    }
  }, [loadSongs]);

  useEffect(() => {
    void loadHome();
  }, [loadHome]);

  const openSheet = useCallback(
    async (song: MusicSong) => {
      if (!song.savedId) return;
      try {
        const full = await withBusy("Opening…", () => libraryApi.get(song.savedId!));
        navigation.navigate("Result", { ...savedSheetParams(full), unsaved: isUnopened(full) });
      } catch (e) {
        showDialog({ title: "Could not open", message: toApiError(e).message, icon: "problem", tone: "danger" });
      }
    },
    [navigation],
  );

  /** The song read: its outcome is never guessed. Ready opens its sheet; failed says why. */
  const readSong = useCallback(
    async (id: string) => {
      let song: MusicSong;
      try {
        song = await musicApi.song(id);
      } catch (e) {
        const status = (e as { response?: { status?: number } } | null)?.response?.status;
        if (status === 404 && mounted.current) setFollowing(null);
        return;
      }
      if (!mounted.current || followingRef.current?.id !== id) return;
      if (song.stage === "ready") {
        logAppEvent("write_song_ready");
        setFollowing(null);
        void loadHome();
        if (song.savedId) void openSheet(song);
        return;
      }
      if (song.stage === "failed") logAppEvent("write_song_failed", { code: song.error ?? "" });
      setFollowing(song);
      if (song.stage === "failed") void loadHome();
    },
    [loadHome, openSheet],
  );

  // A song on its way is read every few seconds while the screen is in front and the app is open.
  const followingId = following && following.stage !== "failed" ? following.id : null;
  useFocusEffect(
    useCallback(() => {
      if (!followingId) return undefined;
      void readSong(followingId);
      const timer = setInterval(() => {
        if (AppState.currentState === "active") void readSong(followingId);
      }, READ_EVERY_MS);
      return () => clearInterval(timer);
    }, [followingId, readSong]),
  );

  const g = gate(home);
  useEffect(() => {
    if (g === "pro" && !lockedTold.current) {
      lockedTold.current = true;
      logAppEvent("write_song_locked");
    }
  }, [g]);

  function set<K extends keyof SongForm>(key: K, value: SongForm[K]) {
    setForm((f) => ({ ...f, [key]: value }));
  }

  async function submit() {
    if (sending) return;
    const check = validate(form);
    setErrors(check.errors);
    setAlert(null);
    if (check.errors.words) setShowWords(true);
    if (!check.ok || !canSend(home, form)) return;
    setSending(true);
    const known = songs.map((s) => s.id);
    try {
      const asked = await musicApi.ask(requestBody(form));
      if (!mounted.current) return;
      logAppEvent("write_song_sent", { style: form.style });
      started(asked.id);
    } catch (e) {
      const err = toApiError(e);
      const status = (e as { response?: { status?: number } } | null)?.response?.status;
      // The connection dropped or the API stumbled: the song may have been taken all the same. Look before Send comes
      // back, so a second tap never asks for (or spends) a second song.
      if (!status || status >= 500) {
        let id: string | null = null;
        try {
          id = freshSongId(known, await musicApi.songs());
        } catch {
          id = null;
        }
        if (!mounted.current) return;
        if (id) {
          logAppEvent("write_song_sent", { style: form.style });
          started(id);
        } else setAlert(err.message);
      } else {
        setAlert(err.message);
        void loadHome();
      }
    } finally {
      if (mounted.current) setSending(false);
    }
  }

  function started(id: string) {
    setFollowing({
      id,
      status: "queued",
      stage: "writing",
      title: null,
      jobId: null,
      savedId: null,
      error: null,
      createdAtUtc: new Date().toISOString(),
    });
    void loadHome();
  }

  const header = (
    <View style={styles.headerRow}>
      <Touchable
        onPress={() => (navigation.canGoBack() ? navigation.goBack() : navigation.navigate("Tabs", { screen: "Home" }))}
        accessibilityLabel="Go back"
        hitSlop={8}
        ripple="borderless"
      >
        <View style={styles.backCircle}>
          <Icon name="back" size={20} color={colors.text} />
        </View>
      </Touchable>
      <View style={styles.titleBlock}>
        <Text style={styles.titleLabel}>{allowanceLine(home)}</Text>
        <Text style={styles.titleMain}>Write a song</Text>
      </View>
    </View>
  );

  let body: React.ReactNode;
  if (loading) body = <ActivityIndicator color={colors.accent} style={styles.loading} />;
  else if (loadError)
    body = (
      <Card style={styles.card}>
        <Text style={styles.body}>{loadError}</Text>
        <Button
          label="Try again"
          variant="secondary"
          onPress={() => {
            setLoading(true);
            void loadHome();
          }}
        />
      </Card>
    );
  else if (g === "soon")
    body = (
      <Card style={styles.card}>
        <Text style={styles.cardTitle}>Coming soon</Text>
        <Text style={styles.body}>{ABOUT}</Text>
      </Card>
    );
  else if (following) body = <Stages song={following} onAgain={() => setFollowing(null)} styles={styles} colors={colors} />;
  else if (g === "pro")
    body = (
      <Card style={styles.card}>
        <Text style={styles.cardTitle}>Writing songs is part of Pro</Text>
        <Text style={styles.body}>
          {ABOUT} Pro members write {home?.songsPerMonth ?? 10} songs a month.
        </Text>
        <Button label="See Pro" icon="pro" onPress={() => navigation.navigate("Upgrade")} />
      </Card>
    );
  else if (g === "month")
    body = (
      <Card style={styles.card}>
        <Text style={styles.cardTitle}>You've written this month's songs</Text>
        <Text style={styles.body}>
          Your {home?.songsPerMonth ?? 10} songs come back on {resetsOn(home)}.
        </Text>
      </Card>
    );
  else if (g === "signin")
    body = (
      <Card style={styles.card}>
        <Text style={styles.cardTitle}>Write a song</Text>
        <Text style={styles.body}>{ABOUT}</Text>
      </Card>
    );
  else if (home) {
    const langs = home.languages?.length ? home.languages : [{ id: "en", name: "English" }];
    const presets = [...(home.presets ?? []), { id: CUSTOM, name: "Something else" }];
    body = (
      <Card style={styles.card}>
        <Text style={styles.fieldLabel}>What's the song about?</Text>
        <TextInput
          value={form.idea}
          onChangeText={(v) => set("idea", v)}
          accessibilityLabel="What's the song about?"
          placeholder="A thanksgiving song for my mother's 60th birthday"
          placeholderTextColor={colors.textFaint}
          multiline
          maxLength={LIMITS.IDEA_MAX}
          style={[styles.input, styles.multiline]}
        />
        {errors.idea ? <ProblemNote>{errors.idea}</ProblemNote> : null}

        {showWords ? (
          <>
            <Text style={styles.fieldLabel}>Your words</Text>
            <TextInput
              value={form.words}
              onChangeText={(v) => set("words", v)}
              accessibilityLabel="Your words"
              placeholder="Paste or type the words. We'll set them to music as they are."
              placeholderTextColor={colors.textFaint}
              multiline
              maxLength={LIMITS.WORDS_MAX}
              style={[styles.input, styles.multilineTall]}
            />
            {errors.words ? <ProblemNote>{errors.words}</ProblemNote> : null}
          </>
        ) : (
          <Button label="Have your own words?" variant="text" icon="lyrics" onPress={() => setShowWords(true)} />
        )}

        <Choice label="Language" styles={styles}>
          {langs.map((l) => (
            <Chip key={l.id} label={l.name} selected={form.language === l.id} onPress={() => set("language", l.id)} />
          ))}
        </Choice>

        <Choice label="Style" styles={styles}>
          {presets.map((p) => (
            <Chip key={p.id} label={p.name} selected={form.style === p.id} onPress={() => set("style", p.id)} />
          ))}
        </Choice>
        {form.style === CUSTOM ? (
          <>
            <TextInput
              value={form.styleText}
              onChangeText={(v) => set("styleText", v)}
              accessibilityLabel="Describe the style"
              placeholder="Highlife with a talking drum"
              placeholderTextColor={colors.textFaint}
              maxLength={LIMITS.STYLE_TEXT_MAX}
              style={styles.input}
            />
            {errors.styleText ? <ProblemNote>{errors.styleText}</ProblemNote> : null}
          </>
        ) : null}

        {(["voice", "pace", "length", "meter"] as const).map((k) => (
          <Choice key={k} label={k === "meter" ? "Beats in a bar" : k[0]!.toUpperCase() + k.slice(1)} styles={styles}>
            {CHOICES[k].map((v) => (
              <Chip key={v} label={WORDS[k]![v] ?? v} selected={form[k] === v} onPress={() => set(k, v)} />
            ))}
          </Choice>
        ))}

        {alert ? <ProblemNote>{alert}</ProblemNote> : null}
        <Button
          label={sending ? "Sending…" : "Write my song"}
          icon="music"
          block
          loading={sending}
          onPress={() => void submit()}
          style={styles.send}
        />
        <Text style={styles.note}>It takes a few minutes. You can leave this screen and come back.</Text>
      </Card>
    );
  }

  return (
    <Screen scroll contentStyle={styles.screen}>
      {header}
      {body}
      {!loading && songs.length ? <YourSongs songs={songs} onOpen={openSheet} styles={styles} colors={colors} /> : null}
    </Screen>
  );
}

type Styles = ReturnType<typeof makeStyles>;

function Choice({ label, children, styles }: { label: string; children: React.ReactNode; styles: Styles }) {
  return (
    <View style={styles.choice} accessibilityRole="radiogroup" accessibilityLabel={label}>
      <Text style={styles.fieldLabel}>{label}</Text>
      <View style={styles.chips}>{children}</View>
    </View>
  );
}

function Stages({
  song,
  onAgain,
  styles,
  colors,
}: {
  song: MusicSong;
  onAgain: () => void;
  styles: Styles;
  colors: Palette;
}) {
  if (song.stage === "failed")
    return (
      <Card style={styles.card}>
        <Text style={styles.cardTitle}>{stageWords("failed")}</Text>
        <Text style={styles.body}>{failureWords(song.error)}</Text>
        <Button label="Try again" icon="retry" onPress={onAgain} />
      </Card>
    );
  const at = STAGES.indexOf(song.stage as (typeof STAGES)[number]);
  return (
    <Card style={styles.card}>
      <Text style={styles.cardTitle} accessibilityLiveRegion="polite">
        {song.title ? `“${song.title}”` : "Your song"}
      </Text>
      {STAGES.slice(0, 3).map((s, i) => (
        <View key={s} style={styles.stepRow}>
          {i < at ? (
            <Icon name="check" size={18} color={colors.success} />
          ) : i === at ? (
            <ActivityIndicator size="small" color={colors.accent} />
          ) : (
            <View style={styles.stepDot} />
          )}
          <Text style={[styles.stepText, i === at && styles.stepNow]}>{stageWords(s)}</Text>
        </View>
      ))}
      <Text style={styles.note}>
        {song.stage === "ready" ? "Opening your sheet…" : "It takes a few minutes. You can leave this screen and come back."}
      </Text>
    </Card>
  );
}

/** The account's songs: a ready one opens its sheet, and its recording plays here (one at a time). */
function YourSongs({
  songs,
  onOpen,
  styles,
  colors,
}: {
  songs: MusicSong[];
  onOpen: (s: MusicSong) => void;
  styles: Styles;
  colors: Palette;
}) {
  const player = useRef<{ id: string; p: AudioPlayer; file: File; stop: () => void } | null>(null);
  const [playing, setPlaying] = useState<string | null>(null);
  const [loadingId, setLoadingId] = useState<string | null>(null);

  const release = useCallback(() => {
    const cur = player.current;
    player.current = null;
    if (!cur) return;
    cur.stop();
    cur.p.remove();
    try {
      if (cur.file.exists) cur.file.delete();
    } catch {
      // Already gone.
    }
  }, []);
  useEffect(() => release, [release]);
  useFocusEffect(
    useCallback(
      () => () => {
        release();
        setPlaying(null);
      },
      [release],
    ),
  );

  async function toggle(song: MusicSong) {
    if (playing === song.id) {
      player.current?.p.pause();
      setPlaying(null);
      return;
    }
    if (player.current?.id === song.id) {
      player.current.p.play();
      setPlaying(song.id);
      return;
    }
    release();
    setPlaying(null);
    setLoadingId(song.id);
    try {
      const bytes = await musicApi.audio(song.id);
      const file = new File(Paths.cache, `notefusion-song-${song.id}-${Date.now()}.mp3`);
      file.write(bytes);
      const p = createAudioPlayer({ uri: file.uri });
      const stop = followStatus(p, (s) => {
        if (s.didJustFinish) setPlaying((cur) => (cur === song.id ? null : cur));
      });
      player.current = { id: song.id, p, file, stop };
      p.play();
      setPlaying(song.id);
      logAppEvent("write_song_play");
    } catch (e) {
      showDialog({ title: "Could not play it", message: toApiError(e).message, icon: "problem", tone: "danger" });
    } finally {
      setLoadingId(null);
    }
  }

  return (
    <View style={styles.songs}>
      <Text style={styles.songsTitle}>Your songs</Text>
      {songs.slice(0, 20).map((s) => {
        const ready = s.stage === "ready" && !!s.savedId;
        return (
          <View key={s.id} style={styles.songRow}>
            <Touchable
              style={styles.songMain}
              onPress={ready ? () => onOpen(s) : undefined}
              disabled={!ready}
              accessibilityRole="button"
              accessibilityLabel={ready ? `Open ${s.title || "Untitled song"}` : s.title || "Untitled song"}
            >
              <Text style={styles.songName} numberOfLines={1}>
                {s.title || "Untitled song"}
              </Text>
              {s.stage !== "ready" ? <Text style={styles.songStage}>{stageWords(s.stage)}</Text> : null}
            </Touchable>
            {s.stage === "ready" ? (
              <Touchable
                onPress={() => void toggle(s)}
                hitSlop={8}
                ripple="borderless"
                accessibilityLabel={playing === s.id ? "Pause the song" : "Play the song"}
              >
                <View style={styles.playCircle}>
                  {loadingId === s.id ? (
                    <ActivityIndicator size="small" color={colors.accent} />
                  ) : (
                    <Icon name={playing === s.id ? "pause" : "play"} size={18} color={colors.text} />
                  )}
                </View>
              </Touchable>
            ) : null}
          </View>
        );
      })}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    screen: { paddingBottom: spacing.xxxl },
    headerRow: { flexDirection: "row", alignItems: "center", marginTop: spacing.sm, marginBottom: spacing.xl },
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
    titleBlock: { flex: 1, marginHorizontal: spacing.md },
    titleLabel: { ...typography.caption, color: c.textFaint, fontSize: 12 },
    titleMain: { ...typography.pageTitle, color: c.text, marginTop: 1 },
    loading: { marginTop: spacing.xxl },
    card: { marginBottom: spacing.md, gap: spacing.sm },
    cardTitle: { ...typography.label, color: c.text, fontSize: 15, fontFamily: fonts.bold },
    body: { ...typography.body, color: c.textMuted, fontSize: 13, lineHeight: 20 },
    fieldLabel: { ...typography.label, color: c.text, marginTop: spacing.sm },
    input: {
      ...typography.body,
      fontSize: 16,
      paddingHorizontal: spacing.md,
      paddingVertical: spacing.md,
      borderRadius: radii.md,
      borderWidth: 1,
      borderColor: c.controlEdge,
      backgroundColor: c.surface,
      color: c.text,
    },
    multiline: { minHeight: 96, textAlignVertical: "top" },
    multilineTall: { minHeight: 150, textAlignVertical: "top" },
    choice: { gap: spacing.xs },
    chips: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
    send: { marginTop: spacing.md },
    note: { ...typography.caption, color: c.textMuted, textAlign: "center" },
    stepRow: { flexDirection: "row", alignItems: "center", gap: spacing.md, minHeight: 32 },
    stepDot: { width: 18, height: 18, borderRadius: 9, borderWidth: 1.5, borderColor: c.border },
    stepText: { ...typography.body, color: c.textMuted, fontSize: 14 },
    stepNow: { color: c.text, fontFamily: fonts.bold },
    songs: { marginTop: spacing.lg },
    songsTitle: { ...typography.label, color: c.text, fontSize: 15, fontFamily: fonts.bold, marginBottom: spacing.sm },
    songRow: {
      flexDirection: "row",
      alignItems: "center",
      gap: spacing.sm,
      paddingVertical: spacing.sm,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderBottomColor: c.border,
    },
    songMain: { flex: 1, minHeight: 44, justifyContent: "center", borderRadius: radii.sm },
    songName: { ...typography.label, color: c.text, fontSize: 14 },
    songStage: { ...typography.caption, color: c.textMuted, marginTop: 2 },
    playCircle: {
      width: 44,
      height: 44,
      borderRadius: 22,
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
      alignItems: "center",
      justifyContent: "center",
    },
  });
