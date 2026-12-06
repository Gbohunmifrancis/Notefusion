"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowUp, Loader2 } from "lucide-react";
import { useState, type FormEvent } from "react";
import { toast } from "sonner";

import { askAdvisor, getAdvisorAsks, type AdvisorAsked } from "@/api/advisor";
import { ApiError } from "@/api/client";
import { Badge, type BadgeTone } from "@/components/Badge";
import { Card } from "@/components/Card";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { formatRelative } from "@/lib/format";
import { LoadingView } from "@/components/StateView";

/* Ask the Advisor: a question in plain words, answered by Claude from the same numbers the page shows (and the facts
 * of anyone named by first name). The last answer is open; earlier ones fold to their question. */

const STARTERS = [
  "Who should I write to today, and what should I say?",
  "Why are people not paying after their trial?",
  "Which source should I put more into?",
  "What is failing most, and who did it hurt?",
];

const CONFIDENCE: Record<string, BadgeTone> = { high: "success", medium: "blue", low: "neutral" };
const MAX = 500;

export function AskCard({ ai, asksLeft, now }: { ai: boolean; asksLeft: number; now: number }) {
  const client = useQueryClient();
  const asks = useQuery({ queryKey: ["advisor-asks"], queryFn: ({ signal }) => getAdvisorAsks(signal), staleTime: 60_000 });
  const [text, setText] = useState("");
  const [asking, setAsking] = useState<string | null>(null);
  const [openId, setOpenId] = useState<string | null>(null);
  const thread = asks.data ?? [];
  const last = thread[thread.length - 1];

  async function ask(question: string) {
    const q = question.trim();
    if (q.length < 3 || asking) return;
    setAsking(q);
    try {
      const asked = await askAdvisor(q);
      client.setQueryData<AdvisorAsked[]>(["advisor-asks"], (old) => [...(old ?? []), asked].slice(-10));
      setText("");
      setOpenId(null);
      void client.invalidateQueries({ queryKey: ["advisor"] });
    } catch (e) {
      toast.error(e instanceof ApiError ? e.message : "That didn't work. Try again.");
    } finally {
      setAsking(null);
    }
  }

  function submit(e: FormEvent) {
    e.preventDefault();
    void ask(text);
  }

  const off = !ai || asksLeft === 0;
  return (
    <Card
      title="Ask the Advisor"
      hint={
        !ai
          ? "Claude isn't set up (Anthropic__ApiKey)."
          : asksLeft === 0
            ? "Today's Claude asks are used up. They come back at midnight, Lagos time."
            : "Answered from the numbers on this page, Growth and Traffic. Name someone by first name to ask about them."
      }
    >
      <div className="space-y-3">
        {thread.length > 1 && (
          <ul className="space-y-1">
            {thread.slice(0, -1).map((a) => (
              <li key={a.id}>
                <button
                  type="button"
                  onClick={() => setOpenId(openId === a.id ? null : a.id)}
                  aria-expanded={openId === a.id}
                  className="flex min-h-11 w-full items-center justify-between gap-3 rounded-[8px] px-2 text-left text-sm text-muted-foreground hover:bg-muted hover:text-foreground"
                >
                  <span className="truncate">{a.question}</span>
                  <span className="shrink-0 text-xs">{formatRelative(a.atUtc, now)}</span>
                </button>
                {openId === a.id && <Answer a={a} onAsk={ask} busy={asking !== null || off} />}
              </li>
            ))}
          </ul>
        )}
        {last && !asking && (
          <div>
            <p className="text-sm font-semibold">{last.question}</p>
            <Answer a={last} onAsk={ask} busy={off} />
          </div>
        )}
        {asking && (
          <div>
            <p className="text-sm font-semibold">{asking}</p>
            <p className="mt-1 text-sm text-muted-foreground" role="status">
              Reading the numbers… this takes up to a minute.
            </p>
            <LoadingView label="Writing the answer" shape="text" rows={4} />
          </div>
        )}
        {thread.length === 0 && !asking && (
          <div className="flex flex-wrap gap-1.5">
            {STARTERS.map((q) => (
              <button
                key={q}
                type="button"
                disabled={off}
                onClick={() => void ask(q)}
                className="min-h-11 rounded-[12px] border border-border bg-card px-3.5 py-2 text-left text-sm text-muted-foreground hover:text-foreground disabled:opacity-50"
              >
                {q}
              </button>
            ))}
          </div>
        )}
        <form onSubmit={submit} className="flex items-center gap-2">
          <Input
            value={text}
            onChange={(e) => setText(e.target.value.slice(0, MAX))}
            placeholder={last ? "Ask a follow-up" : "Ask about the business"}
            aria-label="Your question"
            disabled={off || asking !== null}
            enterKeyHint="send"
            className="h-11 text-base"
          />
          <Button type="submit" size="icon" className="size-11 shrink-0" disabled={off || asking !== null || text.trim().length < 3} aria-label="Ask">
            {asking ? <Loader2 className="animate-spin" /> : <ArrowUp />}
          </Button>
        </form>
      </div>
    </Card>
  );
}

function Answer({ a, onAsk, busy }: { a: AdvisorAsked; onAsk: (q: string) => void; busy: boolean }) {
  const x = a.answer;
  return (
    <div className="mt-1.5 space-y-3">
      <div className="space-y-2 text-sm">
        {x.answer.split(/\n{2,}/).map((p, i) => (
          <p key={i}>{p}</p>
        ))}
      </div>
      {x.points.length > 0 && (
        <ul className="space-y-1 text-xs text-muted-foreground">
          {x.points.map((p, i) => (
            <li key={i} className="flex gap-2">
              <span className="mt-1.5 size-1.5 shrink-0 rounded-full bg-brand" />
              {p}
            </li>
          ))}
        </ul>
      )}
      {x.actions.length > 0 && (
        <div>
          <h3 className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Do this</h3>
          <ol className="space-y-2">
            {x.actions.map((act, i) => (
              <li key={i} className="flex gap-3">
                <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-full bg-brand/10 text-xs font-semibold text-brand-deep">
                  {i + 1}
                </span>
                <div className="min-w-0">
                  <div className="text-sm font-medium">{act.title}</div>
                  <p className="text-xs text-muted-foreground">{act.why}</p>
                </div>
              </li>
            ))}
          </ol>
        </div>
      )}
      {x.missing && <p className="rounded-[8px] bg-muted px-3 py-2 text-xs text-muted-foreground">Not in the numbers: {x.missing}</p>}
      <div className="flex flex-wrap items-center gap-1.5">
        <Badge tone={CONFIDENCE[x.confidence] ?? "neutral"}>{`${x.confidence} confidence`}</Badge>
      </div>
      {x.next.length > 0 && (
        <div className="flex flex-wrap gap-1.5">
          {x.next.map((q) => (
            <button
              key={q}
              type="button"
              disabled={busy}
              onClick={() => onAsk(q)}
              className="min-h-11 rounded-[12px] border border-border bg-card px-3.5 py-2 text-left text-sm text-muted-foreground hover:text-foreground disabled:opacity-50"
            >
              {q}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
