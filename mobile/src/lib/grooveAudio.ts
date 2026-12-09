import { useEffect, useState } from "react";
import { File, Paths } from "expo-file-system";
import { libraryApi } from "../api/endpoints";

export type GrooveFileState = "idle" | "loading" | "ready" | "failed";

/**
 * The practice groove's file (`GET /api/library/{id}/groove`, `audio/mpeg`, the owner's only), fetched once it is wanted
 * (the band on and the groove chosen) and written to a cache file of its own, deleted when the sheet closes or the
 * groove changes (`version`: bumped when a new one is made). A failed fetch is tried again the next time it is wanted.
 */
export function useGrooveFile(
  savedId: string | undefined,
  version: string | null,
  want: boolean,
): { uri: string | null; state: GrooveFileState } {
  const [got, setGot] = useState<{ key: string; uri: string } | null>(null);
  const [state, setState] = useState<GrooveFileState>("idle");
  const key = savedId && version ? `${savedId}:${version}` : null;

  useEffect(() => {
    if (!key || !want || got?.key === key) return;
    let live = true;
    let written: File | null = null;
    setState("loading");
    libraryApi
      .groove(savedId!)
      .then((bytes) => {
        if (!live) return;
        written = new File(Paths.cache, `notefusion-groove-${Date.now()}-${Math.round(Math.random() * 1e6)}.mp3`);
        written.write(bytes);
        setGot({ key, uri: written.uri });
        setState("ready");
        written = null;
      })
      .catch(() => {
        if (live) setState("failed");
      });
    return () => {
      live = false;
    };
  }, [key, want, savedId, got?.key]);

  // The cache file goes with the sheet, or when a new groove replaces it.
  useEffect(() => {
    const uri = got?.uri;
    return () => {
      if (!uri) return;
      try {
        const f = new File(uri);
        if (f.exists) f.delete();
      } catch {
        // Already gone.
      }
    };
  }, [got?.uri]);

  return { uri: got?.key === key ? got.uri : null, state: got?.key === key ? "ready" : state };
}
