"use client";

import { useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { getWhatsAppAnalytics } from "@/api/endpoints";
import type { WhatsAppAnalytics } from "@/api/types";
import { Badge } from "@/components/Badge";
import { Card } from "@/components/Card";
import { PageHeader } from "@/components/PageHeader";
import { StatStrip, StatTile } from "@/components/StatStrip";
import { StateView } from "@/components/StateView";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { formatCount, formatInstantDateTime } from "@/lib/format";
import { TBODY, TD, TH } from "@/lib/tableClasses";

import { BotSwitches, ContactsCard, ConversationSheet } from "./WhatsAppControls";

/* WhatsApp: whether the number is set up, the bot's switches, who writes to it, what we answered with, and where it went
 * wrong. Numbers come masked; a conversation's words are read only in its sheet, after a fresh unlock, and each look is
 * in the audit log (WhatsAppControls.tsx). */

/** The API's reporting day is West Africa Time, as on the console's other pages. */
const OFFSET_MINUTES = 60;

/** What we sent or what they sent, in the console's words. */
const KINDS: Record<string, string> = {
  text: "Text",
  audio: "Voice note",
  image: "Photo",
  document: "Document",
  interactive: "Button",
  button: "Button",
  welcome: "Welcome",
  help: "Help",
  link: "Account link",
  writing: "Writing it",
  sheet: "Sheet",
  sheet_pdf: "Sheet PDF",
  hymn: "Hymn",
  hymn_none: "No hymn found",
  hymn_match: "Hymn book version",
  hymn_pdf: "Hymn PDF",
  part_track: "Part track",
  part_note: "Part track note",
  carol_pack: "Carol pack offer",
  carol_none: "No carol found",
  ready_template: "Ready (template)",
  reminder: "Reminder",
  reminder_template: "Reminder (template)",
  reminders_on: "Reminders on",
  reminders_off: "Reminders off",
  refused: "Refused",
  job_failed: "Job failed",
  slow_down: "Slow down",
  stop: "Stopped",
  start: "Started",
};

function Setup({ d }: { d: WhatsAppAnalytics }) {
  const status = d.ready ? "On" : d.enabled ? "Switched on, missing a setting" : "Off";
  return (
    <Card title="Set-up" hint="Whether each piece is there; the settings themselves never leave the server.">
      <div className="flex flex-wrap gap-2">
        <Badge tone={d.ready ? "success" : d.enabled ? "warning" : "neutral"}>{status}</Badge>
        <Badge tone={d.readyTemplateSet ? "success" : "neutral"}>
          {d.readyTemplateSet ? "Ready template set" : "No ready template"}
        </Badge>
        <Badge tone={d.reminderTemplateSet ? "success" : "neutral"}>
          {d.reminderTemplateSet ? "Reminder template set" : "No reminder template"}
        </Badge>
      </div>
    </Card>
  );
}

export function WhatsAppView() {
  const [open, setOpen] = useState<string | null>(null);
  const state = useQuery({
    queryKey: ["whatsapp-analytics"],
    queryFn: ({ signal }) => getWhatsAppAnalytics(signal),
  });

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="WhatsApp"
        subtitle="People writing to NoteFusion's WhatsApp number: what they sent, what went back, and where it went wrong."
        breadcrumb={["Dashboard", "Analytics", "WhatsApp"]}
      />
      <StateView state={state} loadingLabel="Loading WhatsApp">
        {(d) => {
          const sentIn = d.days.reduce((n, day) => n + day.in, 0);
          const sentOut = d.days.reduce((n, day) => n + day.out, 0);
          const l = d.limits;
          const heldBack = l ? l.stillWriting + l.previewsBusy + l.partTracks + l.linksRefused + l.hourlyCap : 0;
          return (
            <>
              <div className="grid items-start gap-5 lg:grid-cols-2">
                <Setup d={d} />
                {d.controls && <BotSwitches switches={d.controls} />}
              </div>
              <StatStrip className="xl:grid-cols-3">
                <StatTile
                  label="Contacts"
                  value={formatCount(d.totals.contacts)}
                  sub={`${formatCount(d.totals.linked)} linked · ${formatCount(d.totals.optedOut)} sent STOP · ${formatCount(d.totals.blocked ?? 0)} blocked`}
                  hint="Everyone who has ever messaged the number; linked ones are tied to a NoteFusion account."
                />
                <StatTile
                  label="Messages, 14 days"
                  value={formatCount(sentIn)}
                  sub={`${formatCount(sentOut)} sent back`}
                  hint="Messages people sent, and every message we sent (texts, sheets, PDFs, tracks, templates)."
                />
                <StatTile
                  label="Transcriptions, 14 days"
                  value={formatCount(d.jobs.started)}
                  sub={`${formatCount(d.jobs.replied)} answered · ${formatCount(d.jobs.failed)} failed · ${formatCount(d.jobs.skipped)} skipped · ${formatCount(d.jobs.waiting)} running`}
                  hint="Voice notes, photos, PDFs and song links that became a transcription. Skipped: the person sent STOP, or the 24-hour window closed with no template to send."
                />
                <StatTile
                  label="Sent, 14 days"
                  value={formatCount(d.partTracksSent)}
                  sub={`part tracks · ${formatCount(d.hymnLookups)} hymn lookups · ${formatCount(d.templatesSent)} templates · ${formatCount(d.remindersSent)} reminders`}
                  hint="Templates are the only messages Meta charges for: a ready sheet or a reminder after the 24-hour window."
                />
                <StatTile
                  label="Chat replies, 14 days"
                  value={formatCount(d.chat?.replies ?? 0)}
                  sub={`${formatCount(d.chat?.byClaude ?? 0)} Claude · ${formatCount(d.chat?.byGemini ?? 0)} Gemini · ${formatCount(d.chat?.byRules ?? 0)} rules · ${formatCount(d.chat?.capsReached ?? 0)} day caps reached`}
                  hint="Replies to messages that were not a command, a file, a link or a hymn's name: written by Claude while it is set up, else Gemini, else the fixed rules. What was said is never kept or shown."
                />
                <StatTile
                  label="Playbacks, 14 days"
                  value={formatCount(d.playbacks?.sent ?? 0)}
                  sub={`voice notes · ${formatCount(d.playbacks?.locked ?? 0)} locked · ${formatCount(d.playbacks?.tooLong ?? 0)} too long · ${formatCount(d.playbacks?.failed ?? 0)} failed · ${formatCount(d.playbacks?.dayUsed ?? 0)} day caps`}
                  hint="A sheet's tune sent as a voice note after the sheet, or to play, slow or a part's name. Locked: the week's free sheet got the Pro line instead."
                />
                <StatTile
                  label="Held back, 14 days"
                  value={formatCount(heldBack)}
                  sub={`${formatCount(d.limits?.stillWriting ?? 0)} still writing · ${formatCount(d.limits?.previewsBusy ?? 0)} free tries busy · ${formatCount(d.limits?.partTracks ?? 0)} track caps · ${formatCount(d.limits?.linksRefused ?? 0)} links refused · ${formatCount(d.limits?.hourlyCap ?? 0)} hourly cap`}
                  hint="What WhatsApp's own limits held back, each answered with a line in the chat and nothing charged: one transcription at a time per number, a day's budget of free tries for unlinked numbers, part tracks per number and per account, two numbers per account and one move between accounts in 30 days."
                />
              </StatStrip>
              <ContactsCard onOpen={setOpen} />
              <div className="grid gap-5 lg:grid-cols-2">
                <Card title="A day" hint="UTC days, newest last." bleed>
                  <div className="w-full min-w-0 overflow-x-auto">
                    <Table className="w-full">
                      <TableHeader>
                        <TableRow className="hover:bg-transparent">
                          <TableHead className={TH}>Day</TableHead>
                          <TableHead className={`${TH} text-right`}>In</TableHead>
                          <TableHead className={`${TH} text-right`}>Out</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody className={TBODY}>
                        {d.days.map((day) => (
                          <TableRow key={day.date}>
                            <TableCell className={TD}>{day.date}</TableCell>
                            <TableCell className={`${TD} text-right tabular-nums`}>{formatCount(day.in)}</TableCell>
                            <TableCell className={`${TD} text-right tabular-nums`}>{formatCount(day.out)}</TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </div>
                </Card>
                <Card title="Where it went wrong" hint="Failure codes of the last 14 days, commonest first.">
                  {d.topFailures.length === 0 ? (
                    <p className="text-sm text-muted-foreground">Nothing failed.</p>
                  ) : (
                    <ul className="space-y-2">
                      {d.topFailures.map((f) => (
                        <li
                          key={f.code}
                          className="flex items-center justify-between gap-3 rounded-sm border border-border-light px-3.5 py-3"
                        >
                          <span className="truncate font-mono text-[12px] text-muted-foreground">{f.code}</span>
                          <span className="text-[13px] font-semibold tabular-nums text-foreground">{formatCount(f.count)}</span>
                        </li>
                      ))}
                    </ul>
                  )}
                </Card>
              </div>
              <Card title="Latest conversations" hint="Who wrote last, with the number masked. Tap one to open it." bleed>
                {d.recent.length === 0 ? (
                  <p className="px-5 pb-5 text-sm text-muted-foreground">Nobody has written yet.</p>
                ) : (
                  <div className="w-full min-w-0 overflow-x-auto">
                    <Table className="w-full min-w-[40rem]">
                      <TableHeader>
                        <TableRow className="hover:bg-transparent">
                          <TableHead className={TH}>Contact</TableHead>
                          <TableHead className={TH}>Account</TableHead>
                          <TableHead className={TH}>Last message</TableHead>
                          <TableHead className={TH}>When</TableHead>
                        </TableRow>
                      </TableHeader>
                      <TableBody className={TBODY}>
                        {d.recent.map((c) => (
                          <TableRow
                            key={c.contactId}
                            className="cursor-pointer"
                            tabIndex={0}
                            onClick={() => setOpen(c.contactId)}
                            onKeyDown={(e) => {
                              if (e.key === "Enter" || e.key === " ") {
                                e.preventDefault();
                                setOpen(c.contactId);
                              }
                            }}
                          >
                            <TableCell className={TD}>
                              <p className="font-medium text-foreground">{c.name || "WhatsApp user"}</p>
                              <p className="text-[11.5px] tabular-nums text-faint">{c.number ?? "Username only"}</p>
                            </TableCell>
                            <TableCell className={TD}>
                              {c.optedOut ? (
                                <Badge tone="warning">Sent STOP</Badge>
                              ) : c.linked ? (
                                <Badge tone="success">Linked</Badge>
                              ) : (
                                <span className="text-faint">Not linked</span>
                              )}
                            </TableCell>
                            <TableCell className={TD}>
                              {c.lastKind ? (
                                <>
                                  <span className="text-foreground">{KINDS[c.lastKind] ?? c.lastKind}</span>
                                  <span className="ml-1.5 text-[11px] text-faint">{c.lastDirection === "in" ? "from them" : "from us"}</span>
                                </>
                              ) : (
                                <span className="text-faint">—</span>
                              )}
                            </TableCell>
                            <TableCell className={TD}>{formatInstantDateTime(c.lastAtUtc, OFFSET_MINUTES)}</TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  </div>
                )}
              </Card>
            </>
          );
        }}
      </StateView>
      <ConversationSheet contactId={open} onClose={() => setOpen(null)} />
    </div>
  );
}
