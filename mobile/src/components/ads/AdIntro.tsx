import React, { useEffect, useRef, useState } from "react";
import { Text } from "react-native";
import { Sheet, SheetActions, SheetMessage, SheetTitle } from "../Sheet";
import { Button } from "../Button";
import { INTRO_SECONDS, introCountdown } from "../../lib/adRules";
import { fonts } from "../../design/theme";
import { useColors } from "../../lib/theme";

/**
 * The intro a rewarded interstitial must have (AdMob's rule): before the ad, a sheet names what it wins, counts down
 * `INTRO_SECONDS`, and lets the person skip it. At zero `onWatch` runs (the ad plays); Skip, a swipe or back runs
 * `onSkip`, and nothing plays. Either way the sheet closes, and it calls one of them once.
 */
export function AdIntro({
  visible,
  title,
  body,
  onWatch,
  onSkip,
}: {
  visible: boolean;
  title: string;
  body: string;
  onWatch: () => void;
  onSkip: () => void;
}) {
  const colors = useColors();
  const [left, setLeft] = useState(INTRO_SECONDS);
  const settled = useRef(false);

  useEffect(() => {
    if (!visible) return;
    settled.current = false;
    setLeft(INTRO_SECONDS);
    const started = Date.now();
    const timer = setInterval(() => {
      const remaining = INTRO_SECONDS - (Date.now() - started) / 1000;
      setLeft(remaining);
      if (remaining <= 0) {
        clearInterval(timer);
        if (!settled.current) {
          settled.current = true;
          onWatch();
        }
      }
    }, 250);
    return () => clearInterval(timer);
    // The countdown restarts only when the intro is shown afresh.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [visible]);

  const skip = () => {
    if (settled.current) return;
    settled.current = true;
    onSkip();
  };

  return (
    <Sheet visible={visible} onClose={skip}>
      <SheetTitle>{title}</SheetTitle>
      <SheetMessage>{body}</SheetMessage>
      <Text
        style={{ fontFamily: fonts.medium, fontSize: 13, lineHeight: 18, color: colors.textMuted, textAlign: "center" }}
        accessibilityLiveRegion="polite"
      >
        {introCountdown(left)}
      </Text>
      <SheetActions>
        <Button label="Skip" variant="secondary" onPress={skip} block />
      </SheetActions>
    </Sheet>
  );
}
