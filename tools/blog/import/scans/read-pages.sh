#!/bin/bash
# Reads a scanned book's pages for scans-run.mjs (docs/BLOG.md, "Importing tunes from scanned hymn books").
#
#   tools/blog/import/scans/read-pages.sh CACHE_DIR ARCHIVE_ID [--cut]
#
# CACHE_DIR (outside the repository) gets ARCHIVE_ID/ARCHIVE_ID.pdf from the Internet Archive, its pages at 300 dpi
# (pdftoppm), each page's words (tesseract: page.txt and page.hocr) and its music (homr, the server's reader, in
# the virtual environment HOMR_VENV: page.musicxml). With --cut (Sankey: several hymns a page), homr reads not the
# pages but the parts segment.py cuts them into at each hymn's heading (ARCHIVE_ID/seg/). Four at a time, one thread
# each; a page already read is skipped, so a stopped run resumes.
set -euo pipefail
CACHE=$1; ID=$2; CUT=${3:-}
HERE=$(cd "$(dirname "$0")" && pwd)
: "${HOMR_VENV:?set HOMR_VENV to a virtual environment with homr==0.7.0 (pip install homr==0.7.0 && homr --init)}"
export HOMR=$HOMR_VENV/bin/homr
mkdir -p "$CACHE/$ID/p"; cd "$CACHE/$ID"
[ -s "$ID.pdf" ] || curl -sS -L -o "$ID.pdf" "https://archive.org/download/$ID/$ID.pdf"
[ -e p/.rendered ] || { pdftoppm -r 300 -gray -png "$ID.pdf" p/pg && touch p/.rendered; }
ocr() { png=$1; base=${png%.png}; [ -s "$base.hocr" ] || OMP_THREAD_LIMIT=1 tesseract "$png" "$base" -l eng --psm 3 txt hocr >/dev/null 2>&1; }
music() {
  png=$1; base=${png%.png}
  { [ -e "$base.musicxml" ] || [ -e "$base.nomusic" ]; } && return 0
  OMP_NUM_THREADS=1 MKL_NUM_THREADS=1 OPENBLAS_NUM_THREADS=1 timeout 300 "$HOMR" "$png" > "$base.homr.log" 2>&1 || touch "$base.nomusic"
  rm -f "${base}_teaser.png"
}
export -f ocr music
ls p/pg-*.png | xargs -P 4 -I{} bash -c 'ocr {}'
if [ "$CUT" = "--cut" ]; then
  "${TOOLS_PYTHON:-python3}" -I "$HERE/segment.py" .
  ls seg/*.png | grep -v _teaser | xargs -P 4 -I{} bash -c 'music {}'
else
  ls p/pg-*.png | xargs -P 4 -I{} bash -c 'music {}'
fi
