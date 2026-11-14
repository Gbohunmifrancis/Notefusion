import { useEffect } from "react";
import * as Listen from "../../modules/notefusion-listen";
import { adMayShow } from "./adRules";

/**
 * Every microphone recorder the app has mounted (expo-audio's, from `useAudioRecorder`): each screen that records says
 * so with `useRecorderWatched`, and `micRecording` asks them, and Find the key's listener, whether one records now. Read
 * from the recorders themselves, never a count kept beside them, so a stop on any path is seen. Rewarded ads ask it
 * before they load and again before they show (`lib/ads`): never an ad while a take is being recorded.
 */
const recorders = new Set<{ readonly isRecording: boolean }>();

export function useRecorderWatched(recorder: { readonly isRecording: boolean }): void {
  useEffect(() => {
    recorders.add(recorder);
    return () => {
      recorders.delete(recorder);
    };
  }, [recorder]);
}

/** Whether any microphone in the app is recording now. */
export function micRecording(): boolean {
  let keyListening = false;
  try {
    keyListening = Listen.isRunning();
  } catch {
    keyListening = false;
  }
  return !adMayShow(recorders, keyListening);
}
