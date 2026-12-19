"use client";

import { PageHeader } from "@/components/PageHeader";
import { ConsoleNotificationsPanel } from "@/components/ConsoleNotificationsPanel";
import { PasskeysPanel } from "@/components/PasskeysPanel";
import { PhoneCodePanel } from "@/components/PhoneCodePanel";
import { RememberedBrowsersPanel } from "@/components/RememberedBrowsersPanel";

import { ConsoleOwnerPanel } from "./ConsoleOwnerPanel";
import { PasswordPanel } from "./PasswordPanel";

/** The signed-in admin's own settings: notifications, passkeys, the browsers the console remembers and a phone's code. */
export function SettingsView() {
  return (
    <>
      <PageHeader
        title="Settings"
        subtitle="Notifications, and how you sign in to the console."
        breadcrumb={["Dashboard", "Settings", "Security"]}
      />
      <div className="flex max-w-3xl flex-col gap-4">
        <ConsoleNotificationsPanel />
        <ConsoleOwnerPanel />
        <PasswordPanel />
        <PasskeysPanel />
        <RememberedBrowsersPanel />
        <PhoneCodePanel />
      </div>
    </>
  );
}
