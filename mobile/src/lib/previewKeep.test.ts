import { test } from "node:test";
import assert from "node:assert/strict";
import { keepPendingPreview, type PreviewKeepDeps } from "./previewKeep.ts";

type Result = { key: string };
type Answer = { jobId: string } | null | { error: { code: string; message: string } };

/** A phone's keep against a made-up API: each claim answers the next of `claims`; the preview is read as `preview`. */
function harness(claims: Answer[], preview: { result: Result | null; hidden?: boolean } | null = null) {
  const log: string[] = [];
  let claimsMade = 0;
  const deps: PreviewKeepDeps<Result> = {
    claim: async (jobId) => {
      claimsMade++;
      log.push(`claim ${jobId}`);
      const answer = claims.shift() ?? null;
      if (answer && "error" in answer) throw answer.error;
      return answer;
    },
    errorOf: (e) => e as { code: string; message: string },
    finishedPreview: async (jobId) => {
      log.push(`read ${jobId}`);
      return preview;
    },
    openClaimed: async (jobId) => {
      log.push(`open ${jobId}`);
    },
    save: async (result) => {
      log.push(`save ${result.key}`);
    },
    clear: async () => {
      log.push("clear");
    },
    sayGone: (message) => {
      log.push(`gone: ${message}`);
    },
    live: () => true,
  };
  return { deps, log, claims: () => claimsMade };
}

const pending = (result: Result | null = null) => ({ jobId: "p1", result });

test("pay per song: a claim that names the account's job opens it", async () => {
  const h = harness([{ jobId: "j9" }]);
  assert.equal(await keepPendingPreview(pending(), h.deps), "opened");
  assert.deepEqual(h.log, ["claim p1", "open j9"]);
});

test("signed up while the take was still read: the claim answers 204, and once it settles it is claimed again and opened", async () => {
  const h = harness([null, { jobId: "j9" }], { result: null, hidden: true });
  assert.equal(await keepPendingPreview(pending(), h.deps), "opened");
  assert.deepEqual(h.log, ["claim p1", "read p1", "claim p1", "open j9"]);
  assert.ok(!h.log.includes("clear"), "the phone's copy is let go only by the opened job's Result");
});

test("a hidden take that failed (the second claim names no job) is let go", async () => {
  const h = harness([null, null], { result: null, hidden: true });
  assert.equal(await keepPendingPreview(pending(), h.deps), "dropped");
  assert.deepEqual(h.log, ["claim p1", "read p1", "claim p1", "clear"]);
});

for (const code of ["SERVER_ERROR", "RATE_LIMITED", "NETWORK_OFFLINE", "NETWORK_TIMEOUT", "UNKNOWN"]) {
  test(`a claim refused with ${code} keeps the take on the phone for the next start`, async () => {
    const h = harness([{ error: { code, message: "Try again." } }]);
    assert.equal(await keepPendingPreview(pending(), h.deps), "kept");
    assert.deepEqual(h.log, ["claim p1"]);
  });

  test(`a second claim refused with ${code} keeps the take too`, async () => {
    const h = harness([null, { error: { code, message: "Try again." } }], { result: null, hidden: true });
    assert.equal(await keepPendingPreview(pending(), h.deps), "kept");
    assert.ok(!h.log.includes("clear"));
  });
}

test("a take kept too long is gone: said in the API's words and let go", async () => {
  const h = harness([{ error: { code: "PREVIEW_NO_LONGER_AVAILABLE", message: "That take is no longer available." } }]);
  assert.equal(await keepPendingPreview(pending(), h.deps), "gone");
  assert.deepEqual(h.log, ["claim p1", "clear", "gone: That take is no longer available."]);
});

test("gone on the second claim too", async () => {
  const h = harness(
    [null, { error: { code: "PREVIEW_NO_LONGER_AVAILABLE", message: "Gone." } }],
    { result: null, hidden: true },
  );
  assert.equal(await keepPendingPreview(pending(), h.deps), "gone");
  assert.deepEqual(h.log.slice(-2), ["clear", "gone: Gone."]);
});

test("switch off: a finished preview kept on the phone is saved as before, with no second claim", async () => {
  const h = harness([null]);
  assert.equal(await keepPendingPreview(pending({ key: "G" }), h.deps), "saved");
  assert.deepEqual(h.log, ["claim p1", "save G", "clear"]);
});

test("switch off: a preview closed before it finished is read once over, then saved", async () => {
  const h = harness([null], { result: { key: "D" } });
  assert.equal(await keepPendingPreview(pending(), h.deps), "saved");
  assert.deepEqual(h.log, ["claim p1", "read p1", "save D", "clear"]);
  assert.equal(h.claims(), 1);
});

test("switch off: a preview the API no longer has, or that failed, is let go", async () => {
  const gone = harness([null], null);
  assert.equal(await keepPendingPreview(pending(), gone.deps), "dropped");
  assert.deepEqual(gone.log, ["claim p1", "read p1", "clear"]);
  const failed = harness([null], { result: null });
  assert.equal(await keepPendingPreview(pending(), failed.deps), "dropped");
});

test("a keep whose session ended meanwhile does nothing more", async () => {
  const h = harness([null, { jobId: "j9" }], { result: null, hidden: true });
  let alive = true;
  h.deps.live = () => alive;
  h.deps.finishedPreview = async () => {
    alive = false;
    return { result: null, hidden: true };
  };
  assert.equal(await keepPendingPreview(pending(), h.deps), "kept");
  assert.deepEqual(h.log, ["claim p1"]);
});
