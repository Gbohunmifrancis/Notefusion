/**
 * The PDF's header for a song, laid out as a published arrangement: the title centred, "Arranged by / NoteFusion
 * Editions" top left, "By / <artist>" top right. Pure, so it is tested (`pdfCredit.test.ts`); the Result screen's
 * Download PDF uses it, and asks who the song is by when nothing says.
 */

/** What a result says about where its song came from (a subset of `TranscriptionResult`). */
export interface SongResult {
  source?: { title?: string | null; artist?: string | null } | null;
  fileTags?: { title?: string | null; artist?: string | null } | null;
  singing?: unknown;
}

/** What a saved sheet adds (a subset of `SavedTranscription`, and the Result's params). */
export interface SongSheet {
  artist?: string | null;
  fromLink?: boolean | null;
  hasBacking?: boolean | null;
}

export const ARRANGER = "NoteFusion Editions";

export interface PdfHeader {
  title: string;
  left: [string, string] | null;
  right: [string, string] | null;
}

/** An artist worth printing: trimmed, never blank or a tagger's "Unknown Artist". */
function clean(name: string | null | undefined): string | null {
  const t = (name ?? "").trim();
  if (!t || t.toLowerCase() === "unknown artist") return null;
  return t;
}

/** Who the song is by, as far as anything says: the sheet's own, the link's, then the file's tags. */
export function artistFor({ result, sheet }: { result: SongResult; sheet?: SongSheet | null }): string | null {
  return clean(sheet?.artist) ?? clean(result.source?.artist) ?? clean(result.fileTags?.artist);
}

/** A song (linked, a separated upload, tagged with an artist), not a hummed tune or a hymn sung alone. */
export function isSong({ result, sheet }: { result: SongResult; sheet?: SongSheet | null }): boolean {
  return (
    !!result.source ||
    !!clean(result.fileTags?.artist) ||
    !!result.singing ||
    !!sheet?.fromLink ||
    !!sheet?.hasBacking ||
    artistFor({ result, sheet }) !== null
  );
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

/** The title to print: the sheet's name without a trailing " — Artist" when the artist is printed apart. */
export function titleFor({ title, result, artist }: { title?: string | null; result: SongResult; artist?: string | null }): string {
  const given = (title ?? "").trim() || (result.source?.title ?? "").trim() || (result.fileTags?.title ?? "").trim();
  if (!given) return "Untitled";
  const a = clean(artist);
  if (!a) return given;
  const stripped = given.replace(new RegExp(`\\s+[—–-]\\s*${escapeRegExp(a)}\\s*$`, "i"), "").trim();
  return stripped || given;
}

/** What to offer in the "Who is this song by?" field: the file's tag, else what follows " — " in the title. */
export function artistGuess({ title, result }: { title?: string | null; result: SongResult }): string {
  const tagged = clean(result.fileTags?.artist);
  if (tagged) return tagged;
  const t = (title ?? "").trim();
  const at = t.lastIndexOf(" — ");
  if (at > 0) return clean(t.slice(at + 3)) ?? "";
  return "";
}

/** The header blocks: the arranger for every song, the artist only when known; neither for a tune that is no song. */
export function header({ title, artist, song }: { title: string; artist?: string | null; song: boolean }): PdfHeader {
  const a = clean(artist);
  return {
    title,
    left: song ? ["Arranged by", ARRANGER] : null,
    right: song && a ? ["By", a] : null,
  };
}
