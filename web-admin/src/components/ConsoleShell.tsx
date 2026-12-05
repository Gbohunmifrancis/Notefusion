"use client";

import {
  Activity,
  BookOpenText,
  ChartNoAxesCombined,
  Lightbulb,
  ChevronDown,
  CreditCard,
  Flag,
  Footprints,
  Globe,
  HeartPulse,
  Inbox,
  LayoutDashboard,
  ListMusic,
  LogOut,
  Megaphone,
  FileMusic,
  FileDown,
  MessageSquareHeart,
  MessageCircle,
  MessagesSquare,
  MicVocal,
  MonitorPlay,
  Moon,
  Music2,
  Newspaper,
  NotebookPen,
  Radio,
  SlidersHorizontal,
  Scale,
  ScrollText,
  Search,
  Settings,
  ShieldCheck,
  ShoppingCart,
  Contact,
  Sparkles,
  Sun,
  TicketPercent,
  TrendingUp,
  Users2,
  Webhook,
} from "lucide-react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useTheme } from "next-themes";
import { useEffect, useState } from "react";
import type { FormEvent, ReactNode } from "react";

import { AdvisorBriefCard } from "@/components/AdvisorBriefCard";
import { Avatar } from "@/components/Avatar";
import { useQuery, useQueryClient } from "@tanstack/react-query";

import { getAdminAttention, getSupportUnread, markAdminSeen } from "@/api/endpoints";
import { ConsoleLock } from "@/components/ConsoleLock";
import { LiveNotices } from "@/components/LiveNotices";
import { NotificationBell } from "@/components/NotificationBell";
import { Button } from "@/components/ui/button";
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarInset,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarProvider,
  SidebarTrigger,
  useSidebar,
} from "@/components/ui/sidebar";
import { useAuth } from "@/lib/auth";
import { followLiveFeed } from "@/lib/liveFeed";
import { cn } from "@/lib/utils";

type NavEntry = { to: string; label: string; icon: typeof LayoutDashboard; badge?: string };

/** Always open at the top: where the day starts and the inbox that needs a person. */
const TOP_NAV: NavEntry[] = [
  { to: "/", label: "Overview", icon: LayoutDashboard },
  { to: "/support", label: "Support", icon: MessagesSquare },
];

/** The rest, by what you came to do. A group folds away; the one holding the open page never does. */
const NAV_GROUPS: { key: string; label: string; items: NavEntry[] }[] = [
  {
    key: "people",
    label: "People",
    items: [
      { to: "/users", label: "Users", icon: Users2 },
      { to: "/transcriptions", label: "Transcriptions", icon: Music2 },
      { to: "/activity", label: "Activity", icon: Activity },
      { to: "/sessions", label: "Sessions", icon: MonitorPlay },
      { to: "/feedback", label: "Feedback", icon: MessageSquareHeart },
      { to: "/waitlist", label: "Waitlist", icon: Sparkles },
    ],
  },
  {
    key: "analytics",
    label: "Analytics",
    items: [
      { to: "/advisor", label: "Advisor", icon: Lightbulb },
      { to: "/insights", label: "Insights", icon: ChartNoAxesCombined },
      { to: "/growth", label: "Growth", icon: TrendingUp },
      { to: "/traffic", label: "Traffic", icon: Footprints },
      { to: "/seo", label: "Search & AI", icon: Globe },
      { to: "/export", label: "Export for AI", icon: FileDown },
      { to: "/practice", label: "Practice", icon: MicVocal },
      { to: "/listen", label: "Listen anywhere", icon: Radio },
      { to: "/whatsapp", label: "WhatsApp", icon: MessageCircle },
      { to: "/notes", label: "Notes", icon: NotebookPen },
      { to: "/engine", label: "Engine feedback", icon: SlidersHorizontal },
      { to: "/hymns", label: "Hymns recognised", icon: ListMusic },
    ],
  },
  {
    key: "money",
    label: "Money",
    items: [
      { to: "/payments", label: "Payments", icon: CreditCard },
      { to: "/checkouts", label: "Unpaid checkouts", icon: ShoppingCart },
      { to: "/offers", label: "Offers", icon: TicketPercent },
      { to: "/choir-leads", label: "Choir leads", icon: Contact },
      { to: "/ledger", label: "Ledger", icon: Scale },
      { to: "/webhooks", label: "Webhooks", icon: Webhook },
    ],
  },
  {
    key: "content",
    label: "Content & mail",
    items: [
      { to: "/blog", label: "Blog posts", icon: Newspaper },
      { to: "/blog-analytics", label: "Blog analytics", icon: BookOpenText },
      { to: "/inbox", label: "Mail", icon: Inbox },
      { to: "/social", label: "Social", icon: Megaphone },
      { to: "/studio", label: "Publishing studio", icon: FileMusic },
    ],
  },
  {
    key: "system",
    label: "System",
    items: [
      { to: "/health", label: "System Health", icon: HeartPulse },
      { to: "/security", label: "Security", icon: ShieldCheck },
      { to: "/flags", label: "Feature flags", icon: Flag },
      { to: "/audit-log", label: "Audit Log", icon: ScrollText },
      { to: "/settings", label: "Settings", icon: Settings },
    ],
  },
];

/** The groups folded away in this browser (a convenience: unreadable storage just opens them all). */
const FOLDED_KEY = "nf.console.navFolded";

function useFoldedGroups(): [Set<string>, (key: string) => void] {
  const [folded, setFolded] = useState<Set<string>>(() => new Set());
  useEffect(() => {
    try {
      const stored = JSON.parse(localStorage.getItem(FOLDED_KEY) ?? "[]");
      if (Array.isArray(stored)) setFolded(new Set(stored.filter((k): k is string => typeof k === "string")));
    } catch {
      // Private window or blocked storage: every group open.
    }
  }, []);
  function toggle(key: string) {
    setFolded((current) => {
      const next = new Set(current);
      if (!next.delete(key)) next.add(key);
      try {
        localStorage.setItem(FOLDED_KEY, JSON.stringify([...next]));
      } catch {
        // Kept for this visit only.
      }
      return next;
    });
  }
  return [folded, toggle];
}

/** Support threads with something unread, kept live by the feed's `support` event. */
function useSupportUnread(): number {
  const queryClient = useQueryClient();
  const unread = useQuery({ queryKey: ["support-unread"], queryFn: ({ signal }) => getSupportUnread(signal) });
  useEffect(() => followLiveFeed(() => void queryClient.invalidateQueries({ queryKey: ["support-unread"] }), "support"), [queryClient]);
  return unread.data ?? 0;
}

/**
 * The nav's unread badges: Support's threads, videos ready to post (Social), feedback that wants an answer, mail and
 * payments since this admin last opened Feedback, Mail or Payments, payments that need a look (Payments, until put right),
 * failed webhooks (Webhooks), what is down (System Health, only while it is), and the Advisor's brief (its follow-ups) until they open the Advisor. Kept live by the feed
 * (`support`, `inbox`, `attention`; a payment rings `attention`) and read again every two minutes (a TikTok draft reaching
 * TikTok's inbox is not told live). Opening Feedback, Mail or Payments clears its news, and keeps it clear while the page is open.
 */
function useNavBadges(pathname: string): Record<string, number> {
  const queryClient = useQueryClient();
  const support = useSupportUnread();
  const attention = useQuery({
    queryKey: ["admin-attention"],
    queryFn: ({ signal }) => getAdminAttention(signal),
    refetchInterval: 120_000,
  });
  useEffect(() => {
    const refetch = () => void queryClient.invalidateQueries({ queryKey: ["admin-attention"] });
    const stops = [followLiveFeed(refetch, "attention"), followLiveFeed(refetch, "inbox")];
    return () => stops.forEach((stop) => stop());
  }, [queryClient]);

  const area = isActivePath(pathname, "/feedback")
    ? "feedback"
    : isActivePath(pathname, "/inbox")
      ? "mail"
      : isActivePath(pathname, "/advisor")
        ? "advisor"
        : isActivePath(pathname, "/payments")
          ? "payments"
          : null;
  const here =
    area === "feedback"
      ? attention.data?.feedbackNew ?? 0
      : area === "mail"
        ? attention.data?.mailNew ?? 0
        : area === "advisor"
          ? attention.data?.advisorNew ?? 0
          : area === "payments"
            ? attention.data?.paymentsNew ?? 0
            : 0;
  const waitingHere = here > 0;
  useEffect(() => {
    if (!area) return;
    markAdminSeen(area)
      .then(() => queryClient.invalidateQueries({ queryKey: ["admin-attention"] }))
      .catch(() => {
        // The badge stays until the next look: nothing else depends on it.
      });
  }, [area, waitingHere, queryClient]);

  return {
    "/support": support,
    "/social": attention.data?.socialReady ?? 0,
    "/feedback": attention.data?.feedbackNew ?? 0,
    "/inbox": attention.data?.mailNew ?? 0,
    "/advisor": attention.data?.advisorNew ?? 0,
    "/payments": (attention.data?.paymentsNew ?? 0) + (attention.data?.paymentsNeedLook ?? 0),
    "/webhooks": attention.data?.webhooksFailed ?? 0,
    "/health": attention.data?.health?.length ?? 0,
  };
}

/** "(3) NoteFusion Admin" in the browser tab while anything is unread, so a tab in the background still catches the eye. */
function useTabCount(total: number, pathname: string) {
  useEffect(() => {
    // After the page sets its own title on navigation.
    const timer = setTimeout(() => {
      const base = document.title.replace(/^\(\d+\) /, "");
      document.title = total > 0 ? `(${total}) ${base}` : base;
    }, 0);
    return () => clearTimeout(timer);
  }, [total, pathname]);
}

function isActivePath(pathname: string, to: string): boolean {
  if (to === "/") return pathname === "/";
  return pathname === to || pathname.startsWith(`${to}/`);
}

function userInitials(name: string): string {
  const parts = name.trim().split(/\s+/);
  if (parts.length === 0 || !parts[0]) return "NA";
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
  return (parts[0][0]! + parts[parts.length - 1]![0]!).toUpperCase();
}

/**
 * The console's frame: a sidebar (the app icon, the wordmark, an "Admin" marker, the nav, and who
 * is signed in), a top bar, and the plain page every view sits on.
 *
 * Colours come from the theme tokens in src/app/globals.css, never from a hex here, so Day and
 * Night both follow.
 */
export function ConsoleShell({ children }: { children: ReactNode }) {
  const { user, avatarUrl } = useAuth();
  const router = useRouter();

  function onSearch(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const term = new FormData(event.currentTarget).get("q");
    const query = typeof term === "string" ? term.trim() : "";
    router.push(query ? `/users?q=${encodeURIComponent(query)}` : "/users");
  }

  const firstName = user?.fullName
    ? user.fullName.trim().split(/\s+/)[0]
    : user?.email
    ? user.email.split("@")[0]
    : "Admin";

  return (
    <SidebarProvider>
      <Sidebar collapsible="icon" className="border-r border-sidebar-border">
        <SidebarHeader className="h-14 justify-center border-b border-sidebar-border px-3 py-0">
          <Link
            href="/"
            aria-label="NoteFusion Admin — Overview"
            className="flex items-center gap-2.5 rounded-[8px] px-1.5 py-1 group-data-[collapsible=icon]:justify-center group-data-[collapsible=icon]:px-0"
          >
            {/* The launcher icon itself (web-site/assets/icon-192.png), not a redrawing of it. A
                plain <img>: a 14 KB local PNG at a fixed size gains nothing from next/image. */}
            <img
              src="/brand/app-icon-192.png"
              alt=""
              width={28}
              height={28}
              className="size-7 shrink-0 rounded-[7px]"
            />
            <span className="flex min-w-0 items-center gap-2 group-data-[collapsible=icon]:hidden">
              <span className="font-wordmark text-[17px] leading-none text-foreground">NoteFusion</span>
              <span className="rounded-[5px] border border-border px-1.5 py-px text-[11px] font-medium leading-4 text-muted-foreground">
                Admin
              </span>
            </span>
          </Link>
        </SidebarHeader>

        <ConsoleNav />

        <SidebarFooter className="border-t border-sidebar-border p-2">
          <SignedInCard name={user?.fullName || firstName || "Admin"} email={user?.email ?? ""} />
        </SidebarFooter>
      </Sidebar>

      <SidebarInset className="min-w-0 w-full overflow-x-hidden">
        {/* TOP BAR */}
        <header className="sticky top-0 z-20 flex h-14 items-center border-b border-border bg-background px-4 sm:px-6 lg:px-8">
          <div className="mx-auto flex w-full max-w-7xl items-center">
            <SidebarTrigger className="mr-3 size-8 rounded-[8px] text-muted-foreground hover:bg-accent hover:text-foreground" />

            <form onSubmit={onSearch} className="relative w-full max-w-md">
              <Search
                size={16}
                aria-hidden="true"
                className="pointer-events-none absolute left-3 top-1/2 -translate-y-1/2 text-faint"
              />
              <input
                name="q"
                type="search"
                aria-label="Search users"
                placeholder="Search users, transactions, or anything..."
                className="h-8 w-full rounded-[8px] border border-border bg-card pl-9 pr-3 text-xs text-foreground outline-none transition-colors placeholder:text-faint focus:border-ring sm:text-sm"
              />
            </form>

            <div className="ml-auto flex items-center gap-2">
              <LiveNotices />

              <ThemeToggle />

              <NotificationBell />

              <div className="h-6 w-px bg-border" />

              <div className="flex items-center gap-2.5">
                {avatarUrl ? (
                  <Avatar name={user?.fullName || user?.email || "Admin"} src={avatarUrl} size={32} />
                ) : (
                  <div className="flex size-8 items-center justify-center rounded-full bg-muted text-xs font-medium text-foreground ring-1 ring-inset ring-border">
                    {userInitials(user?.fullName || user?.email || "Admin")}
                  </div>
                )}

                <div className="hidden sm:flex items-center gap-1.5 cursor-pointer">
                  <span className="text-[13px] font-medium text-foreground">{firstName}</span>
                  <ChevronDown size={14} aria-hidden="true" className="text-faint" />
                </div>
              </div>
            </div>
          </div>
        </header>

        <div className="min-h-[calc(100vh-3.5rem)] w-full min-w-0 bg-background px-4 py-6 text-foreground sm:px-6 sm:py-8 lg:px-8">
          <div className="mx-auto w-full min-w-0 max-w-7xl space-y-6">{children}</div>
        </div>
      </SidebarInset>

      <AdvisorBriefCard />
      <ConsoleLock />
    </SidebarProvider>
  );
}

/**
 * One nav entry. The page you are on is a neutral raised row with its icon in brand blue; the
 * rest are quiet until pointed at.
 */
function NavItem({
  to,
  label,
  icon: Icon,
  active,
  badge,
  unread = 0,
}: {
  to: string;
  label: string;
  icon: NavEntry["icon"];
  active: boolean;
  /** A small blue pill after the label ("New"); hidden when the sidebar is folded to icons. */
  badge?: string;
  /** Things waiting here: a solid count after the label, and a dot on the icon when the sidebar is folded to icons. */
  unread?: number;
}) {
  const { setOpenMobile } = useSidebar();
  return (
    <SidebarMenuItem>
      <SidebarMenuButton
        asChild
        isActive={active}
        tooltip={label}
        className={cn(
          "h-8 rounded-[6px] px-2.5 text-[13px] font-medium transition-colors",
          active
            ? "bg-sidebar-accent text-foreground data-[active=true]:bg-sidebar-accent data-[active=true]:font-medium data-[active=true]:text-foreground"
            : "text-muted-foreground hover:bg-sidebar-accent hover:text-foreground",
        )}
      >
        <Link href={to} onClick={() => setOpenMobile(false)} className="flex items-center gap-2.5">
          <span className="relative flex">
            <Icon
              size={16}
              className={active || unread > 0 ? "text-brand" : "text-faint"}
              aria-hidden="true"
            />
            {unread > 0 && (
              <span
                aria-hidden="true"
                className="absolute -top-1 -right-1 hidden size-2 rounded-full bg-brand ring-2 ring-sidebar group-data-[collapsible=icon]:block"
              />
            )}
          </span>
          <span className={unread > 0 ? "text-foreground" : undefined}>{label}</span>
          {unread > 0 ? (
            <span
              className="ml-auto min-w-5 rounded-full bg-brand px-1.5 py-px text-center text-[10.5px] font-semibold text-white tabular-nums group-data-[collapsible=icon]:hidden"
              aria-label={`${unread} unread`}
            >
              {unread > 99 ? "99+" : unread}
            </span>
          ) : (
            badge && (
              <span className="ml-auto rounded-[5px] bg-brand/10 px-1.5 py-px text-[10.5px] font-medium text-brand-deep group-data-[collapsible=icon]:hidden">
                {badge}
              </span>
            )
          )}
        </Link>
      </SidebarMenuButton>
    </SidebarMenuItem>
  );
}

function ConsoleNav() {
  const pathname = usePathname();
  const badges = useNavBadges(pathname);
  useTabCount(Object.values(badges).reduce((a, b) => a + b, 0), pathname);
  const [folded, toggle] = useFoldedGroups();
  const { state, isMobile } = useSidebar();
  // Folded to icons there are no group headings to open, so every icon shows.
  const iconsOnly = !isMobile && state === "collapsed";

  return (
    <SidebarContent className="gap-3 px-2 py-3">
      <SidebarGroup className="p-0">
        <SidebarMenu className="gap-0.5">
          {TOP_NAV.map(({ to, label, icon }) => (
            <NavItem
              key={to}
              to={to}
              label={label}
              icon={icon}
              active={isActivePath(pathname, to)}
              unread={badges[to] ?? 0}
            />
          ))}
        </SidebarMenu>
      </SidebarGroup>

      {NAV_GROUPS.map((group) => {
        const holdsActive = group.items.some((item) => isActivePath(pathname, item.to));
        const open = iconsOnly || holdsActive || !folded.has(group.key);
        // A folded group still shows what waits inside it.
        const waiting = open ? 0 : group.items.reduce((sum, item) => sum + (badges[item.to] ?? 0), 0);
        return (
          <SidebarGroup key={group.key} className="p-0">
            <SidebarGroupLabel asChild className="h-7 px-2.5 text-xs font-medium text-faint">
              <button
                type="button"
                onClick={() => toggle(group.key)}
                disabled={holdsActive}
                aria-expanded={open}
                className="w-full justify-between hover:text-foreground disabled:cursor-default disabled:hover:text-faint"
              >
                <span className="flex items-center gap-1.5">
                  {group.label}
                  {waiting > 0 && (
                    <span className="min-w-4 rounded-full bg-brand px-1 text-center text-[10px] font-semibold text-white tabular-nums">
                      {waiting > 99 ? "99+" : waiting}
                    </span>
                  )}
                </span>
                {!holdsActive && (
                  <ChevronDown
                    aria-hidden="true"
                    className={cn("transition-transform", !open && "-rotate-90")}
                  />
                )}
              </button>
            </SidebarGroupLabel>
            {open && (
              <SidebarMenu className="gap-0.5">
                {group.items.map((item) => (
                  <NavItem
                    key={item.to}
                    to={item.to}
                    label={item.label}
                    icon={item.icon}
                    active={isActivePath(pathname, item.to)}
                    unread={badges[item.to] ?? 0}
                    {...(item.badge ? { badge: item.badge } : {})}
                  />
                ))}
              </SidebarMenu>
            )}
          </SidebarGroup>
        );
      })}
    </SidebarContent>
  );
}

/** Who is at the desk, and the way out. Collapsed to an icon, only the way out stays. */
function SignedInCard({ name, email }: { name: string; email: string }) {
  const { signOut } = useAuth();

  return (
    <div className="flex items-center gap-2.5 rounded-[8px] px-1.5 py-1 group-data-[collapsible=icon]:justify-center group-data-[collapsible=icon]:px-0">
      <div className="flex size-7 shrink-0 items-center justify-center rounded-full bg-muted text-[11px] font-medium text-foreground ring-1 ring-inset ring-border group-data-[collapsible=icon]:hidden">
        {userInitials(name)}
      </div>
      <div className="min-w-0 flex-1 group-data-[collapsible=icon]:hidden">
        <p className="truncate text-[13px] font-medium text-foreground" title={name}>{name}</p>
        {email && <p className="truncate text-xs text-muted-foreground" title={email}>{email}</p>}
      </div>
      <button
        type="button"
        onClick={() => void signOut()}
        aria-label="Sign out"
        title="Sign out"
        className="flex size-8 shrink-0 items-center justify-center rounded-[6px] text-muted-foreground transition-colors hover:bg-sidebar-accent hover:text-foreground"
      >
        <LogOut size={16} aria-hidden="true" />
      </button>
    </div>
  );
}

function ThemeToggle() {
  const { resolvedTheme, setTheme } = useTheme();
  const [mounted, setMounted] = useState(false);

  useEffect(() => setMounted(true), []);

  const dark = resolvedTheme === "dark";
  const label = dark ? "Switch to light mode" : "Switch to dark mode";

  return (
    <Button
      variant="ghost"
      size="icon"
      onClick={() => setTheme(dark ? "light" : "dark")}
      disabled={!mounted}
      className="size-8 shrink-0 text-muted-foreground hover:text-foreground disabled:opacity-100"
      {...(mounted ? { title: label, "aria-label": label } : { "aria-label": "Switch theme" })}
    >
      {mounted ? dark ? <Sun size={16} aria-hidden="true" /> : <Moon size={16} aria-hidden="true" /> : null}
    </Button>
  );
}
