import { test } from "node:test";
import assert from "node:assert/strict";
import { PRO_CARD_SNOOZE_MS, freeAccount, proCardHiddenUntil, proCardLine, proCardShown } from "./proNudge.ts";

const FREE = { signedIn: true, known: true, isPro: false };
const NOW = Date.UTC(2026, 10, 25, 12);

test("only a free account the server has answered for sees Pro offered", () => {
  assert.equal(freeAccount(FREE), true);
  assert.equal(freeAccount({ ...FREE, isPro: true }), false);
  assert.equal(freeAccount({ ...FREE, known: false }), false);
  assert.equal(freeAccount({ ...FREE, signedIn: false }), false);
});

test("the card hides for three days after its ×, then comes back", () => {
  assert.equal(proCardShown(FREE, null, NOW), true);
  const until = proCardHiddenUntil(NOW);
  assert.equal(until - NOW, PRO_CARD_SNOOZE_MS);
  assert.equal(proCardShown(FREE, until, NOW + 1000), false);
  assert.equal(proCardShown(FREE, until, NOW + PRO_CARD_SNOOZE_MS - 1), false);
  assert.equal(proCardShown(FREE, until, NOW + PRO_CARD_SNOOZE_MS), true);
  assert.equal(proCardShown({ ...FREE, isPro: true }, null, NOW), false);
});

test("the card's second line is the price, or what Pro adds while it is unknown", () => {
  assert.equal(proCardLine("₦7,500 a month"), "₦7,500 a month");
  assert.equal(proCardLine(null), "Playback, Learn my part, song links and no ads");
});
