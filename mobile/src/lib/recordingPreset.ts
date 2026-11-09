/**
 * What the microphone records. Pure, so the choice is testable without the native recorder; RecordScreen lays it
 * over expo-audio's AAC preset.
 *
 * Every take is AAC in an .m4a at 22,050 Hz mono — the rate the worker resamples every upload to before pyin and
 * Basic Pitch (server/app/pipeline/transcriber.py loads at sr=22050, mono) — at 32 kbps. It used to be 128 kbps
 * unless Data saver was on; measured on the sung corpus through the worker (16 cases, ffmpeg's AAC at these
 * settings): note F1 0.974 at 128 kbps and 0.979 at 32 kbps, the key the same on every case, syllable accuracy
 * unchanged; 30 s is about 125 KB at 32 kbps against ~480 KB at a nominal 128 kbps. A voice's fundamental sits far
 * below what 32 kbps AAC keeps, so everyone now uploads a quarter of the bytes for the same transcription, and Data
 * saver has nothing left to lower here. Only claps (rhythm practice) keep 128 kbps.
 */

export interface RecordingProfile {
  sampleRate: number;
  numberOfChannels: number;
  /** Bits per second the encoder is asked for. */
  bitRate: number;
}

/** The Record screen's take: 32 kbps, a quarter of the bytes of the 128 kbps it used to be, the same transcription. */
export const STANDARD_PROFILE: RecordingProfile = { sampleRate: 22050, numberOfChannels: 1, bitRate: 32_000 };

/** Data saver: the same take, now that the standard one is as small. */
export const DATA_SAVER_PROFILE: RecordingProfile = STANDARD_PROFILE;

/** Claps (rhythm practice): expo-audio's HIGH_QUALITY rate, as their onsets are what is marked. */
export const CLAPS_PROFILE: RecordingProfile = { sampleRate: 22050, numberOfChannels: 1, bitRate: 128_000 };

/**
 * A practice take: always the 32 kbps AAC, whatever data saver says. The grader reads only the voice's pitch, and the
 * same takes marked at 128 and 32 kbps came out the same, note for note, on 11 of 12 cases (the twelfth moved one note
 * on the hit/near line by 10 cents, pyin's own step), at a third of the bytes: the upload that held the mark on a slow
 * connection. Claps (rhythm) keep 128 kbps (`CLAPS_PROFILE`): their onsets are what is marked there.
 */
export const PRACTICE_PROFILE: RecordingProfile = STANDARD_PROFILE;

export function recordingProfile(dataSaver: boolean): RecordingProfile {
  return dataSaver ? DATA_SAVER_PROFILE : STANDARD_PROFILE;
}

/** Roughly how many bytes `seconds` of audio take at this profile (the MP4 container adds ~2%). */
export function estimatedBytes(seconds: number, profile: RecordingProfile): number {
  return Math.round(((profile.bitRate / 8) * seconds) * 1.02);
}

/** A take shorter than this holds nothing to write down: a second tap by mistake, not a tune. */
export const MIN_TAKE_SECONDS = 2;

/** What the Record screen says of a take that short; nothing is uploaded and nothing is used up. */
export const TOO_SHORT_LINE = "That was too short to hear. Try again.";

/** Whether a take that ran `seconds` (whole seconds on the screen's clock) is thrown away unsent. */
export function takeTooShort(seconds: number): boolean {
  return seconds < MIN_TAKE_SECONDS;
}
