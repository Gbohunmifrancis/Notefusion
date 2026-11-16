/** What the support chat takes from the gallery: pure, so it is tested without the native picker (`imagePicker.pickChatPicture`). */

/** The most the support chat takes (the server's limit too, which reads the bytes for what they are). */
export const CHAT_PICTURE_MAX_BYTES = 5 * 1024 * 1024;

/**
 * Why a picked picture cannot go to the support chat, or null when it can: a JPEG, PNG or WebP (by the file the picker
 * wrote) of at most 5 MB. The server checks again and is the one that decides.
 */
export function chatPictureProblem(name: string, size: number): string | null {
  const ext = (name.split('.').pop() ?? '').toLowerCase();
  if (!['jpg', 'jpeg', 'png', 'webp'].includes(ext)) return 'Send a photo or screenshot as a JPEG, PNG or WebP picture.';
  if (size > CHAT_PICTURE_MAX_BYTES) return "That picture is over 5 MB. Send a screenshot of the part that matters.";
  return null;
}
