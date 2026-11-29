import type { Metadata } from "next";

import { WhatsAppView } from "./WhatsAppView";

export const metadata: Metadata = { title: "WhatsApp · NoteFusion Admin" };

export default function WhatsAppPage() {
  return <WhatsAppView />;
}
