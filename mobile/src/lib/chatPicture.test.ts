import { test } from "node:test";
import assert from "node:assert/strict";
import { CHAT_PICTURE_MAX_BYTES, chatPictureProblem } from "./chatPicture.ts";

test("the support chat takes a JPEG, PNG or WebP of up to 5 MB", () => {
  for (const name of ["picture.jpg", "picture.jpeg", "picture.PNG", "picture.webp"]) {
    assert.equal(chatPictureProblem(name, 1000), null);
  }
  assert.equal(chatPictureProblem("picture.jpg", CHAT_PICTURE_MAX_BYTES), null);
});

test("any other kind of file is refused, whatever it holds", () => {
  for (const name of ["picture.heic", "picture.gif", "picture.svg", "picture.html", "picture", "picture.jpg.exe"]) {
    assert.match(chatPictureProblem(name, 1000) ?? "", /JPEG, PNG or WebP/);
  }
});

test("a picture over 5 MB is refused", () => {
  assert.match(chatPictureProblem("picture.jpg", CHAT_PICTURE_MAX_BYTES + 1) ?? "", /over 5 MB/);
});
