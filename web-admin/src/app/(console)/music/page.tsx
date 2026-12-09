import type { Metadata } from "next";

import { MusicView } from "./MusicView";

export const metadata: Metadata = { title: "Music · NoteFusion Admin" };

export default function MusicPage() {
  return <MusicView />;
}
