import type { Metadata } from "next";

import { NotesView } from "./NotesView";

export const metadata: Metadata = { title: "Notes · NoteFusion Admin" };

export default function NotesPage() {
  return <NotesView />;
}
