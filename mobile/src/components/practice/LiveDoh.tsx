/**
 * LiveDoh — Doh, alive, as Practice's Playful buddy (beside START on the path, or in the drill card): plays
 * lib/dohMoves (the web's assets/doh-moves.js, same tests) on his own pictures and the effect pieces around him. The
 * web app's assets/doh-live.js does the same.
 *
 * His mood is the buddy's (lib/practiceTrack mascotMood, or "thinking" while a take is marked), and only a change of it
 * moves him: hello, singing along, thinking with a thought bubble, celebrating with confetti, a nudge to listen again,
 * a worried flinch, Zzz. A tap squishes him with a light tick and he sings his note ("doh", with the app's sound on);
 * three quick taps and he sings d m s d'. Never needed: everything he says is in the label, and a tap is a treat.
 *
 * Frames run on the JS thread at about 30 a second (as lib/svgCanvas does), only while the Practice tab is in front and
 * the app is open, and only while something happens: the idle breath and blinks stop 30 s after the last move or tap.
 * With Reduce Motion only his pose changes. JS only (react-native-svg pictures already in the app): ships over the air.
 */

import React, { memo, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { AppState, Pressable, StyleSheet, View } from "react-native";
import { useIsFocused } from "@react-navigation/native";
import { useReducedMotion } from "react-native-reanimated";

import type { NoteEvent } from "../../api/types";
import * as D from "../../lib/dohMoves";
import * as haptics from "../../lib/haptics";
import type { Costume } from "../../lib/season";
import { playTune } from "../../lib/seasonChime";
import { CostumedArt } from "../season/Costume";
import { Art } from "./Art";
import type { ArtName } from "./art/svgs";

/** Each effect piece's width on his 200 box, before its own scale. */
const BASE: Record<string, number> = { "fx-bubble": 72, "fx-heart": 30, "fx-z": 30, "fx-note": 26, "confetti-sparkle": 26 };
const FRAME_MS = 33;

interface Props {
  /** The buddy's mood: wave, handoff, sing, cheer, encourage, sleepy, worried, or thinking. */
  mood: string;
  /** What he says, read out (never printed). */
  line: string;
  size: number;
  costume: Costume | null;
  /** His doh (a MIDI note), for the note he sings when tapped. */
  dohMidi?: number;
  /**
   * False where he cannot be touched (beside START on the path, drawn outside its row's bounds and under
   * pointerEvents none): he is a picture with his line then, and no screen reader is told to tap him (audit L58).
   */
  tappable?: boolean;
}

/** A tap's tune as notes on the piano: a quarter-second each (one beat at 240 BPM). */
function tune(semitones: readonly number[], doh: number): NoteEvent[] {
  return semitones.map((st, i) => ({
    pitchMidi: doh + st, startBeat: i, durBeats: 1, degree: 0, solfa: "", octaveMark: "", conf: 1,
  }));
}

/** One effect piece, its picture made once (only its place changes from frame to frame). */
const FxPiece = memo(function FxPiece({ art, width }: { art: string; width: number }) {
  return <Art name={art as ArtName} width={width} />;
});

export function LiveDoh({ mood, line, size, costume, dohMidi = 72, tappable = true }: Props) {
  const reduce = useReducedMotion();
  const focused = useIsFocused();
  const [awake, setAwake] = useState(AppState.currentState === "active");
  const k = size / 200;

  const st = useRef({
    mood: "", move: D.moveForMood(mood).move as D.MoveName, restPose: D.moveForMood(mood).pose, pose: D.moveForMood(mood).pose,
    start: Date.now() / 1000, born: Date.now() / 1000, active: Date.now() / 1000, poke: null as number | null,
    taps: [] as number[], back: null as ReturnType<typeof setTimeout> | null, seed: Math.floor(Math.random() * 1000),
  });
  const [frame, setFrame] = useState<{ f: D.Frame; fx: D.Piece[] }>(() => ({
    f: { sx: 1, sy: 1, rot: 0, ty: 0, pose: st.current.pose, blink: false }, fx: [],
  }));
  const [tick, setTick] = useState(0);
  const wake = useCallback(() => setTick((n) => n + 1), []);

  useEffect(() => {
    const sub = AppState.addEventListener("change", (s) => setAwake(s === "active"));
    return () => sub.remove();
  }, []);

  // A change of mood is a move (each render hands in the same mood again: nothing happens then).
  useEffect(() => {
    const s = st.current;
    if (mood === s.mood) return;
    s.mood = mood;
    const x = D.moveForMood(mood);
    if (s.back) clearTimeout(s.back);
    s.move = x.move; s.restPose = x.pose; s.start = Date.now() / 1000; s.active = s.start;
    wake();
  }, [mood, wake]);

  // The frames: about 30 a second while something happens and he is in sight.
  useEffect(() => {
    if (!focused || !awake) return;
    let timer: ReturnType<typeof setTimeout> | null = null;
    const draw = () => {
      const s = st.current, t = Date.now() / 1000;
      let age = t - s.start;
      if (D.finished(s.move, age)) { s.move = "idle"; s.start = t; s.pose = s.restPose; age = 0; }
      const resting = t - s.active > D.IDLE_FOR;
      const pokeAge = s.poke == null ? null : t - s.poke;
      const still = reduce || resting;
      const f = D.sample(still ? "idle" : s.move, still ? 0 : age,
        { pose: s.pose, poke: reduce ? null : pokeAge, since: still ? null : t - s.born, seed: s.seed });
      if (still) f.pose = D.MOVES[s.move].pose ?? s.pose;
      if (f.pose !== s.pose && !D.finished(s.move, age)) s.pose = f.pose;
      setFrame({ f, fx: still ? [] : D.effects(s.move, age) });
      const moving = !reduce && (!resting || (pokeAge != null && pokeAge < D.POKE.dur));
      if (moving) timer = setTimeout(draw, FRAME_MS);
    };
    draw();
    return () => { if (timer) clearTimeout(timer); };
  }, [focused, awake, reduce, tick]);

  useEffect(() => () => { if (st.current.back) clearTimeout(st.current.back); }, []);

  function press() {
    const s = st.current, ms = Date.now(), reaction = D.tapReaction(s.taps, ms);
    s.taps = s.taps.filter((x) => ms - x <= D.SING_WITHIN_MS).concat(ms);
    s.poke = ms / 1000; s.active = s.poke;
    haptics.play("light");
    if (reaction === "sing") {
      s.taps = [];
      const before = { move: D.moveForMood(s.mood).move, pose: s.restPose };
      s.move = "sing"; s.start = s.poke;
      void playTune(tune(D.SING_TUNE, dohMidi), 240);
      if (s.back) clearTimeout(s.back);
      s.back = setTimeout(() => {
        // Back to his mood's rest: a loop picks up again; a one-shot is not played twice.
        const loops = D.MOVES[before.move].loopFrom != null;
        s.move = loops ? before.move : "idle"; s.restPose = before.pose; s.start = Date.now() / 1000; s.active = s.start;
        if (!loops) s.pose = before.pose;
        wake();
      }, D.SING_FOR * 1000);
    } else {
      void playTune(tune(D.CHIRP, dohMidi), 240);
    }
    wake();
  }

  const { f, fx } = frame;
  const pose = (f.blink ? `doh-${f.pose}-blink` : `doh-${f.pose}`) as ArtName;
  const pieces = useMemo(() => fx.map((p, i) => ({ ...p, key: `${p.art}-${i}`, w: (BASE[p.art] ?? 22) * k })), [fx, k]);

  return (
    <Pressable
      onPress={press}
      disabled={!tappable}
      accessibilityRole={tappable ? "button" : "image"}
      accessibilityLabel={`Doh, your practice buddy, says: ${line}`}
      accessibilityHint={tappable ? "Tap him to hear him sing." : undefined}
      style={{ width: size, height: size }}
    >
      <View
        style={[
          styles.feet,
          { width: size, height: size },
          reduce ? null : { transform: [{ translateY: f.ty * k }, { rotate: `${f.rot}deg` }, { scaleX: f.sx }, { scaleY: f.sy }] },
        ]}
      >
        <CostumedArt name={pose} width={size} costume={costume} />
      </View>
      {pieces.map((p) => (
        <View
          key={p.key}
          pointerEvents="none"
          style={[
            styles.piece,
            {
              width: p.w,
              opacity: Math.max(0, Math.min(1, p.o)),
              transform: [{ translateX: p.x * k - p.w / 2 }, { translateY: p.y * k - p.w / 2 }, { rotate: `${p.r}deg` }, { scale: Math.max(0, p.s) }],
            },
          ]}
        >
          <FxPiece art={p.art} width={p.w} />
        </View>
      ))}
    </Pressable>
  );
}

const styles = StyleSheet.create({
  /** Every move turns and squashes about his feet (y ≈ 188 of the 200 box). */
  feet: { transformOrigin: "50% 94%" },
  piece: { position: "absolute", left: 0, top: 0 },
});
