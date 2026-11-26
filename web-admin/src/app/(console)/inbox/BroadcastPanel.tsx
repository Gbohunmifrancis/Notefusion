"use client";

import { AlertCircle, Loader2, Megaphone, Square } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { toast } from "sonner";

import {
  getBroadcastAudience,
  getBroadcasts,
  getEmailTemplates,
  sendBroadcast,
  stopBroadcast,
  type Broadcast,
  type BroadcastAudience,
  type Broadcasts,
  type EmailTemplate,
  type TemplateChoice,
} from "@/api/mail";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";

import { choiceFor, ImagePicker, TemplatePreview, TemplateWords } from "./EmailTemplatePicker";

const FIELD =
  "w-full rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-base text-slate-900 outline-none focus:border-blue-400 focus:ring-2 focus:ring-blue-100 sm:text-sm dark:border-slate-700 dark:bg-slate-800 dark:text-white dark:focus:border-blue-500";

const n = (value: number) => value.toLocaleString("en-GB");

/**
 * Mail › Everyone: a template from the email library sent to every account that has not turned email from us off
 * (admins and the team's accounts only when ticked). Nothing goes at once: each person's copy is queued and the server
 * sends them over the following days, 09:00 to 19:00 in each person's own time, as optional mail the email quota holds
 * back, so receipts and codes always find room. The list below shows each send's progress and a rough number of days left.
 */
export function BroadcastPanel() {
  const [templates, setTemplates] = useState<EmailTemplate[]>([]);
  const [postalAddressSet, setPostalAddressSet] = useState(true);
  const [choice, setChoice] = useState<TemplateChoice | null>(null);
  const [includeTeam, setIncludeTeam] = useState(false);
  const [audience, setAudience] = useState<BroadcastAudience | null>(null);
  const [list, setList] = useState<Broadcasts | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);
  const template = choice ? templates.find((t) => t.key === choice.templateKey) ?? null : null;

  const loadList = useCallback((signal?: AbortSignal) => {
    getBroadcasts(signal)
      .then(setList)
      .catch((caught: unknown) => {
        if (!signal?.aborted) setError(caught instanceof Error ? caught.message : "Couldn't load the sends.");
      });
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    getEmailTemplates(controller.signal)
      .then((library) => {
        setTemplates(library.templates);
        setPostalAddressSet(library.postalAddressSet);
        const first = library.templates[0];
        if (first) setChoice(choiceFor(first));
      })
      .catch((caught: unknown) => {
        if (!controller.signal.aborted) setError(caught instanceof Error ? caught.message : "Couldn't load the email library.");
      });
    loadList(controller.signal);
    // Progress moves as the worker sends: read again every minute while the page is open.
    const timer = window.setInterval(() => loadList(), 60_000);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, [loadList]);

  useEffect(() => {
    const controller = new AbortController();
    setAudience(null);
    getBroadcastAudience(includeTeam, controller.signal)
      .then(setAudience)
      .catch(() => undefined);
    return () => controller.abort();
  }, [includeTeam]);

  const ready = !!choice && !!template && !!choice.subject.trim() && !!choice.heading.trim() && !!choice.body.trim()
    && postalAddressSet && (audience?.count ?? 0) > 0;

  function askToSend() {
    if (!choice || !template || !audience) return;
    const days = list?.perDay ? Math.ceil(audience.count / list.perDay) : null;
    setConfirm({
      title: `Send "${template.name}" to everyone?`,
      body: (
        <div className="space-y-2">
          <p>
            &ldquo;{choice.subject}&rdquo; goes to <strong>{n(audience.count)}</strong> {audience.count === 1 ? "person" : "people"}
            {includeTeam ? ", the team included" : ""}. Each copy is sent between 09:00 and 19:00 in that person&apos;s own time,
            as the email quota allows{days ? `: about ${n(list?.perDay ?? 0)} a day, so roughly ${days} ${days === 1 ? "day" : "days"}` : ""}.
          </p>
          <p>Anyone who turns email off before their turn is skipped. You can stop it from this page.</p>
        </div>
      ),
      confirmLabel: "Send to everyone",
      confirmIdentity: true,
      onConfirm: async () => {
        await sendBroadcast({ ...choice, includeTeam });
        toast.success("Queued for everyone", { description: "It goes out over the following days." });
        loadList();
      },
    });
  }

  function askToStop(broadcast: Broadcast) {
    setConfirm({
      title: "Stop this send?",
      body: <p>The {n(broadcast.queued)} still queued won&apos;t be sent. The {n(broadcast.sent)} already sent stay sent.</p>,
      confirmLabel: "Stop sending",
      tone: "danger",
      confirmIdentity: true,
      onConfirm: async () => {
        await stopBroadcast(broadcast.id);
        loadList();
      },
    });
  }

  return (
    <div className="space-y-4">
      <section className="rounded-[10px] border border-slate-200 bg-white shadow-sm dark:border-white/10 dark:bg-slate-900">
        <header className="flex items-center gap-2 border-b border-slate-100 px-4 py-3 dark:border-white/10">
          <Megaphone size={16} className="text-blue-600" aria-hidden="true" />
          <h2 className="text-sm font-semibold text-slate-800 dark:text-slate-100">Send to everyone</h2>
        </header>
        <div className="space-y-3 p-4">
          {!postalAddressSet && (
            <div role="alert" className="flex items-start gap-2 rounded-lg bg-amber-50 px-3 py-2 text-sm text-amber-800 dark:bg-amber-950/40 dark:text-amber-300">
              <AlertCircle size={16} className="mt-0.5 shrink-0" aria-hidden="true" />
              <span>Emails to everyone carry the company&apos;s postal address. Set Email__PostalAddress on the server first.</span>
            </div>
          )}
          {error && (
            <div role="alert" className="flex items-start gap-2 rounded-lg bg-amber-50 px-3 py-2 text-sm text-amber-800 dark:bg-amber-950/40 dark:text-amber-300">
              <AlertCircle size={16} className="mt-0.5 shrink-0" aria-hidden="true" />
              <span>{error}</span>
            </div>
          )}

          {choice && template ? (
            <div className="grid gap-4 lg:grid-cols-2">
              <div className="space-y-3">
                <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
                  Template
                  <select
                    value={choice.templateKey}
                    onChange={(e) => {
                      const next = templates.find((t) => t.key === e.target.value);
                      if (next) setChoice(choiceFor(next));
                    }}
                    className={`mt-1 ${FIELD}`}
                  >
                    {templates.map((t) => (
                      <option key={t.key} value={t.key}>
                        {t.name}
                      </option>
                    ))}
                  </select>
                  <span className="mt-1 block font-normal text-slate-400">{template.description}</span>
                </label>
                <div>
                  <span className="block text-xs font-medium text-slate-500 dark:text-slate-400">Picture</span>
                  <div className="mt-1">
                    <ImagePicker template={template} value={choice.imageKey} onChange={(imageKey) => setChoice({ ...choice, imageKey })} />
                  </div>
                </div>
                <TemplateWords template={template} choice={choice} onChange={setChoice} />
                <label className="flex min-h-[44px] items-center gap-2 text-sm text-slate-700 dark:text-slate-200">
                  <input type="checkbox" checked={includeTeam} onChange={(e) => setIncludeTeam(e.target.checked)} className="size-4" />
                  Include admins and the team&apos;s own accounts
                </label>
                <p className="text-sm text-slate-600 dark:text-slate-300">
                  {audience ? (
                    <>
                      <strong>{n(audience.count)}</strong> {audience.count === 1 ? "person" : "people"}: every active account with a
                      confirmed address. Left out: {n(audience.optedOut)} who turned email off
                      {includeTeam ? "" : `, ${n(audience.team)} admins and team accounts`}.
                    </>
                  ) : (
                    <span className="text-slate-400">Counting who it would reach…</span>
                  )}
                </p>
                <div className="flex justify-end">
                  <button
                    onClick={askToSend}
                    disabled={!ready}
                    className="flex min-h-[44px] items-center gap-2 rounded-[8px] bg-blue-600 px-4 text-sm font-semibold text-white shadow-sm transition hover:bg-blue-500 disabled:opacity-50"
                  >
                    <Megaphone size={16} aria-hidden="true" />
                    Send to everyone
                  </button>
                </div>
              </div>
              <TemplatePreview choice={choice} />
            </div>
          ) : (
            !error && (
              <p className="flex items-center gap-2 text-sm text-slate-400">
                <Loader2 size={14} className="animate-spin" aria-hidden="true" /> Loading the email library…
              </p>
            )
          )}
        </div>
      </section>

      <section className="rounded-[10px] border border-slate-200 bg-white shadow-sm dark:border-white/10 dark:bg-slate-900">
        <header className="flex flex-wrap items-baseline justify-between gap-2 border-b border-slate-100 px-4 py-3 dark:border-white/10">
          <h2 className="text-sm font-semibold text-slate-800 dark:text-slate-100">Sends</h2>
          {list && (
            <span className="text-xs text-slate-400">
              {list.sending ? "" : "The sender is off (Broadcasts__Enabled). "}
              {list.perDay ? `Up to about ${n(list.perDay)} optional emails a day fit the quota.` : ""}
            </span>
          )}
        </header>
        {!list ? (
          <p className="px-4 py-6 text-sm text-slate-400">Loading…</p>
        ) : list.items.length === 0 ? (
          <p className="px-4 py-6 text-sm text-slate-500 dark:text-slate-400">Nothing sent to everyone yet.</p>
        ) : (
          <ul className="divide-y divide-slate-100 dark:divide-white/10">
            {list.items.map((b) => (
              <BroadcastRow key={b.id} broadcast={b} onStop={() => askToStop(b)} />
            ))}
          </ul>
        )}
      </section>

      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </div>
  );
}

function BroadcastRow({ broadcast: b, onStop }: { broadcast: Broadcast; onStop: () => void }) {
  const done = b.sent + b.skipped + b.failed;
  const share = b.total > 0 ? Math.round((done / b.total) * 100) : 100;
  const state = b.stoppedAtUtc
    ? `Stopped ${new Date(b.stoppedAtUtc).toLocaleDateString("en-GB", { day: "numeric", month: "short" })}`
    : b.queued === 0
      ? "Finished"
      : b.daysLeft
        ? `About ${b.daysLeft} ${b.daysLeft === 1 ? "day" : "days"} left`
        : "Sending";
  return (
    <li className="flex flex-wrap items-start gap-3 px-4 py-3">
      {b.imageUrl ? (
        // eslint-disable-next-line @next/next/no-img-element
        <img src={b.imageUrl} alt="" className="size-12 shrink-0 rounded-md object-cover" loading="lazy" />
      ) : (
        <span className="flex size-12 shrink-0 items-center justify-center rounded-md bg-slate-100 dark:bg-slate-800">
          <Megaphone size={16} className="text-slate-400" aria-hidden="true" />
        </span>
      )}
      <div className="min-w-0 flex-1">
        <p className="truncate text-sm font-medium text-slate-800 dark:text-slate-100">{b.subject}</p>
        <p className="text-xs text-slate-500 dark:text-slate-400">
          {b.templateName} · {new Date(b.createdAtUtc).toLocaleString("en-GB", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" })} by{" "}
          {b.createdByEmail} · {state}
        </p>
        <div className="mt-2 h-1.5 overflow-hidden rounded-full bg-slate-100 dark:bg-slate-800" aria-hidden="true">
          <div className="h-full rounded-full bg-blue-600" style={{ width: `${share}%` }} />
        </div>
        <p className="mt-1.5 text-xs text-slate-500 dark:text-slate-400">
          {n(b.sent)} sent · {n(b.queued)} queued · {n(b.skipped)} skipped · {n(b.failed)} failed, of {n(b.total)}
        </p>
      </div>
      {!b.stoppedAtUtc && b.queued > 0 && (
        <button
          onClick={onStop}
          className="flex min-h-[36px] items-center gap-1.5 rounded-[8px] border border-slate-200 px-3 text-xs font-medium text-slate-600 hover:bg-slate-50 dark:border-white/10 dark:text-slate-300 dark:hover:bg-white/5"
        >
          <Square size={12} aria-hidden="true" />
          Stop
        </button>
      )}
    </li>
  );
}
