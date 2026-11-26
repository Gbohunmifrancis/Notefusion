"use client";

import { Check, ImageOff, Loader2 } from "lucide-react";
import { useEffect, useRef, useState } from "react";

import {
  previewEmailTemplate,
  type EmailTemplate,
  type RenderedEmail,
  type TemplateChoice,
} from "@/api/mail";

const FIELD =
  "w-full rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-base text-slate-900 outline-none focus:border-blue-400 focus:ring-2 focus:ring-blue-100 sm:text-sm dark:border-slate-700 dark:bg-slate-800 dark:text-white dark:focus:border-blue-500";

/** A template's own words and default picture: where a choice starts. */
export function choiceFor(template: EmailTemplate): TemplateChoice {
  return {
    templateKey: template.key,
    imageKey: template.defaultImage,
    subject: template.subject,
    heading: template.heading,
    body: template.body,
  };
}

/** The template's pictures as thumbnails, and "No picture". */
export function ImagePicker({
  template,
  value,
  onChange,
}: {
  template: EmailTemplate;
  value: string | null;
  onChange: (key: string | null) => void;
}) {
  const tile = (selected: boolean) =>
    `relative flex h-24 w-24 shrink-0 items-center justify-center overflow-hidden rounded-lg border-2 bg-slate-100 transition dark:bg-slate-800 ${
      selected ? "border-blue-600 ring-2 ring-blue-200 dark:ring-blue-900" : "border-transparent hover:border-slate-300 dark:hover:border-slate-600"
    }`;
  return (
    <div role="radiogroup" aria-label="Picture" className="flex gap-2 overflow-x-auto pb-1">
      {template.images.map((image) => (
        <button
          key={image.key}
          type="button"
          role="radio"
          aria-checked={value === image.key}
          aria-label={image.label}
          title={image.label}
          onClick={() => onChange(image.key)}
          className={tile(value === image.key)}
        >
          {/* A plain img: the console is a static export, and these are the email's own files. */}
          {/* eslint-disable-next-line @next/next/no-img-element */}
          <img src={image.url} alt="" className="h-full w-full object-cover" loading="lazy" />
          {value === image.key && (
            <span className="absolute right-1 top-1 flex size-5 items-center justify-center rounded-full bg-blue-600 text-white">
              <Check size={12} aria-hidden="true" />
            </span>
          )}
        </button>
      ))}
      <button
        type="button"
        role="radio"
        aria-checked={value === null}
        onClick={() => onChange(null)}
        className={`${tile(value === null)} flex-col gap-1 text-xs text-slate-500 dark:text-slate-400`}
      >
        <ImageOff size={18} aria-hidden="true" />
        No picture
      </button>
    </div>
  );
}

/** The editable words of a template: subject, heading and the paragraphs (the button stays the template's). */
export function TemplateWords({
  template,
  choice,
  onChange,
}: {
  template: EmailTemplate;
  choice: TemplateChoice;
  onChange: (next: TemplateChoice) => void;
}) {
  return (
    <div className="space-y-3">
      <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
        Subject
        <input value={choice.subject} onChange={(e) => onChange({ ...choice, subject: e.target.value })} className={`mt-1 ${FIELD}`} />
      </label>
      <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
        Heading
        <input value={choice.heading} onChange={(e) => onChange({ ...choice, heading: e.target.value })} className={`mt-1 ${FIELD}`} />
      </label>
      <label className="block text-xs font-medium text-slate-500 dark:text-slate-400">
        Words
        <textarea
          value={choice.body}
          onChange={(e) => onChange({ ...choice, body: e.target.value })}
          rows={9}
          className={`mt-1 resize-y ${FIELD}`}
        />
        <span className="mt-1 block font-normal text-slate-400">
          A blank line starts a new paragraph. &ldquo;Hi Ada,&rdquo; is added for each person; the button is &ldquo;{template.buttonLabel}&rdquo;.
        </span>
      </label>
    </div>
  );
}

/**
 * The email as the server renders it for sending (`POST /api/admin/mail/templates/preview`, the sender's own renderer),
 * read again a moment after the words stop changing. Shown in a sandboxed iframe through `srcdoc`: no scripts, forms,
 * pop-ups or navigation; `allow-same-origin` alone lets the console read its height.
 */
export function TemplatePreview({ choice }: { choice: TemplateChoice }) {
  const [email, setEmail] = useState<RenderedEmail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [phone, setPhone] = useState(false);
  const frame = useRef<HTMLIFrameElement>(null);
  const [height, setHeight] = useState(900);

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      setLoading(true);
      previewEmailTemplate(choice, controller.signal)
        .then((rendered) => {
          setEmail(rendered);
          setError(null);
        })
        .catch((caught: unknown) => {
          if (controller.signal.aborted) return;
          setError(caught instanceof Error ? caught.message : "Couldn't show the preview.");
        })
        .finally(() => {
          if (!controller.signal.aborted) setLoading(false);
        });
    }, 400);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [choice]);

  // A new width wraps the words afresh: measure again once the frame has laid out.
  useEffect(() => {
    const timer = window.setTimeout(measure, 50);
    return () => window.clearTimeout(timer);
  }, [phone]);

  function measure() {
    const doc = frame.current?.contentDocument;
    const next = doc?.documentElement?.scrollHeight;
    if (next) setHeight(next);
    for (const image of Array.from(doc?.images ?? [])) {
      if (!image.complete) image.addEventListener("load", measure, { once: true });
    }
  }

  return (
    <div className="overflow-hidden rounded-[10px] border border-slate-200 dark:border-white/10">
      <div className="flex items-center justify-between gap-2 border-b border-slate-100 bg-white px-3 py-2 dark:border-white/10 dark:bg-slate-900">
        <p className="min-w-0 truncate text-xs" title={email ? `${email.subject} · ${email.preheader}` : undefined}>
          {email ? (
            <>
              <span className="font-medium text-slate-800 dark:text-slate-100">{email.subject}</span>
              <span className="text-slate-400"> · {email.preheader}</span>
            </>
          ) : (
            <span className="text-slate-400">Preview</span>
          )}
        </p>
        <div className="flex shrink-0 items-center gap-2">
          {loading && <Loader2 size={14} className="animate-spin text-slate-400" aria-label="Updating the preview" />}
          <div className="inline-flex rounded-md border border-slate-200 p-0.5 text-xs dark:border-white/10">
            {(["Desktop", "Phone"] as const).map((label) => (
              <button
                key={label}
                type="button"
                aria-pressed={(label === "Phone") === phone}
                onClick={() => setPhone(label === "Phone")}
                className={`rounded px-2 py-1 ${(label === "Phone") === phone ? "bg-blue-600 text-white" : "text-slate-600 dark:text-slate-300"}`}
              >
                {label}
              </button>
            ))}
          </div>
        </div>
      </div>
      <div className="bg-[#f3f5f9] dark:bg-[#0b0f17]">
        {error && !email ? (
          <p role="alert" className="px-4 py-6 text-sm text-amber-700 dark:text-amber-300">{error}</p>
        ) : email ? (
          <iframe
            ref={frame}
            title="The email as it will be sent"
            srcDoc={email.html}
            sandbox="allow-same-origin"
            referrerPolicy="no-referrer"
            onLoad={measure}
            className="mx-auto block"
            style={{ width: phone ? 390 : "100%", maxWidth: "100%", height, border: 0, colorScheme: "light" }}
          />
        ) : (
          <p className="px-4 py-6 text-sm text-slate-400">Rendering the email…</p>
        )}
      </div>
    </div>
  );
}
