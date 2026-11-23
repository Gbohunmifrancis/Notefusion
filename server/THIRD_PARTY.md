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
