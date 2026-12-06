import { AlertTriangle, Inbox, Loader2 } from "lucide-react";
import type { LucideIcon } from "lucide-react";
import type { ReactNode } from "react";

import { ApiError } from "@/api/client";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { cn } from "@/lib/utils";

/**
 * The three non-success states, in one place so every panel reports them the same way.
 * An empty result and a failed request look identical if you only render `data ?? []`,
 * and on an admin dashboard that difference is the difference between "no signups this
 * week" and "the query broke".
 */

/**
 * What is coming, drawn as its shape: rows of a list (a round mark, a line and a shorter one under it) shimmering
 * until the data lands, never a spinner. `rows` is how many; `shape` "text" draws lines only, for a paragraph or a
 * preview. The label is read out to a screen reader and not shown.
 */
export function LoadingView({
  label = "Loading",
  rows = 5,
  shape = "list",
  className,
}: {
  label?: string;
  rows?: number;
  shape?: "list" | "text";
  className?: string;
}) {
  return (
    <div className={cn("py-3", className)} role="status" aria-live="polite">
      <span className="sr-only">{label}…</span>
      {shape === "text" ? (
        <div className="space-y-2.5" aria-hidden="true">
          {Array.from({ length: rows }, (_, i) => (
            <Skeleton key={i} className="h-3" style={{ width: `${TEXT_WIDTHS[i % TEXT_WIDTHS.length]}%` }} />
          ))}
        </div>
      ) : (
        <ul className="divide-y divide-border/60" aria-hidden="true">
          {Array.from({ length: rows }, (_, i) => (
            <li key={i} className="flex items-center gap-3 py-3">
              <Skeleton className="size-8 shrink-0 rounded-full" />
              <div className="min-w-0 flex-1 space-y-2">
                <Skeleton className="h-3" style={{ width: `${ROW_WIDTHS[i % ROW_WIDTHS.length]}%` }} />
                <Skeleton className="h-2.5 opacity-70" style={{ width: `${ROW_WIDTHS[(i + 2) % ROW_WIDTHS.length]! * 0.6}%` }} />
              </div>
              <Skeleton className="hidden h-3 w-14 shrink-0 sm:block" />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/** Uneven widths, so the shapes read as words rather than a grid of bars. */
const ROW_WIDTHS = [62, 48, 71, 55, 40, 66];
const TEXT_WIDTHS = [96, 88, 92, 70, 84, 58];

/**
 * "Nothing here yet": a quiet icon, the message, and a line on what will fill the space.
 * `compact` drops the padding for a panel that is short to begin with.
 */
export function EmptyView({
  message,
  hint,
  icon: Icon = Inbox,
  compact = false,
}: {
  message: string;
  hint?: string;
  icon?: LucideIcon;
  compact?: boolean;
}) {
  return (
    <div
      className={cn(
        "flex flex-col items-center justify-center gap-2 text-center",
        compact ? "py-6" : "py-12",
      )}
    >
      <Icon size={20} aria-hidden="true" className="mb-1 text-faint" />
      <p className="text-sm font-medium text-foreground">{message}</p>
      {hint && <p className="max-w-sm text-xs text-muted-foreground">{hint}</p>}
    </div>
  );
}

export function ErrorView({
  error,
  onRetry,
  retrying = false,
}: {
  error: Error;
  onRetry?: () => void;
  /** True while the retry is in flight, so the button can say so instead of looking inert. */
  retrying?: boolean;
}) {
  // Surfacing the server's own code makes a report actionable instead of "it broke".
  const code = error instanceof ApiError ? error.code : null;
  const status = error instanceof ApiError ? error.status : null;

  return (
    <div
      className="flex flex-col items-center justify-center gap-2 py-12 text-center"
      role="alert"
    >
      <AlertTriangle size={20} aria-hidden="true" className="mb-1 text-danger" />
      <p className="text-sm font-medium text-foreground">{error.message}</p>
      {code && (
        <p className="font-mono text-xs text-muted-foreground">
          {code}
          {status ? ` · ${status}` : ""}
        </p>
      )}
      {onRetry && (
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={onRetry}
          disabled={retrying}
          className="mt-2 text-xs"
        >
          {retrying && <Loader2 className="animate-spin" aria-hidden="true" />}
          {retrying ? "Retrying…" : "Try again"}
        </Button>
      )}
    </div>
  );
}

/**
 * The slice of a TanStack Query result this needs. Narrow on purpose: `UseQueryResult` is
 * assignable to it, so a page passes its query straight through, but the panels stay testable
 * without a QueryClient and the props say exactly which four fields drive the rendering.
 */
export interface QueryState<T> {
  data: T | undefined;
  error: Error | null;
  /** No data yet — first load, or a reload after the cache was dropped. */
  isPending: boolean;
  /** A request is in flight, including a background refresh over data already on screen. */
  isFetching: boolean;
  refetch: () => void;
}

interface StateViewProps<T> {
  state: QueryState<T>;
  /** Called with the loaded data. Return the panel's real content. */
  children: (data: T) => ReactNode;
  isEmpty?: (data: T) => boolean;
  emptyMessage?: string;
  emptyHint?: string;
  loadingLabel?: string;
}

/** Renders `children(data)` only once there is data, and reports the other states. */
export function StateView<T>({
  state,
  children,
  isEmpty,
  emptyMessage = "Nothing to show yet",
  emptyHint,
  loadingLabel,
}: StateViewProps<T>) {
  if (state.error) {
    return <ErrorView error={state.error} onRetry={state.refetch} retrying={state.isFetching} />;
  }
  // Keeps the previous data visible while a reload is in flight, so the page does not
  // flash its skeleton every time the range changes. `placeholderData: keepPreviousData` on the
  // query does the same thing across a key change; this covers the plain refetch.
  if (state.data === undefined) {
    return state.isPending ? (
      <LoadingView {...(loadingLabel ? { label: loadingLabel } : {})} />
    ) : (
      <EmptyView message={emptyMessage} {...(emptyHint ? { hint: emptyHint } : {})} />
    );
  }
  if (isEmpty?.(state.data)) {
    return <EmptyView message={emptyMessage} {...(emptyHint ? { hint: emptyHint } : {})} />;
  }

  return <>{children(state.data)}</>;
}
