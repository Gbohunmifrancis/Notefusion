# The web PDFs' fonts

`web-site/assets/fonts/noto-sans-pdf-regular.ttf`, `noto-sans-pdf-bold.ttf` and `noto-sans-mono-pdf-regular.ttf` are what
the web app's jsPDF draws its PDFs with (`web-site/assets/pdf-fonts.js`), so Yoruba (ẹ ọ ṣ, tone marks), ń and ₦ print.
They are Noto Sans / Noto Sans Mono (SIL OFL 1.1, notice in `web-site/assets/fonts/LICENSE.txt`), unhinted TTFs from
https://github.com/notofonts/notofonts.github.io, made like this:

1. Cut to the ranges the PDFs need:
   `pyftsubset <font>.ttf --unicodes=U+0020-024F,U+0300-036F,U+1E00-1EFF,U+2000-206F,U+20A6 --layout-features='*' --no-hinting --output-file=<out>.ttf`
2. Add one glyph per Yoruba letter Unicode has no precomposed form for (ẹ ọ Ẹ Ọ m M n N with a grave, acute or macron),
   built from the font's own mark anchors, at U+E000 + base×3 + mark: `python compose_pdf_fonts.py <in>.ttf <out>.ttf`.
   jsPDF does no mark positioning (GPOS), so `NfPdfFonts.prepare()` swaps each such pair for its glyph after NFC.
   `BASES`/`MARKS` here must match `pdf-fonts.js`.

The fonts are cached for a year (`/assets/fonts/*` in `web-site/_headers`): a changed font needs a new file name.
