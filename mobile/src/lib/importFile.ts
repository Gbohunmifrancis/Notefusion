/**
 * Which files Record's Import can send. The picker still offers every file: Android types many the worker reads
 * under no audio type at all (a video's .mp4 or .webm, an .ogg as application/ogg, a .musicxml or .abc score), so
 * the name's ending is checked here instead, before anything is uploaded. Mirrors the worker's ACCEPTED_SUFFIXES and
 * ACCEPTED_SCORE_SUFFIXES (server/app/api/routes.py), whose scores include a photo or PDF of printed music (the worker
 * reads the tune off the page first). Pure (`importFile.test.ts`).
 */

const AUDIO_EXTENSIONS: ReadonlySet<string> = new Set(["wav", "flac", "ogg", "opus", "mp3", "m4a", "aac", "webm", "mp4", "mov", "caf", "weba"]);
const SCORE_EXTENSIONS: ReadonlySet<string> = new Set(["mid", "midi", "xml", "musicxml", "mxl", "abc", "jpg", "jpeg", "png", "webp", "pdf"]);

/** "mp3" for "Take 1.MP3"; "" when the name has no ending. */
export function fileExtension(name: string | null | undefined): string {
  const base = (name ?? "").split(/[\\/]/).pop() ?? "";
  const dot = base.lastIndexOf(".");
  return dot > 0 ? base.slice(dot + 1).toLowerCase() : "";
}

const PAGE_EXTENSIONS: ReadonlySet<string> = new Set(["jpg", "jpeg", "png", "webp", "pdf"]);

/** A photo or PDF of a printed page: staff notation or tonic solfa, which the app asks (`notation` on the submit). */
export function isPageFile(name: string | null | undefined): boolean {
  return PAGE_EXTENSIONS.has(fileExtension(name));
}

/** A score, a MIDI file, or a photo or PDF of printed music: read as written, nothing to isolate. */
export function isScoreFile(name: string | null | undefined): boolean {
  return SCORE_EXTENSIONS.has(fileExtension(name));
}

/**
 * Whether the worker will take the file. A name with no ending is sent as a recording (the API names it), so only a
 * known ending that is neither audio nor a score is refused.
 */
export function canImport(name: string | null | undefined): boolean {
  const ext = fileExtension(name);
  return ext === "" || AUDIO_EXTENSIONS.has(ext) || SCORE_EXTENSIONS.has(ext);
}

/**
 * The API refused the audio itself — a format it cannot read (415) or no clear notes in it (422) — so sending the same
 * take again would be refused again: Record's failure card offers a new take instead of a retry.
 */
export function audioRefused(code: string | null | undefined): boolean {
  return code === "UNSUPPORTED_MEDIA" || code === "INVALID_AUDIO";
}

/** The largest file the API takes (`TranscriptionsController.MaxAudioBytes`, the worker's `NF_MAX_UPLOAD_BYTES`). */
export const MAX_UPLOAD_BYTES = 25 * 1024 * 1024;

/** The code `toApiError` gives an upload the server refused as too large (HTTP 413), which has no body of its own. */
export const TOO_LARGE_CODE = "PAYLOAD_TOO_LARGE";

/** A file the API would refuse for its size: said before it is uploaded, never after. An unknown size is sent. */
export function tooLarge(bytes: number | null | undefined): boolean {
  return (bytes ?? 0) > MAX_UPLOAD_BYTES;
}

/** The website's sentence for a file over the limit; a photo or PDF of a page is told what to do about a page. */
export function tooLargeLine(name?: string | null): string {
  return isPageFile(name)
    ? "That file is over 25 MB. Choose a smaller photo, or a PDF with fewer pages."
    : "That file is over 25 MB. Choose a shorter recording, or one saved as MP3 or M4A.";
}
