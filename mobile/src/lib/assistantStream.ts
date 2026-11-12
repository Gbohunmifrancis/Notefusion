import { AppState } from "react-native";
import { baseURL, refreshIfDue, streamHeaders } from "../api/client";
import { SseParser } from "./sse";
import { CONVERSATION_READ_MS, WATCHDOG_MS, afterConversationStream } from "./streamPolicy";

/**
 * A Notes conversation told rather than asked, as the support chat is (`SupportChatScreen`): the API streams `turn`
 * when one of the conversation's turns starts, moves on or ends (`GET /api/assistant/conversations/{id}/events`, a ping
 * every 20 s, closed after ten minutes), and `onTurn` is called to read the thread then. Also on `ready`, once the
 * stream is listening, so nothing that changed before it is missed: that is the one read on opening, and on coming
 * back to the front.
 *
 * Only while the app is in front: in the background the stream is closed, and coming forward opens it again (whose
 * `ready`, or failure, reads the thread once). A stream the server closed after its ten minutes is opened again at once;
 * one that will not open (404 while Notes is off, 429 `JOB_STREAMS_FULL`, no answer, a 200 that ends as it opens) or
 * goes silent past two pings (`WATCHDOG_MS`) gives way to a read at once and every 15 s until the app next comes forward
 * (`streamPolicy.afterConversationStream`). XMLHttpRequest, as `lib/jobStream` and the support chat read theirs: React
 * Native's fetch cannot stream.
 *
 * Returns the function that stops it all. `onTurn` should not throw (its read catches its own failures); one that does
 * is caught here, so it never stops the stream or the 15 s read.
 */
export function watchConversation(id: string, onTurn: () => void): () => void {
  const turn = () => {
    try {
      onTurn();
    } catch {
      // The next event, or the next timed read, asks again.
    }
  };
  let xhr: XMLHttpRequest | null = null;
  let reads: ReturnType<typeof setInterval> | null = null;
  let watchdog: ReturnType<typeof setTimeout> | null = null;
  let live = false; // a stream is open or being opened, or the thread is read on the timer
  let stopped = false;
  let gen = 0;

  const close = () => {
    gen++;
    live = false;
    if (xhr) {
      const request = xhr;
      xhr = null;
      request.onprogress = null;
      request.onreadystatechange = null;
      try { request.abort(); } catch { /* finished */ }
    }
    if (reads) clearInterval(reads);
    reads = null;
    if (watchdog) clearTimeout(watchdog);
    watchdog = null;
  };

  const readOnTimer = () => {
    close();
    if (stopped) return;
    live = true;
    turn();
    reads = setInterval(turn, CONVERSATION_READ_MS);
  };

  const open = async () => {
    close();
    if (stopped || AppState.currentState !== "active") return;
    live = true;
    const mine = gen;
    // An access token run out while the app was away would be refused here (the stream has no refresh of its own).
    await refreshIfDue().catch(() => undefined);
    const headers = await streamHeaders().catch(() => ({} as Record<string, string>));
    if (mine !== gen) return;
    const request = new XMLHttpRequest();
    xhr = request;
    const parser = new SseParser();
    const askedAt = Date.now();
    let seen = 0;
    const arm = () => {
      if (watchdog) clearTimeout(watchdog);
      watchdog = setTimeout(() => { if (xhr === request) readOnTimer(); }, WATCHDOG_MS);
    };
    request.open("GET", `${baseURL}/api/assistant/conversations/${encodeURIComponent(id)}/events`);
    for (const [k, v] of Object.entries({ ...headers, Accept: "text/event-stream" })) request.setRequestHeader(k, v);
    request.onprogress = () => {
      if (xhr !== request || request.status !== 200) return;
      arm();
      const text = request.responseText ?? "";
      const events = parser.feed(text.slice(seen));
      seen = text.length;
      if (events.some((e) => e.event === "turn" || e.event === "ready")) turn();
    };
    request.onreadystatechange = () => {
      if (request.readyState !== 4 || xhr !== request) return;
      xhr = null;
      if (afterConversationStream(request.status, Date.now() - askedAt) === "reopen") void open();
      else readOnTimer();
    };
    arm();
    request.send();
  };

  void open();
  const sub = AppState.addEventListener("change", (state) => {
    if (state !== "active") close();
    else if (!live) void open();
  });
  return () => {
    stopped = true;
    close();
    sub.remove();
  };
}
