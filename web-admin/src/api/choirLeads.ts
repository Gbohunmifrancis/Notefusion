/**
 * Money › Choir leads: choirs the choir plan may be offered to. The types mirror the C# `ChoirLeadsDto` and
 * `ChoirLeadDto` behind `/api/admin/choir-leads` (camelCase). Change both together. Nothing here sends mail: a status
 * or a note is the admin's own record, written to the audit log as `UpdateChoirLead`.
 */

import { query, request } from "@/api/client";

export type ChoirLeadStatus =
  | "new"
  | "contacted"
  | "replied"
  | "interested"
  | "customer"
  | "notInterested"
  | "optedOut"
  | "bounced";

export const CHOIR_LEAD_STATUSES: { value: ChoirLeadStatus; label: string }[] = [
  { value: "new", label: "New" },
  { value: "contacted", label: "Contacted" },
  { value: "replied", label: "Replied" },
  { value: "interested", label: "Interested" },
  { value: "customer", label: "Customer" },
  { value: "notInterested", label: "Not interested" },
  { value: "optedOut", label: "Opted out" },
  { value: "bounced", label: "Bounced" },
];

export interface ChoirLead {
  id: string;
  name: string;
  type: string | null;
  city: string | null;
  country: string;
  region: string;
  /** "High", "Medium" or "Low". */
  priority: string;
  sings: string | null;
  /** "yes", "no" or "unknown". */
  tonicSolfa: string | null;
  size: string | null;
  website: string;
  contactPage: string | null;
  fit: string | null;
  email: string | null;
  emailFoundOn: string | null;
  language: string | null;
  status: ChoirLeadStatus;
  notes: string | null;
  lastContactedAtUtc: string | null;
  updatedAtUtc: string;
}

export interface ChoirLeads {
  /** Every lead held, whatever the filters. */
  total: number;
  /** Leads matching the filters. */
  matching: number;
  withEmail: number;
  /** Over the whole list. */
  byStatus: { status: ChoirLeadStatus; count: number }[];
  /** Over the whole list. */
  byRegion: { region: string; count: number }[];
  leads: ChoirLead[];
}

export interface ChoirLeadFilters {
  region?: string;
  country?: string;
  status?: ChoirLeadStatus;
  priority?: string;
  hasEmail?: boolean;
  /** Looked for in the name, city and country. */
  q?: string;
}

const base = "/api/admin/choir-leads";

export const getChoirLeads = (filters: ChoirLeadFilters, signal?: AbortSignal) =>
  request<ChoirLeads>(`${base}${query({ ...filters })}`, signal ? { signal } : {});

/** Status and/or notes; what is left out stays, blank notes clear them. Audit `UpdateChoirLead`. */
export const updateChoirLead = (id: string, change: { status?: ChoirLeadStatus; notes?: string }) =>
  request<ChoirLead>(`${base}/${encodeURIComponent(id)}`, { method: "PUT", body: change });
