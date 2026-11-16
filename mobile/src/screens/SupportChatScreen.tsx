/**
 * SupportChatScreen — "Chat with us": the account's one support thread (the same one the website and web app show),
 * answered by a person from the admin console.
 *
 * While the screen is open and the app in front, the thread's stream (`GET /api/support/events`) says `message` when
 * either side writes and the thread is read again; the API then pushes nothing, since the person is looking. Behind
 * or closed, an answer comes as a push (`data.screen` "SupportChat") that opens this screen. A stream that cannot be
 * held is replaced by a read every 15 s while the screen is open.
 *
 * A picture from the gallery (a screenshot of what went wrong) can go with a message: a JPEG, PNG or WebP of at most 5 MB,
 * re-encoded by the picker without its EXIF, then checked and made afresh by the server, which keeps only its own JPEG.
 * Pictures in the thread are read with the account's headers (`/api/support/pictures/{id}`); a tap opens one full screen.
 *
 * Both sides see "typing…" (`supportApi.typing` at most every 3 s while the box is typed in; the stream's `typing` names who
 * is typing on our side, the assistant included), the customer's messages say Sent or Seen (the stream's `read` when the
 * team opens the thread), the header says whether the team is online or when it was last seen, and web addresses in a
 * message are links (http and https only, opened in the browser: `lib/chatText`).
 */

import React, { useCallback, useEffect, useRef, useState } from "react";
import {
  Animated,
  AppState,
  FlatList,
  Image,
  Linking,
  KeyboardAvoidingView,
  Modal,
  Platform,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import { useFocusEffect } from "@react-navigation/native";
import type { NativeStackScreenProps } from "@react-navigation/native-stack";
import { useReducedMotion } from "react-native-reanimated";

import { baseURL, streamHeaders, toApiError } from "../api/client";
import { supportApi } from "../api/endpoints";
import type { SupportMessage, SupportThread } from "../api/types";
import { Button } from "../components/Button";
import { Icon } from "../components/Icon";
import { Screen } from "../components/Screen";
import { Touchable } from "../components/Touchable";
import { fonts, radii, spacing, typography, type Palette } from "../design/theme";
import { chatPictureProblem } from "../lib/chatPicture";
import { isWebAddress, lastSeen, linkParts } from "../lib/chatText";
import { pickChatPicture, type PickedChatPicture } from "../lib/imagePicker";
import { markSupportSeen } from "../lib/supportSeen";
import { SseParser } from "../lib/sse";
import { useColors, useThemedStyles } from "../lib/theme";
import type { RootStackParams } from "../navigation/types";

type Props = NativeStackScreenProps<RootStackParams, "SupportChat">;

const FALLBACK_MS = 15_000;
/** "typing…" shows this long after our side's last note, unless the message lands first. */
const TYPING_SHOWN_MS = 6_000;
/** The customer's own notes, at most this often while they type. */
const TYPING_EVERY_MS = 3_000;

/** "14:05" today, "Mon 14:05" before. */
export function messageTime(iso: string, now = new Date()): string {
  const d = new Date(iso);
  const hm = `${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
  return d.toDateString() === now.toDateString() ? hm : `${d.toLocaleDateString(undefined, { weekday: "short" })} ${hm}`;
}

export function SupportChatScreen({ navigation }: Props) {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const [thread, setThread] = useState<SupportThread | null>(null);
  const [draft, setDraft] = useState("");
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [picture, setPicture] = useState<PickedChatPicture | null>(null);
  const [opened, setOpened] = useState<{ uri: string; headers: Record<string, string> } | null>(null);
  const [typing, setTyping] = useState<{ name: string | null; until: number } | null>(null);
  const typedAt = useRef(0);
  const list = useRef<FlatList<SupportMessage>>(null);

  // Our side's "typing…" goes when its time is up.
  useEffect(() => {
    if (!typing) return;
    const t = setTimeout(() => setTyping((now) => (now && now.until <= Date.now() ? null : now)), Math.max(0, typing.until - Date.now()) + 50);
    return () => clearTimeout(t);
  }, [typing]);

  const read = useCallback(async () => {
    try {
      const next = await supportApi.thread();
      // An answer that arrived ends its writer's "typing…".
      if (next.messages[next.messages.length - 1]?.fromAdmin) setTyping(null);
      setThread(next);
      const last = next.messages[next.messages.length - 1];
      if (last) void markSupportSeen(last.createdAtUtc);
    } catch {
      // Kept as it was; the next event or read tries again.
    }
  }, []);

  // The stream while the screen is in focus and the app in front; a timed read when it cannot be held.
  useFocusEffect(
    useCallback(() => {
      let xhr: XMLHttpRequest | null = null;
      let fallback: ReturnType<typeof setInterval> | null = null;
      let stopped = false;

      const stop = () => {
        if (xhr) {
          xhr.onprogress = null;
          xhr.onreadystatechange = null;
          try { xhr.abort(); } catch { /* finished */ }
          xhr = null;
        }
        if (fallback) clearInterval(fallback);
        fallback = null;
      };
      const poll = () => { if (!fallback) fallback = setInterval(() => void read(), FALLBACK_MS); };

      const open = async () => {
        stop();
        if (stopped || AppState.currentState !== "active") return;
        await read();
        const headers = await streamHeaders().catch(() => ({} as Record<string, string>));
        if (stopped) return;
        const request = new XMLHttpRequest();
        xhr = request;
        const parser = new SseParser();
        let seen = 0;
        request.open("GET", `${baseURL}/api/support/events`);
        for (const [k, v] of Object.entries({ ...headers, Accept: "text/event-stream" })) request.setRequestHeader(k, v);
        request.onprogress = () => {
          const text = request.responseText ?? "";
          const events = parser.feed(text.slice(seen));
          seen = text.length;
          if (events.some((e) => e.event === "message" || e.event === "read")) void read();
          const said = events.filter((e) => e.event === "typing").pop();
          if (said) {
            let name: string | null = null;
            try {
              name = (JSON.parse(said.data || "{}") as { name?: string | null }).name ?? null;
            } catch {
              // No name: "NoteFusion" types.
            }
            setTyping({ name, until: Date.now() + TYPING_SHOWN_MS });
          }
        };
        request.onreadystatechange = () => {
          if (request.readyState !== 4 || xhr !== request) return;
          xhr = null;
          // Closed by the server after ten minutes: open again. Refused (no thread yet, too many open): read on a timer.
          if (request.status === 200) void open();
          else poll();
        };
        request.send();
      };

      void open();
      const sub = AppState.addEventListener("change", (state) => (state === "active" ? void open() : stop()));
      return () => {
        stopped = true;
        stop();
        sub.remove();
      };
    }, [read]),
  );

  useEffect(() => {
    if (thread?.messages.length) requestAnimationFrame(() => list.current?.scrollToEnd({ animated: false }));
  }, [thread?.messages.length]);

  /** The customer typed: the team's console is told, at most every 3 s, once there is a thread to tell it about. */
  function typed(next: string) {
    setDraft(next);
    const now = Date.now();
    if (!next.trim() || !thread?.conversationId || now - typedAt.current < TYPING_EVERY_MS) return;
    typedAt.current = now;
    supportApi.typing().catch(() => {});
  }

  async function choosePicture() {
    setError(null);
    const picked = await pickChatPicture();
    if (!picked) return;
    const problem = chatPictureProblem(picked.name, picked.size);
    if (problem) setError(problem);
    else setPicture(picked);
  }

  async function send() {
    const body = draft.trim();
    if ((!body && !picture) || sending) return;
    setSending(true);
    setError(null);
    try {
      const sent = picture
        ? await supportApi.sendPicture(picture, body, "SupportChat")
        : await supportApi.send(body, "SupportChat");
      // This phone has a thread now: Home's bubble asks after its answers (lib/supportSeen), even if the read below fails.
      void markSupportSeen(sent.createdAtUtc);
      setDraft("");
      setPicture(null);
      await read();
    } catch (e) {
      setError(toApiError(e).message);
    } finally {
      setSending(false);
    }
  }

  const messages = thread?.messages ?? [];
  const presence = thread ? lastSeen(thread.teamOnline, thread.teamLastSeenAtUtc) : null;
  const theyType = typing !== null && typing.until > Date.now();
  useEffect(() => {
    if (theyType) requestAnimationFrame(() => list.current?.scrollToEnd({ animated: true }));
  }, [theyType]);
  return (
    <Screen edges={["top", "bottom"]} contentStyle={styles.screen}>
      <View style={styles.header}>
        <Touchable onPress={() => navigation.goBack()} accessibilityLabel="Go back" hitSlop={8} ripple="borderless">
          <View style={styles.back}>
            <Icon name="back" size={20} color={colors.text} />
          </View>
        </Touchable>
        <View style={styles.titles}>
          <Text style={styles.title}>Chat with us</Text>
          {presence ? (
            <View style={styles.presence}>
              {thread?.teamOnline ? <View style={styles.onlineDot} /> : null}
              <Text style={styles.subtitle}>{theyType ? `${typing?.name ?? "NoteFusion"} is typing…` : presence}</Text>
            </View>
          ) : (
            <Text style={styles.subtitle}>A person from NoteFusion answers here, usually within a few hours.</Text>
          )}
        </View>
      </View>

      <KeyboardAvoidingView style={styles.body} behavior={Platform.OS === "ios" ? "padding" : undefined} keyboardVerticalOffset={8}>
        <FlatList
          ref={list}
          data={messages}
          keyExtractor={(m) => m.id}
          contentContainerStyle={messages.length ? styles.listContent : styles.emptyContent}
          ListEmptyComponent={
            thread ? (
              <View style={styles.hello}>
                <Icon name="chat" size={28} color={colors.textMuted} />
                <Text style={styles.helloText}>
                  Ask a question, or tell us what went wrong with a recording or a payment. We'll answer here and send you a
                  notification.
                </Text>
              </View>
            ) : null
          }
          ListFooterComponent={theyType ? <TypingDots name={typing?.name ?? null} /> : null}
          renderItem={({ item }) => (
            <View style={[styles.row, item.fromAdmin ? styles.rowThem : styles.rowMe]}>
              {item.picture ? <ChatPicture message={item} onOpen={setOpened} /> : null}
              {item.body ? (
                <View style={[styles.bubble, item.fromAdmin ? styles.bubbleThem : styles.bubbleMe]}>
                  <Text style={item.fromAdmin ? styles.textThem : styles.textMe}>
                    {linkParts(item.body).map((part, i) =>
                      part.href ? (
                        <Text
                          key={i}
                          style={[styles.link, item.fromAdmin ? styles.linkThem : null]}
                          onPress={() => { if (part.href && isWebAddress(part.href)) void Linking.openURL(part.href); }}
                          accessibilityRole="link"
                        >
                          {part.text}
                        </Text>
                      ) : (
                        part.text
                      ),
                    )}
                  </Text>
                </View>
              ) : null}
              <Text style={styles.meta}>
                {item.fromAdmin && item.adminName ? `${item.adminName} · ` : ""}
                {messageTime(item.createdAtUtc)}
                {item.fromAdmin ? null : <Text style={item.seen ? styles.seen : null}>{item.seen ? " · Seen" : " · Sent"}</Text>}
              </Text>
            </View>
          )}
        />

        {error ? <Text style={styles.error}>{error}</Text> : null}
        {picture ? (
          <View style={styles.attached}>
            <Image source={{ uri: picture.uri }} style={styles.attachedThumb} accessibilityLabel="The picture to send" />
            <Text style={styles.attachedText}>Picture</Text>
            <Touchable onPress={() => setPicture(null)} accessibilityLabel="Remove the picture" hitSlop={8} ripple="borderless">
              <View style={styles.iconButton}>
                <Icon name="close" size={18} color={colors.textMuted} />
              </View>
            </Touchable>
          </View>
        ) : null}
        <View style={styles.composer}>
          <Touchable onPress={() => void choosePicture()} accessibilityLabel="Add a picture" hitSlop={4} ripple="borderless">
            <View style={styles.iconButton}>
              <Icon name="image" size={22} color={colors.textMuted} />
            </View>
          </Touchable>
          <TextInput
            value={draft}
            onChangeText={typed}
            placeholder="Write a message"
            placeholderTextColor={colors.textMuted}
            style={styles.input}
            multiline
            maxLength={2000}
            accessibilityLabel="Message"
          />
          <Button label="Send" icon="send" size="md" onPress={() => void send()} loading={sending} disabled={!draft.trim() && !picture} />
        </View>
      </KeyboardAvoidingView>

      <Modal visible={opened !== null} transparent animationType="fade" onRequestClose={() => setOpened(null)}>
        <Pressable style={styles.viewer} onPress={() => setOpened(null)} accessibilityLabel="Close the picture">
          {opened ? <Image source={opened} style={styles.viewerImage} resizeMode="contain" accessibilityLabel="The picture, full screen" /> : null}
        </Pressable>
      </Modal>
    </Screen>
  );
}

/** Three dots rising in turn (still under Reduce Motion), in our side's grey bubble, with who is typing under it. */
function TypingDots({ name }: { name: string | null }) {
  const styles = useThemedStyles(makeStyles);
  const reduceMotion = useReducedMotion();
  const dots = useRef([0, 1, 2].map(() => new Animated.Value(0.45))).current;
  useEffect(() => {
    if (reduceMotion) return;
    const loop = Animated.loop(
      Animated.stagger(
        150,
        dots.map((d) =>
          Animated.sequence([
            Animated.timing(d, { toValue: 1, duration: 300, useNativeDriver: true }),
            Animated.timing(d, { toValue: 0.45, duration: 300, useNativeDriver: true }),
          ]),
        ),
      ),
    );
    loop.start();
    return () => loop.stop();
  }, [dots, reduceMotion]);
  return (
    <View style={[styles.row, styles.rowThem]} accessibilityLabel={`${name ?? "NoteFusion"} is typing`}>
      <View style={[styles.bubble, styles.bubbleThem, styles.typingBubble]}>
        {dots.map((d, i) => (
          <Animated.View key={i} style={[styles.typingDot, { opacity: d, transform: [{ translateY: d.interpolate({ inputRange: [0.45, 1], outputRange: [0, -3] }) }] }]} />
        ))}
      </View>
      <Text style={styles.meta}>{name ?? "NoteFusion"} is typing…</Text>
    </View>
  );
}

/**
 * A message's picture at its own shape (at most 240 wide), read with the account's headers, as an `<Image>` cannot be
 * handed a token any other way. A tap opens it full screen.
 */
function ChatPicture({
  message,
  onOpen,
}: {
  message: SupportMessage;
  onOpen: (source: { uri: string; headers: Record<string, string> }) => void;
}) {
  const styles = useThemedStyles(makeStyles);
  const [headers, setHeaders] = useState<Record<string, string> | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    streamHeaders()
      .catch(() => ({} as Record<string, string>))
      .then((h) => { if (live) setHeaders(h); });
    return () => { live = false; };
  }, []);

  const size = message.picture!;
  const width = Math.min(240, size.width);
  const height = Math.min(320, Math.round((width * size.height) / size.width));
  if (failed) return <Text style={styles.meta}>This picture couldn't be loaded.</Text>;
  const source = headers ? { uri: `${baseURL}/api/support/pictures/${encodeURIComponent(message.id)}`, headers } : null;
  return (
    <Touchable onPress={() => source && onOpen(source)} accessibilityLabel={message.fromAdmin ? "A picture from NoteFusion" : "Your picture"}>
      <View style={[styles.picture, { width, height }]}>
        {source ? (
          <Image source={source} style={StyleSheet.absoluteFill} resizeMode="cover" onError={() => setFailed(true)} />
        ) : null}
      </View>
    </Touchable>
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
    listContent: { padding: spacing.lg, gap: spacing.sm },
    emptyContent: { flexGrow: 1, justifyContent: "center", padding: spacing.xl },
    hello: { alignItems: "center", gap: spacing.md },
    helloText: { ...typography.body, color: c.textMuted, textAlign: "center" },
    row: { maxWidth: "84%", gap: 2 },
    rowMe: { alignSelf: "flex-end", alignItems: "flex-end" },
    rowThem: { alignSelf: "flex-start" },
    bubble: { paddingHorizontal: spacing.md, paddingVertical: spacing.sm, borderRadius: radii.lg },
    bubbleMe: { backgroundColor: c.accent, borderBottomRightRadius: 4 },
    bubbleThem: { backgroundColor: c.surfaceAlt, borderBottomLeftRadius: 4 },
    textMe: { ...typography.body, color: "#fff" },
    textThem: { ...typography.body, color: c.text },
    meta: { fontFamily: fonts.regular, fontSize: 12, color: c.textMuted, marginHorizontal: 4 },
    error: { ...typography.caption, color: c.warningText, paddingHorizontal: spacing.lg, paddingBottom: spacing.xs },
    composer: { flexDirection: "row", alignItems: "flex-end", gap: spacing.sm, padding: spacing.md, borderTopWidth: StyleSheet.hairlineWidth, borderTopColor: c.border },
    presence: { flexDirection: "row", alignItems: "center", gap: 6 },
    onlineDot: { width: 8, height: 8, borderRadius: 4, backgroundColor: "#16a34a" },
    link: { textDecorationLine: "underline" },
    linkThem: { color: c.accent },
    seen: { color: c.accent, fontFamily: fonts.semibold },
    typingBubble: { flexDirection: "row", alignItems: "center", gap: 4, minHeight: 36 },
    typingDot: { width: 7, height: 7, borderRadius: 4, backgroundColor: c.textMuted },
    iconButton: { width: 44, height: 44, borderRadius: 22, alignItems: "center", justifyContent: "center" },
    attached: { flexDirection: "row", alignItems: "center", gap: spacing.sm, marginHorizontal: spacing.md, marginBottom: spacing.xs, padding: spacing.xs, borderRadius: radii.md, borderWidth: 1, borderColor: c.border },
    attachedThumb: { width: 48, height: 48, borderRadius: 6, backgroundColor: c.surfaceAlt },
    attachedText: { ...typography.caption, flex: 1, color: c.textMuted },
    picture: { borderRadius: radii.lg, overflow: "hidden", backgroundColor: c.surfaceAlt },
    viewer: { flex: 1, backgroundColor: "rgba(0,0,0,0.92)", alignItems: "center", justifyContent: "center" },
    viewerImage: { width: "100%", height: "100%" },
    input: { flex: 1, minHeight: 44, maxHeight: 140, paddingHorizontal: spacing.md, paddingVertical: 10, borderRadius: radii.md, borderWidth: 1, borderColor: c.border, color: c.text, fontFamily: fonts.regular, fontSize: 16 },
  });
