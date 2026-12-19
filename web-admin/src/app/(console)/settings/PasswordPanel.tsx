"use client";

import { useState } from "react";
import { toast } from "sonner";

import { ApiError } from "@/api/client";
import { changeOwnPassword } from "@/api/endpoints";
import { Card } from "@/components/Card";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { isRemembered, setTokens } from "@/lib/session";

/**
 * The signed-in admin's own password. The server asks for a fresh unlock first (the passkey, for an admin who has
 * one), which stands in for the code the website and the app email; every other session ends with the old password.
 */
export function PasswordPanel() {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function save(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    if (!current) return setError("Enter the password you use now.");
    if (next.length < 8) return setError("Your new password needs at least 8 characters.");
    setBusy(true);
    try {
      const pair = await changeOwnPassword(current, next);
      // Every refresh token was revoked, this console's too: the pair that came back is the one left.
      setTokens(pair.accessToken, pair.refreshToken, isRemembered());
      setCurrent("");
      setNext("");
      toast.success("Password changed. Every other device was signed out.");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Couldn’t change it. Try again.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card title="Password" hint="You confirm it is you with your passkey. Every other device is signed out.">
      <form className="flex flex-col gap-3" onSubmit={(e) => void save(e)} noValidate>
        <div>
          <Label htmlFor="own-current-password">Current password</Label>
          <Input
            id="own-current-password"
            type="password"
            autoComplete="current-password"
            value={current}
            onChange={(e) => setCurrent(e.target.value)}
            className="mt-1.5"
          />
        </div>
        <div>
          <Label htmlFor="own-new-password">New password</Label>
          <Input
            id="own-new-password"
            type="password"
            autoComplete="new-password"
            minLength={8}
            value={next}
            onChange={(e) => setNext(e.target.value)}
            placeholder="At least 8 characters"
            className="mt-1.5"
          />
        </div>
        {error && (
          <p role="alert" className="text-[12.5px] text-destructive">
            {error}
          </p>
        )}
        <div>
          <Button type="submit" disabled={busy || !current || next.length < 8}>
            {busy ? "Changing…" : "Change password"}
          </Button>
        </div>
      </form>
    </Card>
  );
}
