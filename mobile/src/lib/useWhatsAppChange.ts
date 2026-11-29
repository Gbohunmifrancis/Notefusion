import { useCallback, useEffect, useRef } from "react";
import { AppState, Linking } from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { meApi } from "../api/endpoints";
import { logAppEvent } from "./appEvents";
import { isDialogShowing, showDialog } from "./dialog";
import { waChangeDue, waChangeMessage, waChatLink, waSeenKey } from "./whatsAppChange";

/**
 * The account whose WhatsApp link was read in this stay in the front: one read a foreground (going to the background
 * lets the next return read again), however often Home is focused in between.
 */
let readFor: string | null = null;

/**
 * Home tells a change to the account's WhatsApp link once on this phone ("WhatsApp connected", "WhatsApp changed",
 * "WhatsApp disconnected"), wherever it was made: GET /api/whatsapp/me's `lastChange`, newer than `nf.waSeen.<userId>`
 * (`lib/whatsAppChange`). Read when Home is in front, at most once a foreground; never over another sheet (it waits for
 * the next look then).
 */
export function useWhatsAppChange(userId: string | undefined, focused: boolean): void {
  const focusedRef = useRef(focused);
  focusedRef.current = focused;

  const look = useCallback(async () => {
    if (!userId || readFor === userId) return;
    readFor = userId;
    let state;
    try {
      state = await meApi.whatsApp();
    } catch {
      readFor = null; // tried again on the next look
      return;
    }
    const change = state.lastChange;
    const key = waSeenKey(userId);
    const seen = await AsyncStorage.getItem(key).catch(() => null);
    if (!change || !waChangeDue(change, seen, Date.now())) return;
    if (isDialogShowing()) {
      readFor = null;
      return;
    }
    await AsyncStorage.setItem(key, change.atUtc).catch(() => undefined);
    logAppEvent("whatsapp_notice", { kind: change.kind });
    const m = waChangeMessage(change);
    const chat = waChatLink(state.chatUrl);
    showDialog({
      kind: "info",
      title: m.title,
      message: m.text,
      icon: change.kind === "disconnected" ? undefined : "done",
      actions:
        m.open && chat
          ? [
              { label: "Done", style: "cancel" },
              { label: "Open WhatsApp", onPress: () => void Linking.openURL(chat).catch(() => undefined) },
            ]
          : [{ label: "Done", style: "cancel" }],
    });
  }, [userId]);

  useEffect(() => {
    if (focused) void look();
  }, [focused, look]);

  useEffect(() => {
    const sub = AppState.addEventListener("change", (next) => {
      if (next === "background") readFor = null;
      else if (next === "active" && focusedRef.current) void look();
    });
    return () => sub.remove();
  }, [look]);
}
