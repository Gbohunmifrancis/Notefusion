import type { Metadata } from "next";

import { AdvisorView } from "./AdvisorView";

export const metadata: Metadata = { title: "Advisor · NoteFusion Admin" };

export default function AdvisorPage() {
  return <AdvisorView />;
}
