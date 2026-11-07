"use client";

import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertCircle, Check, CircleAlert, Copy, Download, ExternalLink, FileMusic, Loader2, Plus, Trash2, Wand2 } from "lucide-react";
import { useEffect, useMemo, useState } from "react";

import {
  arrangeStudioSong,
  createStudioProject,
  deleteStudioProject,
  getStudioFile,
  getStudioProject,
  getStudioProjects,
  readStudioSong,
  saveStudioProject,
  type StudioFormat,
  type StudioProject,
  type StudioProjectFields,
} from "@/api/endpoints";
import { PageHeader } from "@/components/PageHeader";
import { EmptyView, StateView } from "@/components/StateView";
import { formatRelative } from "@/lib/format";

/* The publishing studio: arrangements for sale on ArrangeMe (docs/ARRANGEME.md). Paste the song's catalogue entry
 * (title, writers, copyright notice: ArrangeMe wants them exactly as its Song Search gives them), read the song once on
 * the engine's studio lane (it waits until no one else is being transcribed), arrange it as SATB choir or easy piano,
 * check it against ArrangeMe's rules, then download the PDF and upload it on ArrangeMe yourself. */

const FIELD =
  "w-full rounded-lg border border-border bg-background px-3 py-2 text-base text-foreground outline-none focus:border-brand focus:ring-2 focus:ring-brand/20 sm:text-sm";
const BUTTON =
  "inline-flex min-h-[44px] items-center justify-center gap-2 rounded-[8px] px-4 text-sm font-semibold transition disabled:opacity-50";
const PRIMARY = `${BUTTON} bg-blue-600 text-white shadow-sm hover:bg-blue-500`;
const SECONDARY = `${BUTTON} border border-border bg-background text-foreground hover:bg-muted`;

const FORMATS: { value: StudioFormat; label: string; hint: string }[] = [
  { value: "satb", label: "SATB choir", hint: "Four voices, words under every part. Pays best: $2.99 a copy, 10 copies at least." },
  { value: "easy_piano", label: "Easy piano", hint: "Tune in the right hand, chords in the left, key with one sharp or flat at most." },
];

const STATUS_LABEL: Record<StudioProject["status"], string> = {
  Draft: "Not read yet",
  Reading: "Reading the song",
  Read: "Read",
  Failed: "Could not read",
};

/** Songs the research found approved on ArrangeMe with few or no arrangements (7 Nov 2026; recheck the upload counts). */
const IDEAS: { song: string; artist: string; format: string; why: string }[] = [
  { song: "Calm Down", artist: "Rema", format: "SATB choir", why: "104 uploads and not one choir version" },
  { song: "Unavailable", artist: "Davido", format: "SATB choir, easy piano", why: "Approved with no arrangements at all" },
  { song: "Free Mind", artist: "Tems", format: "SATB choir, easy piano", why: "Approved with no arrangements at all" },
  { song: "Last Last", artist: "Burna Boy", format: "SATB choir, easy piano", why: "One arrangement in the store" },
  { song: "Water", artist: "Tyla", format: "SATB choir", why: "One SAT choir version, no SATB" },
  { song: "Love Nwantiti", artist: "CKay", format: "SATB choir", why: "No choir version" },
  { song: "Essence", artist: "Wizkid", format: "Easy piano, SATB choir", why: "One upload" },
  { song: "Lonely At The Top", artist: "Asake", format: "Easy piano", why: "One orchestra arrangement only" },
  { song: "Sungba", artist: "Asake", format: "Easy piano", why: "Approved with no arrangements" },
  { song: "Ojuelegba", artist: "Wizkid", format: "Easy piano", why: "Approved with no arrangements" },
  { song: "Commas", artist: "Ayra Starr", format: "Easy piano", why: "Approved with no arrangements" },
  { song: "Imela", artist: "Tim Godfrey / Judikay", format: "SATB choir", why: "Approved worship song, no arrangements; check the writers" },
];

const EMPTY: StudioProjectFields = {
  title: "",
  artist: "",
  writers: "",
  copyrightNotice: "",
  arranger: "NoteFusion Editions",
  format: "satb",
  lyrics: "",
};

function fieldsOf(p: StudioProject): StudioProjectFields {
  return {
    title: p.title,
    artist: p.artist,
    writers: p.writers,
    copyrightNotice: p.copyrightNotice,
    arranger: p.arranger,
    format: p.format,
    lyrics: p.lyrics,
  };
}

function message(err: unknown): string {
  return err instanceof Error ? err.message : "It didn't work. Try again.";
}

export function StudioView() {
  const queryClient = useQueryClient();
  const [selected, setSelected] = useState<string | null>(null);
  const list = useQuery({ queryKey: ["studio-projects"], queryFn: ({ signal }) => getStudioProjects(signal) });
  const create = useMutation({
    mutationFn: () => createStudioProject(EMPTY),
    onSuccess: (p) => {
      void queryClient.invalidateQueries({ queryKey: ["studio-projects"] });
      setSelected(p.id);
    },
  });

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="Publishing studio"
        subtitle="Arrangements for sale on ArrangeMe: read a song once, arrange it, check it against ArrangeMe's rules, download the PDF."
        breadcrumb={["Dashboard", "Publishing studio"]}
        actions={
          <button type="button" onClick={() => create.mutate()} disabled={create.isPending} className={PRIMARY}>
            {create.isPending ? <Loader2 size={16} className="animate-spin" /> : <Plus size={16} />}
            New song
          </button>
        }
      />
      {create.isError && <Note tone="warn">{message(create.error)}</Note>}
      <div className="grid gap-5 lg:grid-cols-[300px_minmax(0,1fr)]">
        <div className="space-y-5">
          <section className="nf-panel p-3" aria-label="Songs">
            <StateView state={list} loadingLabel="Loading songs" isEmpty={(rows) => rows.length === 0}
              emptyMessage="No songs yet" emptyHint="Tap New song, then paste the song's ArrangeMe catalogue entry.">
              {(rows) => (
                <ul className="divide-y divide-border">
                  {rows.map((r) => (
                    <li key={r.id}>
                      <button
                        type="button"
                        onClick={() => setSelected(r.id)}
                        aria-current={selected === r.id}
                        className={`flex w-full min-h-[52px] items-start gap-3 rounded-md px-2 py-2 text-left hover:bg-muted ${selected === r.id ? "bg-brand/10" : ""}`}
                      >
                        <FileMusic size={16} className="mt-0.5 shrink-0 text-muted-foreground" aria-hidden="true" />
                        <span className="min-w-0 flex-1">
                          <span className="block truncate text-sm font-semibold text-foreground">{r.title || "Untitled song"}</span>
                          <span className="block truncate text-xs text-muted-foreground">
                            {[r.artist, r.format === "satb" ? "SATB choir" : "Easy piano", STATUS_LABEL[r.status]].filter(Boolean).join(" · ")}
                          </span>
                        </span>
                        {r.passesRules === true && <Check size={16} className="mt-0.5 text-emerald-600" aria-label="Meets ArrangeMe's rules" />}
                        {r.passesRules === false && <CircleAlert size={16} className="mt-0.5 text-amber-600" aria-label="Fails a rule" />}
                      </button>
                    </li>
                  ))}
                </ul>
              )}
            </StateView>
          </section>
          <Ideas />
        </div>
        {selected ? (
          <Editor key={selected} id={selected} onDeleted={() => setSelected(null)} />
        ) : (
          <div className="nf-panel p-6">
            <EmptyView message="Pick a song or start a new one" hint="Each song keeps its catalogue words, its reading and its latest sheet." />
          </div>
        )}
      </div>
    </div>
  );
}

function Editor({ id, onDeleted }: { id: string; onDeleted: () => void }) {
  const queryClient = useQueryClient();
  const project = useQuery({
    queryKey: ["studio-project", id],
    queryFn: ({ signal }) => getStudioProject(id, signal),
    refetchInterval: (q) => (q.state.data?.status === "Reading" ? 3000 : false),
  });
  const [fields, setFields] = useState<StudioProjectFields | null>(null);
  const [url, setUrl] = useState("");
  const [file, setFile] = useState<File | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const p = project.data;

  // The form starts from the saved song once, then holds the admin's edits.
  useEffect(() => {
    if (p && fields === null) {
      setFields(fieldsOf(p));
      setUrl(p.sourceUrl ?? "");
    }
  }, [p, fields]);

  const dirty = useMemo(() => !!p && !!fields && JSON.stringify(fieldsOf(p)) !== JSON.stringify(fields), [p, fields]);

  function settle(next: StudioProject) {
    queryClient.setQueryData(["studio-project", id], next);
    void queryClient.invalidateQueries({ queryKey: ["studio-projects"] });
  }

  const save = useMutation({
    mutationFn: () => saveStudioProject(id, fields!),
    onSuccess: (next) => {
      settle(next);
      setFields(fieldsOf(next));
      setError(null);
    },
    onError: (e) => setError(message(e)),
  });
  const read = useMutation({
    mutationFn: async () => {
      if (dirty) await saveStudioProject(id, fields!);
      return readStudioSong(id, file ? { file } : { url: url.trim() });
    },
    onSuccess: (next) => {
      settle(next);
      setError(null);
    },
    onError: (e) => setError(message(e)),
  });
  const arrange = useMutation({
    mutationFn: async () => {
      if (dirty) settle(await saveStudioProject(id, fields!));
      return arrangeStudioSong(id);
    },
    onSuccess: (next) => {
      settle(next);
      setFields(fieldsOf(next));
      setError(null);
    },
    onError: (e) => setError(message(e)),
  });
  const remove = useMutation({
    mutationFn: () => deleteStudioProject(id),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["studio-projects"] });
      onDeleted();
    },
    onError: (e) => setError(message(e)),
  });

  // Only while the file is still going up does leaving lose it: past that the server has it, and the read goes on
  // (and is kept) whether or not this page is open.
  const sending = read.isPending;
  useEffect(() => {
    if (!sending) return;
    const warn = (e: BeforeUnloadEvent) => {
      e.preventDefault();
      e.returnValue = "";
    };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [sending]);

  if (!p || !fields) {
    return (
      <div className="nf-panel p-6">
        <StateView state={project} loadingLabel="Loading the song">{() => null}</StateView>
      </div>
    );
  }

  const set = (k: keyof StudioProjectFields) => (e: { target: { value: string } }) => setFields({ ...fields, [k]: e.target.value });
  const busy = save.isPending || read.isPending || arrange.isPending;
  const reading = p.status === "Reading";

  return (
    <div className="space-y-5">
      <section className="nf-panel space-y-3 p-4" aria-labelledby="studio-entry">
        <h2 id="studio-entry" className="text-sm font-semibold text-foreground">1 · The catalogue entry</h2>
        <p className="text-xs text-muted-foreground">
          From the song&rsquo;s ArrangeMe Song Search window, exactly as it is written there. Pick the entry whose writers match the recording.
        </p>
        <div className="grid gap-3 sm:grid-cols-2">
          <Labelled label="Title">
            <input value={fields.title} onChange={set("title")} className={FIELD} placeholder="Calm Down" />
          </Labelled>
          <Labelled label="Artist">
            <input value={fields.artist} onChange={set("artist")} className={FIELD} placeholder="Rema" />
          </Labelled>
        </div>
        <Labelled label="Writer credit, as it is to print">
          <input value={fields.writers} onChange={set("writers")} className={FIELD} placeholder="Words and Music by Divine Ikubor and Andre Robertson" />
        </Labelled>
        <Labelled label="Copyright notice, word for word (goes at the bottom of page 1)">
          <textarea value={fields.copyrightNotice} onChange={set("copyrightNotice")} rows={3} className={`resize-y ${FIELD}`}
            placeholder="Copyright © 2022 … All Rights Reserved. Used by Permission." />
        </Labelled>
        <div className="grid gap-3 sm:grid-cols-2">
          <Labelled label="Arranged by">
            <input value={fields.arranger} onChange={set("arranger")} className={FIELD} />
          </Labelled>
          <fieldset>
            <legend className="text-xs font-medium text-muted-foreground">Format</legend>
            <div className="mt-1 grid grid-cols-2 gap-2">
              {FORMATS.map((f) => (
                <button key={f.value} type="button" aria-pressed={fields.format === f.value}
                  onClick={() => setFields({ ...fields, format: f.value })}
                  className={`min-h-[44px] rounded-lg border px-3 text-sm font-medium ${fields.format === f.value ? "border-brand bg-brand/10 text-brand" : "border-border text-foreground hover:bg-muted"}`}>
                  {f.label}
                </button>
              ))}
            </div>
            <p className="mt-1 text-xs text-muted-foreground">{FORMATS.find((f) => f.value === fields.format)?.hint}</p>
          </fieldset>
        </div>
        {fields.format === "satb" && (
          <Labelled label="Words: spaces between words, hyphens between syllables, _ for a held note">
            <textarea value={fields.lyrics} onChange={set("lyrics")} rows={6} className={`resize-y font-mono ${FIELD}`}
              placeholder={"Ba-by, ca-lm down, ca-lm down _\nGirl this cam-pus…"} />
          </Labelled>
        )}
        <div className="flex flex-wrap items-center justify-between gap-2">
          {confirmDelete ? (
            <button type="button" onClick={() => remove.mutate()} className={`${SECONDARY} text-red-600`}>Delete this song for good</button>
          ) : (
            <button type="button" onClick={() => setConfirmDelete(true)} className={SECONDARY}>
              <Trash2 size={16} /> Delete
            </button>
          )}
          <button type="button" onClick={() => save.mutate()} disabled={!dirty || busy} className={SECONDARY}>
            {save.isPending ? <Loader2 size={16} className="animate-spin" /> : null}
            {dirty ? "Save" : "Saved"}
          </button>
        </div>
      </section>

      <section className="nf-panel space-y-3 p-4" aria-labelledby="studio-read">
        <h2 id="studio-read" className="text-sm font-semibold text-foreground">2 · Read the song</h2>
        <p className="text-xs text-muted-foreground">
          Once per song. It starts the moment no one else is being transcribed and then has the whole engine to itself; a
          whole song takes a few minutes.
        </p>
        <div className="grid gap-3 sm:grid-cols-[minmax(0,1fr)_auto]">
          <input value={url} onChange={(e) => { setUrl(e.target.value); setFile(null); }} inputMode="url" autoCapitalize="none"
            spellCheck={false} placeholder="https://www.youtube.com/watch?v=…" aria-label="Song link" className={FIELD} disabled={reading} />
          <label className={`${SECONDARY} cursor-pointer`}>
            <input type="file" accept="audio/*,video/mp4" className="sr-only" disabled={reading}
              onChange={(e) => { setFile(e.target.files?.[0] ?? null); if (e.target.files?.[0]) setUrl(""); }} />
            {file ? file.name.slice(0, 24) : "Or upload a recording"}
          </label>
        </div>
        <div className="flex flex-wrap items-center gap-3">
          <button type="button" onClick={() => read.mutate()} disabled={busy || reading || (!file && !url.trim())} className={PRIMARY}>
            {read.isPending || reading ? <Loader2 size={16} className="animate-spin" /> : null}
            {p.reading ? "Read it again" : "Read the song"}
          </button>
          <span className="text-sm text-muted-foreground" role="status">
            {read.isPending ? "Sending the song… stay on this page until it is sent" : STATUS_LABEL[p.status]}
            {!read.isPending && p.statusDetail ? `: ${p.statusDetail}` : ""}
          </span>
        </div>
        {reading && (
          <p className="text-xs text-muted-foreground">You can leave this page: the song keeps being read and is kept when it is done.</p>
        )}
        {reading && p.readingPercent != null && (
          <div className="space-y-1">
            <div
              role="progressbar"
              aria-label="How far the song has been read"
              aria-valuemin={0}
              aria-valuemax={100}
              aria-valuenow={p.readingPercent}
              className="h-2 w-full overflow-hidden rounded-full bg-muted"
            >
              <div className="h-full rounded-full bg-blue-600 transition-[width] duration-700" style={{ width: `${p.readingPercent}%` }} />
            </div>
            <p className="text-sm font-semibold tabular-nums text-foreground">{p.readingPercent}%</p>
          </div>
        )}
        {p.reading && (
          <p className="text-xs text-muted-foreground">
            Heard {p.reading.notes} notes and {p.reading.chords} chord changes
            {p.reading.key ? `, in ${p.reading.key}` : ""}
            {p.reading.timeSignature ? `, ${p.reading.timeSignature}` : ""}
            {p.reading.tempo ? `, about ${p.reading.tempo} BPM` : ""}
            {p.reading.seconds ? ` (${Math.round(p.reading.seconds)} s of the song)` : ""}.
          </p>
        )}
      </section>

      <section className="nf-panel space-y-3 p-4" aria-labelledby="studio-sheet">
        <h2 id="studio-sheet" className="text-sm font-semibold text-foreground">3 · Arrange and check</h2>
        <button type="button" onClick={() => arrange.mutate()} disabled={busy || !p.reading} className={PRIMARY}>
          {arrange.isPending ? <Loader2 size={16} className="animate-spin" /> : <Wand2 size={16} />}
          {p.hasSheet ? "Arrange again" : "Arrange"}
        </button>
        {!p.reading && <p className="text-xs text-muted-foreground">Read the song first.</p>}
        {p.hasSheet && <Sheet project={p} />}
      </section>

      {error && <Note tone="warn">{error}</Note>}
      {p.hasSheet && <UploadSteps project={p} />}
    </div>
  );
}

function Sheet({ project: p }: { project: StudioProject }) {
  const [pdfUrl, setPdfUrl] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  const pdf = useQuery({
    queryKey: ["studio-pdf", p.id, p.arrangedAtUtc],
    queryFn: ({ signal }) => getStudioFile(p.id, "pdf", signal),
  });
  useEffect(() => {
    if (!pdf.data) return;
    const objectUrl = URL.createObjectURL(pdf.data);
    setPdfUrl(objectUrl);
    return () => URL.revokeObjectURL(objectUrl);
  }, [pdf.data]);

  async function download(kind: "pdf" | "musicxml") {
    const blob = kind === "pdf" && pdf.data ? pdf.data : await getStudioFile(p.id, kind);
    const a = document.createElement("a");
    const href = URL.createObjectURL(blob);
    a.href = href;
    const stem = (p.title || "arrangement").toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "") || "arrangement";
    a.download = `${stem}-${(p.arrangedFormat ?? p.format).replace("_", "-")}.${kind}`;
    a.click();
    setTimeout(() => URL.revokeObjectURL(href), 1000);
  }

  const must = (p.checks ?? []).filter((c) => c.level === "must");
  const should = (p.checks ?? []).filter((c) => c.level === "should");
  return (
    <div className="space-y-4">
      {p.summary && (
        <p className="text-sm text-foreground">
          {p.summary.key}, {p.summary.timeSignature}, about {p.summary.tempo} BPM · {p.summary.pages} {p.summary.pages === 1 ? "page" : "pages"} ·{" "}
          {Math.round(p.summary.bytes / 1024)} KB{p.arrangedAtUtc ? ` · arranged ${formatRelative(p.arrangedAtUtc, Date.now())}` : ""}
        </p>
      )}
      <div className="grid gap-4 xl:grid-cols-2">
        <div>
          <h3 className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">ArrangeMe&rsquo;s rules</h3>
          <CheckList checks={must} />
          <h3 className="mt-3 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Worth fixing</h3>
          <CheckList checks={should} />
        </div>
        <div className="space-y-2">
          <div className="flex flex-wrap gap-2">
            <button type="button" onClick={() => void download("pdf")} className={SECONDARY}><Download size={16} /> PDF</button>
            <button type="button" onClick={() => void download("musicxml")} className={SECONDARY}><Download size={16} /> MusicXML</button>
            {pdfUrl && (
              <a href={pdfUrl} target="_blank" rel="noreferrer" className={SECONDARY}><ExternalLink size={16} /> Open</a>
            )}
          </div>
          {pdfUrl ? (
            <iframe title="The sheet" src={pdfUrl} className="h-[70dvh] min-h-[420px] w-full rounded-lg border border-border bg-white" />
          ) : (
            <p className="text-xs text-muted-foreground">{pdf.isError ? "Couldn’t load the PDF." : "Loading the PDF…"}</p>
          )}
        </div>
      </div>
      <div>
        <div className="flex items-center justify-between gap-2">
          <h3 className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">Product description (a draft: edit it on ArrangeMe)</h3>
          <button type="button" className={SECONDARY}
            onClick={() => { void navigator.clipboard?.writeText(p.description).then(() => { setCopied(true); setTimeout(() => setCopied(false), 2000); }); }}>
            {copied ? <Check size={16} /> : <Copy size={16} />} {copied ? "Copied" : "Copy"}
          </button>
        </div>
        <p className="mt-2 whitespace-pre-wrap rounded-lg bg-muted/50 p-3 text-sm text-foreground">{p.description}</p>
      </div>
    </div>
  );
}

function CheckList({ checks }: { checks: StudioProject["checks"] }) {
  if (!checks || checks.length === 0) return <p className="mt-1 text-xs text-muted-foreground">None.</p>;
  return (
    <ul className="mt-1 space-y-1.5">
      {checks.map((c) => (
        <li key={c.id} className="flex items-start gap-2 text-sm">
          {c.ok ? (
            <Check size={16} className="mt-0.5 shrink-0 text-emerald-600" aria-label="Passes" />
          ) : (
            <CircleAlert size={16} className="mt-0.5 shrink-0 text-amber-600" aria-label="Needs a look" />
          )}
          <span className="text-foreground">
            {c.label}
            {c.detail && <span className="text-muted-foreground"> · {c.detail}</span>}
          </span>
        </li>
      ))}
    </ul>
  );
}

function UploadSteps({ project: p }: { project: StudioProject }) {
  const choir = (p.arrangedFormat ?? p.format) === "satb";
  const search = `https://www.arrangeme.com/sell/copyrighted/search?q=${encodeURIComponent(p.title)}`;
  return (
    <section className="nf-panel space-y-2 p-4" aria-labelledby="studio-upload">
      <h2 id="studio-upload" className="text-sm font-semibold text-foreground">4 · Upload it on ArrangeMe</h2>
      <ol className="list-decimal space-y-1.5 pl-5 text-sm text-foreground">
        <li>
          Open{" "}
          <a href={search} target="_blank" rel="noreferrer" className="font-medium text-brand underline">ArrangeMe&rsquo;s song search for {p.title || "the song"}</a>{" "}
          and choose the entry whose writers match the credit on the sheet.
        </li>
        <li>Upload the PDF. Look at the preview: Sheet Music Direct shows only the first page.</li>
        <li>
          {choir
            ? "Arrangement type: choral, SATB; difficulty intermediate. Price at the minimum, $2.99 a copy (10 copies at least)."
            : "Arrangement type: easy piano; difficulty beginning. Price $4.99, the usual for easy piano."}
        </li>
        <li>Paste the description above (no emojis, no links) and publish. It is on sale within about three days.</li>
        <li>The arrangement is ArrangeMe-only: never sell or share this PDF anywhere else.</li>
      </ol>
    </section>
  );
}

function Ideas() {
  return (
    <section className="nf-panel space-y-2 p-3" aria-labelledby="studio-ideas">
      <h2 id="studio-ideas" className="px-1 text-sm font-semibold text-foreground">Where the gaps are</h2>
      <p className="px-1 text-xs text-muted-foreground">
        Approved on ArrangeMe with few or no arrangements when we looked (7 Nov 2026). Check the upload count before you start; zero can also mean no one is buying.
      </p>
      <ul className="divide-y divide-border">
        {IDEAS.map((i) => (
          <li key={`${i.song}-${i.artist}`} className="px-1 py-2">
            <a href={`https://www.arrangeme.com/sell/copyrighted/search?q=${encodeURIComponent(i.song)}`} target="_blank" rel="noreferrer"
              className="text-sm font-medium text-foreground hover:underline">
              {i.song} · {i.artist}
            </a>
            <p className="text-xs text-muted-foreground">{i.format}: {i.why}</p>
          </li>
        ))}
      </ul>
    </section>
  );
}

function Labelled({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="block text-xs font-medium text-muted-foreground">
      {label}
      <div className="mt-1">{children}</div>
    </label>
  );
}

function Note({ tone, children }: { tone: "warn"; children: React.ReactNode }) {
  return (
    <div role="alert" className={`flex items-start gap-2 rounded-lg px-3 py-2 text-sm ${tone === "warn" ? "bg-amber-50 text-amber-800 dark:bg-amber-950/40 dark:text-amber-300" : ""}`}>
      <AlertCircle size={16} className="mt-0.5 shrink-0" aria-hidden="true" />
      <span>{children}</span>
    </div>
  );
}
