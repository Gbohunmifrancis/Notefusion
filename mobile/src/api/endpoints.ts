import { api, refreshIfDue } from "./client";
import { emitSheetEvent, libraryChanged, sheetSaved } from "../lib/sheetEvents";
import { practiceProgressFresh } from "../lib/freshness";
import type { SeasonName } from "../lib/season";
import type {
  AdminLedgerRow,
  SupportMessage,
  SupportThread,
  AdminPaymentDetail,
  AdminPaymentRow,
  AdminReconcileResult,
  AdminUserDetail,
  AdminUserRow,
  AdminWebhookEventDetail,
  AdminWebhookEventRow,
  AdsCheck,
  AnalyticsOverview,
  AppSeason,
  FeatureFlag,
  FeatureFlagChange,
  Growth,
  LiveActivity,
  PaymentAlertSettings,
  TestPaymentAlert,
  AdminCodeSent,
  AdminPhoneSetUp,
  AdminPhoneSession,
  AppVersionInfo,
  BillingInterval,
  CarolsPath,
  CheckoutExit,
  CheckoutExitRequest,
  CheckoutSession,
  ClaimedPreview,
  Choir,
  ChoirLeague,
  Drill,
  EmailPreferences,
  HelpImprove,
  SecurityCodes,
  WhatsAppLink,
  UserTipState,
  ChoirMember,
  ChoirSheet,
  ChordSymbol,
  ClearStalePaymentsResult,
  GradeResult,
  GradeTarget,
  HarmonisedSheet,
  LinkInfo,
  LoginResponse,
  MyProfile,
  NoteEvent,
  PagedResult,
  PaymentOpsSummary,
  Plan,
  PracticeMode,
  PracticeModeGrade,
  PracticeTip,
  PracticeGame,
  PracticeGameGrade,
  PracticeGameId,
  PracticeModeId,
  PracticeProgress,
  PracticeReminders,
  PracticeTrack,
  ReferralStatus,
  ReferralValidation,
  RegistrationResponse,
  SavedTranscription,
  ShareLink,
  SharedSheet,
  Subscription,
  SystemAnnouncement,
  SystemHealth,
  TokenPairResponse,
  TranscriptionJob,
  TranscriptionPart,
  TransposedSheet,
  VoiceRange,
  WarmUp,
  AppEventsRequest,
  AppEventsResult,
  AssistantConversation,
  AssistantHome,
  AssistantThread,
  AssistantTurn,
  GrooveRequest,
  MusicGrooveStatus,
  MusicHome,
  MusicId,
  MusicSong,
  SongRequest,
} from "./types";

/** Typed wrappers over the C# Web API endpoints. One function per route. */

export const authApi = {
  /**
   * Creates the account and mails a six-digit code. Returns no session — the caller
   * must send the returned email to `verifyEmail` with the code before there are tokens.
   * `referralCode` is the singer whose invite brought this account, when one did.
   */
  register: (fullName: string, email: string, password: string, referralCode?: string) =>
    api
      .post<RegistrationResponse>("/api/auth/register", {
        fullName,
        email,
        password,
        source: "mobile",
        ...(referralCode ? { referralCode } : {}),
      })
      .then((r) => r.data),

  /** Exchanges a sign-up code for the session `register` withheld. */
  verifyEmail: (email: string, code: string) =>
    api
      .post<LoginResponse>("/api/auth/verify-email", { email, code })
      .then((r) => r.data),

  /**
   * Asks for another code. Succeeds whether or not one was actually sent — the server
   * refuses to say whether the address is registered, or whether the 60-second cooldown
   * swallowed the request, so the countdown the user sees is ours to run.
   */
  resendVerification: (email: string) =>
    api
      .post("/api/auth/resend-verification", { email })
      .then(() => undefined),

  login: (email: string, password: string) =>
    api
      .post<LoginResponse>("/api/auth/login", { email, password })
      .then((r) => r.data),

  /**
   * Signs in with a Google ID token. Serves sign-up and sign-in alike — the server
   * creates the account the first time it sees the Google subject. `referralCode` is
   * the singer whose invite brought this account, when one did and the account is new.
   */
  google: (idToken: string, referralCode?: string) =>
    api
      .post<LoginResponse>("/api/auth/google", {
        idToken,
        ...(referralCode ? { referralCode } : {}),
      })
      .then((r) => r.data),

  logout: (refreshToken: string) =>
    api.post("/api/auth/logout", { refreshToken }).then(() => undefined),

  /** Returns a fresh pair: the server revokes every other session, this one's refresh token included. */
  changePassword: (currentPassword: string, newPassword: string) =>
    api
      .post<TokenPairResponse>("/api/auth/change-password", { currentPassword, newPassword })
      .then((r) => r.data),

  forgotPassword: (email: string) =>
    api.post("/api/auth/forgot-password", { email }).then((r) => r.data),
};

export const meApi = {
  get: () => api.get<MyProfile>("/api/me").then((r) => r.data),
  update: (fullName: string) =>
    api.put<MyProfile>("/api/me", { fullName }).then((r) => r.data),

  /**
   * Uploads a new avatar. Multipart to our own API, which resizes it and forwards it to
   * Cloudflare R2 with server-side credentials — the app never holds a storage key.
   *
   * Same FormData shape and the same Content-Type caveat as transcriptionsApi.submit:
   * let React Native set the header so the multipart boundary is included.
   */
  uploadPicture: (fileUri: string, fileName: string, mimeType: string) => {
    const form = new FormData();
    form.append("image", {
      uri: fileUri,
      name: fileName,
      type: mimeType,
    } as unknown as Blob);

    return api
      .post<MyProfile>("/api/me/picture", form, { timeout: 60_000 })
      .then((r) => r.data);
  },

  /** Clears the avatar; the app falls back to initials. */
  removePicture: () =>
    api.delete<MyProfile>("/api/me/picture").then((r) => r.data),

  /**
   * Closes the account and deletes its library. The server re-checks the proof rather
   * than trusting the access token: pass a password, or — for Google accounts, which
   * have none — a freshly obtained Google ID token.
   */
  remove: (proof: { password: string } | { googleIdToken: string }) =>
    api.delete("/api/me", { data: proof }).then(() => undefined),

  /** The "Notes and offers from NoteFusion" email switch (the same opt-out the email's unsubscribe link records). */
  emailPreferences: () =>
    api.get<EmailPreferences>("/api/me/email-preferences").then((r) => r.data),
  setEmailPreferences: (prefs: EmailPreferences) =>
    api.put<EmailPreferences>("/api/me/email-preferences", prefs).then((r) => r.data),

  /** "Security codes on WhatsApp too": a password reset's code also goes to the linked WhatsApp number. */
  securityCodes: () => api.get<SecurityCodes>("/api/me/security-codes").then((r) => r.data),
  setSecurityCodes: (enabled: boolean) =>
    api.put<SecurityCodes>("/api/me/security-codes", { enabled }).then((r) => r.data),

  /** The account's WhatsApp number (masked) and its latest change, which Home tells once (`lib/whatsAppChange`). */
  whatsApp: () => api.get<WhatsAppLink>("/api/whatsapp/me").then((r) => r.data),

  /** "Help improve NoteFusion": off unless turned on; off deletes every recording kept. */
  helpImprove: () => api.get<HelpImprove>("/api/me/help-improve").then((r) => r.data),
  setHelpImprove: (helpImprove: boolean) =>
    api.put<HelpImprove>("/api/me/help-improve", { helpImprove }).then((r) => r.data),

  /**
   * "Tips for you": Home's one suggestion from the account's own activity, and the account's switch for it. `path` is
   * `lib/userTip` `tipPath`, which asks for the WhatsApp tip too until it is put away on this phone.
   */
  tip: (path = "/api/me/tip") => api.get<UserTipState>(path).then((r) => r.data),
  setTips: (enabled: boolean, path = "/api/me/tip") => api.put<UserTipState>(path, { enabled }).then((r) => r.data),
};

/** The answers to "where did you hear about us?" the API accepts (UserFeedback.HeardAboutSources). */
export type HeardAboutSource =
  | "friend" | "church" | "whatsapp" | "instagram" | "tiktok" | "youtube"
  | "facebook" | "x" | "google" | "play_store" | "other";

/** Feedback categories the API accepts (UserFeedback.Categories). */
export type FeedbackCategory = "bug" | "idea" | "accuracy" | "payments" | "other";

export interface FeedbackSubmission {
  kind: "feedback" | "rating" | "rating_dismissed" | "heard_about" | "transcription";
  rating?: number;
  /** A feedback message's category, or what was off about a transcription (`lib/verdict` VerdictIssue). */
  category?: FeedbackCategory | "notes" | "key" | "rhythm" | "missing";
  /** The job a transcription verdict is about. */
  jobId?: string;
  message?: string;
  source?: HeardAboutSource;
  client?: "app";
  appVersion?: string;
  screen?: string;
}

export const feedbackApi = {
  /** Which prompts are due for this account in the app: the API owns the rules. */
  prompts: () =>
    api
      .get<{ askHeardAbout: boolean; askRating: boolean }>("/api/feedback/prompts", { params: { client: "app" } })
      .then((r) => r.data),
  submit: (body: FeedbackSubmission) => api.post("/api/feedback", body).then(() => undefined),
};

/** Live support: the account's one thread (the same on the web), a message, and its stream (`/api/support/events`). */
export const supportApi = {
  thread: () => api.get<SupportThread>("/api/support/thread").then((r) => r.data),
  /** The customer is typing: the team's console shows it. At most every 3 s while typing; nothing comes of a failure. */
  typing: () => api.post("/api/support/typing").then(() => undefined),
  send: (body: string, path?: string) =>
    api.post<SupportMessage>("/api/support/messages", { body, source: "app", path: path ?? null }).then((r) => r.data),
  /**
   * A message carrying a picture from the gallery (a JPEG, PNG or WebP, 5 MB at most) and optional words, multipart as
   * Notes' page goes. The server reads the bytes for what they are and keeps only a JPEG it makes of them.
   */
  sendPicture: async (picture: { uri: string; name: string }, body: string, path?: string) => {
    await refreshIfDue();
    const form = new FormData();
    form.append("picture", pagePart(picture.uri, picture.name));
    if (body) form.append("body", body);
    form.append("source", "app");
    if (path) form.append("path", path);
    return api.post<SupportMessage>("/api/support/pictures", form, { timeout: 120_000 }).then((r) => r.data);
  },
};

/** A photo or PDF of a page for Notes, as a multipart part: the server reads its kind off the name (jpg, png, webp, pdf). */
function pagePart(fileUri: string, fileName: string): Blob {
  const ext = fileName.split(".").pop()?.toLowerCase() ?? "";
  const mime =
    ext === "pdf" ? "application/pdf" : ext === "png" ? "image/png" : ext === "webp" ? "image/webp" : "image/jpeg";
  return { uri: fileUri, name: fileName, type: mime } as unknown as Blob;
}

/**
 * Notes, the music assistant (`api/assistant`; 404 `ASSISTANT_OFF` on every route while it is off for this account): the
 * credits and the newest conversations, a conversation (about a sheet or not), a message, and a proposal decided. The
 * conversation's live stream is `lib/assistantStream`. Nothing here buys anything.
 */
export const assistantApi = {
  home: () => api.get<AssistantHome>("/api/assistant").then((r) => r.data),
  /** A new conversation, about `sheetId` when given (the caller's own sheet, or their choir's). */
  start: (sheetId?: string | null) =>
    api.post<AssistantConversation>("/api/assistant/conversations", { sheetId: sheetId ?? null }).then((r) => r.data),
  thread: (id: string) =>
    api.get<AssistantThread>(`/api/assistant/conversations/${encodeURIComponent(id)}`).then((r) => r.data),
  /**
   * A message, with a photo or PDF of a page (`{uri, name}`, 25 MB at most) written in `notation` ("staff", or "solfa"
   * for tonic solfa): 202 with the turn, queued. Multipart as `transcriptionsApi.submit` sends it (no Content-Type of
   * our own, so the boundary is set), the token renewed first when it is nearly out so a page is not uploaded twice,
   * and five minutes to leave the phone.
   */
  send: async (id: string, text: string, page?: { uri: string; name: string } | null, notation?: "staff" | "solfa") => {
    await refreshIfDue();
    const form = new FormData();
    form.append("text", text);
    if (page) {
      form.append("page", pagePart(page.uri, page.name));
      form.append("notation", notation ?? "staff");
    }
    return api
      .post<AssistantTurn>(`/api/assistant/conversations/${encodeURIComponent(id)}/messages`, form, { timeout: 300_000 })
      .then((r) => r.data);
  },
  /** Gone for good, with what was said in it and its pages; 409 `ASSISTANT_BUSY` while a turn is being answered. */
  remove: (id: string) => api.delete(`/api/assistant/conversations/${encodeURIComponent(id)}`).then(() => undefined),
  /** The owner applied the proposal (the sheet saved through Fix a note first) or dismissed it. */
  decide: (proposalId: string, applied: boolean) =>
    api
      .post(`/api/assistant/proposals/${encodeURIComponent(proposalId)}/${applied ? "applied" : "dismissed"}`)
      .then(() => undefined),
};

export const devicesApi = {
  /**
   * Registers this handset's push token, and tells the server which build it is running so
   * the update notice only goes to someone genuinely behind. `appBuild` 0 means unknown,
   * which the server reads as "behind" — the right guess for a client too old to report.
   *
   * `serverReminders: true` tells the server this code takes its practice reminders by push and no longer
   * schedules its own (`lib/practiceReminder`). The native build cannot say that — the change ships over the
   * air and leaves `appBuild` as it was — so a phone still on older code (which leaves it out) is skipped.
   *
   * `tips: true` says the same of tip notifications: this code has their channel (`lib/push`) and opens where a
   * tip's tap goes (`lib/navTargets`), so the server may send them here. `tipWhatsApp: true`: this code opens the
   * WhatsApp tip's chat from its notification (`navTargets` "WhatsApp"), so that tip may be pushed here too.
   */
  register: (token: string, platform: "ios" | "android" | "web", appBuild = 0) =>
    api.post("/api/devices", { token, platform, appBuild, serverReminders: true, tips: true, tipWhatsApp: true }).then(() => undefined),
  unregister: (token: string) =>
    api.delete("/api/devices", { data: { token } }).then(() => undefined),
};

export const appApi = {
  /** A seasonal offer's notification was tapped (its token, as the email's button sends it): counted once. Anonymous. */
  offerTapped: (token: string) => api.post("/api/offers/click", { token }).then(() => undefined),

  /**
   * What the stores carry. Anonymous, so it answers before sign-in — the hard block has to
   * work on the login screen too, which is where a user stuck on a broken build ends up.
   */
  version: () => api.get<AppVersionInfo>("/api/app/version").then((r) => r.data),

  /**
   * The season every surface dresses for now (`{ christmas, halloween }`, at most one true), anonymous; with a token an admin also sees one in
   * preview. A few bytes, cached by the API for a minute (lib/seasonStore keeps the last answer on the phone).
   */
  season: () => api.get<AppSeason>("/api/app/season").then((r) => r.data),

  /**
   * What the app (and the native Listen from anywhere service) did, for the admin console: at most 50 a call, each a
   * name and flat `key=value` details, never about the person. Signed in only; `lib/appEvents` batches and retries.
   */
  events: (body: AppEventsRequest) => api.post<AppEventsResult>("/api/app/events", body).then((r) => r.data),
};

export interface SubmitOptions {
  mode: "melody" | "poly" | "choir" | "chords";
  key?: string;
  tempo?: number;
  /** "Beats in a bar", one of `METERS` (lib/meter.ts); left out when the user is not sure. */
  timeSignature?: string;
  /**
   * The file is a whole song with instruments behind the voice, not a hummed or sung
   * line: the worker isolates the lead vocal first and reads the beat from the full mix.
   * Mirrors `SubmitTranscriptionRequest.Separate` on the API.
   */
  separate?: boolean;
  /**
   * The transpose setting on the player's keyboard, -11 to 11 semitones (e.g. -4 when
   * A shapes sound F). The sheet is written as played. Omitted or 0 when it is off.
   */
  keyboardTranspose?: number;
  /**
   * Melody only: when the take turns out to hold no voice, the worker reads it as chords instead. Sent by Listen from
   * anywhere, whose takes are music caught over another app. Mirrors `SubmitTranscriptionRequest.NoVoiceAsChords`.
   */
  noVoiceAsChords?: boolean;
  /**
   * A photo or PDF of a page of tonic solfa: the server reads its tune (with Claude). Unset reads a page as staff
   * notation. Mirrors `SubmitTranscriptionRequest.Notation`.
   */
  notation?: "solfa";
  /**
   * Pro's Trim (`components/result/TrimSheet`): only this part of the recording is read, from `startSeconds` to
   * `endSeconds` (more than two seconds, at most six minutes). A free account is refused `PRO_REQUIRED_TRIM`.
   * Mirrors `SubmitTranscriptionRequest.StartSeconds`/`EndSeconds`.
   */
  startSeconds?: number;
  endSeconds?: number;
  /**
   * Pay per song: the take a free account is trimming, a song it unlocked with a credit, which gets one Trim
   * (`access.trimAvailable`). Mirrors `SubmitTranscriptionRequest.TrimOfJobId`.
   */
  trimOfJobId?: string;
}

/** For `.then((r) => marked(r.data))`: a marked take earns XP and moves the streak, so Home reads the progress again. */
function marked<T>(answer: T): T {
  practiceProgressFresh.stale();
  return answer;
}

/** A recording or score on the phone as a multipart part: React Native's FormData takes a {uri,name,type} descriptor. */
function audioPart(fileUri: string, fileName: string): Blob {
  const ext = fileName.split(".").pop()?.toLowerCase() ?? "";
  const mime =
    ext === "mp3"
      ? "audio/mpeg"
      : ext === "wav"
      ? "audio/wav"
      : ext === "mid" || ext === "midi"
      ? "audio/midi"
      : ext === "xml" || ext === "musicxml"
      ? "application/xml"
      : ext === "mxl"
      ? "application/vnd.recordare.musicxml"
      : ext === "abc"
      ? "text/plain"
      : "audio/m4a";
  return { uri: fileUri, name: fileName, type: mime } as unknown as Blob;
}

export const transcriptionsApi = {
  /**
   * Upload a captured clip as multipart/form-data; returns the polling job. `onUploadProgress`
   * hears the upload itself, 0..1, so the screen can show a real figure before the server answers.
   */
  submit: (
    fileUri: string,
    fileName: string,
    opts: SubmitOptions,
    extra?: {
      onUploadProgress?: (fraction: number) => void;
      /**
       * The take's own id (lib/outbox): a send that reached the server but lost its answer is handed the same job
       * when it is sent again, never a second job or a second charge.
       */
      idempotencyKey?: string;
    },
  ) => {
    const form = new FormData();
    form.append("audio", audioPart(fileUri, fileName));
    form.append("mode", opts.mode);
    if (opts.key) form.append("key", opts.key);
    if (opts.tempo != null) form.append("tempo", String(opts.tempo));
    if (opts.timeSignature) form.append("timeSignature", opts.timeSignature);
    if (opts.separate) form.append("separate", "true");
    if (opts.keyboardTranspose) form.append("keyboardTranspose", String(opts.keyboardTranspose));
    if (opts.noVoiceAsChords && opts.mode === "melody") form.append("noVoiceAsChords", "true");
    if (opts.notation === "solfa") form.append("notation", "solfa");
    if (opts.startSeconds != null && opts.endSeconds != null) {
      form.append("startSeconds", String(opts.startSeconds));
      form.append("endSeconds", String(opts.endSeconds));
      if (opts.trimOfJobId) form.append("trimOfJobId", opts.trimOfJobId);
    }
    // The app plays results with its own sampled piano, so the worker's rendered preview is never used.
    form.append("audioPreview", "false");

    // Do NOT set Content-Type manually here.
    // React Native's XHR layer auto-inserts the multipart boundary when the body is
    // a FormData object (e.g. "multipart/form-data; boundary=----XYZ").
    // Manually overriding to 'multipart/form-data' (without the boundary param)
    // causes ASP.NET Core's multipart parser to receive a boundary-less header →
    // it cannot parse the body → request.Audio binds as null →
    // TranscriptionErrors.InvalidAudio (Error.Validation) → HTTP 422.
    // Five minutes, not one: a 20 MB recording over a mobile connection can take well over a
    // minute to leave the phone, and the old 60 s timeout abandoned the upload mid-flight —
    // the server went on to transcribe a job nobody was polling, and the user saw "try again".
    return api
      .post<TranscriptionJob>("/api/transcriptions", form, {
        timeout: 300_000,
        headers: extra?.idempotencyKey ? { "Idempotency-Key": extra.idempotencyKey } : undefined,
        onUploadProgress: extra?.onUploadProgress
          ? (e) => {
              const total = e.total ?? 0;
              if (total > 0) extra.onUploadProgress?.(Math.min(1, e.loaded / total));
            }
          : undefined,
      })
      .then((r) => r.data);
  },

  /**
   * Sing-along grading (Pro): the recorded take and the part it was sung to. `practised` names the saved
   * sheet and part when known, so the practice the server records (and its XP) is tied to them.
   */
  grade: (
    fileUri: string,
    fileName: string,
    target: GradeTarget,
    practised?: { transcriptionId?: string; part?: string },
  ) => {
    const form = new FormData();
    form.append("audio", { uri: fileUri, name: fileName, type: "audio/m4a" } as unknown as Blob);
    form.append("target", JSON.stringify(target));
    if (practised?.transcriptionId) form.append("transcriptionId", practised.transcriptionId);
    if (practised?.part) form.append("part", practised.part);
    return api.post<GradeResult>("/api/transcriptions/grade", form, { timeout: 90_000 }).then((r) => marked(r.data));
  },

  /**
   * Four-part harmony (Pro), written only when asked: the transcription is the one voice that
   * was heard, and parts under it are an arrangement. Nothing is stored; a saved sheet keeps
   * them through `libraryApi.setParts`. `jobId` (pay per song) names the account's own song unlocked with a credit:
   * its parts are written from the song's notes as the server holds them, and the one free harmony is not spent.
   */
  harmonise: (body: { key: string; tempoBpm: number; timeSignature: string; notes: NoteEvent[]; jobId?: string | null }) =>
    api.post<HarmonisedSheet>("/api/transcriptions/harmonise", body, { timeout: 90_000 }).then((r) => r.data),

  /** Transposes a result that is not saved yet; the saved form is `libraryApi.transpose`. */
  transpose: (body: {
    key: string;
    semitones: number;
    notes: SavedTranscription["notes"];
    musicXml: string;
    parts?: Record<string, { notes: NonNullable<SavedTranscription["notes"]>; solfaLines: string[] }> | null;
    partsMusicXml?: string | null;
    chords?: ChordSymbol[] | null;
  }) => api.post<TransposedSheet>("/api/transcriptions/transpose", body).then((r) => r.data),

  /**
   * A job, without the song's backing in it (`?backing=false`): a megabyte of base64 in every read, and through the
   * Result's navigation params, is what the backing route below exists to avoid. An older server ignores the query.
   */
  getJob: (jobId: string) =>
    api
      .get<TranscriptionJob>(`/api/transcriptions/jobs/${jobId}`, { params: { backing: false } })
      .then((r) => r.data),

  /**
   * Pay per song: Unlock this song with one of the account's song credits, answered with the job as it now reads (whole).
   * 403 `BILLING_NO_SONG_CREDITS` with none left, 409 `TRANS_JOB_NOT_DONE` before it has a sheet, 409
   * `TRANS_PREVIEW_NOT_UNLOCKABLE` for a store preview, 404 for another account's. A take not locked spends nothing.
   */
  unlockSong: (jobId: string) =>
    api
      .post<TranscriptionJob>(`/api/transcriptions/jobs/${encodeURIComponent(jobId)}/unlock`)
      .then((r) => r.data),

  /**
   * The song's backing for a finished job (`audio/mpeg`, the owner's only) while the server still holds it; 404
   * `BACKING_NOT_FOUND` when there is none or it has gone.
   */
  backing: (jobId: string) => getAudio(`/api/transcriptions/jobs/${encodeURIComponent(jobId)}/backing`),

  /**
   * "Which hymn is it?" in the owner's own words: the slug of the hymn, among those the job's tune was offered, that a
   * typed title or remembered line names (Claude chooses), or null. Nothing is changed on the server.
   */
  findHymn: (jobId: string, text: string) =>
    api
      .post<{ slug: string | null }>(`/api/transcriptions/jobs/${encodeURIComponent(jobId)}/hymn`, { text })
      .then((r) => r.data.slug),

  /**
   * What a pasted link points at — title, artist, artwork, length — and how much of
   * the song this account may transcribe in one go. Costs nothing; asked as soon as a
   * pasted value is a song link, so the section picker can be drawn before submitting.
   */
  linkInfo: (url: string) =>
    api.post<LinkInfo>("/api/transcriptions/link/info", { url }, { timeout: 30_000 }).then((r) => r.data),

  /**
   * A song behind a YouTube, Spotify or Apple Music link. The worker fetches the
   * audio, isolates the lead vocal and transcribes it; the job carries the song's
   * title and artist as soon as the link resolves. Pro gets six minutes in the fast
   * lane; a free account gets one sixty-second preview. `startSeconds` / `endSeconds`
   * name the section the user chose; left out, the first part of the song is taken.
   */
  submitLink: (
    url: string,
    opts: Pick<SubmitOptions, "mode" | "key" | "tempo" | "timeSignature" | "keyboardTranspose"> & {
      startSeconds?: number;
      endSeconds?: number;
      instruments?: boolean;
    },
  ) =>
    api
      .post<TranscriptionJob>(
        "/api/transcriptions/link",
        {
          url,
          mode: opts.mode,
          key: opts.key,
          tempo: opts.tempo,
          timeSignature: opts.timeSignature || undefined,
          keyboardTranspose: opts.keyboardTranspose || undefined,
          audioPreview: false,
          startSeconds: opts.startSeconds,
          endSeconds: opts.endSeconds,
          instruments: opts.instruments || undefined,
        },
        { timeout: 30_000 },
      )
      .then((r) => r.data),
};

/**
 * The guest preview (board l-ux-high/07): the website's try-it-free thirty seconds, from a phone with no account.
 * Anonymous, as the website sends it — the API meters it by the `X-Device-Id` every request carries, one per phone
 * ever — and answered with an ordinary job, which is followed on the preview's own routes. `claim` is the one call
 * made with an account: the sign-up that keeps the preview.
 */
export const previewApi = {
  /** The take or file, as the web app's guest form sends it; only its first thirty seconds are transcribed. */
  submit: (
    fileUri: string,
    fileName: string,
    opts: Pick<SubmitOptions, "mode" | "timeSignature" | "keyboardTranspose">,
    extra?: { onUploadProgress?: (fraction: number) => void },
  ) => {
    const form = new FormData();
    form.append("audio", audioPart(fileUri, fileName));
    form.append("mode", opts.mode);
    if (opts.timeSignature) form.append("timeSignature", opts.timeSignature);
    if (opts.keyboardTranspose) form.append("keyboardTranspose", String(opts.keyboardTranspose));
    // Played back with the app's own piano, as every result is.
    form.append("audioPreview", "false");
    return api
      .post<TranscriptionJob>("/api/preview", form, {
        timeout: 300_000,
        onUploadProgress: extra?.onUploadProgress
          ? (e) => {
              const total = e.total ?? 0;
              if (total > 0) extra.onUploadProgress?.(Math.min(1, e.loaded / total));
            }
          : undefined,
      })
      .then((r) => r.data);
  },

  /** The preview job; its id is the credential. A finished one carries the sheet as a free account sees it. */
  getJob: (jobId: string) =>
    api.get<TranscriptionJob>(`/api/preview/jobs/${encodeURIComponent(jobId)}`).then((r) => r.data),

  /**
   * The signed-in account says the preview was theirs (the funnel's conversion). Idempotent. With pay per song the
   * answer is the account's own job the take became (`{ jobId }`, opened as any job is); before it, 204 and null.
   * 404 `PREVIEW_NO_LONGER_AVAILABLE` for a visitor's take kept too long.
   */
  claim: (jobId: string) =>
    api
      .post<ClaimedPreview | "">(`/api/preview/jobs/${encodeURIComponent(jobId)}/claim`)
      .then((r) => (r.data && typeof r.data === "object" && r.data.jobId ? { jobId: r.data.jobId } : null)),
};

/**
 * Practice: the free daily solfa drill and the XP, level, streak and badges every marked take earns. The
 * server records practice when it grades a take; nothing here reports a score.
 */
export const practiceApi = {
  /** The next drill on the practice path: the same until a take of it is marked. */
  nextDrill: () => api.get<Drill>("/api/practice/drills/next").then((r) => r.data),

  /**
   * Marks a sung drill (free, a session a day) and returns the marks with what the take earned and any milestone.
   * `leadInSec` is the count-in the take starts with (lib/take `leadInFor`), so the server finds beat one where it was.
   */
  gradeDrill: (fileUri: string, drillId: string, leadInSec: number, onUploaded?: () => void) => {
    const form = new FormData();
    form.append("audio", { uri: fileUri, name: "drill.m4a", type: "audio/m4a" } as unknown as Blob);
    form.append("drillId", drillId);
    form.append("leadInSec", String(leadInSec));
    return api
      .post<GradeResult>("/api/practice/drills/grade", form, {
        timeout: 60_000,
        // The take is up: what is left is the marking (the screen says "Checking each note").
        onUploadProgress: onUploaded
          ? (e) => {
              if (e.total && e.loaded >= e.total) onUploaded();
            }
          : undefined,
      })
      .then((r) => marked(r.data));
  },

  /** XP, level, streak, weekly goal, badges, the last seven days and the track (null until chosen). */
  progress: () => api.get<PracticeProgress>("/api/practice/progress").then((r) => r.data),

  /**
   * A season's path while that season is on for the singer (404 PRACTICE_SEASON_OFF otherwise): the Christmas carols
   * or Halloween's Midnight path, six drills each graded at `gradeDrill` with its `drill.id` like any drill, with the
   * tune the piano plays under a part and a sing-along's words. The carols keep their own address, which every server
   * since Christmas answers.
   */
  seasonPath: (season: SeasonName) =>
    api
      .get<CarolsPath>(season === "christmas" ? "/api/practice/carols" : `/api/practice/seasons/${season}`)
      .then((r) => r.data),

  /** Sets how the singer likes to practise; answers with the progress. Today's drill becomes the track's own. */
  setTrack: (track: PracticeTrack) =>
    api.put<PracticeProgress>("/api/practice/track", { track }).then((r) => marked(r.data)),

  /** The account's practice reminders: on/off, the local hour, and whether they sound. */
  reminders: () => api.get<PracticeReminders>("/api/practice/reminders").then((r) => r.data),

  /** Changes what is given (hour 8–21) and answers with the reminders as they now stand. */
  setReminders: (change: Partial<PracticeReminders>) =>
    api.put<PracticeReminders>("/api/practice/reminders", change).then((r) => r.data),

  /** The warm-up routine: breath, lip trills, sirens and the range finder, with the synth's guides. Never marked. */
  warmUp: () => api.get<WarmUp>("/api/practice/warm-up").then((r) => r.data),

  /** The singer's range as last measured (each end null until measured). */
  range: () => api.get<VoiceRange>("/api/practice/range").then((r) => r.data),

  /** The range card's two switches; one left out stays as it is. Answers with the range, which carries both. */
  rangeSettings: (change: { practiceInRange?: boolean; learnPartFromRange?: boolean }) =>
    api.put<VoiceRange>("/api/practice/range/settings", change).then((r) => r.data),

  /** The range finder: a take holding the lowest ("low") or highest ("high") comfortable note. Measured, not scored. */
  measureRange: (fileUri: string, end: "low" | "high") => {
    const form = new FormData();
    form.append("audio", { uri: fileUri, name: "range.m4a", type: "audio/m4a" } as unknown as Blob);
    form.append("end", end);
    return api.post<VoiceRange>("/api/practice/range", form, { timeout: 60_000 }).then((r) => r.data);
  },

  /** A practice mode's exercises on the singer's track, placed in today's key, with the day's allowance. */
  mode: (mode: Exclude<PracticeModeId, "warm-up">) =>
    api.get<PracticeMode>(`/api/practice/modes/${mode}`).then((r) => r.data),

  /**
   * Marks a mode's take (spends one of the day's marked drills) and returns the mark with what it earned. `leadInSec` is
   * the count-in played before beat one, required.
   */
  /** Doh's tip for a take just marked (its marks' `coachId`): once per take, written from the marks alone. */
  coachTip: (coachId: string) =>
    api.post<PracticeTip>(`/api/practice/coach/${encodeURIComponent(coachId)}`, null, { timeout: 45_000 }).then((r) => r.data),

  gradeMode: (fileUri: string, exerciseId: string, leadInSec: number) => {
    const form = new FormData();
    form.append("audio", { uri: fileUri, name: "take.m4a", type: "audio/m4a" } as unknown as Blob);
    form.append("exerciseId", exerciseId);
    form.append("leadInSec", String(leadInSec));
    return api.post<PracticeModeGrade>("/api/practice/modes/grade", form, { timeout: 90_000 }).then((r) => marked(r.data));
  },

  /**
   * A fresh deal of a quick game on the singer's track: its rounds, each with its answer. With `level`, an arcade stage
   * at that level (an older server ignores it and deals a one-off game, `level` null on the deal).
   */
  game: (game: PracticeGameId, level?: number) =>
    api
      .get<PracticeGame>(`/api/practice/games/${game}`, level != null ? { params: { level } } : undefined)
      .then((r) => r.data),

  /**
   * Sends a game's answers (one per round from the first, null for one left unanswered) to be marked by the server; a
   * game that counts earns XP. Each deal once.
   */
  gradeGame: (dealId: string, answers: (string | null)[], seconds: number) =>
    api.post<PracticeGameGrade>("/api/practice/games/grade", { dealId, answers, seconds }).then((r) => marked(r.data)),
};

export const libraryApi = {
  list: () => api.get<SavedTranscription[]>("/api/library").then((r) => r.data),

  get: (id: string) =>
    api.get<SavedTranscription>(`/api/library/${id}`).then((r) => r.data),

  save: (body: {
    title: string;
    key: string;
    tempoBpm: number;
    timeSignature: string;
    musicXml: string;
    notes: SavedTranscription["notes"];
    overallConfidence: number;
    sourceJobId?: string;
    lyrics?: string;
    parts?: Record<string, { notes: NonNullable<SavedTranscription["notes"]>; solfaLines: string[] }>;
    partsMusicXml?: string;
    chords?: ChordSymbol[] | null;
    /** The hymn whose hymnbook version this is, as the job offered it; the API keeps its credit. */
    hymnSlug?: string | null;
    /** How far the notes were moved from the key the recording was heard in, so a kept backing sits out under them. */
    transposedBy?: number;
  }) => api.post<SavedTranscription>("/api/library", body).then((r) => sheetSaved(r.data)),

  rename: (id: string, title: string) =>
    api
      .put<SavedTranscription>(`/api/library/${id}/title`, { title })
      .then((r) => sheetSaved(r.data)),

  /** Who the song is by, as its PDF prints it ("By …"); an empty string clears it. */
  setArtist: (id: string, artist: string) =>
    api
      .put<SavedTranscription>(`/api/library/${id}/artist`, { artist })
      .then((r) => sheetSaved(r.data)),

  /** The owner opened a sheet saved automatically: it stops showing as unopened. */
  markOpened: (id: string) => api.post(`/api/library/${id}/opened`).then(() => libraryChanged()),

  updateKey: (id: string, key: string) =>
    api
      .put<SavedTranscription>(`/api/library/${id}/key`, { key })
      .then((r) => sheetSaved(r.data)),

  /**
   * Persists tap-to-correct edits (F-07). The whole list, not one note: a
   * correction may delete a note, and that shifts every index after it. The
   * server ignores the solfa fields and re-derives them for the stored key.
   */
  updateNotes: (id: string, notes: SavedTranscription["notes"]) =>
    api
      .put<SavedTranscription>(`/api/library/${id}/notes`, { notes })
      .then((r) => sheetSaved(r.data)),

  updateTempo: (id: string, tempo: number) =>
    api
      .put<SavedTranscription>(`/api/library/${id}/tempo`, { tempo })
      .then((r) => sheetSaved(r.data)),

  updateTimeSignature: (id: string, timeSignature: string) =>
    api
      .put<SavedTranscription>(`/api/library/${id}/time-signature`, { timeSignature })
      .then((r) => sheetSaved(r.data)),

  remove: (id: string) =>
    api.delete(`/api/library/${id}`).then(() => emitSheetEvent({ type: "removed", id })),

  updateLyrics: (id: string, lyrics: string) =>
    api.put<SavedTranscription>(`/api/library/${id}/lyrics`, { lyrics }).then((r) => sheetSaved(r.data)),

  /** Transpose for a choir's range: moves every note and the key; the solfa reads as before. */
  transpose: (id: string, semitones: number) =>
    api.post<SavedTranscription>(`/api/library/${id}/transpose`, { semitones }).then((r) => sheetSaved(r.data)),

  /** Files a sheet in a folder; null or blank takes it out of one. */
  setFolder: (id: string, folder: string | null) =>
    api.put<SavedTranscription>(`/api/library/${id}/folder`, { folder }).then((r) => sheetSaved(r.data)),

  /** One public link for a whole folder, including sheets filed in it later. */
  shareFolder: (folder: string) =>
    api.post<{ token: string; url: string }>("/api/library/folders/share", { folder }).then((r) => r.data),

  /** Keeps the parts written for a saved sheet after it was saved (null removes them). */
  setParts: (id: string, parts: Record<string, TranscriptionPart> | null, partsMusicXml: string | null) =>
    api.put<SavedTranscription>(`/api/library/${id}/parts`, { parts, partsMusicXml }).then((r) => sheetSaved(r.data)),

  // A share changes the sheet's row with no sheet to hand over: the list is read afresh (lib/sheetEvents).
  share: (id: string) =>
    api.post<ShareLink>(`/api/library/${id}/share`).then((r) => {
      libraryChanged();
      return r.data;
    }),

  unshare: (id: string) => api.delete(`/api/library/${id}/share`).then(() => libraryChanged()),

  /**
   * The song's backing kept with a saved sheet (`audio/mpeg`, the owner's only, never a link's); 404
   * `BACKING_NOT_FOUND` when there is none.
   */
  backing: (id: string) => getAudio(`/api/library/${encodeURIComponent(id)}/backing`),

  /**
   * A practice groove asked for on the caller's own sheet: 202 with `{ id }`, followed at `musicApi.groove`. 403
   * `MUSIC_GROOVE_LOCKED` while the sheet's playback is not open, 422 `MUSIC_GROOVE_METER`, and the allowance's refusals.
   */
  askGroove: (id: string, body: GrooveRequest) =>
    api.post<MusicId>(`/api/library/${encodeURIComponent(id)}/groove`, body).then((r) => r.data),

  /** The groove kept with a saved sheet (`audio/mpeg`, the owner's only); 404 `MUSIC_GROOVE_NOT_FOUND` when there is none. */
  groove: (id: string) => getAudio(`/api/library/${encodeURIComponent(id)}/groove`),
};

/** Write a song and practice grooves (C# `MusicController`, `api/music`). */
export const musicApi = {
  /** Whether it is on, the presets and, signed in, the caller's allowance. Anonymous. */
  home: () => api.get<MusicHome>("/api/music").then((r) => r.data),
  /** A song asked for: 202 with `{ id }`. */
  ask: (body: SongRequest) => api.post<MusicId>("/api/music/songs", body).then((r) => r.data),
  /** The caller's last 30 songs, newest first. */
  songs: () => api.get<MusicSong[]>("/api/music/songs").then((r) => r.data),
  song: (id: string) => api.get<MusicSong>(`/api/music/songs/${encodeURIComponent(id)}`).then((r) => r.data),
  groove: (id: string) => api.get<MusicGrooveStatus>(`/api/music/grooves/${encodeURIComponent(id)}`).then((r) => r.data),
  /** A written song's recording (`audio/mpeg`), its owner's only. */
  audio: (id: string) => getAudio(`/api/music/songs/${encodeURIComponent(id)}/audio`),
};

/**
 * An audio file from the API as bytes, through the client (the token, its refresh and the device id ride along as on
 * every call). Two minutes: a song's backing is about a megabyte, which a slow connection takes a while over.
 */
function getAudio(url: string): Promise<Uint8Array> {
  return api
    .get<ArrayBuffer>(url, { responseType: "arraybuffer", timeout: 120_000, headers: { Accept: "audio/mpeg" } })
    .then((r) => new Uint8Array(r.data));
}

export const billingApi = {
  /** Plans shown on the paywall, cheapest first. */
  plans: () => api.get<Plan[]>("/api/billing/plans").then((r) => r.data),

  /** The choir plans this account may buy (one director pays, the singers are Pro), cheapest first. */
  choirPlans: () => api.get<Plan[]>("/api/billing/plans/choir").then((r) => r.data),

  /**
   * The one-song purchase this account may buy (empty for a Pro member). Listed apart from `plans`
   * because older app builds render every plan in that list as a month or year of Pro. `packs` lists the five-song
   * pack beside it (pay per song; `Plan.songs` 5): asked only where the website's checkout sells, never on Google Play.
   */
  singlePlans: (packs = false) =>
    api.get<Plan[]>("/api/billing/plans/single", packs ? { params: { packs: true } } : undefined).then((r) => r.data),

  /**
   * Starts a hosted-checkout session for a plan. Returns the provider URL the app
   * opens in an external browser. Idempotent server-side: an in-flight checkout is
   * reused, so tapping "Upgrade" twice never opens a second charge.
   */
  checkout: (planId: string, unlockJobId?: string | null) =>
    api
      // Unlock this song: the payment unlocks this job as it lands (the server checks it is this account's, locked).
      .post<CheckoutSession>("/api/billing/checkout", unlockJobId ? { planId, unlockJobId } : { planId })
      .then((r) => r.data),

  /**
   * Hands the server a Google Play purchase (just made, or found on restore). The server asks Google what it is
   * worth and returns the membership afterwards; a purchase made on another account is refused
   * (`BILLING_PLAY_OTHER_ACCOUNT`).
   */
  /** Whether the server can confirm Google Play purchases; until then Android keeps the website's checkout. */
  googlePlayStatus: () =>
    api.get<{ ready: boolean }>("/api/billing/google-play/status").then((r) => r.data.ready),
  registerPlayPurchase: (productId: string, purchaseToken: string) =>
    api
      .post<Subscription>("/api/billing/google-play/purchases", { productId, purchaseToken })
      .then((r) => r.data),

  /** The caller's subscription state — the app gates Pro features on this. */
  mySubscription: () =>
    api.get<Subscription>("/api/billing/my-subscription").then((r) => r.data),

  /**
   * Asks the server to verify the caller's in-flight checkout with the provider *now*,
   * and returns the resulting subscription state. Send this the moment the checkout
   * browser closes: without it the app is waiting on the provider's webhook, which is
   * the entire reason "paid" used to take minutes to become "Pro".
   *
   * Safe to call at any time — no pending checkout is a no-op that just reports state —
   * and idempotent, so a retry cannot double-charge or double-fulfil. Returns the same
   * shape as `mySubscription()`, so one call both confirms and reports.
   */
  confirm: () =>
    api.post<Subscription>("/api/billing/confirm").then((r) => r.data),

  /**
   * "What stopped you?": the caller came back from their checkout (`reference` from `checkout`) without paying.
   * Sent once with the seconds the page was open, and again with the answer when they tap one. The return is
   * recorded the first time and the answer at most once; `ask` says whether to show the question.
   */
  checkoutExit: (reference: string, body: CheckoutExitRequest) =>
    api
      .post<CheckoutExit>(`/api/billing/checkouts/${encodeURIComponent(reference)}/exit`, body)
      .then((r) => r.data),

  /**
   * Cancels at the end of the paid period. Pro is *not* withdrawn early and nothing is
   * refunded, so the caller should re-read `mySubscription()` afterwards rather than
   * assume the account just went Free. Idempotent server-side (204 either way).
   */
  cancel: () => api.post<void>("/api/billing/cancel").then(() => undefined),
};

/**
 * The choir plan. `mine` is the caller's choir as director or singer; 404 `CHOIR_NOT_FOUND`
 * when they are in none. Managing it (rename, members, invite) is the director's alone.
 */
export const choirApi = {
  /** The caller's choir, or null when they are in none. */
  mine: () =>
    api
      .get<Choir>("/api/choirs/mine")
      .then((r) => r.data as Choir | null)
      .catch((e: { response?: { status?: number } }) => {
        if (e?.response?.status === 404) return null;
        throw e;
      }),

  rename: (name: string) => api.put<Choir>("/api/choirs/mine", { name }).then((r) => r.data),

  members: () => api.get<ChoirMember[]>("/api/choirs/mine/members").then((r) => r.data),

  /** The choir's practice league this week; null outside a choir or once its plan has run out. */
  league: () =>
    api
      .get<ChoirLeague>("/api/choirs/mine/league")
      .then((r) => r.data as ChoirLeague | null)
      .catch((e: { response?: { status?: number } }) => {
        if (e?.response?.status === 404 || e?.response?.status === 403) return null;
        throw e;
      }),

  removeMember: (userId: string) => api.delete(`/api/choirs/mine/members/${userId}`).then(() => undefined),

  /** A new invite code; the old one stops working. */
  regenerateInvite: () => api.post<Choir>("/api/choirs/mine/invite").then((r) => r.data),

  join: (code: string) => api.post<Choir>("/api/choirs/join", { code }).then((r) => r.data),

  leave: () => api.post("/api/choirs/leave").then(() => undefined),

  /** The choir's shared library. */
  sheets: () => api.get<ChoirSheet[]>("/api/choirs/mine/sheets").then((r) => r.data),

  /** One sheet of the choir's library, read-only. */
  sheet: (id: string) => api.get<SharedSheet>(`/api/choirs/mine/sheets/${id}`).then((r) => r.data),

  /** Shares one of the caller's own sheets with their choir. */
  share: (id: string) => api.put(`/api/choirs/mine/sheets/${id}`).then(() => libraryChanged()),

  /** Takes a sheet out of the choir's library. */
  unshare: (id: string) => api.delete(`/api/choirs/mine/sheets/${id}`).then(() => libraryChanged()),
};

/**
 * The referral programme. `mine` is the caller's code, invite link and rewards so far;
 * `validate` names only the first name behind a code, so a sign-up link can say who invited
 * this singer without giving anything else away.
 */
export const referralApi = {
  mine: () => api.get<ReferralStatus>("/api/referrals/me").then((r) => r.data),

  validate: (code: string) =>
    api
      .get<ReferralValidation>("/api/referrals/validate", { params: { code } })
      .then((r) => r.data),
};

/**
 * The admin console's routes, behind `AuthorizationPolicies.Admin`. An ordinary
 * account gets 403 from every one of these, so the mobile gate (`useAuth().isAdmin`)
 * is a courtesy that keeps a normal user from seeing a screen full of errors — not
 * the security boundary. That is the server's.
 *
 * Every mutation is a POST carrying an optional `note`, and the target account or
 * payment is always in the URL rather than the body: a mismatched body could act on
 * a different row than the route names, which is the one thing an audit trail cannot
 * help with, because the row would be truthful about the wrong person.
 */
export const adminApi = {
  /** State of the money right now — counts, stuck rows, today's takings and what the ledger sums to. */
  paymentsSummary: () =>
    api
      .get<PaymentOpsSummary>("/api/admin/payments/summary")
      .then((r) => r.data),

  /** Always 200 while the API is up: a dependency being down is the answer. */
  health: () => api.get<SystemHealth>("/api/admin/health").then((r) => r.data),

  /** The console's Overview for a window (`from`/`to` instants; the server's default is the last 30 days). */
  overview: (from?: string, to?: string) =>
    api
      .get<AnalyticsOverview>("/api/admin/analytics/overview", { params: { from, to } })
      .then((r) => r.data),

  /** Who is online, transcribing and paying right now: the top bar's "9 online". */
  live: () => api.get<LiveActivity>("/api/admin/analytics/live").then((r) => r.data),

  /** The Growth page: renewals, free to paid, transcription health, app versions. */
  growth: (from?: string, to?: string) =>
    api
      .get<Growth>("/api/admin/analytics/growth", { params: { from, to } })
      .then((r) => r.data),

  /** More › Ad check: the server's ad settings and the ads phones showed; with `email`, that account as the ad rule reads it. */
  adsCheck: (email?: string) => api.get<AdsCheck>("/api/admin/ads/check", { params: { email } }).then((r) => r.data),

  payments: (params: {
    page?: number;
    pageSize?: number;
    /** PascalCase on the way out too, though ASP.NET binds enums case-insensitively. */
    status?: string;
    provider?: string;
    stuckOnly?: boolean;
    /** Paid with no Pro (Verified) and stuck checkouts: "Needs a look". */
    needsLook?: boolean;
    search?: string;
  }) =>
    api
      .get<PagedResult<AdminPaymentRow>>("/api/admin/payments", { params })
      .then((r) => r.data),

  payment: (id: string) =>
    api
      .get<AdminPaymentDetail>(`/api/admin/payments/${id}`)
      .then((r) => r.data),

  /**
   * Asks the provider what happened and applies the answer, instead of waiting for
   * the sweep. Runs the same command the background worker runs, so an operator
   * cannot reach an outcome the sweep could not. Safe to repeat — a settled payment
   * is a no-op, and `changed` says which one you got.
   */
  reconcile: (id: string, note?: string) =>
    api
      .post<AdminReconcileResult>(`/api/admin/payments/${id}/reconcile`, { note })
      .then((r) => r.data),

  webhooks: (params: {
    page?: number;
    pageSize?: number;
    status?: string;
    provider?: string;
    search?: string;
  }) =>
    api
      .get<PagedResult<AdminWebhookEventRow>>("/api/admin/webhooks", { params })
      .then((r) => r.data),

  /** Carries the provider's request body — the field that explains a parked event. */
  webhook: (id: string) =>
    api
      .get<AdminWebhookEventDetail>(`/api/admin/webhooks/${id}`)
      .then((r) => r.data),

  /** Money in and out across every account, newest first. */
  ledger: (params: { page?: number; pageSize?: number; direction?: string; search?: string }) =>
    api
      .get<PagedResult<AdminLedgerRow>>("/api/admin/ledger", { params })
      .then((r) => r.data),

  users: (params: {
    page?: number;
    pageSize?: number;
    search?: string;
    isActive?: boolean;
    isOnline?: boolean;
    /** "online", "today", "week", "month" or "inactive". */
    lastSeen?: string;
    /** "lastSeen" for the most recently seen first; anything else is newest account first. */
    sort?: string;
    /** The team's and test accounts too; customers only without it. */
    includeInternal?: boolean;
    /** "pro" or "free". */
    plan?: string;
  }) =>
    api
      .get<PagedResult<AdminUserRow>>("/api/admin/analytics/users", { params })
      .then((r) => r.data),

  user: (id: string) =>
    api.get<AdminUserDetail>(`/api/admin/users/${id}`).then((r) => r.data),

  /** Grants Pro at no charge. Records no payment and no ledger entry — a gift is
   *  not revenue — and is refused when the account already has an active one. */
  giftPro: (id: string, duration: BillingInterval, note?: string) =>
    api
      .post(`/api/admin/users/${id}/gift-pro`, { duration, note })
      .then(() => undefined),

  /** Takes a gift back. Refused for a subscription somebody paid for. */
  revokePro: (id: string, note?: string) =>
    api.post(`/api/admin/users/${id}/revoke-pro`, { note }).then(() => undefined),

  /** Ends it now, gift or paid, forfeiting the rest of the period. Refunds nothing. */
  endSubscription: (id: string, note?: string) =>
    api
      .post(`/api/admin/users/${id}/subscription/end`, { note })
      .then(() => undefined),

  /**
   * Blocks sign-in and revokes refresh tokens. Not instant: an access token already
   * issued keeps working until it expires (up to `Auth:AccessTokenMinutes`, 60 by
   * default), because there is no server-side session to tear down.
   */
  suspend: (id: string, note?: string) =>
    api.post(`/api/admin/users/${id}/suspend`, { note }).then(() => undefined),

  reactivate: (id: string, note?: string) =>
    api.post(`/api/admin/users/${id}/reactivate`, { note }).then(() => undefined),

  /** Makes an account an admin, or takes it away. Refused for your own account and for the last admin. */
  setRole: (id: string, role: "user" | "admin", note?: string) =>
    api.post(`/api/admin/users/${id}/role`, { role, note }).then(() => undefined),

  /** Leaves a team or test account out of the analytics (or counts it again). */
  setInternal: (id: string, isInternal: boolean, note?: string) =>
    api.post(`/api/admin/users/${id}/internal`, { isInternal, note }).then(() => undefined),

  /** Mails a reset link — the supported way to help someone locked out, because it
   *  puts the new password in their hands and not in an operator's. */
  sendPasswordReset: (id: string, note?: string) =>
    api
      .post(`/api/admin/users/${id}/send-password-reset`, { note })
      .then(() => undefined),

  /** Gives an account this week's free ones back. */
  resetTrialQuota: (id: string, note?: string) =>
    api
      .post<number>(`/api/admin/users/${id}/reset-trial`, { note })
      .then((r) => r.data),

  /** The switches that change what everyone sees (the Halloween and Christmas seasons, in that order). */
  features: () => api.get<FeatureFlag[]>("/api/admin/features").then((r) => r.data),

  /** Changes part of a flag; written to the audit log as SetFeatureFlag. Answers with the flag as it now stands. */
  setFeature: (key: string, change: FeatureFlagChange) =>
    api.put<FeatureFlag>(`/api/admin/features/${key}`, change).then((r) => r.data),

  /** This phone's payment alerts, by its push token (`registered` false when the token is not this account's). */
  alertSettings: (token: string) =>
    api
      .get<PaymentAlertSettings>("/api/admin/alerts/device", { params: { token } })
      .then((r) => r.data),

  setAlertSettings: (body: {
    token: string;
    on: boolean;
    sound: PaymentAlertSettings["sound"];
    vibrate: boolean;
    quietAtNight: boolean;
    hideNames: boolean;
    problems: boolean;
    /** The payment channel version this code made (C# `SetPaymentAlertsRequest.Channels`). */
    channels?: number;
  }) => api.put<PaymentAlertSettings>("/api/admin/alerts/device", body).then((r) => r.data),

  /** "Mute 1 hour": `minutes` of alerts without a sound, or 0 to unmute. */
  muteAlerts: (token: string, minutes: number) =>
    api
      .post<PaymentAlertSettings>("/api/admin/alerts/device/mute", { token, minutes })
      .then((r) => r.data),

  /** A sample payment push to this phone alone. */
  testAlert: (token: string) =>
    api.post<TestPaymentAlert>("/api/admin/alerts/test", { token }).then((r) => r.data),

  /** Confirms a destructive action on a phone with no sensor: the account password, which freshens the pass. 204 when right. */
  confirmPassword: (password: string) =>
    api.post("/api/admin/lock/password", { password }).then(() => undefined),

  // ── The phone's Admin lock (board f-admin/10 revised; answered while Admin is locked) ──────────────────────
  /** The password, then a six-digit code to the account's inbox: "setup" (once per phone) or "unlock" (no sensor). */
  requestAdminCode: (password: string, purpose: "setup" | "unlock") =>
    api.post<AdminCodeSent>("/api/admin/phone-lock/code", { password, purpose }).then((r) => r.data),
  /** The setup code: this phone's key (its secret shown once, kept behind the fingerprint) and an open pass. */
  setUpPhone: (codeId: string, code: string, label: string, replacesKeyId: string | null) =>
    api
      .post<AdminPhoneSetUp>("/api/admin/phone-lock/keys", { codeId, code, label, replacesKeyId })
      .then((r) => r.data),
  /** The key, read with the fingerprint or face: an open pass (also a destructive action's confirmation). */
  unlockPhone: (keyId: string, secret: string) =>
    api.post<AdminPhoneSession>("/api/admin/phone-lock/unlock", { keyId, secret }).then((r) => r.data),
  /** A phone with no sensor: the unlock code opens a pass. */
  verifyAdminCode: (codeId: string, code: string) =>
    api.post<AdminPhoneSession>("/api/admin/phone-lock/code/verify", { codeId, code }).then((r) => r.data),
  /** Admin locked on this phone (5 minutes without a tap): `pass` ends now rather than 5 minutes on. */
  lockPhone: (pass: string) =>
    api.post("/api/admin/phone-lock/lock", null, { headers: { "X-Admin-Session": pass } }).then(() => undefined),
};
