// The front of SheetSage2's container (wrangler.jsonc). Every request needs the worker's key; only POST /v1/read is
// passed on. One container does every reading (the worker sends one song at a time): 4 vCPU and 12 GiB, where its
// speed was measured, kept warm INACTIVITY_MS after the last request so a busy hour loads the model once, then
// stopped, so nothing is billed while no song is read. It has no Internet: its models are in the image.
import { DurableObject } from "cloudflare:workers";

const PORT = 8080;
const INACTIVITY_MS = 5 * 60 * 1000;
const INSTANCE = { vcpu: 4, memoryMib: 12288, diskMb: 20000 };

export class SheetSage extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    if (ctx.container.running) {
      void ctx.blockConcurrencyWhile(() => ctx.container.setInactivityTimeout(INACTIVITY_MS));
    }
  }

  async fetch(request) {
    this.starting ??= this.start().finally(() => {
      this.starting = undefined;
    });
    await this.starting;
    const url = new URL(request.url);
    url.protocol = "http:";
    url.host = "container";
    const forwarded = new Request(url, request);
    forwarded.headers.delete("host");
    forwarded.headers.delete("authorization");
    return this.ctx.container.getTcpPort(PORT).fetch(forwarded);
  }

  async start() {
    const container = this.ctx.container;
    if (!container.running) {
      container.start({
        image: container.images.base,
        instance: INSTANCE,
        enableInternet: false,
        env: { SHEETSAGE_THREADS: String(INSTANCE.vcpu) },
      });
    }
    await container.setInactivityTimeout(INACTIVITY_MS);
    const port = container.getTcpPort(PORT);
    let lastError;
    // The server listens at once and loads the model beside it; a read waits for the model.
    for (let attempt = 0; attempt < 300; attempt++) {
      try {
        const response = await port.fetch("http://container/health", { signal: AbortSignal.timeout(1000) });
        await response.body?.cancel();
        if (response.ok) return;
        lastError = new Error(`health ${response.status}`);
      } catch (error) {
        lastError = error;
      }
      await scheduler.wait(200);
    }
    throw new Error("SheetSage2's container did not start", { cause: lastError });
  }
}

async function digest(text) {
  return new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text)));
}

// Compared as hashes, so the comparison takes the same time whatever the guess.
async function keyMatches(request, key) {
  const given = request.headers.get("authorization") ?? "";
  if (!key || !given.startsWith("Bearer ")) return false;
  return crypto.subtle.timingSafeEqual(await digest(given.slice(7)), await digest(key));
}

export default {
  async fetch(request, env) {
    if (!(await keyMatches(request, env.SHEETSAGE_KEY))) {
      return new Response("not found", { status: 404 });
    }
    const { pathname } = new URL(request.url);
    if (request.method !== "POST" || pathname !== "/v1/read") {
      return new Response("not found", { status: 404 });
    }
    try {
      return await env.SHEETSAGE.getByName("sheetsage").fetch(request);
    } catch (error) {
      console.error("sheetsage: container unavailable", error);
      return new Response("unavailable", { status: 503 });
    }
  },
};
