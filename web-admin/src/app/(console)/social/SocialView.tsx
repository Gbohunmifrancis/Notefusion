"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Copy, ExternalLink, ImagePlus, Loader2, RotateCcw, Send, Trash2, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { toast } from "sonner";

import {
  cancelSocialPost,
  connectSocial,
  disconnectSocial,
  getSocial,
  hashtagCount,
  retrySocialPost,
  scheduleSocialPost,
  SOCIAL_ACCEPT,
  SOCIAL_LIMITS,
  uploadSocialMedia,
  type SocialConnection,
  type SocialMedia,
  type SocialPlatform,
  type SocialPost,
  type SocialTarget,
} from "@/api/social";
import { Badge } from "@/components/Badge";
import { Card } from "@/components/Card";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { PageHeader } from "@/components/PageHeader";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { cn } from "@/lib/utils";

const SOCIAL_KEY = ["social"] as const;

/** A time in the admin's own clock: "Mon 3 Nov, 18:30". */
function when(iso: string | null): string {
  if (!iso) return "—";
  return new Date(iso).toLocaleString(undefined, {
    weekday: "short",
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
  });
}

/** `<input type="datetime-local">`'s value for a time, in the admin's own clock. */
function localInput(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

function errorText(error: unknown): string {
  return error instanceof Error ? error.message : "Something went wrong.";
}

export function SocialView() {
  const social = useQuery({
    queryKey: SOCIAL_KEY,
    queryFn: ({ signal }) => getSocial(signal),
    // Posts move on their own (the worker): look again while the page is open.
    refetchInterval: 20_000,
  });

  // Back from a platform's sign-in: say how it went, then tidy the address.
  useEffect(() => {
    const params = new URLSearchParams(window.location.search);
    const connected = params.get("connected");
    const failed = params.get("connectError");
    if (!connected && !failed) return;
    if (connected) toast.success(`${connected === "tiktok" ? "TikTok" : "Instagram"} is connected.`);
    if (failed) toast.error(failed);
    window.history.replaceState(null, "", window.location.pathname);
  }, []);

  return (
    <div className="animate-fade-in space-y-6">
      <PageHeader
        title="Social"
        subtitle="Schedule posts to NoteFusion's Instagram and TikTok. They go out at the time you choose, from here."
        breadcrumb={["Dashboard", "Content & mail", "Social"]}
      />
      <StateView state={social}>
        {(data) => (
          <>
            <Accounts connections={data.connections} />
            <Compose connections={data.connections} />
            <Posts posts={data.posts} />
          </>
        )}
      </StateView>
    </div>
  );
}

// ── Accounts ─────────────────────────────────────────────────────────────────

function Accounts({ connections }: { connections: SocialConnection[] }) {
  const client = useQueryClient();
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);
  const [busy, setBusy] = useState<SocialPlatform | null>(null);

  async function connect(platform: SocialPlatform) {
    setBusy(platform);
    try {
      const { url } = await connectSocial(platform);
      window.location.assign(url);
    } catch (error) {
      toast.error(errorText(error));
      setBusy(null);
    }
  }

  return (
    <Card title="Accounts" hint="NoteFusion's own accounts. Each is connected once, by signing in to it.">
      <ul className="divide-y divide-border">
        {connections.map((c) => (
          <li key={c.platform} className="flex flex-wrap items-center justify-between gap-3 py-3">
            <div className="min-w-0 space-y-1">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium">{c.platform}</span>
                {c.connected ? (
                  <Badge tone="success">{`@${c.handle ?? "connected"}`}</Badge>
                ) : c.ready ? (
                  <Badge tone="neutral">Not connected</Badge>
                ) : (
                  <Badge tone="warning">Not set up</Badge>
                )}
              </div>
              <p className="text-sm text-muted-foreground">
                {!c.ready
                  ? `The server has no ${c.platform} app keys yet (Social__${c.platform === "TikTok" ? "TikTokClientKey" : "InstagramAppId"}).`
                  : c.platform === "TikTok"
                    ? c.mode === "direct"
                      ? "Videos are posted directly. Until TikTok approves the app, they stay private."
                      : "Videos land in the TikTok app's inbox as drafts: open the notification there to add the caption and post."
                    : "Photos, Reels and carousels are posted directly."}
                {c.connected && c.accessExpiresAtUtc ? ` Sign-in renews itself (now until ${when(c.accessExpiresAtUtc)}).` : ""}
              </p>
              {c.lastError ? <p className="text-sm text-warning-deep">Renewal failed: {c.lastError}</p> : null}
            </div>
            <div className="flex gap-2">
              <Button size="sm" variant={c.connected ? "outline" : "default"} disabled={!c.ready || busy !== null}
                onClick={() => void connect(c.platform)}>
                {busy === c.platform ? <Loader2 className="animate-spin" aria-hidden="true" /> : null}
                {c.connected ? "Reconnect" : "Connect"}
              </Button>
              {c.connected ? (
                <Button size="sm" variant="ghost" onClick={() => setConfirm({
                  title: `Disconnect ${c.platform}?`,
                  body: `Scheduled posts to @${c.handle} will fail until it is connected again.`,
                  confirmLabel: "Disconnect",
                  tone: "danger",
                  onConfirm: async () => {
                    client.setQueryData(SOCIAL_KEY, await disconnectSocial(c.platform));
                    toast.success(`${c.platform} is disconnected.`);
                  },
                })}>
                  Disconnect
                </Button>
              ) : null}
            </div>
          </li>
        ))}
      </ul>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </Card>
  );
}

// ── Compose ──────────────────────────────────────────────────────────────────

interface Upload {
  id: string;
  name: string;
  preview: string;
  video: boolean;
  media: SocialMedia | null;
  error: string | null;
}

function Compose({ connections }: { connections: SocialConnection[] }) {
  const client = useQueryClient();
  const input = useRef<HTMLInputElement>(null);
  const [caption, setCaption] = useState("");
  const [files, setFiles] = useState<Upload[]>([]);
  const [platforms, setPlatforms] = useState<SocialPlatform[]>([]);
  const [later, setLater] = useState(false);
  const [at, setAt] = useState(() => localInput(new Date(Date.now() + 60 * 60 * 1000)));
  const [sending, setSending] = useState(false);

  const connected = connections.filter((c) => c.connected).map((c) => c.platform);
  useEffect(() => {
    setPlatforms((chosen) => (chosen.length === 0 ? connected : chosen.filter((p) => connected.includes(p))));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [connected.join(",")]);

  function add(list: FileList | null) {
    if (!list) return;
    for (const file of Array.from(list)) {
      const video = file.type.startsWith("video/");
      const limit = (video ? SOCIAL_LIMITS.videoMb : SOCIAL_LIMITS.imageMb) * 1024 * 1024;
      const upload: Upload = {
        id: crypto.randomUUID(), name: file.name, preview: URL.createObjectURL(file), video, media: null,
        error: file.size > limit ? `Over ${video ? SOCIAL_LIMITS.videoMb : SOCIAL_LIMITS.imageMb} MB` : null,
      };
      setFiles((all) => [...all, upload]);
      if (upload.error) continue;
      uploadSocialMedia(file)
        .then((media) => setFiles((all) => all.map((f) => (f.id === upload.id ? { ...f, media } : f))))
        .catch((error) => setFiles((all) => all.map((f) => (f.id === upload.id ? { ...f, error: errorText(error) } : f))));
    }
    if (input.current) input.current.value = "";
  }

  const uploading = files.some((f) => !f.media && !f.error);
  const ready = files.filter((f) => f.media).map((f) => f.media as SocialMedia);
  const tags = hashtagCount(caption);
  const problems: string[] = [];
  if (platforms.length === 0) problems.push("Choose where it goes.");
  if (ready.length === 0) problems.push("Add a photo or a video.");
  if (ready.length > SOCIAL_LIMITS.files) problems.push(`At most ${SOCIAL_LIMITS.files} files.`);
  if (platforms.includes("TikTok") && (ready.length !== 1 || ready[0]?.kind !== "video"))
    problems.push("TikTok takes one video per post.");
  if (caption.length > SOCIAL_LIMITS.captionChars) problems.push("The caption is too long.");
  if (platforms.includes("Instagram") && tags > SOCIAL_LIMITS.hashtags) problems.push("Instagram takes 30 hashtags at most.");
  if (files.some((f) => f.error)) problems.push("Remove the files that didn't upload.");

  async function submit() {
    setSending(true);
    try {
      await scheduleSocialPost({
        caption,
        mediaKeys: ready.map((m) => m.key),
        platforms,
        scheduledAtUtc: later ? new Date(at).toISOString() : null,
      });
      toast.success(later ? `Scheduled for ${when(new Date(at).toISOString())}.` : "Posting now.");
      files.forEach((f) => URL.revokeObjectURL(f.preview));
      setFiles([]);
      setCaption("");
      await client.invalidateQueries({ queryKey: SOCIAL_KEY });
    } catch (error) {
      toast.error(errorText(error));
    } finally {
      setSending(false);
    }
  }

  if (connected.length === 0) {
    return (
      <Card title="New post">
        <p className="text-sm text-muted-foreground">Connect Instagram or TikTok above to schedule posts.</p>
      </Card>
    );
  }

  return (
    <Card title="New post" hint="Instagram: one photo, one video (a Reel) or a carousel of up to 10. TikTok: one video.">
      <div className="space-y-4">
        <div className="space-y-1.5">
          <Label htmlFor="social-caption">Caption</Label>
          <Textarea id="social-caption" rows={5} value={caption} onChange={(e) => setCaption(e.target.value)}
            placeholder="What it is, in your own words. Hashtags at the end." />
          <p className={cn("text-xs text-muted-foreground",
            (caption.length > SOCIAL_LIMITS.captionChars || tags > SOCIAL_LIMITS.hashtags) && "text-danger-deep")}>
            {caption.length} / {SOCIAL_LIMITS.captionChars} characters · {tags} / {SOCIAL_LIMITS.hashtags} hashtags
          </p>
        </div>

        <div className="space-y-2">
          <Label>Photos and videos</Label>
          <div className="flex flex-wrap gap-3">
            {files.map((f) => (
              <figure key={f.id} className="relative h-28 w-24 overflow-hidden rounded-md border border-border bg-muted">
                {f.video ? (
                  <video src={f.preview} className="h-full w-full object-cover" muted playsInline />
                ) : (
                  // eslint-disable-next-line @next/next/no-img-element
                  <img src={f.preview} alt={f.name} className="h-full w-full object-cover" />
                )}
                <figcaption className="absolute inset-x-0 bottom-0 bg-black/60 px-1 py-0.5 text-[10px] text-white">
                  {f.error ? f.error : f.media ? (f.video ? "Video" : "Photo") : "Uploading…"}
                </figcaption>
                {!f.media && !f.error ? (
                  <Loader2 className="absolute left-1/2 top-1/2 -translate-x-1/2 -translate-y-1/2 animate-spin text-white" aria-hidden="true" />
                ) : null}
                <button type="button" aria-label={`Remove ${f.name}`}
                  className="absolute right-1 top-1 rounded-full bg-black/60 p-1 text-white"
                  onClick={() => {
                    URL.revokeObjectURL(f.preview);
                    setFiles((all) => all.filter((x) => x.id !== f.id));
                  }}>
                  <X className="size-3" aria-hidden="true" />
                </button>
              </figure>
            ))}
            <button type="button" onClick={() => input.current?.click()}
              className="flex h-28 w-24 flex-col items-center justify-center gap-1 rounded-md border border-dashed border-border text-xs text-muted-foreground hover:bg-muted">
              <ImagePlus className="size-5" aria-hidden="true" />
              Add
            </button>
            <input ref={input} type="file" accept={SOCIAL_ACCEPT} multiple hidden onChange={(e) => add(e.target.files)} />
          </div>
          <p className="text-xs text-muted-foreground">
            JPEG, PNG or WebP photos up to {SOCIAL_LIMITS.imageMb} MB; MP4 or MOV videos up to {SOCIAL_LIMITS.videoMb} MB (vertical 9:16 for Reels and TikTok).
          </p>
        </div>

        <fieldset className="space-y-2">
          <legend className="text-sm font-medium">Post to</legend>
          <div className="flex flex-wrap gap-4">
            {connections.map((c) => (
              <label key={c.platform} className={cn("flex items-center gap-2 text-sm", !c.connected && "opacity-50")}>
                <input type="checkbox" disabled={!c.connected} checked={platforms.includes(c.platform)}
                  onChange={(e) => setPlatforms((all) => (e.target.checked ? [...all, c.platform] : all.filter((p) => p !== c.platform)))} />
                {c.platform}
                {c.connected ? <span className="text-muted-foreground">@{c.handle}</span> : null}
              </label>
            ))}
          </div>
        </fieldset>

        <fieldset className="space-y-2">
          <legend className="text-sm font-medium">When</legend>
          <div className="flex flex-wrap items-center gap-4 text-sm">
            <label className="flex items-center gap-2">
              <input type="radio" name="social-when" checked={!later} onChange={() => setLater(false)} />
              Now
            </label>
            <label className="flex items-center gap-2">
              <input type="radio" name="social-when" checked={later} onChange={() => setLater(true)} />
              Later
            </label>
            {later ? (
              <Input type="datetime-local" className="w-auto" value={at} min={localInput(new Date())}
                onChange={(e) => setAt(e.target.value)} aria-label="Date and time, in your own time" />
            ) : null}
          </div>
          {later ? <p className="text-xs text-muted-foreground">In your own time ({Intl.DateTimeFormat().resolvedOptions().timeZone}).</p> : null}
        </fieldset>

        {problems.length > 0 && files.length > 0 ? (
          <ul className="list-disc pl-5 text-sm text-warning-deep">
            {problems.map((p) => <li key={p}>{p}</li>)}
          </ul>
        ) : null}

        <Button disabled={problems.length > 0 || uploading || sending} onClick={() => void submit()}>
          {sending ? <Loader2 className="animate-spin" aria-hidden="true" /> : <Send aria-hidden="true" />}
          {later ? "Schedule" : "Post now"}
        </Button>
      </div>
    </Card>
  );
}

// ── Posts ────────────────────────────────────────────────────────────────────

const STATUS: Record<SocialTarget["status"], { label: string; tone: "neutral" | "blue" | "success" | "warning" | "danger" }> = {
  Pending: { label: "Scheduled", tone: "blue" },
  Processing: { label: "Posting…", tone: "blue" },
  InInbox: { label: "In the TikTok inbox", tone: "warning" },
  Published: { label: "Posted", tone: "success" },
  Failed: { label: "Failed", tone: "danger" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
};

function Posts({ posts }: { posts: SocialPost[] }) {
  const client = useQueryClient();
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);

  async function act(run: () => Promise<SocialPost>, done: string) {
    try {
      await run();
      toast.success(done);
      await client.invalidateQueries({ queryKey: SOCIAL_KEY });
    } catch (error) {
      toast.error(errorText(error));
    }
  }

  if (posts.length === 0) {
    return (
      <Card title="Posts">
        <p className="text-sm text-muted-foreground">Nothing scheduled yet.</p>
      </Card>
    );
  }

  return (
    <Card title="Posts" hint="Newest time first. A post's status moves on by itself.">
      <ul className="divide-y divide-border">
        {posts.map((post) => {
          const pending = post.targets.some((t) => t.status === "Pending");
          const failed = post.targets.some((t) => t.status === "Failed");
          const inbox = post.targets.some((t) => t.status === "InInbox");
          return (
            <li key={post.id} className="flex flex-wrap gap-4 py-4">
              <div className="flex gap-1">
                {post.media.slice(0, 3).map((m) => (
                  <div key={m.key} className="h-16 w-12 overflow-hidden rounded border border-border bg-muted">
                    {m.kind === "video" ? (
                      <video src={m.url} className="h-full w-full object-cover" muted playsInline preload="metadata" />
                    ) : (
                      // eslint-disable-next-line @next/next/no-img-element
                      <img src={m.url} alt="" className="h-full w-full object-cover" />
                    )}
                  </div>
                ))}
              </div>
              <div className="min-w-0 flex-1 space-y-2">
                <p className="text-sm font-medium">{when(post.scheduledAtUtc)}</p>
                <p className="line-clamp-2 text-sm text-muted-foreground">{post.caption || "No caption"}</p>
                <div className="flex flex-wrap gap-2">
                  {post.targets.map((t) => (
                    <span key={t.platform} className="inline-flex items-center gap-1.5">
                      <Badge tone={STATUS[t.status].tone} {...(t.error ? { title: t.error } : {})}>
                        {`${t.platform}: ${STATUS[t.status].label}`}
                      </Badge>
                      {t.permalink ? (
                        <a href={t.permalink} target="_blank" rel="noreferrer" className="text-brand-deep" aria-label={`Open on ${t.platform}`}>
                          <ExternalLink className="size-3.5" aria-hidden="true" />
                        </a>
                      ) : null}
                    </span>
                  ))}
                </div>
                {post.targets.filter((t) => t.error).map((t) => (
                  <p key={t.platform} className="text-xs text-danger-deep">{t.platform}: {t.error}</p>
                ))}
              </div>
              <div className="flex items-start gap-2">
                {inbox ? (
                  <Button size="sm" variant="outline" onClick={() => {
                    void navigator.clipboard.writeText(post.caption);
                    toast.success("Caption copied: paste it in TikTok.");
                  }}>
                    <Copy aria-hidden="true" />
                    Copy caption
                  </Button>
                ) : null}
                {failed ? (
                  <Button size="sm" variant="outline" onClick={() => setConfirm({
                    title: "Try again?",
                    body: "The failed platforms start again from the beginning. If the post did go up there, it will go up twice: check the account first.",
                    confirmLabel: "Retry",
                    onConfirm: async () => act(() => retrySocialPost(post.id), "It will go out again shortly."),
                  })}>
                    <RotateCcw aria-hidden="true" />
                    Retry
                  </Button>
                ) : null}
                {pending ? (
                  <Button size="sm" variant="ghost" onClick={() => setConfirm({
                    title: "Cancel this post?",
                    body: "What hasn't gone out yet won't. Anything already posted stays up.",
                    confirmLabel: "Cancel post",
                    tone: "danger",
                    onConfirm: async () => act(() => cancelSocialPost(post.id), "Cancelled."),
                  })}>
                    <Trash2 aria-hidden="true" />
                    Cancel
                  </Button>
                ) : null}
              </div>
            </li>
          );
        })}
      </ul>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </Card>
  );
}
