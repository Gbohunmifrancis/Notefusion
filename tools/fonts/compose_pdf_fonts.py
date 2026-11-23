"""Adds one glyph per Yoruba letter that Unicode has no precomposed form for (a dotted vowel, m or n with a tone
mark or macron), mapped at U+E000 + base*3 + mark, so jsPDF (no GPOS) draws the mark where the font's own anchors put it.
Must match BASES/MARKS in web-site/assets/pdf-fonts.js."""
import sys
from fontTools.ttLib import TTFont
from fontTools.ttLib.tables._g_l_y_f import Glyph, GlyphComponent

BASES = "ẹọẸỌ" + "mMnN"
MARKS = [0x300, 0x301, 0x304]
PUA = 0xE000

def anchors(font):
    """{(base glyph, mark glyph): (dx, dy)} from every mark-to-base subtable."""
    out = {}
    for lookup in font["GPOS"].table.LookupList.Lookup:
        subs = lookup.SubTable
        if lookup.LookupType == 9:
            subs = [s.ExtSubTable for s in subs if s.ExtensionLookupType == 4]
        elif lookup.LookupType != 4:
            continue
        for st in subs:
            marks = {g: r for g, r in zip(st.MarkCoverage.glyphs, st.MarkArray.MarkRecord)}
            for bg, br in zip(st.BaseCoverage.glyphs, st.BaseArray.BaseRecord):
                for mg, mr in marks.items():
                    ba = br.BaseAnchor[mr.Class]
                    if ba is None or (bg, mg) in out:
                        continue
                    out[(bg, mg)] = (ba.XCoordinate - mr.MarkAnchor.XCoordinate, ba.YCoordinate - mr.MarkAnchor.YCoordinate)
    return out

def main(src, dst):
    font = TTFont(src)
    cmap = font.getBestCmap()
    pos = anchors(font)
    glyf, hmtx = font["glyf"], font["hmtx"]
    order = list(font.getGlyphOrder())
    added = {}
    for bi, base in enumerate(BASES):
        for mi, mark in enumerate(MARKS):
            bg, mg = cmap[ord(base)], cmap[mark]
            if (bg, mg) not in pos:
                raise SystemExit(f"no anchor for {bg} + {mg}")
            dx, dy = pos[(bg, mg)]
            name = f"{bg}_{mg}.pdf"
            g = Glyph(); g.numberOfContours = -1; g.components = []
            for cname, x, y in ((bg, 0, 0), (mg, dx, dy)):
                c = GlyphComponent(); c.glyphName = cname; c.x, c.y = x, y; c.flags = 0x200 if cname == bg else 0  # USE_MY_METRICS on the base
                g.components.append(c)
            glyf.glyphs[name] = g
            hmtx.metrics[name] = (hmtx[bg][0], 0)
            order.append(name)
            added[PUA + bi * len(MARKS) + mi] = name
    font.setGlyphOrder(order)
    glyf.glyphOrder = order
    for g in added.values():
        glyf[g].recalcBounds(glyf)
        hmtx.metrics[g] = (hmtx.metrics[g][0], glyf[g].xMin)
    for t in font["cmap"].tables:
        if t.isUnicode():
            t.cmap.update(added)
    font.save(dst)
    print(dst, len(added), "glyphs added")

main(sys.argv[1], sys.argv[2])
