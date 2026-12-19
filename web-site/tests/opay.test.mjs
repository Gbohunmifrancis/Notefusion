// node --test web-site/tests/*.test.mjs
// opay.js is a plain browser script that sets window.NfOpay.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/opay.js", import.meta.url), "utf8"), { window });
const { offered, body } = window.NfOpay;

test("the button is offered only for a plan the API marked, and never at an offer's price", () => {
  assert.equal(offered({ payWithOpay: true }, null), true);
  assert.equal(offered({ payWithOpay: true }, { key: "x" }), false);
  assert.equal(offered({}, null), false);
  assert.equal(offered({ payWithOpay: false }, null), false);
  assert.equal(offered(null, null), false);
});

test("the OPay body names payWith and drops autoRenew", () => {
  assert.deepEqual(JSON.parse(JSON.stringify(body({ planId: "p", client: "web", autoRenew: true }))), { planId: "p", client: "web", payWith: "opay" });
  assert.deepEqual(JSON.parse(JSON.stringify(body({ planId: "p", client: "web", unlockJobId: "j" }))), { planId: "p", client: "web", unlockJobId: "j", payWith: "opay" });
});
