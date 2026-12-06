"use client";

import { ChevronDown, LogOut, Monitor, Moon, Sun } from "lucide-react";
import Link from "next/link";
import { useTheme } from "next-themes";
import { DropdownMenu } from "radix-ui";

import { Avatar } from "@/components/Avatar";
import { Icon8, type Icon8Name } from "@/components/Icon8";
import { useAuth } from "@/lib/auth";
import { haptic } from "@/lib/haptics";

/** Where the admin's own things are kept, each with its page's colour icon. */
const LINKS: { href: string; label: string; icon: Icon8Name }[] = [
  { href: "/settings", label: "Settings", icon: "settings" },
  { href: "/security", label: "Security and sessions", icon: "security-shield-green" },
  { href: "/audit-log", label: "Audit log", icon: "scroll" },
];

const THEMES = [
  { value: "light", label: "Day", icon: Sun },
  { value: "dark", label: "Night", icon: Moon },
  { value: "system", label: "System", icon: Monitor },
] as const;

/**
 * The top bar's own corner: the admin's picture and first name open who is signed in, their settings, security and
 * audit log, Day / Night / System, and Sign out. Radix's menu, so it opens from the keyboard, closes on Escape or a
 * click outside, and keeps focus inside while open.
 */
export function ProfileMenu() {
  const { user, avatarUrl, signOut } = useAuth();
  const { theme, setTheme } = useTheme();

  const name = user?.fullName?.trim() || user?.email || "Admin";
  const firstName = user?.fullName ? user.fullName.trim().split(/\s+/)[0] : user?.email?.split("@")[0] ?? "Admin";

  return (
    <DropdownMenu.Root onOpenChange={(open) => open && haptic("tap")}>
      <DropdownMenu.Trigger
        aria-label={`Account: ${name}`}
        className="group flex items-center gap-2 rounded-full p-0.5 pr-1 outline-none transition-colors hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring sm:pr-2.5 data-[state=open]:bg-accent"
      >
        <Face name={name} src={avatarUrl} size={32} />
        <span className="hidden text-[13px] font-medium text-foreground sm:inline">{firstName}</span>
        <ChevronDown
          size={14}
          aria-hidden="true"
          className="hidden text-faint transition-transform duration-200 group-data-[state=open]:rotate-180 sm:block"
        />
      </DropdownMenu.Trigger>

      <DropdownMenu.Portal>
        <DropdownMenu.Content
          align="end"
          sideOffset={8}
          collisionPadding={12}
          className="nf-menu z-50 w-[min(18rem,calc(100vw-1.5rem))] rounded-[14px] border border-border bg-popover p-1.5 text-popover-foreground shadow-lift"
        >
          <div className="flex items-center gap-3 px-2.5 pb-3 pt-2">
            <Face name={name} src={avatarUrl} size={40} />
            <div className="min-w-0">
              <p className="truncate text-sm font-semibold text-foreground" title={name}>
                {name}
              </p>
              {user?.email && (
                <p className="truncate text-xs text-muted-foreground" title={user.email}>
                  {user.email}
                </p>
              )}
              <span className="mt-1 inline-flex rounded-[5px] bg-primary/12 px-1.5 py-px text-[11px] font-medium text-primary">
                Admin
              </span>
            </div>
          </div>

          <DropdownMenu.Separator className="mx-1 my-1 h-px bg-border" />

          {LINKS.map((link) => (
            <DropdownMenu.Item key={link.href} asChild>
              <Link href={link.href} className={ITEM}>
                <Icon8 name={link.icon} size={18} />
                {link.label}
              </Link>
            </DropdownMenu.Item>
          ))}

          <DropdownMenu.Separator className="mx-1 my-1 h-px bg-border" />

          <p className="px-2.5 pb-1 pt-1.5 text-[11px] font-medium uppercase tracking-wide text-faint">Appearance</p>
          <DropdownMenu.RadioGroup value={theme ?? "system"} onValueChange={setTheme} className="grid grid-cols-3 gap-1 px-1 pb-1">
            {THEMES.map(({ value, label, icon: ThemeIcon }) => (
              <DropdownMenu.RadioItem
                key={value}
                value={value}
                onSelect={(event) => event.preventDefault()}
                className="flex cursor-pointer flex-col items-center gap-1 rounded-[9px] border border-transparent py-2 text-xs text-muted-foreground outline-none transition-colors data-[highlighted]:bg-accent data-[highlighted]:text-foreground data-[state=checked]:border-border data-[state=checked]:bg-accent data-[state=checked]:text-foreground"
              >
                <ThemeIcon size={16} aria-hidden="true" />
                {label}
              </DropdownMenu.RadioItem>
            ))}
          </DropdownMenu.RadioGroup>

          <DropdownMenu.Separator className="mx-1 my-1 h-px bg-border" />

          <DropdownMenu.Item onSelect={() => void signOut()} className={`${ITEM} text-destructive data-[highlighted]:text-destructive`}>
            <LogOut size={17} aria-hidden="true" />
            Sign out
          </DropdownMenu.Item>
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
}

const ITEM =
  "flex w-full cursor-pointer items-center gap-2.5 rounded-[9px] px-2.5 py-2 text-[13.5px] text-foreground outline-none transition-colors data-[highlighted]:bg-accent";

function Face({ name, src, size }: { name: string; src: string | null; size: number }) {
  if (src) return <Avatar name={name} src={src} size={size} />;
  const initials = name
    .split(/[\s@.]+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]!.toUpperCase())
    .join("");
  return (
    <span
      className="flex shrink-0 items-center justify-center rounded-full bg-muted font-medium text-foreground ring-1 ring-inset ring-border"
      style={{ width: size, height: size, fontSize: size * 0.36 }}
    >
      {initials || "A"}
    </span>
  );
}
