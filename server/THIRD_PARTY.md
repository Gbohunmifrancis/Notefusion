# Third-party programs in the worker image

## homr — reading photos and PDFs of printed music

- Source: https://github.com/liebharc/homr (version 0.7.0 from PyPI, with the models its `homr --init` downloads)
- Licence: GNU Affero General Public License v3.0
- How it is used: installed unmodified in its own virtual environment (`/opt/homr`) and run as a separate program,
  one page at a time, by `app/pipeline/sheet_reader.py`, which reads the MusicXML it writes. NoteFusion's code does
  not import, link or change it. Its source is available at the address above.

## Tesseract — reading the words printed on a page of music

- Source: https://github.com/tesseract-ocr/tesseract (Debian's `tesseract-ocr` and `tesseract-ocr-eng` packages)
- Licence: Apache License 2.0
- How it is used: run as a separate program (`NF_OCR_BIN`, default `tesseract`) by `app/pipeline/page_words.py` on the
  first pages of a photographed or PDF score, to read the title and words printed there and name the hymn among those
  sung to the matched tune. The text is used for that job only and kept nowhere.

## faster-whisper, CTranslate2 and Whisper small — a song's words

- faster-whisper: https://github.com/SYSTRAN/faster-whisper (version 1.2.1 from PyPI), MIT; CTranslate2:
  https://github.com/OpenNMT/CTranslate2 (from PyPI with it), MIT.
- The model: OpenAI's Whisper "small" (https://github.com/openai/whisper), MIT, as converted by Systran
  (https://huggingface.co/Systran/faster-whisper-small, revision 536b0662742c02347bc0e980a01041f333bce120), MIT;
  fetched into the image at build time and checked against its hashes.
- How it is used: run on our own server, in a child process, by `app/pipeline/lyrics.py` on a song's separated vocal,
  to hear its words and lay them under its notes. Nothing is sent anywhere else, and the audio is deleted with the job.

## SheetSage2 and MERT-v2-FullSong — a song's second reading

- SheetSage2: https://huggingface.co/m-a-p/SheetSage2 (revision b83c3d79a6d98bcffaf8f9ed112c90aa887887bc); Jiang
  et al., "SheetSage2", arXiv 2610.05336. Its encoder, MERT-v2-FullSong:
  https://huggingface.co/m-a-p/MERT-v2-FullSong (revision d8ba1c745e733b3908ce6ad16ebeb17ac7600a42, the one
  SheetSage2's own configuration names).
- Licence: the weights of both are Creative Commons Attribution-NonCommercial 4.0 International (CC BY-NC 4.0).
  NoteFusion is a commercial service, so they are used here only with the written permission of their authors,
  which the owner holds; without that permission this must stay off. Their decoder runs on Hugging Face
  Transformers (Apache 2.0) and PyTorch (BSD-style); their own `LICENSE` and `THIRD_PARTY_NOTICES.md` are kept
  beside the weights in the image.
- How it is used: only in an image built with `NF_SHEETSAGE=1` (off by default; `sheetsage/` holds the recipe and
  the hash of every file fetched, its code included). Installed unmodified in its own virtual environment
  (`/opt/sheetsage`) and run as a separate program, on our own server, by `app/pipeline/sheetsage.py` on a song
  whose voice was separated from its band: the notes and bar lines it writes are checked against our own reading of
  the voice and, where the two agree, make the sheet (`app/pipeline/sheetsage_sheet.py`). NoteFusion's code does
  not import or change it. Nothing is sent anywhere else, and the audio is deleted with the job. Or, with
  `NF_SHEETSAGE_URL`, the same installation runs on a host of NoteFusion's own on Cloudflare (`sheetsage/Dockerfile`,
  `sheetsage/service.py`, `ops/cloudflare/sheetsage`): only the WAV the worker decoded is sent there, over HTTPS with a
  key, and its working copy is deleted when the reading is done. Before that is switched on, the owner checks that
  the authors' permission covers it.

## LRCLIB — a song's published lyrics

- Service: https://lrclib.net (its public API, no key), asked by `app/pipeline/lyrics_lookup.py` with a song's title,
  artist and length only. Its lyrics are contributed by its users; the song's words remain their writers' copyright.
  The owner chose to lay them under a sheet's notes (where a song's own words, heard by Whisper, would go);
  `NF_LYRICS_LOOKUP=0` stops every lookup.

## Pyphen — syllables

- Source: https://github.com/Kozea/Pyphen (version 0.18.1 from PyPI), GPL 2.0+ / LGPL 2.1+ / MPL 1.1 (used under the
  LGPL); its English hyphenation patterns come from LibreOffice (LGPL/MPL).
- How it is used: imported unmodified by `app/pipeline/lyrics.py` to split a song's English words into syllables.

## Verovio, CairoSVG, pypdf and the fonts — the publishing studio's PDFs

- Verovio: https://github.com/rism-digital/verovio (version 6.4.1 from PyPI), GNU Lesser General Public License v3.0.
  Imported unmodified by `app/studio/engrave.py` to engrave an arrangement's MusicXML into SVG pages (its own Leipzig
  music font, drawn as shapes).
- CairoSVG: https://github.com/Kozea/CairoSVG (version 2.9.1), GNU Lesser General Public License v3.0, on Debian's
  `libcairo2` (LGPL-2.1 / MPL-1.1): turns each page into PDF, unmodified.
- pypdf: https://github.com/py-pdf/pypdf (version 7.0.0), BSD 3-Clause: joins the pages and reads them back for the
  checks in `app/studio/checks.py`.
- Liberation Serif (Debian's `fonts-liberation`, SIL Open Font License 1.1) and DejaVu Sans (`fonts-dejavu-core`, a
  free licence based on the Bitstream Vera licence): embedded in the PDFs as their text faces.
- Used only for the admin console's publishing studio (docs/ARRANGEME.md); no user's transcription goes through them.

## Salamander Grand Piano and MuseScore General — the rehearsal tracks' instruments

- Piano: Salamander Grand Piano V3 by Alexander Holm (https://archive.org/details/SalamanderGrandPianoV3), licensed
  under CC BY 3.0 (https://creativecommons.org/licenses/by/3.0/): 17 notes of its soft layer, mixed to mono, resampled
  to 22 050 Hz, trimmed and level-matched by NoteFusion (`app/data/samples/piano/LICENSE.txt` says how), the same pack
  the web and phone players use, stored as FLAC.
- Saxophone, trumpet, violin, cello and guitar: rendered by NoteFusion from MuseScore_General.sf3
  (https://ftp.osuosl.org/pub/musescore/soundfont/MuseScore_General/), MIT License; its text and acknowledgements are in
  `app/data/samples/LICENSE-instruments.txt`.
- How they are used: `app/pipeline/part_audio.py` plays them to make the rehearsal tracks and sheet playback sent on
  WhatsApp as voice notes.
