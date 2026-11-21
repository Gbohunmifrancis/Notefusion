/**
 * The small round chat button at the bottom right of Home, and only Home: the record button owns the middle of the tab
 * bar and Hymns' right edge is its letter rail, so one quiet way in is enough (Profile and Help also say "Chat with
 * us"). A dot shows when support has answered and this phone has not shown it yet (`lib/supportSeen`); the thread is
 * read at most every two minutes for that, and only on a phone that has had the chat open with a message in it (as
 * the website asks only once its browser has written): reading the thread marks it read on the server, so asking for
 * everyone marked answers read for people who had never opened the chat, and cost every Home visit a request.
 */
import { useStripBannerRoom } from "../lib/stripBannerRoom";
import React, { useCallback, useState } from "react";
import { StyleSheet, View, useWindowDimensions } from "react-native";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { useFocusEffect, useNavigation } from "@react-navigation/native";
import type { NativeStackNavigationProp } from "@react-navigation/native-stack";

import { supportApi } from "../api/endpoints";
import { spacing, type Palette } from "../design/theme";
import { hasUnreadAnswer, supportSeenAt } from "../lib/supportSeen";
import { tabBarTop } from "../lib/tabBarLayout";
import { useColors, useThemedStyles } from "../lib/theme";
import type { RootStackParams } from "../navigation/types";
import { Icon } from "./Icon";
import { Touchable } from "./Touchable";

const SIZE = 48;
const RECHECK_MS = 2 * 60_000;
let lastCheck = { at: 0, unread: false };

export function SupportBubble() {
  const colors = useColors();
  const styles = useThemedStyles(makeStyles);
  const navigation = useNavigation<NativeStackNavigationProp<RootStackParams>>();
  const [unread, setUnread] = useState(lastCheck.unread);
  // The tab bar floats over Home's content, so the bubble stands above the bar's top, not the screen's edge.
  const { fontScale } = useWindowDimensions();
  const insets = useSafeAreaInsets();
  const bottom = tabBarTop(fontScale, insets.bottom) + spacing.md + useStripBannerRoom();

  useFocusEffect(
    useCallback(() => {
      let live = true;
      if (Date.now() - lastCheck.at < RECHECK_MS) {
        setUnread(lastCheck.unread);
        return;
      }
      void (async () => {
        try {
          const seenAt = await supportSeenAt();
          // Never chatted from this phone: nothing to ask after.
          const thread = seenAt ? await supportApi.thread() : null;
          lastCheck = { at: Date.now(), unread: thread ? hasUnreadAnswer(thread.messages, seenAt) : false };
          if (live) setUnread(lastCheck.unread);
        } catch {
          // No dot this time.
        }
      })();
      return () => {
        live = false;
      };
    }, []),
  );

  return (
    <View style={[styles.anchor, { bottom }]} pointerEvents="box-none">
      <Touchable
        onPress={() => {
          lastCheck = { at: Date.now(), unread: false };
          setUnread(false);
          navigation.navigate("SupportChat");
        }}
        radius={SIZE / 2}
        accessibilityLabel={unread ? "Chat with us: support has answered" : "Chat with us"}
        style={styles.button}
      >
        <Icon name="chat" size={22} color={colors.accent} />
        {unread ? <View style={styles.dot} /> : null}
      </Touchable>
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    anchor: { position: "absolute", right: spacing.lg },
    button: {
      width: SIZE,
      height: SIZE,
      borderRadius: SIZE / 2,
      alignItems: "center",
      justifyContent: "center",
      // A neutral surface with a blue mark: a filled blue circle read as a second hero beside Home's record button.
      backgroundColor: c.surfaceAlt,
      borderWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
      shadowColor: "#000",
      shadowOpacity: 0.25,
      shadowRadius: 8,
      shadowOffset: { width: 0, height: 4 },
      elevation: 6,
    },
    dot: {
      position: "absolute",
      top: 4,
      right: 4,
      width: 12,
      height: 12,
      borderRadius: 6,
      backgroundColor: c.warning,
      borderWidth: 2,
      borderColor: c.bg,
    },
  });
