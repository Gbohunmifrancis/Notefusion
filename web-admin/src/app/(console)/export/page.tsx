import type { Metadata } from "next";

import { ExportView } from "./ExportView";

export const metadata: Metadata = { title: "Export for AI · NoteFusion Admin" };

export default function ExportPage() {
  return <ExportView />;
}
