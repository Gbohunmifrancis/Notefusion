import type { Metadata } from "next";

import { SeoView } from "./SeoView";

export const metadata: Metadata = { title: "Search & AI · NoteFusion Admin" };

export default function SeoPage() {
  return <SeoView />;
}
