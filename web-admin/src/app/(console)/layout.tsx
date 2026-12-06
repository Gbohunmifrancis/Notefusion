"use client";

import { usePathname, useRouter } from "next/navigation";
import { useEffect } from "react";
import type { ReactNode } from "react";

import { Skeleton } from "@/components/ui/skeleton";
import { ConsoleShell } from "@/components/ConsoleShell";
import { useAuth } from "@/lib/auth";
import { isAdmin } from "@/lib/session";

/**
 * The gate, and the shell every console page sits inside.
 *
 * The gate hides the dashboard from someone who is not signed in as an admin; it does not protect
 * the data. The API enforces the Admin policy on every request, so editing localStorage to get past
 * this buys a 403 from the server, not analytics.
 *
 * It wraps the layout rather than each page, so a route added under `(console)` inherits it instead
 * of shipping unprotected because someone forgot the wrapper.
 *
 * The redirect happens in an effect and only once `ready` is true. `user === null` means two
 * different things before and after the stored session has been read — "nobody is signed in" and
 * "we have not looked yet" — and redirecting on the first would bounce every signed-in admin to
 * /login on load. Until then this renders a spinner rather than nothing: the server render always
 * lands in that state, so an empty body is what the operator would otherwise stare at until
 * hydration finishes.
 */
export default function ConsoleLayout({ children }: { children: ReactNode }) {
  const { user, ready } = useAuth();
  const router = useRouter();
  const pathname = usePathname();

  const allowed = isAdmin(user);

  useEffect(() => {
    // The attempted path rides along so sign-in can return the admin to it.
    if (ready && !allowed) router.replace(`/login?next=${encodeURIComponent(pathname)}`);
  }, [ready, allowed, pathname, router]);

  if (!allowed) {
    return (
      // The console's own frame in outline (sidebar, top bar, a heading and cards) while the sign-in is read.
      <div className="flex min-h-screen bg-background" role="status" aria-label="Loading">
        <div className="hidden w-64 shrink-0 space-y-3 border-r border-border p-4 md:block" aria-hidden="true">
          <Skeleton className="h-7 w-32" />
          {Array.from({ length: 9 }, (_, i) => (
            <Skeleton key={i} className="h-5" style={{ width: `${60 + ((i * 17) % 30)}%` }} />
          ))}
        </div>
        <div className="flex-1" aria-hidden="true">
          <div className="flex h-14 items-center gap-3 border-b border-border px-6">
            <Skeleton className="h-8 w-48" />
            <Skeleton className="ml-auto size-8 rounded-full" />
          </div>
          <div className="mx-auto max-w-7xl space-y-6 p-6 sm:p-8">
            <Skeleton className="h-8 w-56" />
            <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
              {Array.from({ length: 4 }, (_, i) => (
                <Skeleton key={i} className="h-24 rounded-[14px]" />
              ))}
            </div>
            <Skeleton className="h-72 rounded-[14px]" />
          </div>
        </div>
      </div>
    );
  }

  return <ConsoleShell>{children}</ConsoleShell>;
}
