import { Linking } from 'react-native';
import { fileSize } from './blobStore';
import { showDialog } from './dialog';
import { fileExtension } from './importFile';

/**
 * Profile-photo picking, isolated behind one function.
 *
 * `expo-image-picker` is required lazily for the same reason `push.ts` defers
 * `expo-notifications`: it is a native module, so an older binary that predates it
 * would crash on import at app start rather than merely failing at the tap. Here the
 * failure is contained to this call and reported honestly.
 */

export interface PickedImage {
  uri: string;
  fileName: string;
  mimeType: string;
}

/**
 * Opens the photo library and returns the chosen image, or null if the user
 * cancelled, refused permission, or this build cannot pick images. Explains
 * itself in each of those cases — the caller only has to handle null.
 */
export async function pickProfileImage(): Promise<PickedImage | null> {
  let ImagePicker: typeof import('expo-image-picker');
  try {
    ImagePicker = require('expo-image-picker') as typeof import('expo-image-picker');
  } catch {
    showDialog({
      title: 'Not available in this build',
      message:
        'Choosing a photo needs a newer version of the app. Please update to continue.',
      icon: 'keep-offline',
    });
    return null;
  }

  const permission = await ImagePicker.requestMediaLibraryPermissionsAsync();
  if (!permission.granted) {
    // canAskAgain false means the OS will no longer show the prompt, so pointing
    // at Settings is the only actionable advice.
    if (permission.canAskAgain) return null;
    showDialog({
      title: 'Photo access blocked',
      message: 'Allow photo access in system settings to choose a profile picture.',
      icon: 'lock',
      actions: [
        { label: 'Open Settings', icon: 'settings', onPress: () => Linking.openSettings() },
        { label: 'Not now', style: 'cancel' },
      ],
    });
    return null;
  }

  const result = await ImagePicker.launchImageLibraryAsync({
    mediaTypes: ['images'],
    allowsEditing: true,
    aspect: [1, 1], // The avatar is a circle; crop to square before uploading.
    quality: 0.8,
    // Downscale on the device rather than shipping a 12 MP original over mobile
    // data — the avatar renders at ~104pt, and the API caps the upload at 5 MB.
    exif: false,
  });

  if (result.canceled || result.assets.length === 0) return null;

  const asset = result.assets[0];
  const mimeType = asset.mimeType ?? 'image/jpeg';
  const extension = mimeType === 'image/png' ? 'png' : mimeType === 'image/webp' ? 'webp' : 'jpg';

  return {
    uri: asset.uri,
    fileName: asset.fileName ?? `avatar.${extension}`,
    mimeType,
  };
}

/** A picture for the support chat: the gallery's, re-encoded by the picker, as `pickSheetPhoto` does. */
export interface PickedChatPicture {
  uri: string;
  name: string;
  /** Bytes as written to the phone's cache; 0 when it cannot be read. */
  size: number;
}

/**
 * A screenshot or photo from the gallery for the support chat. The gallery only (no camera permission), re-encoded at
 * quality 0.7 without its EXIF, so a phone's photo goes up at a fraction of its bytes. Null when nothing was chosen, or
 * (said) when this build cannot pick images.
 */
export async function pickChatPicture(): Promise<PickedChatPicture | null> {
  let ImagePicker: typeof import('expo-image-picker');
  try {
    ImagePicker = require('expo-image-picker') as typeof import('expo-image-picker');
  } catch {
    showDialog({
      title: 'Not available in this build',
      message: 'Sending a picture needs a newer version of the app. You can describe it in words for now.',
      icon: 'keep-offline',
    });
    return null;
  }

  const result = await ImagePicker.launchImageLibraryAsync({ mediaTypes: ['images'], quality: 0.7, exif: false });
  if (result.canceled || result.assets.length === 0) return null;

  const asset = result.assets[0];
  return {
    uri: asset.uri,
    name: `picture.${fileExtension(asset.uri) || 'jpg'}`,
    size: fileSize(asset.uri),
  };
}

export interface PickedPage {
  uri: string;
  name: string;
  /** Bytes as written to the phone's cache; 0 when it cannot be read. */
  size: number;
}

/**
 * A photo of printed music from the phone's gallery, for Record's "Sheet music". The gallery only, never the camera
 * (the app has no camera permission), and the system's photo picker asks for no permission of its own. Re-encoded at
 * quality 0.8, so a phone's photo goes up at a fraction of its bytes; the picker has no way to make it smaller in
 * pixels. Named for the file the picker wrote, not the gallery's name: a HEIC photo comes back as a JPEG.
 * Null when nothing was chosen, or (said) when this build cannot pick images.
 */
export async function pickSheetPhoto(): Promise<PickedPage | null> {
  let ImagePicker: typeof import('expo-image-picker');
  try {
    ImagePicker = require('expo-image-picker') as typeof import('expo-image-picker');
  } catch {
    showDialog({
      title: 'Not available in this build',
      message: 'Choosing a photo needs a newer version of the app. You can still import a PDF or a photo as a file.',
      icon: 'keep-offline',
    });
    return null;
  }

  const result = await ImagePicker.launchImageLibraryAsync({ mediaTypes: ['images'], quality: 0.8, exif: false });
  if (result.canceled || result.assets.length === 0) return null;

  const asset = result.assets[0];
  return {
    uri: asset.uri,
    name: `sheet-music.${fileExtension(asset.uri) || 'jpg'}`,
    size: fileSize(asset.uri),
  };
}
