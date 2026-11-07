import type { Metadata } from "next";

import { StudioView } from "./StudioView";

export const metadata: Metadata = { title: "Publishing studio · NoteFusion Admin" };

export default function StudioPage() {
  return <StudioView />;
}
