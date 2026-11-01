import type { Metadata } from "next";

import { SocialView } from "./SocialView";

export const metadata: Metadata = { title: "Social · NoteFusion Admin" };

export default function SocialPage() {
  return <SocialView />;
}
