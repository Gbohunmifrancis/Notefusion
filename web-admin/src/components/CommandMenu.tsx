"use client";

import { ArrowRight, CornerDownLeft, Loader2, Search, Sparkles, X } from "lucide-react";
import { useRouter } from "next/navigation";
import { Dialog } from "radix-ui";
import { useEffect, useMemo, useRef, useState, type KeyboardEvent } from "react";

import { askAdvisor, type AdvisorAsked } from "@/api/advisor";
import { ApiError } from "@/api/client";
import { Icon8, PAGE_ICONS } from "@/components/Icon8";
import { haptic } from "@/lib/haptics";
import { cn } from "@/lib/utils";

export type CommandPage = { to: string; label: string; group: string };

type Row =
  | { kind: "page"; page: CommandPage }
  | { kind: "users"; term: string }
  | { kind: "ask"; question: string };

const STARTERS = [
  "What happened today, in three lines?",
  "Who should I write to today?",
  "Why are people not paying after their trial?",
  "What is failing most this week?",
];

/**
 * The console's command menu (Ctrl K or ⌘K, or the top bar's button): go to any page by typing part of its name, look
 * someone up on Users, or ask Claude anything about the business. A question is the Advisor's (`POST
 * /api/admin/advisor/ask`: answered from the brief's numbers, the likely payers, the alerts and the latest brief, one of
 * the day's asks, kept with the Advisor's own questions), and its answer opens here with its figures, what to do and
 * what to ask next. Arrow keys move, Enter picks, Escape closes.
 */
export function CommandMenu({ pages }: { pages: CommandPage[] }) {
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState("");
  const [at, setAt] = useState(0);
  const [asking, setAsking] = useState<string | null>(null);
  const [answer, setAnswer] = useState<AdvisorAsked | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const list = useRef<HTMLUListElement>(null);

  useEffect(() => {
    const onKey = (event: globalThis.KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "k") {
        event.preventDefault();
        setOpen((o) => !o);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  useEffect(() => {
    if (open) return;
    setText("");
    setAt(0);
    setProblem(null);
  }, [open]);

  const rows = useMemo<Row[]>(() => {
    const q = text.trim().toLowerCase();
    const found = q
      ? pages.filter((p) => p.label.toLowerCase().includes(q) || p.group.toLowerCase().includes(q) || p.to.includes(q))
      : pages.slice(0, 8);
    const out: Row[] = found.slice(0, 8).map((page) => ({ kind: "page", page }));
    if (q.length >= 2) {
      out.push({ kind: "users", term: text.trim() });
      out.push({ kind: "ask", question: text.trim() });
    }
    return out;
  }, [pages, text]);

  useEffect(() => setAt(0), [text]);
  useEffect(() => {
    list.current?.querySelector<HTMLElement>(`[data-row="${at}"]`)?.scrollIntoView({ block: "nearest" });
  }, [at]);

  async function ask(question: string) {
    if (question.trim().length < 3 || asking) return;
    setAsking(question);
    setProblem(null);
    haptic("tap");
    try {
      setAnswer(await askAdvisor(question.trim()));
      setText("");
      haptic("success");
    } catch (e) {
      setProblem(e instanceof ApiError ? e.message : "Claude couldn't answer that just now. Try again.");
    } finally {
      setAsking(null);
    }
  }

  function pick(row: Row) {
    if (row.kind === "ask") return void ask(row.question);
    haptic("select");
    setOpen(false);
    router.push(row.kind === "page" ? row.page.to : `/users?q=${encodeURIComponent(row.term)}`);
  }

  function onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === "ArrowDown") {
      event.preventDefault();
      setAt((i) => Math.min(rows.length - 1, i + 1));
    } else if (event.key === "ArrowUp") {
      event.preventDefault();
      setAt((i) => Math.max(0, i - 1));
    } else if (event.key === "Enter") {
      event.preventDefault();
      const row = rows[at];
      if (row) pick(row);
      else if (text.trim().length >= 3) void ask(text);
    }
  }

  return (
    <Dialog.Root open={open} onOpenChange={setOpen}>
      <Dialog.Trigger asChild>
        <button
          type="button"
          className="nf-press group flex h-8 w-8 shrink-0 items-center justify-center gap-2 rounded-[8px] border border-border bg-card text-left text-xs text-faint shadow-[0_2px_0_var(--border)] transition-colors hover:text-muted-foreground sm:w-full sm:max-w-md sm:shrink sm:justify-start sm:px-3 sm:text-sm"
          aria-label="Search or ask Claude"
        >
          <Search size={16} aria-hidden="true" className="shrink-0" />
          <span className="hidden min-w-0 flex-1 truncate sm:block">Go to a page, find someone, or ask Claude…</span>
          <kbd className="hidden rounded-[5px] border border-border px-1.5 font-sans text-[11px] text-muted-foreground sm:inline">
            Ctrl K
          </kbd>
        </button>
      </Dialog.Trigger>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-50 bg-black/40 backdrop-blur-[2px] data-[state=open]:animate-in data-[state=open]:fade-in-0 data-[state=closed]:animate-out data-[state=closed]:fade-out-0" />
        <Dialog.Content
          className="fixed inset-x-0 bottom-0 z-50 mx-auto flex max-h-[85dvh] w-full max-w-xl flex-col overflow-hidden rounded-t-[16px] border border-border bg-popover text-popover-foreground shadow-2xl outline-none data-[state=open]:animate-in data-[state=open]:slide-in-from-bottom-8 data-[state=open]:fade-in-0 sm:top-[12vh] sm:bottom-auto sm:rounded-[16px] sm:data-[state=open]:slide-in-from-bottom-2 sm:data-[state=open]:zoom-in-95"
          aria-describedby={undefined}
        >
          <Dialog.Title className="sr-only">Search or ask Claude</Dialog.Title>
          <div className="flex items-center gap-2 border-b border-border px-4">
            <Search size={18} aria-hidden="true" className="shrink-0 text-faint" />
            <input
              autoFocus
              value={text}
              onChange={(e) => setText(e.target.value.slice(0, 500))}
              onKeyDown={onKeyDown}
              placeholder="Type a page, a name, or a question for Claude"
              aria-label="Search or ask Claude"
              className="h-14 min-w-0 flex-1 bg-transparent text-base text-foreground outline-none placeholder:text-faint"
            />
            <Dialog.Close className="nf-press flex size-8 items-center justify-center rounded-[8px] text-muted-foreground hover:bg-accent" aria-label="Close">
              <X size={16} aria-hidden="true" />
            </Dialog.Close>
          </div>

          <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain">
            {(asking || answer || problem) && (
              <AnswerPanel asking={asking} answer={answer} problem={problem} onAsk={(q) => void ask(q)} onClear={() => setAnswer(null)} />
            )}

            <ul ref={list} role="listbox" aria-label="Results" className="p-2">
              {rows.map((row, i) => (
                <li key={row.kind === "page" ? row.page.to : row.kind} role="option" aria-selected={i === at}>
                  <button
                    type="button"
                    data-row={i}
                    onMouseMove={() => setAt(i)}
                    onClick={() => pick(row)}
                    className={cn(
                      "nf-press flex w-full items-center gap-3 rounded-[10px] px-3 py-2.5 text-left transition-colors",
                      i === at ? "bg-accent" : "hover:bg-accent/60",
                    )}
                  >
                    {row.kind === "page" ? (
                      <>
                        <Icon8 name={PAGE_ICONS[row.page.to] ?? "dashboard-layout"} size={24} />
                        <span className="min-w-0 flex-1">
                          <span className="block truncate text-sm font-medium text-foreground">{row.page.label}</span>
                          <span className="block text-xs text-muted-foreground">{row.page.group}</span>
                        </span>
                      </>
                    ) : row.kind === "users" ? (
                      <>
                        <Icon8 name="search" size={24} />
                        <span className="min-w-0 flex-1 truncate text-sm text-foreground">
                          Find <span className="font-medium">“{row.term}”</span> on Users
                        </span>
                      </>
                    ) : (
                      <>
                        <Icon8 name="sparkling" size={24} />
                        <span className="min-w-0 flex-1 text-sm text-foreground">
                          Ask Claude: <span className="font-medium">“{row.question}”</span>
                        </span>
                      </>
                    )}
                    {i === at ? (
                      <CornerDownLeft size={14} aria-hidden="true" className="text-faint" />
                    ) : (
                      <ArrowRight size={14} aria-hidden="true" className="text-transparent" />
                    )}
                  </button>
                </li>
              ))}
            </ul>

            {!text && !answer && !asking && (
              <div className="border-t border-border p-3">
                <p className="flex items-center gap-1.5 px-1 pb-2 text-xs font-medium text-muted-foreground">
                  <Sparkles size={13} aria-hidden="true" className="text-brand" /> Ask Claude about the business
                </p>
                <div className="flex flex-wrap gap-1.5">
                  {STARTERS.map((q) => (
                    <button
                      key={q}
                      type="button"
                      onClick={() => void ask(q)}
                      className="nf-press rounded-full border border-border bg-card px-3 py-1.5 text-xs text-foreground shadow-[0_2px_0_var(--border)] hover:bg-accent"
                    >
                      {q}
                    </button>
                  ))}
                </div>
              </div>
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function AnswerPanel({
  asking,
  answer,
  problem,
  onAsk,
  onClear,
}: {
  asking: string | null;
  answer: AdvisorAsked | null;
  problem: string | null;
  onAsk: (question: string) => void;
  onClear: () => void;
}) {
  if (asking) {
    return (
      <div className="nf-rise m-3 rounded-[12px] border border-border bg-card p-4" aria-live="polite">
        <p className="text-xs text-muted-foreground">“{asking}”</p>
        <p className="mt-2 flex items-center gap-2 text-sm text-foreground">
          <Loader2 size={15} aria-hidden="true" className="animate-spin text-brand" /> Claude is reading the numbers…
        </p>
        <div className="mt-3 space-y-2">
          <div className="nf-shimmer h-3 w-11/12 rounded" />
          <div className="nf-shimmer h-3 w-4/5 rounded" />
          <div className="nf-shimmer h-3 w-3/5 rounded" />
        </div>
      </div>
    );
  }
  if (problem) {
    return (
      <p role="alert" className="nf-rise m-3 rounded-[12px] border border-amber-500/40 bg-amber-500/10 p-3 text-sm text-foreground">
        {problem}
      </p>
    );
  }
  if (!answer) return null;
  const a = answer.answer;
  return (
    <div className="nf-rise m-3 rounded-[12px] border border-border bg-card p-4" aria-live="polite">
      <div className="flex items-start justify-between gap-3">
        <p className="flex items-center gap-1.5 text-xs text-muted-foreground">
          <Icon8 name="sparkling" size={16} /> “{answer.question}”
        </p>
        <button type="button" onClick={onClear} className="text-xs text-muted-foreground hover:text-foreground">
          Clear
        </button>
      </div>
      <p className="mt-2 whitespace-pre-line text-sm leading-relaxed text-foreground">{a.answer}</p>
      {a.points.length > 0 && (
        <ul className="mt-3 space-y-1 text-[13px] text-muted-foreground">
          {a.points.map((p) => (
            <li key={p} className="flex gap-2">
              <span aria-hidden="true" className="mt-[7px] size-1.5 shrink-0 rounded-full bg-brand" />
              {p}
            </li>
          ))}
        </ul>
      )}
      {a.actions.length > 0 && (
        <div className="mt-3 space-y-1.5">
          {a.actions.map((act) => (
            <div key={act.title} className="rounded-[8px] bg-accent/60 px-3 py-2">
              <p className="text-[13px] font-medium text-foreground">{act.title}</p>
              <p className="text-xs text-muted-foreground">{act.why}</p>
            </div>
          ))}
        </div>
      )}
      {a.missing && <p className="mt-3 text-xs text-muted-foreground">Not in the numbers: {a.missing}</p>}
      {a.next.length > 0 && (
        <div className="mt-3 flex flex-wrap gap-1.5">
          {a.next.map((q) => (
            <button
              key={q}
              type="button"
              onClick={() => onAsk(q)}
              className="nf-press rounded-full border border-border px-3 py-1 text-xs text-foreground hover:bg-accent"
            >
              {q}
            </button>
          ))}
        </div>
      )}
      <p className="mt-3 text-[11px] text-faint">Confidence: {a.confidence} · kept with the Advisor’s questions</p>
    </div>
  );
}
