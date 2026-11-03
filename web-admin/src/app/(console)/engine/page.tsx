import type { Metadata } from "next";

import { EngineView } from "./EngineView";

export const metadata: Metadata = { title: "Engine feedback · NoteFusion Admin" };

export default function EnginePage() {
  return <EngineView />;
}
