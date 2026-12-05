import type { Metadata } from "next";
import { Suspense } from "react";

import { ChoirLeadsView } from "./ChoirLeadsView";

export const metadata: Metadata = { title: "Choir leads · NoteFusion Admin" };

export default function ChoirLeadsPage() {
  return (
    <Suspense>
      <ChoirLeadsView />
    </Suspense>
  );
}
