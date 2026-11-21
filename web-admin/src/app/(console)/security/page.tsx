import type { Metadata } from "next";

import { SecurityView } from "./SecurityView";

export const metadata: Metadata = { title: "Security · NoteFusion Admin" };

export default function SecurityPage() {
  return <SecurityView />;
}
