"""Makes the fonts in Mac/Assets (needs: pip package fonttools). Only run again when an icon or a weight is added.

  python make-fonts.py <folder with InterLight/Regular/SemiBold/Bold.ttf> <FluentSystemIcons-Regular.ttf>

The Segoe fonts of Windows may not be shipped with a Mac app. Two replacements are made:
- "Cutline Sans": Inter (SIL OFL 1.1; from the NuGet package Avalonia.Fonts.Inter) with the line height and the average
  text width of Segoe UI, so projects and screens keep their layout. The Black weight is extrapolated from Regular and Bold.
- "Cutline Icons": the icons the app uses, taken from Fluent UI System Icons (MIT; from the NuGet package
  IconFont.Maui.FluentIcons), placed at the character codes the shared code uses (those of the Windows icon font).
"""
import sys, os, copy
from fontTools.ttLib import TTFont
from fontTools import subset

SRC, FLUENT = sys.argv[1], sys.argv[2]
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'Assets')

# ---------------------------------------------------------------- text fonts
SEGOE_ASC, SEGOE_DESC = 2210 / 2048, 514 / 2048
TEXT = "U+0020-024F,U+0259,U+0300-0304,U+0306-0308,U+030A-030C,U+0326-0328,U+0370-03FF,U+0400-045F,U+0490-0491,U+04D8-04D9,U+1E00-1EFF,U+2002-2027,U+2030-203A,U+2044,U+20A0-20BF,U+2116,U+2122,U+2190-2199,U+21A9,U+21E7,U+2318,U+2325,U+2303,U+232B,U+2212,U+2215,U+2248,U+2260,U+2264,U+2265,U+25A0,U+25B2,U+25B6,U+25B8,U+25BC,U+25BE,U+25C0,U+25C6,U+25CF,U+2713,U+FF0B"

def extrapolate(a, b, k):
    """a + (b - a) * k for outlines, advances (Inter's weights share their point structure)"""
    f = copy.deepcopy(b)
    r = lambda x, y: int(round(x + (y - x) * k))
    for g in a.getGlyphOrder():
        ga, gb, go = a['glyf'][g], b['glyf'][g], f['glyf'][g]
        if gb.isComposite():
            for ca, cb, co in zip(ga.components, gb.components, go.components): co.x, co.y = r(ca.x, cb.x), r(ca.y, cb.y)
        elif gb.numberOfContours > 0:
            for i, (pa, pb) in enumerate(zip(ga.coordinates, gb.coordinates)): go.coordinates[i] = (r(pa[0], pb[0]), r(pa[1], pb[1]))
    for g in f.getGlyphOrder():
        f['glyf'][g].recalcBounds(f['glyf'])
        gg = f['glyf'][g]
        f['hmtx'][g] = (r(a['hmtx'][g][0], b['hmtx'][g][0]), getattr(gg, 'xMin', 0) if gg.numberOfContours else 0)
    return f

def track(f, em):
    """letter spacing: d font units off (or on) every advance, shared between both sides"""
    d = int(round(em * f['head'].unitsPerEm))
    half = d // 2
    marks = {g for g, w in f['hmtx'].metrics.items() if w[0] == 0}
    comp = {g for g in f.getGlyphOrder() if f['glyf'][g].isComposite()}
    for g in f.getGlyphOrder():
        if g in marks: continue
        gl = f['glyf'][g]
        if g not in comp and gl.numberOfContours > 0:
            for i, (x, y) in enumerate(gl.coordinates): gl.coordinates[i] = (x + half, y)
    # composites follow their base glyph (already moved); accents (zero width) move with it
    for g in comp:
        gl = f['glyf'][g]
        for i, c in enumerate(gl.components):
            if c.glyphName in marks: c.x += half
            elif i > 0 and c.glyphName not in marks: pass
    for g in f.getGlyphOrder():
        if g in marks: continue
        gl = f['glyf'][g]; gl.recalcBounds(f['glyf'])
        w = f['hmtx'][g][0]
        f['hmtx'][g] = (max(1, w + d), getattr(gl, 'xMin', 0) if gl.numberOfContours else 0)

def names(f, family, style, weight):
    n = f['name']; n.names = [r for r in n.names if r.nameID in (0, 13, 14)]
    for i, s in ((1, family), (2, style), (3, f'Cutline 1.0;{family} {style}'), (4, f'{family} {style}'), (5, 'Version 1.000'),
                 (6, (family + '-' + style).replace(' ', '')), (10, 'Inter, changed for Cutline: letter spacing, line height, weights')):
        n.setName(s, i, 3, 1, 0x409); n.setName(s, i, 1, 0, 0)
    f['OS/2'].usWeightClass = weight
    bold = style == 'Bold'
    f['OS/2'].fsSelection = (0x20 if bold else 0x40 if style == 'Regular' else 0) | 0x80
    f['head'].macStyle = 1 if bold else 0

def finish(f, family, style, weight, spacing, file):
    track(f, spacing)
    u = f['head'].unitsPerEm; h, o = f['hhea'], f['OS/2']
    h.ascent = o.sTypoAscender = o.usWinAscent = int(round(SEGOE_ASC * u))
    h.descent = o.sTypoDescender = -int(round(SEGOE_DESC * u)); o.usWinDescent = -h.descent
    h.lineGap = o.sTypoLineGap = 0
    names(f, family, style, weight)
    opt = subset.Options(); opt.layout_features = ['kern', 'mark', 'mkmk', 'ccmp', 'locl', 'tnum']; opt.name_IDs = ['*']; opt.notdef_outline = True; opt.hinting = False
    s = subset.Subsetter(opt); s.populate(unicodes=subset.parse_unicodes(TEXT.replace('U+', ''))); s.subset(f)
    f.save(os.path.join(OUT, file)); print(file, os.path.getsize(os.path.join(OUT, file)))

w = {n: TTFont(os.path.join(SRC, f'Inter{n}.ttf')) for n in ('Light', 'Regular', 'SemiBold', 'Bold')}
black = extrapolate(w['Regular'], w['Bold'], (900 - 400) / 300)
finish(copy.deepcopy(w['Regular']), 'Cutline Sans', 'Regular', 400, -0.032, 'CutlineSans-Regular.ttf')
finish(copy.deepcopy(w['SemiBold']), 'Cutline Sans', 'SemiBold', 600, -0.032, 'CutlineSans-SemiBold.ttf')
finish(copy.deepcopy(w['Bold']), 'Cutline Sans', 'Bold', 700, -0.019, 'CutlineSans-Bold.ttf')
finish(copy.deepcopy(w['Light']), 'Cutline Sans Light', 'Regular', 400, -0.050, 'CutlineSansLight.ttf')
finish(copy.deepcopy(w['SemiBold']), 'Cutline Sans Semibold', 'Regular', 400, -0.032, 'CutlineSansSemibold.ttf')
finish(black, 'Cutline Sans Black', 'Regular', 400, -0.045, 'CutlineSansBlack.ttf')

# ---------------------------------------------------------------- icons: code → Fluent icon name
ICONS = dict(E16F='copy', E707='location', E70D='chevron_down', E70E='chevron_up', E710='add', E711='dismiss', E712='more_horizontal', E713='settings',
    E714='video', E715='mail', E71B='link', E71E='search', E71F='zoom_out', E721='search', E72A='arrow_right', E72C='arrow_clockwise', E72E='lock_closed',
    E73E='checkmark', E740='arrow_expand', E74D='delete', E74E='save', E74F='speaker_mute', E765='keyboard', E767='speaker_2', E768='play', E769='pause',
    E76B='chevron_left', E76C='chevron_right', E77B='person', E783='error_circle', E785='lock_open', E790='color', E7A6='arrow_redo', E7A7='arrow_undo',
    E7A8='crop', E7AD='arrow_rotate_clockwise', E7B3='eye', E7B8='archive', E7BA='warning', E7C1='flag', E7C3='document', E7C9='cursor_hover', E7F4='desktop',
    E81C='history', E823='clock', E890='eye', E892='previous', E893='next', E896='arrow_download', E897='question', E898='arrow_upload', E8A3='zoom_in',
    E8A5='document', E8A9='grid', E8AB='arrow_swap', E8B3='select_all_on', E8B7='folder', E8B9='image_multiple', E8BB='dismiss', E8BD='chat', E8C6='cut',
    E8C8='copy', E8D2='text_font', E8D6='music_note_2', E8D8='arrow_sync_off', E8E1='thumb_like', E8E5='document_arrow_up', E8EE='arrow_repeat_all', E8F1='library',
    E90F='wrench', E916='timer', E91B='image', E921='subtract', E922='maximize', E923='square_multiple', E946='info', E993='speaker_1', E995='speaker_2',
    E99A='bot', E9A6='zoom_fit', E9F5='settings_cog_multiple', EB9F='image', EC32='drink_coffee', EC4A='top_speed', EC4F='music_note_1', ED1A='rectangle_portrait',
    ED1E='closed_caption', EF3C='eyedropper', F0E2='grid')
f = TTFont(FLUENT)
order = set(f.getGlyphOrder())
cmap, missing = {}, []
for code, name in ICONS.items():
    g = next((g for s in (20, 24, 16, 28) for g in (f'ic_fluent_{name}_{s}_regular',) if g in order), None)
    if g is None: missing.append((code, name))
    else: cmap[int(code, 16)] = g
if missing: print('MISSING', missing)
# the Windows icons fill more of their square: enlarge around the middle
u = f['head'].unitsPerEm
for g in set(cmap.values()):
    gl = f['glyf'][g]
    if gl.numberOfContours > 0:
        for i, (x, y) in enumerate(gl.coordinates): gl.coordinates[i] = (round(u / 2 + (x - u / 2) * 1.17), round(u / 2 + (y - u / 2) * 1.17))
        gl.recalcBounds(f['glyf']); f['hmtx'][g] = (u, gl.xMin)
# F5B0, a filled play triangle: drawn here
from fontTools.pens.ttGlyphPen import TTGlyphPen
pen = TTGlyphPen(None); u = f['head'].unitsPerEm
pen.moveTo((int(u * .28), int(u * .14))); pen.lineTo((int(u * .28), int(u * .86))); pen.lineTo((int(u * .86), int(u * .5))); pen.closePath()
g = cmap[0xF5B0] = 'ic_fluent_triangle_right_20_regular'; f['glyf'][g] = pen.glyph(); f['hmtx'][g] = (u, int(u * .28))
f['cmap'].tables = [t for t in f['cmap'].tables if t.isUnicode()][:1]
t = f['cmap'].tables[0]
if t.format != 4: t.format = 4; t.platEncID = 1
t.cmap = cmap
for tag in ('GSUB', 'GPOS', 'post'):
    if tag in f and tag != 'post': del f[tag]
opt = subset.Options(); opt.hinting = False; opt.name_IDs = ['*']; opt.glyph_names = False
s = subset.Subsetter(opt); s.populate(unicodes=list(cmap)); s.subset(f)
n = f['name']; n.names = [r for r in n.names if r.nameID in (0, 13, 14)]
for i, v in ((0, 'Fluent UI System Icons, (c) 2020 Microsoft Corporation, MIT License'), (1, 'Cutline Icons'), (2, 'Regular'), (3, 'Cutline Icons 1.0'), (4, 'Cutline Icons'), (5, 'Version 1.000'), (6, 'CutlineIcons')):
    n.setName(v, i, 3, 1, 0x409)
# Segoe MDL2 draws its icons in a square em with the baseline at the bottom: same box here
u = f['head'].unitsPerEm
f['hhea'].ascent = f['OS/2'].sTypoAscender = f['OS/2'].usWinAscent = u; f['hhea'].descent = f['OS/2'].sTypoDescender = 0; f['OS/2'].usWinDescent = 0
f['hhea'].lineGap = f['OS/2'].sTypoLineGap = 0
f.save(os.path.join(OUT, 'CutlineIcons.ttf')); print('icons', len(cmap), os.path.getsize(os.path.join(OUT, 'CutlineIcons.ttf')))
