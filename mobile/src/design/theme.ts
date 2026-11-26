/**
 * NoteFusion design tokens — Light mode (the default) and its dark twin.
 *
 * Root canvas is Mist (#F4F7FC); cards sit on pure white with a hairline
 * slate border and a very soft shadow instead of the old glass fill. The
 * signature brand gradient — "The Fusion" — runs from Deep Blue (#1D4ED8) to
 * Bright Blue (#3B82F6) and is used for primary buttons, active states, and
 * energetic accents.
 *
 * Every export name from the original dark theme is preserved (ink, accent,
 * purple, gold, pink, …) so existing screen/component imports keep
 * compiling. Only the values changed. Semantic signals (success / warning /
 * danger / confidence) keep their meaningful hues.
 *
 * ── Runtime theming ────────────────────────────────────────────────────────
 * `colors` is the light palette and stays a plain export: it is the fallback
 * for module-scope constants and the shape every palette must satisfy. Screens
 * do NOT import it directly — they call `useColors()` (see ../lib/theme) and
 * build styles through a factory, because StyleSheet.create captures values at
 * module-evaluation time and could never re-run on a mode change.
 *
 * That last rule was widely broken: roughly forty-five sites across thirteen
 * files retyped the *light* accent as a literal `#2563EB` / `#EFF6FF` /
 * `rgba(37,99,235,…)`, so those controls stayed light-mode blue on a navy
 * canvas and ignored the theme switch entirely. If you find yourself typing a
 * brand hex into a screen, reach for `useColors()` instead.
 */

import { CONFIDENCE } from "../lib/confidence";

// ─── Colours ────────────────────────────────────────────────────────────────

export const colors = {
  // Root & elevated surfaces
  bg: "#F4F7FC", // Mist — root canvas
  bgElevated: "#FFFFFF", // White — modals, sheets

  // Card surfaces
  surface: "#FFFFFF",
  surfaceAlt: "#EEF3FB", // Faint blue tint — nested rows, chips

  // Borders
  border: "#E2E8F0", // Slate hairline
  borderLight: "#EFF3F9",
  /**
   * The edge a control shows at rest — a text field, a secondary button, a switch that is off — so it can be found
   * before it is touched: ≥3:1 on bg, surface and surfaceAlt (WCAG's non-text contrast). `border` (1.2:1) is for
   * hairlines between things, never the only sign that something can be pressed.
   */
  controlEdge: "#7F8CA1", // 3.17 bg · 3.40 surface · 3.06 surfaceAlt

  // ── "The Fusion" brand palette ──────────────────────────────────────────
  /** Brand names kept from the dark theme; values are now blue-family. */
  purple: "#2563EB", // Primary Blue    — gradient start
  purpleDark: "#1D4ED8", // Deep Blue       — pressed / darker shade
  gold: "#3B82F6", // Bright Blue     — gradient end
  pink: "#0EA5E9", // Sky             — logo "Note" half, accents

  // ── Legacy aliases (used by existing screens / components) ──────────────
  /**
   * The two have different jobs, and mixing them up is what breaks contrast:
   *
   *   `ink`    — a *fill* that carries white text (active chips, the mic
   *              circle, the tab-bar mic). Stays dark in both modes so
   *              `onAccent` white holds well past AA on top of it.
   *   `accent` — brand colour *on* a surface: text, icons, hairlines. Lifts in
   *              dark mode, where a fill-weight blue goes muddy on navy.
   */
  ink: "#1D4ED8",
  accent: "#2563EB",
  accentAlt: "#3B82F6",
  accentSoft: "rgba(37, 99, 235, 0.10)",
  /** The soft blue made opaque, for a tab that sits across a card's edge (Upgrade's "Best value"), where a
   *  see-through fill would show the border through it. */
  accentSoftOpaque: "#E3ECFC",
  accentGlow: "rgba(37, 99, 235, 0.22)",
  pinkSoft: "rgba(14, 165, 233, 0.10)",

  // ── Premium (Pro subscribers) ───────────────────────────────────────────
  /** Genuine amber. `gold` above is blue — it kept its name through the light
   *  redesign and only the value changed — so the premium treatment needs its
   *  own tokens rather than the misleading alias. Used for the Pro avatar ring
   *  and plan badge, and nowhere a free account can see.
   *  A yellower gold than the problem amber (`warning` #D97706, `warningText` #B45309), as Night's is: #F59E0B sat 6°
   *  of hue from the alert sign and `premiumDeep` was `warningText` itself, so a crown and a problem differed only in
   *  shape. This is 14° away and 3.15:1 on white (the crown, the Pro initials; #F59E0B was 2.15). */
  premium: "#B58B00",
  /** The crown on its tint (the Pro row's tile, the PRO tags): 4.91:1 there (#B45309 was 4.44). */
  premiumDeep: "#856300",
  /** The words of a gold chip on its tint (Fast lane, the PRO tags; board m-ux-medium P3g): 6.07:1. The crown and
   *  the tint keep `premiumDeep` and `premiumSoft`. */
  premiumText: "#735600",
  premiumSoft: "rgba(181, 139, 0, 0.12)",
  premiumBorder: "rgba(181, 139, 0, 0.35)",

  // ── Play (Practice's warm accent) ───────────────────────────────────────
  /** Practice's Playful track and the streak flame: a warm orange, never the
   *  Pro amber above. `play` is safe as text (4.6:1 and more on every Day
   *  surface); the soft fill and border are for the game card and chips. */
  play: "#C2410C",
  playSoft: "rgba(249, 115, 22, 0.08)",
  playBorder: "rgba(249, 115, 22, 0.35)",

  // ── Typography ──────────────────────────────────────────────────────────
  text: "#0F172A", // Ink Navy   — primary text
  // ≥4.87:1 on every Day surface (canvas, card and the tinted rows); #64748B was 4.43 on the canvas, 4.27 on the tint.
  // The admin console's Day muted grey.
  textMuted: "#5B6B82", // Slate      — secondary / subtitles
  textFaint: "#5B6B82", // Slate — placeholder / tertiary (#94A3B8 was 2.6:1, #64748B 4.27)
  /** Row and chip icons at rest (components/Icon): a step under `text`, so the words lead. Controls use `text`. */
  icon: "#334155",

  // ── Semantic signals ────────────────────────────────────────────────────
  success: "#16A34A",
  warning: "#D97706",
  danger: "#DC2626",
  /** The signals as words (board l-ux-high 01b): the bright hues above read under 3.3:1 as Day text, so a word in a
   *  signal colour takes the deep shade (≥4.68:1 on the canvas). So does an icon: the bright mint and amber are under
   *  3:1 on Day's canvas (2.96, 2.97), the floor for a glyph. Dots, underlines and borders keep the bright hue. */
  warningText: "#B45309",
  successText: "#15803D",
  /** A blue notice's words on its `accentSoft` tint. */
  noticeText: "#1D4ED8",
  /** A blue notice's quieter line on that tint (the Library's folder banner): `textMuted` is 4.42:1 there, this 5.12. */
  noticeMuted: "#526178",
  /** A destructive word (Delete, Discard, Sign out): `danger` is 4.33:1 on the quiet pill, this 5.81:1. */
  dangerText: "#B91C1C",

  /** Destructive washes. These were retyped as literal `rgba(220, 38, 38, …)`
   *  in eight places, which meant dark mode painted a light-mode maroon fill
   *  under a lightened salmon label — the tint and the text came from
   *  different hues. */
  dangerSoft: "rgba(220, 38, 38, 0.12)",
  dangerBorder: "rgba(220, 38, 38, 0.30)",

  /** The wash behind every bottom sheet (components/Sheet): 45 % slate in Day, 62 % in Night,
   *  enough to set the sheet above the screen without blacking out where the user was. */
  scrim: "rgba(15, 23, 42, 0.45)",

  // ── The popup system (components/Button, Sheet, Toast) ──────────────────
  /** The one primary button's fill. Flat, no gradient: blue acts. */
  primary: "#2563EB",
  /** Text buttons, links and the "Last time" chip: the blue that reads on a surface. */
  link: "#1D4ED8",
  /** The bar at the top of a sheet that says it can be swiped down. */
  grabber: "#D5DEEA",
  /** A choice or option row inside a sheet. */
  sheetRow: "#FFFFFF",
  /** The icon tile on a sheet's rows: a step above the row in either mode. */
  sheetTile: "#EEF3FB",
  /** The toast's surface: good news that leaves by itself. */
  toast: "#FFFFFF",
  /**
   * Selected (a chosen chip, the open action, the reading shown): this wash under an `accent` line and `link` words,
   * the tab bar's own selected look (board m-ux-medium P1d). Never a fill under white words, which reads as a button.
   */
  selectedWash: "rgba(37, 99, 235, 0.12)",
  /** Choir's own colour (violet), as gold is Pro's: the choir welcome's tile. */
  choir: "#7C3AED",
  choirSoft: "rgba(124, 58, 237, 0.10)",

  // ── The Christmas season (board d-christmas), only while it is on: tints, never a second accent ──
  /** Pine: the Carols chip and shelf tile, the season card. Darker and bluer than mint, which stays "correct". */
  pine: "#1F6B50",
  pineSoft: "rgba(31, 107, 80, 0.09)",
  pineLine: "rgba(31, 107, 80, 0.22)",
  /** Small seasonal labels and glyphs: candle ivory on Night, pine on Day. Never Pro's gold. */
  candle: "#1F6B50",
  /** The flakes: pale blue-grey on Day, white on Night. */
  snow: "#9DB3D4",

  // ── The Halloween season (board j-halloween), only while it is on: tints and hairlines, never an icon fill or flame ──
  /** Pumpkin: the Spooky songs chip and shelf tile, the Midnight path card. Yellower than Playful's orange. */
  pumpkin: "#B4531C",
  pumpkinSoft: "rgba(180, 83, 28, 0.09)",
  pumpkinLine: "rgba(180, 83, 28, 0.24)",
  /** Small seasonal labels and glyphs: moon cream on Night, pumpkin on Day. Never Pro's gold. */
  moon: "#B4531C",
  /** The bats (drawn in currentColor): slate on Day, pale on Night, so they show on both canvases. */
  bat: "#475569",

  /** Floating chrome (the tab bar, a player dock): semi-opaque, standing in for a blur. */
  glass: "rgba(255, 255, 255, 0.96)",

  // ── Confidence scale (PRD: honest confidence, never hidden) ─────────────
  /**
   * Low is grey, never red: red is the one word that deletes, and a note heard poorly is not a mistake. The Result's
   * accuracy badge already says "Hard to hear" in this grey (`textMuted`, lib/confidence `accuracyLabel`).
   * A six-digit hex, as ConfidenceBadge adds an alpha to it.
   */
  confHigh: "#16A34A",
  confMed: "#D97706",
  confLow: "#5B6B82",

  // ── Foreground on coloured fills ────────────────────────────────────────
  onInk: "#FFFFFF",
  onAccent: "#FFFFFF",
} as const;

/** The contract every palette satisfies. Adding a token to `colors` requires it here. */
export type Palette = { readonly [K in keyof typeof colors]: string };

/**
 * Dark palette: the night design. A near-black canvas with a cool cast, solid
 * surfaces a step above it (solid rather than translucent so a sheet or dialog
 * never shows what is behind it), one blue, and mint / amber / red for the
 * honest confidence signal. Dark is the default mode; Day stays one switch away.
 *
 * `ink` is the fill blue and carries white labels; `accent` is the lifted blue
 * for text and icons on the dark canvas, where the fill weight reads as muddy.
 */
export const darkColors: Palette = {
  bg: "#07090E",
  bgElevated: "#0E121A",

  surface: "#0E121A",
  surfaceAlt: "#151A24",

  border: "#1C212B",
  borderLight: "#12161E",
  controlEdge: "#5F6A80", // 3.66 bg · 3.45 surface · 3.20 surfaceAlt

  purple: "#2F7BFF",
  purpleDark: "#1B5FE0",
  gold: "#5C9BFF",
  pink: "#9CC2FF",

  // Fills under white words are the deeper blue (5.59:1 with white; #2F7BFF was 3.89:1), board l-ux-high 01a.
  ink: "#1B5FE0",
  accent: "#5C9BFF",
  accentAlt: "#9CC2FF",
  accentSoft: "rgba(47, 123, 255, 0.14)",
  accentSoftOpaque: "#13254A",
  accentGlow: "rgba(47, 123, 255, 0.35)",
  pinkSoft: "rgba(156, 194, 255, 0.12)",

  // Pro's gold is its own colour, never the problem amber (`warning` #F5B544): a paler, yellower gold, so a
  // crown and an alert sign differ in colour as well as shape.
  premium: "#F0D27A",
  premiumDeep: "#D9B65A",
  // Night's gold already reads on its tint (7.86:1), so the chip's words keep it.
  premiumText: "#D9B65A",
  premiumSoft: "rgba(240, 210, 122, 0.14)",
  premiumBorder: "rgba(240, 210, 122, 0.40)",

  play: "#FB923C",
  playSoft: "rgba(251, 146, 60, 0.12)",
  playBorder: "rgba(251, 146, 60, 0.40)",

  text: "#F3F6FB",
  textMuted: "#8B95AA",
  textFaint: "#8089A0", // ≥4.98:1 on bg, surface and surfaceAlt (#5A6478 was 3.3:1)
  icon: "#D3DAE6",

  success: "#3DDC97",
  warning: "#F5B544",
  danger: "#FF4D5E",
  // Night's signals already read as words, so the text tokens are the same hues.
  warningText: "#F5B544",
  successText: "#3DDC97",
  noticeText: "#9CC2FF",
  // Night's muted grey already reads on the tint (5.83:1).
  noticeMuted: "#8B95AA",
  dangerText: "#FF4D5E",

  dangerSoft: "rgba(255, 77, 94, 0.12)",
  dangerBorder: "rgba(255, 77, 94, 0.35)",

  scrim: "rgba(3, 5, 9, 0.62)",

  primary: "#1B5FE0",
  link: "#9CC2FF",
  grabber: "rgba(255, 255, 255, 0.12)",
  sheetRow: "rgba(255, 255, 255, 0.035)",
  sheetTile: "rgba(255, 255, 255, 0.07)",
  toast: "#1A202B",
  selectedWash: "rgba(47, 123, 255, 0.20)",
  choir: "#A78BFA",
  choirSoft: "rgba(167, 139, 250, 0.12)",

  pine: "#2E8A66",
  pineSoft: "rgba(46, 138, 102, 0.14)",
  pineLine: "rgba(46, 138, 102, 0.34)",
  candle: "#F3DFB4",
  snow: "#FFFFFF",

  pumpkin: "#F28A3A",
  pumpkinSoft: "rgba(242, 138, 58, 0.14)",
  pumpkinLine: "rgba(242, 138, 58, 0.34)",
  moon: "#EDE6CF",
  bat: "#C9D1E0",

  glass: "rgba(20, 25, 35, 0.94)",

  confHigh: "#3DDC97",
  confMed: "#F5B544",
  confLow: "#8B95AA",

  onInk: "#FFFFFF",
  onAccent: "#FFFFFF",
};

/** The light palette under its role name; `colors` remains the direct export. */
export const lightColors: Palette = colors;

export type ThemeMode = "light" | "dark";

export function paletteFor(mode: ThemeMode): Palette {
  return mode === "dark" ? darkColors : lightColors;
}

// ─── The phone admin (board f-admin) ────────────────────────────────────────
/**
 * The web console's tokens on the phone (web-admin/src/app/globals.css `.dark` and `:root`, lib/chart.ts), so the
 * phone admin reads as the console's phone-sized sibling: the same canvas, card and hairline, one brand blue, mint /
 * amber / red only for status, gold only for Pro. Red is a status pill's tint (Failed, Suspended) and a destructive
 * word, never a button or an icon. It follows the app's own Day/Night switch.
 */
export const adminDark = {
  bg: "#07090E",
  card: "#0E121A",
  card2: "#121722",
  sub: "#151A24",
  line: "#1E2533",
  line2: "#141922",
  text: "#F3F6FB",
  muted: "#8B95AA",
  faint: "#8089A0",
  dim: "#5A6478",
  icon: "#D3DAE6",
  brand: "#5C9BFF",
  brandDeep: "#9CC2FF",
  fill: "#2563EB",
  ok: "#3DDC97",
  okDeep: "#3DDC97",
  warn: "#F5B544",
  warnDeep: "#F5B544",
  bad: "#FF4D5E",
  badDeep: "#FF7A86",
  prem: "#F5B544",
  premDeep: "#F5B544",
  choir: "#A78BFA",
  series: "#4D8DFF",
  sky: "#38BDF8",
  indigo: "#818CF8",
  grey: "#8089A0",
  /** The renewals bar's "renewed after the end" and "lapsed" (web-admin lib/chart.ts). */
  teal: "#14A37F",
  orange: "#E5602F",
  grid: "#161B25",
  tick: "#8089A0",
  seriesFaint: "#5A6478",
  /** The raised segment of a segmented control. */
  segOn: "#222A39",
  /** Tints behind status words: [fill, hairline]. */
  okTint: ["rgba(61,220,151,0.10)", "rgba(61,220,151,0.22)"],
  warnTint: ["rgba(245,181,68,0.10)", "rgba(245,181,68,0.24)"],
  badTint: ["rgba(255,77,94,0.10)", "rgba(255,77,94,0.22)"],
  blueTint: ["rgba(92,155,255,0.10)", "rgba(92,155,255,0.22)"],
  premTint: ["rgba(245,181,68,0.12)", "rgba(245,181,68,0.26)"],
  choirTint: ["rgba(167,139,250,0.12)", "rgba(167,139,250,0.30)"],
  onlineBg: "rgba(61,220,151,0.10)",
  onlineText: "#3DDC97",
  selected: "rgba(92,155,255,0.06)",
  scrim: "rgba(3,5,9,0.62)",
} as const;

export type AdminPalette = { readonly [K in keyof typeof adminDark]: (typeof adminDark)[K] extends readonly string[] ? readonly [string, string] : string };

export const adminLight: AdminPalette = {
  bg: "#F4F7FC",
  card: "#FFFFFF",
  card2: "#F6F9FE",
  sub: "#EEF3FB",
  line: "#E2E8F0",
  line2: "#EFF3F9",
  text: "#0F172A",
  muted: "#5B6B82",
  faint: "#606F86",
  dim: "#94A3B8",
  icon: "#334155",
  brand: "#2563EB",
  brandDeep: "#1D4ED8",
  fill: "#2563EB",
  ok: "#16A34A",
  okDeep: "#166534",
  warn: "#D97706",
  warnDeep: "#92400E",
  bad: "#DC2626",
  badDeep: "#991B1B",
  prem: "#F59E0B",
  premDeep: "#B45309",
  choir: "#7C3AED",
  series: "#2563EB",
  sky: "#0EA5E9",
  indigo: "#6366F1",
  grey: "#94A3B8",
  teal: "#0F8A6B",
  orange: "#EA580C",
  grid: "#EFF3F9",
  tick: "#64748B",
  seriesFaint: "#94A3B8",
  segOn: "#FFFFFF",
  okTint: ["rgba(22,163,74,0.08)", "rgba(22,163,74,0.22)"],
  warnTint: ["rgba(217,119,6,0.08)", "rgba(217,119,6,0.24)"],
  badTint: ["rgba(220,38,38,0.07)", "rgba(220,38,38,0.22)"],
  blueTint: ["rgba(37,99,235,0.08)", "rgba(37,99,235,0.22)"],
  premTint: ["rgba(245,158,11,0.10)", "rgba(245,158,11,0.26)"],
  choirTint: ["rgba(124,58,237,0.08)", "rgba(124,58,237,0.24)"],
  onlineBg: "#ECFDF3",
  onlineText: "#15803D",
  selected: "rgba(37,99,235,0.06)",
  scrim: "rgba(15,23,42,0.45)",
};

export function adminPaletteFor(mode: ThemeMode): AdminPalette {
  return mode === "dark" ? adminDark : adminLight;
}

// ─── Gradients ──────────────────────────────────────────────────────────────

export const gradients = {
  /** "The Fusion" — primary CTA, active states, energetic accents. */
  brand: ["#3A84FF", "#2F7BFF"] as const,

  /** Sky → Blue — logo wordmark, onboarding icons. */
  brandStart: ["#0EA5E9", "#2563EB"] as const,

  /** Dim tinted version of brand — subtle background washes. */
  brandDim: ["rgba(29, 78, 216, 0.10)", "rgba(59, 130, 246, 0.10)"] as const,

  /** Brand at 40 % — the record button while a job is analysing. Half-strength
   *  rather than greyed out, because the button is busy, not disabled. */
  brandMuted: ["rgba(29, 78, 216, 0.4)", "rgba(59, 130, 246, 0.4)"] as const,

  /** Recording-state button — deep blue pulse. */
  record: ["#2563EB", "#1D4ED8"] as const,

  /** Light accent — confidence high, saved state. */
  gold: ["#3B82F6", "#60A5FA"] as const,

  /** Real amber — the Pro avatar ring. Four stops so the ring reads as
   *  brushed metal rather than a flat band. */
  premium: ["#FBBF24", "#F59E0B", "#D97706", "#B45309"] as const,

  /** Soft wash — subtle top→bottom sheen on cards. */
  glass: ["rgba(255, 255, 255, 0.95)", "rgba(238, 243, 251, 0.95)"] as const,

  /** Legacy aliases kept for backward compatibility. */
  pink: ["#0EA5E9", "#2563EB"] as const,
} as const;

// ─── Spacing ────────────────────────────────────────────────────────────────

export const spacing = {
  xs: 4,
  sm: 8,
  md: 12,
  lg: 16,
  xl: 24,
  xxl: 32,
  xxxl: 48,
} as const;

// ─── Border radii ───────────────────────────────────────────────────────────

export const radii = {
  sm: 8,
  md: 14,
  lg: 20,
  xl: 28,
  pill: 999,
} as const;

// ─── Typography ─────────────────────────────────────────────────────────────

/**
 * Geist, loaded in `lib/appReady.ts` via `useFonts`, carries every piece of
 * interface text in both modes; the night design sets its headings tight in the
 * same family rather than switching to a display face. Solfa is set in JetBrains
 * Mono (`typography.mono`, `nightFonts.mono`) so it reads as notation, not UI.
 *
 * These are family names, not weights, and that distinction matters: once a
 * custom `fontFamily` is set, React Native stops honouring `fontWeight` —
 * iOS resolves the exact PostScript face and ignores the weight, while Android
 * looks for a variant that isn't registered and silently falls back. So weight
 * is selected by *picking a family*, and no style in this app should pair the
 * two. Every token below therefore carries `fontFamily` and no `fontWeight`.
 */
export const fonts = {
  regular: "Geist_400Regular",
  medium: "Geist_500Medium",
  semibold: "Geist_600SemiBold",
  bold: "Geist_700Bold",

  /** Display tier: screen titles and headings. Geist set tight, as in the night design. */
  display: "Geist_600SemiBold",
  displayBold: "Geist_700Bold",
} as const;

/**
 * The type scale. `hero`/`display`/`screenTitle` are the large headings, set
 * tight; the rest are the everyday in-app sizes.
 */
export const typography = {
  /** Splash + login wordmark. */
  hero: { fontSize: 40, fontFamily: fonts.displayBold, letterSpacing: -1.4 },
  display: { fontSize: 34, fontFamily: fonts.display, letterSpacing: -1.3 },
  /** Onboarding slide titles, "Welcome back!". */
  screenTitle: {
    fontSize: 30,
    fontFamily: fonts.display,
    letterSpacing: -1.1,
  },
  /** Large in-app headings (a result's word, a big figure); a screen's own name is `pageTitle`. */
  title: { fontSize: 28, fontFamily: fonts.display, letterSpacing: -1 },
  /**
   * The headings' one ladder, largest first: `pageTitle` > `sheetTitle` > `groupTitle`. A screen's name is
   * `pageTitle`, a tab's (components/TabHeader) and a pushed page's (settings/Rows `PageTitle`) alike, so Settings
   * never outranks the tab it came from (it was 30 bold under a 22 tab title). 24, as "Record" must still leave the
   * Record tab's mode pill its room at 360 dp.
   */
  pageTitle: { fontSize: 24, lineHeight: 30, fontFamily: fonts.display, letterSpacing: -0.5 },
  /** A sheet's title (components/Sheet `SheetTitle`): a step under the screen it rises over. */
  sheetTitle: { fontSize: 19, lineHeight: 25, fontFamily: fonts.semibold, letterSpacing: -0.2 },
  /** The small title over a card of rows (settings/Rows `Group`). */
  groupTitle: { fontSize: 13, lineHeight: 18, fontFamily: fonts.semibold },
  heading: { fontSize: 18, fontFamily: fonts.semibold, letterSpacing: -0.2 },
  /**
   * Running text at 16, on a 1.45 line (audit M9: 14.5 with no line height set got the system's ~1.2). Nothing in the
   * app is set under 12: `caption` is the floor.
   */
  body: { fontSize: 16, lineHeight: 23, fontFamily: fonts.regular },
  label: { fontSize: 14, lineHeight: 20, fontFamily: fonts.semibold },
  caption: { fontSize: 12, lineHeight: 17, fontFamily: fonts.medium, letterSpacing: 0.2 },
  /** Solfa syllables and note names — stays monospaced so columns line up. */
  mono: {
    fontSize: 17,
    fontFamily: "JetBrainsMono_600SemiBold",
  },
} as const;

// ─── Shadows / Glows ────────────────────────────────────────────────────────

export const shadow = {
  /** Barely-there navy lift — default card. On a light canvas the shadow
   *  does the separating work that the glass border used to do. */
  card: {
    shadowColor: "#0F172A",
    shadowOffset: { width: 0, height: 2 },
    shadowOpacity: 0.06,
    shadowRadius: 10,
    elevation: 2,
  },

  /** Blue lift — hero buttons, record button. */
  glow: {
    shadowColor: "#2563EB",
    shadowOffset: { width: 0, height: 8 },
    shadowOpacity: 0.28,
    shadowRadius: 20,
    elevation: 8,
  },

  /** Lighter blue lift — save/confirm actions, high-confidence badges. */
  goldGlow: {
    shadowColor: "#3B82F6",
    shadowOffset: { width: 0, height: 6 },
    shadowOpacity: 0.24,
    shadowRadius: 16,
    elevation: 6,
  },

  /** Sky lift — wordmark "Note" half on splash. */
  pinkGlow: {
    shadowColor: "#0EA5E9",
    shadowOffset: { width: 0, height: 6 },
    shadowOpacity: 0.26,
    shadowRadius: 18,
    elevation: 6,
  },

  /** Amber lift — the Pro avatar ring. */
  premiumGlow: {
    shadowColor: "#F59E0B",
    shadowOffset: { width: 0, height: 4 },
    shadowOpacity: 0.35,
    shadowRadius: 12,
    elevation: 6,
  },
} as const;

/** One shadow token. Written out rather than inferred from `shadow`, whose
 *  `as const` would freeze the light values as literal types and leave the
 *  dark twin unable to carry different numbers. */
type ShadowStyle = {
  shadowColor: string;
  shadowOffset: { width: number; height: number };
  shadowOpacity: number;
  shadowRadius: number;
  elevation: number;
};

export type Shadows = Record<keyof typeof shadow, ShadowStyle>;

/**
 * Dark-mode shadows. A near-black drop shadow is invisible on a navy canvas,
 * so the card lift becomes a stronger black (it reads as depth against the
 * lighter surface) and the coloured glows brighten to stay perceptible.
 */
export const darkShadow: Shadows = {
  card: {
    shadowColor: "#000000",
    shadowOffset: { width: 0, height: 2 },
    shadowOpacity: 0.45,
    shadowRadius: 12,
    elevation: 2,
  },
  glow: {
    shadowColor: "#3B82F6",
    shadowOffset: { width: 0, height: 8 },
    shadowOpacity: 0.4,
    shadowRadius: 22,
    elevation: 8,
  },
  goldGlow: {
    shadowColor: "#60A5FA",
    shadowOffset: { width: 0, height: 6 },
    shadowOpacity: 0.34,
    shadowRadius: 18,
    elevation: 6,
  },
  pinkGlow: {
    shadowColor: "#38BDF8",
    shadowOffset: { width: 0, height: 6 },
    shadowOpacity: 0.36,
    shadowRadius: 20,
    elevation: 6,
  },
  premiumGlow: {
    shadowColor: "#FBBF24",
    shadowOffset: { width: 0, height: 4 },
    shadowOpacity: 0.45,
    shadowRadius: 14,
    elevation: 6,
  },
};

export function shadowsFor(mode: ThemeMode): Shadows {
  return mode === "dark" ? darkShadow : shadow;
}

// ─── Motion ─────────────────────────────────────────────────────────────────

/**
 * Press-feedback motion, shared by `components/Touchable.tsx` and anything else
 * that springs under a finger.
 *
 * The house style is snappy and restrained: settle in roughly 120 ms with no
 * perceptible overshoot. In a `withSpring` config that comes from keeping `damping`
 * high relative to `stiffness` — a bouncier feel would mean dropping damping, not
 * lengthening a duration, because springs here are driven by physics rather than a
 * curve and a time.
 */
export const motion = {
  /** The one press spring. Passed straight to Reanimated's `withSpring`. */
  press: { damping: 20, stiffness: 400, mass: 0.4 },

  /** How far a control travels under the finger, by target shape. */
  scale: {
    /** Cards, chips, icon buttons — the default. */
    default: 0.97,
    /** Large circular targets (the tab-bar mic, Home's mic stage). At that
     *  diameter 0.97 is too small a move to read. */
    large: 0.94,
    /** Full-bleed rows. Anything deeper reveals the canvas down both edges. */
    row: 0.99,
  },
} as const;

// ─── Helpers ────────────────────────────────────────────────────────────────

/**
 * Map a 0‥1 confidence value to the traffic-light colour.
 * PRD requirement: surface confidence honestly, never hide low results.
 * Pass the active palette in dark mode — the light hues lose contrast on navy.
 */
export function confidenceColor(conf: number, palette: Palette = colors): string {
  if (conf >= CONFIDENCE.clear) return palette.confHigh;
  if (conf >= CONFIDENCE.hard) return palette.confMed;
  return palette.confLow;
}

/**
 * Human-readable label for a confidence value.
 * PRD requirement: explicit wording so users know when to double-check.
 */
export function confidenceLabel(conf: number): string {
  if (conf >= CONFIDENCE.clear) return "High confidence";
  if (conf >= CONFIDENCE.hard) return "Fair — worth a review";
  return "Low — please double-check";
}

/** The seven letter names, in the order the white keys run. */
export type PitchLetter = "C" | "D" | "E" | "F" | "G" | "A" | "B";

/**
 * One hue per letter name, for the piano's stave and its key labels.
 *
 * A seventh colour wheel of its own, deliberately outside the brand palette: the
 * palette is entirely blue (`purple`, `gold` and `pink` all hold blues since the
 * light redesign kept the names and changed the values), so seven distinguishable
 * hues cannot be drawn from it. Nor should they be — these say "this chip is the
 * key under your finger", which is a different job from an accent or a signal.
 *
 * Not a palette token for the same reason `gradients` is not: `Palette` maps every
 * key to a flat `string`, and this is a record per mode.
 *
 * An accidental takes its *letter's* colour — E♭ is a green E, not a colour of its
 * own — because that is what makes a chip match the key you have to press.
 */
const PITCH_INK: Record<ThemeMode, Record<PitchLetter, string>> = {
  light: {
    C: "#8B5CF6",
    D: "#F97316",
    E: "#16A34A",
    F: "#DB2777",
    G: "#2563EB",
    A: "#E11D48",
    B: "#0D9488",
  },
  // Lifted a step for the navy canvas, exactly as the confidence scale is.
  dark: {
    C: "#A78BFA",
    D: "#FB923C",
    E: "#22C55E",
    F: "#F472B6",
    G: "#3B82F6",
    A: "#FB7185",
    B: "#2DD4BF",
  },
};

export function pitchColor(letter: PitchLetter, mode: ThemeMode = "light"): string {
  return PITCH_INK[mode][letter];
}

// ─── Barrel export ──────────────────────────────────────────────────────────

export const theme = {
  colors,
  gradients,
  spacing,
  radii,
  fonts,
  typography,
  shadow,
} as const;
export type Theme = typeof theme;


// ─── Night (the redesign) ───────────────────────────────────────────────────

/**
 * The night palette from the redesign board: near-black canvas, hairline white
 * borders, translucent "glass" surfaces and one blue. The first-run screens
 * (splash, onboarding, sign-in) use it whatever the light/dark setting, because
 * they are the brand's front door; the in-app screens move onto it as they are
 * rebuilt.
 *
 * Glass is a semi-opaque fill rather than a blur: a real backdrop blur needs a
 * native module, and these screens must ship as an over-the-air update.
 */
export const night = {
  bg: "#07090E",
  bgDeep: "#05070B",
  /** Hairline borders and dividers. */
  line: "rgba(255, 255, 255, 0.07)",
  /** Stronger hairline: secondary buttons, unselected S/A/T/B rings. */
  line2: "rgba(255, 255, 255, 0.12)",
  glass: "rgba(24, 29, 40, 0.72)",
  surface: "rgba(255, 255, 255, 0.035)",
  /** Fields, icon buttons, secondary buttons. */
  surface2: "rgba(255, 255, 255, 0.06)",

  text: "#F3F6FB",
  muted: "#8B95AA",
  /** The faintest grey: art and shapes only. As words it is 3.35:1, so tertiary words take `faint`. */
  dim: "#5A6478",
  /** Tertiary words (legal lines, hints, the resend countdown, "or", placeholders): 5.69:1, as the in-app `textFaint`. */
  faint: "#8089A0",

  blue: "#2F7BFF",
  /** The fill under white words (5.59:1 with white; `blue` is 3.89:1): `blue` stays the glow, ring and stroke. */
  blueDeep: "#1B5FE0",
  blueGlow: "rgba(47, 123, 255, 0.45)",
  /** The focus ring around an active field or code box. */
  blueRing: "rgba(47, 123, 255, 0.70)",
  blueSoft: "rgba(47, 123, 255, 0.14)",
  /** Links and highlights on the dark canvas, where the fill blue is too heavy. */
  ice: "#9CC2FF",
  mint: "#3DDC97",
  mintSoft: "rgba(61, 220, 151, 0.07)",
  mintBorder: "rgba(61, 220, 151, 0.25)",
  amber: "#F5B544",
  red: "#FF4D5E",
  redSoft: "rgba(255, 77, 94, 0.10)",

  /** Text on the white primary button. */
  onWhite: "#0A0D14",
  /** The native splash field in app.json; the animated splash starts from it. */
  nativeSplash: "#1D6FF2",
} as const;

/** The night canvas's colours, by name: `night` itself, or its Day counterpart `nightLight`. */
export type NightPalette = { readonly [K in keyof typeof night]: string };

/**
 * The night design in Day (the first-run screens' light look, Nov 2026): the same names as `night`, so a screen that
 * reads its colours from `useNight()` is drawn in either. Pale canvas, navy words, the deep blue for fills and links;
 * every pair meets the same contrast as its Night twin (words ≥ 4.5:1 on `bg`, `faint` ≥ 4.5:1, strokes ≥ 3:1).
 */
export const nightLight: NightPalette = {
  bg: "#F4F7FC",
  bgDeep: "#EEF2F8",
  line: "#E2E8F0",
  line2: "#CBD5E1",
  glass: "rgba(255, 255, 255, 0.86)",
  surface: "#FFFFFF",
  surface2: "#FFFFFF",

  text: "#0F172A",
  muted: "#475569",
  dim: "#94A3B8",
  faint: "#556274",

  blue: "#2F7BFF",
  blueDeep: "#1D4ED8",
  blueGlow: "rgba(47, 123, 255, 0.28)",
  blueRing: "rgba(29, 78, 216, 0.60)",
  blueSoft: "rgba(29, 78, 216, 0.10)",
  ice: "#1D4ED8",
  mint: "#047857",
  mintSoft: "rgba(4, 120, 87, 0.07)",
  mintBorder: "rgba(4, 120, 87, 0.28)",
  amber: "#B45309",
  red: "#DC2626",
  redSoft: "rgba(220, 38, 38, 0.08)",

  onWhite: "#0A0D14",
  nativeSplash: "#1D6FF2",
};

/**
 * Night type. Geist carries the interface, JetBrains Mono the solfa (its "r"
 * and "l" stay unmistakable at small sizes, which Geist Mono's do not), and
 * Nunito Black is the wordmark only. As with `fonts`, weight is chosen by
 * family name and never by `fontWeight`.
 */
export const nightFonts = {
  regular: "Geist_400Regular",
  medium: "Geist_500Medium",
  semibold: "Geist_600SemiBold",
  bold: "Geist_700Bold",
  mono: "JetBrainsMono_500Medium",
  monoBold: "JetBrainsMono_600SemiBold",
  wordmark: "Nunito_900Black",
} as const;
