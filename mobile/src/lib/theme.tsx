/**
 * Theme runtime — owns the light/dark choice and hands screens the active palette.
 *
 * Why a provider rather than swapping the exported `colors` object: RN's
 * StyleSheet.create runs once at module evaluation and freezes the values it
 * read, so a mutated palette would never reach an already-imported stylesheet.
 * Screens therefore build styles through `useThemedStyles(factory)`, which
 * re-runs the factory when the mode changes.
 *
 * The preference lives in AsyncStorage, not SecureStore: it is a display setting,
 * not a credential, and it has to be readable on the very first frame — which is
 * why AppRoot waits for `loading` before rendering rather than flashing light
 * and then correcting itself.
 *
 * The preference is Night, Day or "system" (the phone's own light/dark setting, read live
 * with `useColorScheme`); `mode` is always the one it resolves to, so every screen that
 * reads it is unchanged. Nothing stored means Night, as before, except on a fresh install (onboarding not yet
 * seen), which follows the phone ("system"), so the first run matches its light/dark setting.
 */

import React, {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
} from "react";
import { StyleSheet, useColorScheme } from "react-native";
import AsyncStorage from "@react-native-async-storage/async-storage";
import { onboarding } from "./onboarding";
import {
  adminPaletteFor,
  paletteFor,
  shadowsFor,
  type AdminPalette,
  type Palette,
  type Shadows,
  type ThemeMode,
} from "../design/theme";

const STORAGE_KEY = "nf.themeMode";

/** What the person chose: Night, Day, or whatever the phone is set to. */
export type ThemePreference = ThemeMode | "system";

interface ThemeState {
  /** The look on screen now: the preference, with "system" resolved. */
  mode: ThemeMode;
  /** What was chosen in Settings (Theme: System | Night | Day). */
  preference: ThemePreference;
  palette: Palette;
  shadows: Shadows;
  /** True until the stored preference has been read; AppRoot holds the splash for it. */
  loading: boolean;
  setPreference: (preference: ThemePreference) => void;
  setMode: (mode: ThemeMode) => void;
  toggle: () => void;
}

const ThemeContext = createContext<ThemeState | undefined>(undefined);

export function ThemeProvider({ children }: { children: React.ReactNode }) {
  // Night is the default look; a stored "light" (Day) or "system" choice still wins below.
  const [preference, setPreferenceState] = useState<ThemePreference>("dark");
  const [loading, setLoading] = useState(true);
  // The phone's setting, live: a phone that turns dark at sunset takes the app with it. One that says
  // nothing ("unspecified", null) gets Night, the default.
  const system = useColorScheme();
  const mode: ThemeMode = preference === "system" ? (system === "light" ? "light" : "dark") : preference;

  useEffect(() => {
    let cancelled = false;
    AsyncStorage.getItem(STORAGE_KEY)
      .then(async (stored) => {
        if (cancelled) return;
        if (stored === "light" || stored === "dark" || stored === "system") {
          setPreferenceState(stored);
          return;
        }
        // Nothing chosen: a fresh install (onboarding not yet seen) follows the phone, and that is written, so the
        // look the person met on their first run is the one they keep after onboarding (and the splash reads it);
        // anyone who has been through onboarding with nothing stored keeps Night, the default.
        if (!(await onboarding.seen()) && !cancelled) {
          setPreferenceState("system");
          AsyncStorage.setItem(STORAGE_KEY, "system").catch(() => undefined);
        }
      })
      .catch(() => undefined) // an unreadable preference just means the default
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const setPreference = useCallback((next: ThemePreference) => {
    // Applied immediately; the write is best-effort so a storage failure costs
    // the user the preference next launch, not the tap they just made.
    setPreferenceState(next);
    AsyncStorage.setItem(STORAGE_KEY, next).catch(() => undefined);
  }, []);

  const value = useMemo<ThemeState>(
    () => ({
      mode,
      preference,
      palette: paletteFor(mode),
      shadows: shadowsFor(mode),
      loading,
      setPreference,
      setMode: setPreference,
      // A flip is a choice of its own: away from "system" to the other look.
      toggle: () => setPreference(mode === "dark" ? "light" : "dark"),
    }),
    [mode, preference, loading, setPreference],
  );

  return (
    <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>
  );
}

/**
 * Paints its children in one mode whatever the user chose. For the first-run screens (welcome,
 * sign-in, onboarding), which are drawn on the night canvas in either mode, so the shared
 * components on them (`Button`) take the night palette too.
 */
export function ThemeOverride({ mode, children }: { mode: ThemeMode; children: React.ReactNode }) {
  const outer = useTheme();
  const value = useMemo<ThemeState>(
    () => ({ ...outer, mode, palette: paletteFor(mode), shadows: shadowsFor(mode) }),
    [outer, mode],
  );
  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>;
}

export function useTheme(): ThemeState {
  const ctx = useContext(ThemeContext);
  if (!ctx) throw new Error("useTheme must be used inside ThemeProvider");
  return ctx;
}

/** The active palette. The common case — most components need nothing else. */
export function useColors(): Palette {
  return useTheme().palette;
}

/**
 * Builds a stylesheet from the active palette, rebuilding only when the mode
 * flips. Call with a module-scope factory so the reference is stable:
 *
 *   const makeStyles = (c: Palette) => StyleSheet.create({ … });
 *   const styles = useThemedStyles(makeStyles);
 */
export function useThemedStyles<T extends StyleSheet.NamedStyles<T>>(
  factory: (palette: Palette, shadows: Shadows) => T,
): T {
  const { palette, shadows } = useTheme();
  return useMemo(() => factory(palette, shadows), [factory, palette, shadows]);
}

/** The phone admin's palette: the web console's tokens (`design/theme` `adminDark`/`adminLight`) in the active mode. */
export function useAdminColors(): AdminPalette {
  return adminPaletteFor(useTheme().mode);
}

/** `useThemedStyles` for the phone admin: the factory gets the console's palette. */
export function useAdminStyles<T extends StyleSheet.NamedStyles<T>>(factory: (palette: AdminPalette) => T): T {
  const { mode } = useTheme();
  return useMemo(() => factory(adminPaletteFor(mode)), [factory, mode]);
}
