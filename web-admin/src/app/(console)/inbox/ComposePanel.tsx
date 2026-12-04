"use client";

import { AlertCircle, Check, Loader2, Send, X } from "lucide-react";
import { useEffect, useState } from "react";

import { composeEmail, getComposeEmailInfo, type ComposeEmailInfo, type ComposeEmailResult } from "@/api/endpoints";
import { getEmailTemplates, type EmailTemplate, type TemplateChoice } from "@/api/mail";

import { choiceFor, ImagePicker, TemplatePreview, TemplateWords } from "./EmailTemplatePicker";

/** The From last used in this browser (a convenience: unreadable storage just starts from the suggestion). */
const FROM_KEY = "nf.console.composeFrom";

const FIELD =
  "w-full rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-base text-slate-900 outline-none focus:border-blue-400 focus:ring-2 focus:ring-blue-100 sm:text-sm dark:border-slate-700 dark:bg-slate-800 dark:text-white dark:focus:border-blue-500";

/** Addresses typed or pasted, split on commas, semicolons, spaces or new lines. */
export function splitAddresses(text: string): string[] {
  return [...new Set(text.split(/[\s,;]+/).map((a) => a.trim().toLowerCase()).filter(Boolean))];
}

/**
 * Mail's Write: a plain letter to anyone, account or not, from any name at the sending domain (remembered in this browser),
 * or a template from the email library (the 1,000 users note, the Christmas emails) with the picture chosen and the words
 * as edited, previewed as it will be sent. Each address gets its own copy; replies go to the From. The server refuses it
 * whole when it would pass the email plan's limit, and asks for a fresh unlock before it goes.
 */
export function ComposePanel({
  onClose,
  onSent,
  initialTo = "",
  initialSubject = "",
  initialBody = "",
}: {
  onClose: () => void;
  onSent: () => void;
  /** Addresses to start the To box with (Choir leads' Write). */
  initialTo?: string;
  /** A drafted letter to start from (Choir leads' Write), edited before it is sent. */
  initialSubject?: string;
  initialBody?: string;
}) {
  const [info, setInfo] = useState<ComposeEmailInfo | null>(null);
  const [fromLocal, setFromLocal] = useState("");
  const [fromName, setFromName] = useState("");
  const [to, setTo] = useState(initialTo);
  const [subject, setSubject] = useState(initialSubject);
  const [body, setBody] = useState(initialBody);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<ComposeEmailResult | null>(null);
  const [templates, setTemplates] = useState<EmailTemplate[]>([]);
  const [choice, setChoice] = useState<TemplateChoice | null>(null);
  const template = choice ? templates.find((t) => t.key === choice.templateKey) ?? null : null;

  useEffect(() => {
    const controller = new AbortController();
    getComposeEmailInfo(controller.signal)
      .then((i) => {
        setInfo(i);
        let saved: { local?: string; name?: string } = {};
        try {
          saved = JSON.parse(localStorage.getItem(FROM_KEY) ?? "{}");
        } catch {
          // Private window or blocked storage: the suggestion stands.
        }
        setFromLocal(saved.local || i.fromLocal);
        setFromName(saved.name || i.fromName);
      })
      .catch(() => setError("Couldn't load the sending address. Try again."));
    getEmailTemplates(controller.signal)
      .then((library) => setTemplates(library.templates))
      .catch(() => undefined); // the plain letter still works without the library
    return () => controller.abort();
  }, []);

  function pickTemplate(key: string) {
    const next = templates.find((t) => t.key === key);
    setChoice(next ? choiceFor(next) : null);
    setDone(null);
  }

  const addresses = splitAddresses(to);
  const words = choice
    ? !!choice.subject.trim() && !!choice.heading.trim() && !!choice.body.trim()
    : !!subject.trim() && !!body.trim();
  const ready = !!info && !!fromLocal.trim() && !!fromName.trim() && addresses.length > 0 && words;

  async function send() {
    if (!ready) return;
    setSending(true);
    setError(null);
    try {
      const local = fromLocal.trim().toLowerCase();
      const result = await composeEmail(
        choice
          ? {
              fromLocal: local,
              fromName: fromName.trim(),
              to: addresses,
              subject: choice.subject.trim(),
              body: choice.body,
              templateKey: choice.templateKey,
              imageKey: choice.imageKey,
              heading: choice.heading.trim(),
            }
          : { fromLocal: local, fromName: fromName.trim(), to: addresses, subject: subject.trim(), body },
      );
      try {
        localStorage.setItem(FROM_KEY, JSON.stringify({ local, name: fromName.trim() }));
      } catch {
        // Kept for this visit only.
      }
      setDone(result);
      setTo("");
      setSubject("");
      setBody("");
      onSent();
    } catch (err) {
      setError(err instanceof Error ? err.message : "It didn't send. Try again.");
    } finally {
      setSending(false);
    }
  }

  return (
    <div className="rounded-[10px] border border-slate-200 bg-white shadow-sm dark:border-white/10 dark:bg-slate-900">
      <div className="flex items-center justify-between border-b border-slate-100 px-4 py-3 dark:border-white/10">
        <span className="text-sm font-semibold text-slate-800 dark:text-slate-100">New email</span>
        <button
          onClick={onClose}
          className="flex size-9 items-center justify-center rounded-lg text-slate-400 hover:bg-slate-100 hover:text-slate-700 dark:hover:bg-white/5"
          aria-label="Close"
        >
          <X size={16} />
        </button>
      </div>

      <div className="space-y-3 p-4">
        {templates.length > 0 && (
          <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
            Template
            <select
              value={choice?.templateKey ?? ""}
              onChange={(e) => pickTemplate(e.target.value)}
              className={`mt-1 ${FIELD}`}
            >
              <option value="">Plain letter (your own words)</option>
              {templates.map((t) => (
                <option key={t.key} value={t.key}>
                  {t.name}
                </option>
              ))}
            </select>
            {template && <span className="mt-1 block font-normal text-slate-400">{template.description}</span>}
          </label>
        )}
        <div className="grid gap-3 sm:grid-cols-2">
          <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
            From
            <div className="mt-1 flex items-center gap-1">
              <input
                value={fromLocal}
                onChange={(e) => setFromLocal(e.target.value)}
                autoCapitalize="none"
                spellCheck={false}
                aria-label="Name before the @"
                placeholder="francis"
                className={FIELD}
              />
              <span className="shrink-0 text-sm text-slate-500 dark:text-slate-400">@{info?.domain ?? "…"}</span>
            </div>
          </label>
          <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
            Sender's name
            <input value={fromName} onChange={(e) => setFromName(e.target.value)} placeholder="Francis from NoteFusion" className={`mt-1 ${FIELD}`} />
          </label>
        </div>

        <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
          To
          <input
            value={to}
            onChange={(e) => setTo(e.target.value)}
            inputMode="email"
            autoCapitalize="none"
            spellCheck={false}
            placeholder="name@example.com, another@example.com"
            className={`mt-1 ${FIELD}`}
          />
          {addresses.length > 1 && (
            <span className="mt-1 block font-normal text-slate-400">{addresses.length} addresses: each gets its own copy.</span>
          )}
        </label>

        {choice && template ? (
          <div className="grid gap-4 lg:grid-cols-2">
            <div className="space-y-3">
              <div>
                <span className="block text-xs font-medium text-slate-500 dark:text-slate-400">Picture</span>
                <div className="mt-1">
                  <ImagePicker template={template} value={choice.imageKey} onChange={(imageKey) => setChoice({ ...choice, imageKey })} />
                </div>
              </div>
              <TemplateWords template={template} choice={choice} onChange={setChoice} />
              <p className="text-xs text-slate-400">
                Sent from {fromLocal.trim() || "…"}@{info?.domain ?? "…"}; replies go to that address. An account that turned
                email from us off is skipped, and every account&apos;s copy has the unsubscribe link.
              </p>
            </div>
            <TemplatePreview choice={choice} />
          </div>
        ) : (
          <>
            <input value={subject} onChange={(e) => setSubject(e.target.value)} placeholder="Subject" aria-label="Subject" className={FIELD} />
            <textarea
              value={body}
              onChange={(e) => setBody(e.target.value)}
              rows={12}
              placeholder={"Hi …,\n\nWrite as you would in any email, with your sign-off at the end.\n\nThanks,\nFrancis"}
              aria-label="Message"
              className={`resize-y ${FIELD}`}
            />
            <p className="text-xs text-slate-400">
              Sent as a plain email from {fromLocal.trim() || "…"}@{info?.domain ?? "…"}; replies go to that address.
            </p>
          </>
        )}

        {error && (
          <div role="alert" className="flex items-start gap-2 rounded-lg bg-amber-50 px-3 py-2 text-sm text-amber-800 dark:bg-amber-950/40 dark:text-amber-300">
            <AlertCircle size={16} className="mt-0.5 shrink-0" aria-hidden="true" />
            <span>{error}</span>
          </div>
        )}
        {done && !error && (
          <div role="status" className="flex items-start gap-2 rounded-lg bg-emerald-50 px-3 py-2 text-sm text-emerald-800 dark:bg-emerald-950/40 dark:text-emerald-300">
            <Check size={16} className="mt-0.5 shrink-0" aria-hidden="true" />
            <span>
              Sent from {done.from} to {done.sent} {done.sent === 1 ? "address" : "addresses"}.
              {done.failed.length > 0 && ` Not sent to: ${done.failed.join(", ")}.`}
              {(done.skipped?.length ?? 0) > 0 && ` Skipped (turned email off): ${done.skipped?.join(", ")}.`}
            </span>
          </div>
        )}

        <div className="flex justify-end">
          <button
            onClick={() => void send()}
            disabled={sending || !ready}
            className="flex min-h-[44px] items-center gap-2 rounded-[8px] bg-blue-600 px-4 text-sm font-semibold text-white shadow-sm transition hover:bg-blue-500 disabled:opacity-50"
          >
            {sending ? <Loader2 size={16} className="animate-spin" /> : <Send size={16} />}
            {sending ? "Sending…" : "Send"}
          </button>
        </div>
      </div>
    </div>
  );
}
