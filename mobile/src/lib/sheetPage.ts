/**
 * A page of printed music picked on the phone, for Record › Sheet music and Notes' "Add a page": a photo from the
 * gallery (`pickSheetPhoto`) or a PDF, and the question of what it is written in. One place, so both ask it alike.
 */
import * as DocumentPicker from "expo-document-picker";
import { withBusy } from "./busy";
import { showDialog } from "./dialog";
import { pickSheetPhoto } from "./imagePicker";
import { isPageFile } from "./importFile";

export interface SheetPage {
  uri: string;
  name: string;
  /** Bytes, when the picker says. */
  size: number | null;
}

/** A photo of the page from the gallery, or a PDF of it. Null when nothing was chosen. */
export async function pickSheetPage(from: "photo" | "pdf"): Promise<SheetPage | null> {
  if (from === "photo") {
    const photo = await pickSheetPhoto();
    return photo ? { uri: photo.uri, name: photo.name, size: photo.size } : null;
  }
  const res = await withBusy("Getting the file…", () =>
    DocumentPicker.getDocumentAsync({ type: "application/pdf", copyToCacheDirectory: true }),
  );
  const asset = res.canceled ? undefined : res.assets?.[0];
  if (!asset) return null;
  // A PDF some file apps name without its ending is still a PDF: named so, or it would be sent as a recording.
  const named = isPageFile(asset.name) || asset.mimeType !== "application/pdf";
  return { uri: asset.uri, name: named ? asset.name : `${asset.name || "sheet-music"}.pdf`, size: asset.size ?? null };
}

/** Is the page staff notation or tonic solfa? Null when the sheet is put away. */
export function askPageNotation(): Promise<"staff" | "solfa" | null> {
  return new Promise((resolve) => {
    showDialog({
      title: "What is the page written in?",
      message: "We read the tune off the page and write it in both solfa and staff notation.",
      choices: [
        { label: "Staff notation", icon: "music", onPress: () => resolve("staff") },
        { label: "Tonic solfa", icon: "doh", onPress: () => resolve("solfa") },
      ],
      actions: [{ label: "Cancel", style: "cancel", onPress: () => resolve(null) }],
    });
  });
}
