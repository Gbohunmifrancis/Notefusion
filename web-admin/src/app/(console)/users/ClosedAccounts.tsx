"use client";

import { useQuery } from "@tanstack/react-query";
import Link from "next/link";

import { getClosedAccounts } from "@/api/endpoints";
import { Badge } from "@/components/Badge";
import { Card } from "@/components/Card";
import { formatInstantDate } from "@/lib/format";
import { getReportingOffset } from "@/lib/reporting";

/**
 * Accounts their owners closed (kept 30 days, in which only an admin can restore one, then erased) and accounts under a
 * legal hold. Nothing shows while there are none. Each opens the account's page, where Restore and Legal hold live.
 */
export function ClosedAccounts() {
  const offset = getReportingOffset();
  const closed = useQuery({ queryKey: ["closed-accounts"], queryFn: ({ signal }) => getClosedAccounts(signal) });
  const rows = closed.data ?? [];
  if (!rows.length) return null;

  return (
    <Card
      title="Closed accounts"
      hint="Closed by their owners: kept 30 days, in which you can restore them, then erased. A legal hold keeps one for as long as it holds."
    >
      <ul className="divide-y divide-border">
        {rows.map((a) => (
          <li key={a.id}>
            <Link
              href={`/users/${a.id}`}
              className="flex min-h-11 flex-wrap items-center justify-between gap-2 py-2.5 text-sm hover:underline"
            >
              <span className="min-w-0">
                <span className="font-semibold">{a.fullName}</span>{" "}
                <span className="text-muted-foreground">{a.email}</span>
              </span>
              <span className="flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground">
                {a.closedAtUtc && <Badge tone="danger">{`Closed ${formatInstantDate(a.closedAtUtc, offset)}`}</Badge>}
                {a.legalHoldAtUtc ? (
                  <Badge tone="danger">Legal hold</Badge>
                ) : (
                  a.eraseAtUtc && <span>Erased {formatInstantDate(a.eraseAtUtc, offset)}</span>
                )}
              </span>
            </Link>
          </li>
        ))}
      </ul>
    </Card>
  );
}
