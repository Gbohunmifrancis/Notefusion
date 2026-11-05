/**
 * Where a song link can come from: the four services as their own marks, so someone
 * holding a Spotify link sees at a glance that it will do. YouTube Music has no provider
 * of its own — its links are youtube.com links (`lib/songLink`) — but people know it as a
 * separate app, so it gets its own mark.
 *
 * A picture, not four things to pick (board n-ux-low Q5d): a plain line of small marks, each with its name beside it,
 * no card and no border. At 42 px over their names they read as app icons to tap, which they never were; small and
 * inline they read as the list they are. One text for a screen reader, never a button.
 */

import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { AppleMusicLogo, SpotifyLogo, YouTubeLogo, YouTubeMusicLogo } from "../SourceLogos";
import { Icon } from "../Icon";
import { fonts, spacing, type Palette } from "../../design/theme";
import { useThemedStyles } from "../../lib/theme";
import type { SongProvider } from "../../lib/songLink";

const SOURCES = [
  { name: "YouTube", Logo: YouTubeLogo },
  { name: "YouTube Music", Logo: YouTubeMusicLogo },
  { name: "Spotify", Logo: SpotifyLogo },
  { name: "Apple Music", Logo: AppleMusicLogo },
] as const;

/** The mark of the service a link points at. */
export function ProviderMark({ provider, size }: { provider: SongProvider; size: number }) {
  if (provider === "spotify") return <SpotifyLogo size={size} />;
  if (provider === "apple_music") return <AppleMusicLogo size={size} />;
  // Instagram and TikTok: no mark of theirs here, the plain link sign.
  if (provider === "instagram" || provider === "tiktok") return <Icon name="link" size={Math.round(size * 0.7)} />;
  return <YouTubeLogo size={size} />;
}

export function SourceTiles() {
  const styles = useThemedStyles(makeStyles);
  return (
    <View
      style={styles.row}
      accessible
      accessibilityRole="text"
      accessibilityLabel="Works with YouTube, YouTube Music, Spotify and Apple Music"
    >
      {SOURCES.map(({ name, Logo }) => (
        <View key={name} style={styles.source}>
          <Logo size={20} />
          <Text style={styles.name}>{name}</Text>
        </View>
      ))}
    </View>
  );
}

const makeStyles = (c: Palette) =>
  StyleSheet.create({
    // Wraps on a narrow phone or a large text setting, a service never split from its mark.
    row: { flexDirection: "row", flexWrap: "wrap", columnGap: spacing.md, rowGap: spacing.xs, marginTop: spacing.sm },
    source: { flexDirection: "row", alignItems: "center", gap: 6 },
    name: { fontFamily: fonts.regular, fontSize: 14, lineHeight: 20, color: c.textMuted },
  });
