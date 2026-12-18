import { test } from "node:test";
import assert from "node:assert/strict";
import { hintsHeader } from "./clientDevice.ts";

test("the real brand, not Chromium or the GREASE one", () => {
  assert.equal(
    hintsHeader({
      fullVersionList: [{ brand: "Not A(Brand", version: "99.0.0.0" }, { brand: "Chromium", version: "131.0.6778.86" }, { brand: "Google Chrome", version: "131.0.6778.86" }],
      platform: "Windows", platformVersion: "15.0.0", model: "",
    }),
    "browser=Google Chrome; browserVersion=131.0.6778.86; platform=Windows; platformVersion=15.0.0",
  );
});

test("; and = in a brand become spaces; nothing known is null", () => {
  assert.equal(hintsHeader({ fullVersionList: [{ brand: "A;B=C", version: "1" }] }), "browser=A B C; browserVersion=1");
  assert.equal(hintsHeader({}), null);
});

test("non-ASCII is dropped; an all non-ASCII value is left out", () => {
  const h = hintsHeader({ platform: "Android", model: "Ксиоми 13" })!;
  assert.match(h, /^[\x20-\x7E]+$/);
  assert.equal(h, "platform=Android; model=13");
  assert.equal(hintsHeader({ platform: "Android", model: "Ксиоми" }), "platform=Android");
});
