"use client";

import { useQuery } from "@tanstack/react-query";
import { Banknote, Music2, Play, Radio, Volume2, VolumeX } from "lucide-react";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { toast } from "sonner";

import { getLiveActivity } from "@/api/endpoints";
import { Icon8 } from "@/components/Icon8";
import { Switch } from "@/components/ui/switch";
import type { LiveActivity } from "@/api/types";
import { formatMoney } from "@/lib/format";
import { playJob, playOnline, playPayment } from "@/lib/consoleSounds";
import { haptic } from "@/lib/haptics";
import { followLiveFeed } from "@/lib/liveFeed";

const SOUND_KEY = "notefusion_admin_live_sound";

/**
 * Live notices for the console: a pop-up and a sound of its own for each kind of news (src/lib/consoleSounds.ts):
 * a soft drop when someone comes online, a marimba run when a transcription starts, and a loud cash-register
 * "ka-ching" when a payment goes through (with a buzz on a phone that can). The live endpoint is
 * fetched when its feed says something changed (src/lib/liveFeed.ts), and only what is new since the last
 * look is announced; the first look of a session is taken quietly, so opening the console does not ring for
 * everyone who was already there. The speaker button opens a small menu: sound on or off (remembered on this browser; the pop-ups stay) and
 * a play button for each sound, so an admin learns which is which.
 */
export function LiveNotices() {
  const router = useRouter();
  const [soundOn, setSoundOn] = useState(true);
  const seenOnline = useRef<Set<string> | null>(null);
  const seenJobs = useRef<Set<string> | null>(null);
  const seenPayments = useRef<Set<string> | null>(null);
  const audio = useRef<AudioContext | null>(null);

  useEffect(() => {
    try {
      setSoundOn(localStorage.getItem(SOUND_KEY) !== "off");
    } catch {
      /* private mode: sound on */
    }
    // Browsers only let a page play sound after the person has interacted with it, so the audio
    // context is created (or resumed) on the first click anywhere in the console.
    const unlock = () => {
      try {
        audio.current ??= new AudioContext();
        void audio.current.resume();
      } catch {
        /* no Web Audio: pop-ups only */
      }
    };
    window.addEventListener("pointerdown", unlock, { once: true });
    return () => window.removeEventListener("pointerdown", unlock);
  }, []);

  const live = useQuery({
    queryKey: ["live-activity"],
    queryFn: ({ signal }) => getLiveActivity(signal),
    retry: false,
  });

  // Fetched again when the feed says something changed, in a hidden tab too (the ka-ching still rings).
  const refetch = useRef(live.refetch);
  useEffect(() => {
    refetch.current = live.refetch;
  });
  useEffect(() => followLiveFeed(() => void refetch.current()), []);

  useEffect(() => {
    if (!live.data) return;
    announce(live.data);
    // announce reads refs and the latest soundOn; it runs once per fresh payload.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [live.data]);

  /** Plays one of the three sounds while sound is on and the browser has let the page make one. */
  function ring(kind: "online" | "job" | "payment", force = false) {
    if ((!soundOn && !force) || !audio.current || audio.current.state !== "running") return;
    const play = kind === "online" ? playOnline : kind === "job" ? playJob : playPayment;
    play(audio.current);
  }

  function announce(data: LiveActivity) {
    const onlineIds = new Set(data.online.map((u) => u.id));
    const jobIds = new Set(data.transcribing.map((j) => j.jobId));
    const payments = data.payments ?? [];
    const paymentIds = new Set(payments.map((p) => p.id));

    // First look: remember, say nothing.
    if (seenOnline.current === null || seenJobs.current === null || seenPayments.current === null) {
      seenOnline.current = onlineIds;
      seenJobs.current = jobIds;
      seenPayments.current = paymentIds;
      return;
    }

    // Money first: it is the one alert that should never be lost in a burst.
    const paid = payments.filter((p) => !seenPayments.current!.has(p.id));
    for (const id of paymentIds) seenPayments.current.add(id);
    for (const p of paid) {
      toast.success(`${p.fullName || p.email || "Someone"} paid ${formatMoney(p.amountMinor, p.currency)}`, {
        description: p.planName,
        duration: 15_000,
        icon: <Banknote size={16} className="text-emerald-600" />,
        action: { label: "View", onClick: () => router.push(`/users/${p.userId}`) },
      });
    }
    if (paid.length) {
      ring("payment");
      haptic("success");
    }

    const arrived = data.online.filter((u) => !seenOnline.current!.has(u.id));
    const started = data.transcribing.filter((j) => !seenJobs.current!.has(j.jobId) && !j.finished);
    seenOnline.current = onlineIds;
    for (const id of jobIds) seenJobs.current.add(id);

    // A burst (a deploy, a returning network) becomes one summary, not a stack of pop-ups.
    if (arrived.length > 3) {
      toast(`${arrived.length} people came online`, { icon: <Radio size={16} className="text-emerald-500" /> });
    } else {
      for (const u of arrived) {
        toast(`${u.fullName || u.email} came online`, {
          description: u.email,
          icon: <span className="block h-2.5 w-2.5 rounded-full bg-emerald-500" />,
          action: { label: "View", onClick: () => router.push(`/users/${u.id}`) },
        });
      }
    }
    if (arrived.length) ring("online");

    for (const j of started.slice(0, 3)) {
      const who = j.preview ? "Someone on the website" : j.fullName || j.email || "A user";
      toast(`${who} is transcribing`, {
        description: j.preview ? `A free preview · ${j.kind}` : `${j.kind}${j.email ? ` · ${j.email}` : ""}`,
        icon: <Music2 size={16} className="text-blue-600" />,
        ...(j.userId ? { action: { label: "Journey", onClick: () => router.push(`/activity/journey?userId=${j.userId}`) } } : {}),
      });
    }
    if (started.length > 3) toast(`${started.length - 3} more transcriptions started`);
    if (started.length) ring("job");
  }

  function setSound(next: boolean) {
    setSoundOn(next);
    try {
      localStorage.setItem(SOUND_KEY, next ? "on" : "off");
    } catch {
      /* private mode */
    }
    if (next) wake();
  }

  function wake() {
    try {
      audio.current ??= new AudioContext();
      void audio.current.resume();
    } catch {
      /* no Web Audio */
    }
  }

  /** A preview from the menu: the click itself unlocks the audio, so it plays even before any other tap. */
  async function preview(kind: "online" | "job" | "payment") {
    wake();
    try {
      await audio.current?.resume();
    } catch {
      /* no Web Audio */
    }
    ring(kind, true);
    if (kind === "payment") haptic("success");
  }

  const online = live.data?.online.length ?? 0;
  return (
    <div className="flex items-center gap-1.5">
      <span
        className="hidden items-center gap-1.5 rounded-full bg-emerald-50 px-2.5 py-1 text-xs font-medium text-emerald-700 sm:inline-flex dark:bg-emerald-950/50 dark:text-emerald-400"
        title="Accounts seen in the last five minutes"
      >
        <span className="relative flex h-2 w-2">
          {online > 0 && <span className="absolute inline-flex h-full w-full rounded-full bg-emerald-400 opacity-75 motion-safe:animate-ping" />}
          <span className="relative inline-flex h-2 w-2 rounded-full bg-emerald-500" />
        </span>
        {online} online
      </span>
      <SoundMenu soundOn={soundOn} onSound={setSound} onPreview={(kind) => void preview(kind)} />
    </div>
  );
}

const SOUNDS: { kind: "online" | "job" | "payment"; label: string; what: string; icon: string }[] = [
  { kind: "online", label: "Someone came online", what: "A soft drop", icon: "online" },
  { kind: "job", label: "A transcription started", what: "A marimba run", icon: "musical-notes" },
  { kind: "payment", label: "A payment", what: "Ka-ching", icon: "cash-register" },
];

/** The speaker: a menu with sound on or off and a play button for each of the three sounds. */
function SoundMenu({
  soundOn,
  onSound,
  onPreview,
}: {
  soundOn: boolean;
  onSound: (on: boolean) => void;
  onPreview: (kind: "online" | "job" | "payment") => void;
}) {
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const away = (event: PointerEvent) => {
      if (box.current && event.target instanceof Node && !box.current.contains(event.target)) setOpen(false);
    };
    const key = (event: KeyboardEvent) => event.key === "Escape" && setOpen(false);
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", key);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", key);
    };
  }, [open]);

  return (
    <div ref={box} className="relative">
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        aria-expanded={open}
        aria-haspopup="true"
        aria-label={soundOn ? "Live alert sounds: on" : "Live alert sounds: off"}
        title={soundOn ? "Live alerts: sound on" : "Live alerts: sound off"}
        className="nf-press flex size-8 items-center justify-center rounded-[8px] text-muted-foreground transition-colors hover:bg-accent hover:text-foreground"
      >
        {soundOn ? <Volume2 size={16} aria-hidden="true" /> : <VolumeX size={16} aria-hidden="true" />}
      </button>
      {open && (
        <div
          role="dialog"
          aria-label="Live alert sounds"
          className="nf-pop fixed inset-x-4 top-14 z-50 rounded-[12px] sm:absolute sm:inset-x-auto sm:right-0 sm:top-10 sm:w-72 border border-border bg-popover p-2 text-popover-foreground shadow-lg"
        >
          <div className="flex items-center justify-between gap-3 px-2 py-1.5">
            <span className="text-sm font-medium">Sounds</span>
            <Switch checked={soundOn} onCheckedChange={onSound} aria-label="Live alert sounds" />
          </div>
          <p className="px-2 pb-2 text-xs text-muted-foreground">Each kind of news has its own sound. Tap one to hear it.</p>
          <ul className="space-y-0.5">
            {SOUNDS.map((s) => (
              <li key={s.kind}>
                <button
                  type="button"
                  onClick={() => onPreview(s.kind)}
                  className="nf-press flex w-full items-center gap-3 rounded-[8px] px-2 py-2 text-left transition-colors hover:bg-accent"
                >
                  <Icon8 name={s.icon} size={22} />
                  <span className="min-w-0 flex-1">
                    <span className="block text-[13px] font-medium text-foreground">{s.label}</span>
                    <span className="block text-xs text-muted-foreground">{s.what}</span>
                  </span>
                  <Play size={14} aria-hidden="true" className="text-brand" />
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}
