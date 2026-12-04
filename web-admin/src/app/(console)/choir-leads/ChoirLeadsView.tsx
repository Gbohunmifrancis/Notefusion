"use client";

import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import { Copy, ExternalLink, Mail, PenLine, Search } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";

import {
  CHOIR_LEAD_STATUSES,
  getChoirLeads,
  updateChoirLead,
  type ChoirLead,
  type ChoirLeadFilters,
  type ChoirLeadStatus,
} from "@/api/choirLeads";
import { Badge, type BadgeTone } from "@/components/Badge";
import { Card } from "@/components/Card";
import { PageHeader } from "@/components/PageHeader";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { choirPitch } from "@/lib/choirPitch";
import { useDebounced } from "@/lib/useDebounced";

import { ComposePanel } from "../inbox/ComposePanel";

const SELECT =
  "h-11 w-full rounded-md border border-input bg-transparent px-2.5 text-base text-foreground shadow-xs outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 md:h-9 md:text-sm dark:bg-input/30";

const PRIORITY_TONE: Record<string, BadgeTone> = { High: "success", Medium: "blue", Low: "neutral" };

const STATUS_LABEL = new Map(CHOIR_LEAD_STATUSES.map((s) => [s.value, s.label]));

/**
 * Money › Choir leads: choirs around the world the choir plan may be offered to, from the facts each publishes on its
 * own site. Filter, see who to contact, set a status and keep notes. Nothing is sent by itself: Write opens Mail's own
 * Write with the lead's address and a drafted letter (`choirPitch`, in the lead's language), which the admin reads,
 * edits and sends by hand, one choir at a time; once it is sent the lead is marked Contacted.
 */
export function ChoirLeadsView() {
  const [region, setRegion] = useState("");
  const [status, setStatus] = useState<ChoirLeadStatus | "">("");
  const [priority, setPriority] = useState("");
  const [hasEmail, setHasEmail] = useState<"" | "yes" | "no">("");
  const [search, setSearch] = useState("");
  const [writingTo, setWritingTo] = useState<ChoirLead | null>(null);
  const queryClient = useQueryClient();
  const q = useDebounced(search).trim();

  const filters: ChoirLeadFilters = {
    ...(region ? { region } : {}),
    ...(status ? { status } : {}),
    ...(priority ? { priority } : {}),
    ...(hasEmail ? { hasEmail: hasEmail === "yes" } : {}),
    ...(q ? { q } : {}),
  };
  const state = useQuery({
    queryKey: ["choir-leads", filters],
    queryFn: ({ signal }) => getChoirLeads(filters, signal),
    placeholderData: keepPreviousData,
  });
  const regions = state.data?.byRegion ?? [];

  return (
    <div className="space-y-6">
      <PageHeader
        title="Choir leads"
        subtitle="Choirs the choir plan may be offered to, from what each publishes on its own website. Write opens a drafted letter you read and send yourself."
        breadcrumb={["Money", "Choir leads"]}
      />

      {state.data && (
        <div className="space-y-3">
          <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <Count label="Leads" value={state.data.total} />
            <Count label="With an inbox" value={state.data.withEmail} />
            <Count label="Contacted" value={countOf(state.data.byStatus, "contacted")} />
            <Count
              label="Interested or customer"
              value={countOf(state.data.byStatus, "interested") + countOf(state.data.byStatus, "customer")}
            />
          </div>
          <div className="flex flex-wrap gap-1.5">
            {state.data.byStatus
              .filter((s) => s.count > 0)
              .map((s) => (
                <button
                  key={s.status}
                  type="button"
                  onClick={() => setStatus(status === s.status ? "" : s.status)}
                  className={`min-h-9 rounded-full px-3 text-xs font-medium ring-1 ring-inset transition ${
                    status === s.status
                      ? "bg-brand text-white ring-brand"
                      : "bg-muted text-muted-foreground ring-border hover:text-foreground"
                  }`}
                >
                  {STATUS_LABEL.get(s.status) ?? s.status} · {s.count}
                </button>
              ))}
          </div>
        </div>
      )}

      <Card className="grid gap-3 p-4 sm:grid-cols-2 lg:grid-cols-5">
        <div className="relative sm:col-span-2 lg:col-span-1">
          <Search className="absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted-foreground" />
          <Input
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Name, city or country"
            className="h-11 pl-9 md:h-9"
            aria-label="Search"
          />
        </div>
        <select value={region} onChange={(e) => setRegion(e.target.value)} className={SELECT} aria-label="Region">
          <option value="">Every region</option>
          {regions.map((r) => (
            <option key={r.region} value={r.region}>
              {r.region} ({r.count})
            </option>
          ))}
        </select>
        <select
          value={status}
          onChange={(e) => setStatus(e.target.value as ChoirLeadStatus | "")}
          className={SELECT}
          aria-label="Status"
        >
          <option value="">Every status</option>
          {CHOIR_LEAD_STATUSES.map((s) => (
            <option key={s.value} value={s.value}>
              {s.label}
            </option>
          ))}
        </select>
        <select value={priority} onChange={(e) => setPriority(e.target.value)} className={SELECT} aria-label="Priority">
          <option value="">Every priority</option>
          <option value="High">High</option>
          <option value="Medium">Medium</option>
          <option value="Low">Low</option>
        </select>
        <select
          value={hasEmail}
          onChange={(e) => setHasEmail(e.target.value as "" | "yes" | "no")}
          className={SELECT}
          aria-label="Inbox"
        >
          <option value="">With or without an inbox</option>
          <option value="yes">With an inbox</option>
          <option value="no">Without an inbox</option>
        </select>
      </Card>

      {writingTo?.email && (
        <ComposePanel
          key={writingTo.id}
          initialTo={writingTo.email}
          initialSubject={choirPitch(writingTo).subject}
          initialBody={choirPitch(writingTo).body}
          onClose={() => setWritingTo(null)}
          onSent={() => {
            const lead = writingTo;
            if (lead.status !== "new") return;
            void updateChoirLead(lead.id, { status: "contacted" })
              .then(() => queryClient.invalidateQueries({ queryKey: ["choir-leads"] }))
              .then(() => toast.success(`${lead.name}: marked Contacted`))
              .catch(() => toast.error("Sent, but the lead wasn't marked Contacted. Set its status by hand."));
          }}
        />
      )}

      <Card className="overflow-hidden">
        <StateView
          state={state}
          isEmpty={(d) => d.leads.length === 0}
          emptyMessage="No leads match"
          emptyHint="Loosen a filter or clear the search."
        >
          {(data) => (
            <div>
              <p className="border-b border-border px-4 py-2.5 text-xs text-muted-foreground">
                {data.matching} of {data.total}
              </p>
              <ul className="divide-y divide-border">
                {data.leads.map((lead) => (
                  <LeadRow key={lead.id} lead={lead} onWrite={setWritingTo} />
                ))}
              </ul>
            </div>
          )}
        </StateView>
      </Card>
    </div>
  );
}

function countOf(rows: { status: ChoirLeadStatus; count: number }[], status: ChoirLeadStatus) {
  return rows.find((r) => r.status === status)?.count ?? 0;
}

function Count({ label, value }: { label: string; value: number }) {
  return (
    <Card className="p-4">
      <p className="text-[13px] font-medium text-muted-foreground">{label}</p>
      <p className="mt-2 text-2xl font-semibold leading-none tabular-nums text-foreground">{value}</p>
    </Card>
  );
}

/** One lead: phone first, so its parts stack and sit side by side only from `md` up. */
function LeadRow({ lead, onWrite }: { lead: ChoirLead; onWrite: (lead: ChoirLead) => void }) {
  const queryClient = useQueryClient();
  const [notes, setNotes] = useState(lead.notes ?? "");
  const [saving, setSaving] = useState(false);
  const place = [lead.city, lead.country].filter(Boolean).join(", ");

  async function save(change: { status?: ChoirLeadStatus; notes?: string }) {
    setSaving(true);
    try {
      await updateChoirLead(lead.id, change);
      await queryClient.invalidateQueries({ queryKey: ["choir-leads"] });
      toast.success(change.status ? `Marked ${STATUS_LABEL.get(change.status)}` : "Notes saved");
    } catch (err) {
      toast.error(err instanceof Error ? err.message : "It didn't save. Try again.");
    } finally {
      setSaving(false);
    }
  }

  function copy(email: string) {
    void navigator.clipboard
      .writeText(email)
      .then(() => toast.success("Address copied"))
      .catch(() => toast.error("Couldn't copy it"));
  }

  const notesChanged = notes.trim() !== (lead.notes ?? "");

  return (
    <li className="grid gap-3 px-4 py-4 md:grid-cols-[minmax(0,2fr)_minmax(0,1.4fr)_minmax(0,1.6fr)]">
      <div className="min-w-0 space-y-1">
        <a
          href={lead.website}
          target="_blank"
          rel="noopener noreferrer"
          className="inline-flex items-start gap-1 text-sm font-semibold text-foreground hover:text-brand"
        >
          <span className="break-words">{lead.name}</span>
          <ExternalLink size={12} className="mt-1 shrink-0" aria-hidden="true" />
        </a>
        <p className="text-xs text-muted-foreground">
          {place} · {lead.region}
          {lead.type ? ` · ${lead.type}` : ""}
          {lead.language === "fr" ? " · French" : ""}
        </p>
        <div className="flex flex-wrap gap-1.5">
          <Badge tone={PRIORITY_TONE[lead.priority] ?? "neutral"}>{`${lead.priority} priority`}</Badge>
          {lead.tonicSolfa === "yes" && <Badge tone="blue">Reads solfa</Badge>}
        </div>
        {lead.fit && <p className="text-xs text-muted-foreground">{lead.fit}</p>}
      </div>

      <div className="min-w-0 space-y-2">
        {lead.email ? (
          <>
            <a
              href={`mailto:${lead.email}`}
              className="inline-flex max-w-full items-center gap-1.5 text-sm text-brand hover:underline"
            >
              <Mail size={14} className="shrink-0" aria-hidden="true" />
              <span className="truncate">{lead.email}</span>
            </a>
            <div className="flex flex-wrap gap-2">
              <Button type="button" variant="outline" size="sm" className="min-h-9 gap-1.5" onClick={() => copy(lead.email!)}>
                <Copy size={13} aria-hidden="true" />
                Copy
              </Button>
              <Button type="button" variant="outline" size="sm" className="min-h-9 gap-1.5" onClick={() => {
                  onWrite(lead);
                  window.scrollTo({ top: 0, behavior: "smooth" });
                }}>
                <PenLine size={13} aria-hidden="true" />
                Write
              </Button>
            </div>
          </>
        ) : lead.contactPage ? (
          <a
            href={lead.contactPage}
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex items-center gap-1 text-sm text-brand hover:underline"
          >
            Contact page
            <ExternalLink size={12} aria-hidden="true" />
          </a>
        ) : (
          <p className="text-sm text-muted-foreground">No inbox listed</p>
        )}
        {lead.lastContactedAtUtc && (
          <p className="text-xs text-muted-foreground">
            Contacted {new Date(lead.lastContactedAtUtc).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" })}
          </p>
        )}
      </div>

      <div className="min-w-0 space-y-2">
        <select
          value={lead.status}
          disabled={saving}
          onChange={(e) => void save({ status: e.target.value as ChoirLeadStatus })}
          className={SELECT}
          aria-label={`Status of ${lead.name}`}
        >
          {CHOIR_LEAD_STATUSES.map((s) => (
            <option key={s.value} value={s.value}>
              {s.label}
            </option>
          ))}
        </select>
        <Textarea
          value={notes}
          maxLength={2000}
          onChange={(e) => setNotes(e.target.value)}
          placeholder="Notes"
          aria-label={`Notes on ${lead.name}`}
          className="min-h-11"
        />
        {notesChanged && (
          <div className="flex gap-2">
            <Button type="button" size="sm" className="min-h-9" disabled={saving} onClick={() => void save({ notes: notes.trim() })}>
              Save notes
            </Button>
            <Button type="button" variant="ghost" size="sm" className="min-h-9" onClick={() => setNotes(lead.notes ?? "")}>
              Cancel
            </Button>
          </div>
        )}
      </div>
    </li>
  );
}
