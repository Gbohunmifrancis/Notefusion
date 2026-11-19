# Checking the engine on real Nigerian songs

The engine is measured every day on songs whose notes are known, but those are composed or synthetic. To know how it
does on the songs people actually bring (Afrobeats, amapiano, Nigerian hip hop), a musician writes down what they hear
in a song's 30-second Apple Music preview, and `server/tests/accuracy/chart_songs.py` scores the engine against it.

## Which songs

`server/tests/accuracy/chart_frozen.json` lists Apple Music Nigeria's most-played songs on the day it was frozen (rank,
artist, title, Apple id). Refresh it with `python -m tests.accuracy.chart_songs --freeze --top 30` from `server/`.

## Writing a reference

Listen to the song's preview on Apple Music (the same 30 seconds the engine reads; the bench caches them under
`~/.cache/notefusion/chart/<id>.m4a` too). For each song, make one file named `<id>.json`:

```json
{
  "doh": "A",
  "time": "4/4",
  "bpm": 104,
  "from": 3.5,
  "to": 18.0,
  "solfa": "| d : r . m : - : s | l : - : s : m |",
  "words": "If you like, I could lie, me and you go somewhere nice",
  "rapped": [[18.0, 29.0]]
}
```

- `doh`: the key's doh as you would write "Doh is A" (A, Bb, F#...).
- `time` and `bpm`: the meter and the tempo you would print on the sheet (most Afrobeats is 4/4 at 95-120).
- `from` and `to`: the seconds of the preview your `solfa` and `words` cover; one clear sung phrase or hook is enough.
- `solfa`: that stretch's tune in Curwen, as a hymn book prints it (octave marks may be left out: the score ignores them).
- `words`: the words sung in that stretch, as you hear them (Pidgin and Yoruba spelled as you would write them).
- `rapped`: the seconds of the preview that are rapped or spoken rather than sung; `[]` when none.

Ten songs give a first reading; thirty give a number worth tuning against.

## Keep them out of the repository

A song's melody and words are copyright, so reference files are never committed. Keep them in a folder of your own
and point the bench at it:

```bash
cd server && NF_CHART_REFS=~/chart-refs python -m tests.accuracy.chart_songs --out chart_report.json
```

The run prints each song's singing score, notes, key, tempo and words, and for each song with a reference its marks:
`doh`, `tempo`, `syllables` (1 - edit distance over the reference's syllables), `word_error` (lower is better) and
`rapped_found`/`rapped_false`; then the mean of each.
