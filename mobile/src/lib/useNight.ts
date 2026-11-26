import { useTheme } from "./theme";
import { night, nightLight, type NightPalette } from "../design/theme";

/**
 * The first-run screens' colours (splash, onboarding, Welcome, sign in, sign up, the email code, forgot password, and
 * the night components they are built from): `night` while the app is in Night, `nightLight` in Day. The same names
 * either way, so a screen draws itself from the one it is given. `dark` says which, for the status bar and the art.
 */
export function useNight(): { c: NightPalette; dark: boolean } {
  const { mode } = useTheme();
  const dark = mode !== "light";
  return { c: dark ? night : nightLight, dark };
}
