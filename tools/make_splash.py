"""Generates Resources/Splash/splash.svg: the check-engine lamp plus a hand-drawn "kosmilab" signature.
The lettering is an original cursive centreline stroked many times along a slanted nib, which gives the
thick/thin contrast of a broad-nib calligraphy pen. Run: python3 tools/make_splash.py"""
import math, pathlib, sys

ENGINE = ('M330 450 H400 L430 405 H610 L640 450 H690 V490 H730 V420 H762 V640 H730 V570 H690 V640 '
          'L640 682 H420 L380 640 H330 Z M270 440 V600 M270 520 H330 M462 340 H562 M512 340 V405')

# Cursive centreline: one continuous pen stroke (baseline y=0, x-height 30, ascenders to -80)
WORD = ' '.join([
    'M -16 6 C -6 2 8 -40 12 -62 C 14 -76 8 -86 3 -78 C -1 -70 2 -30 0 0',          # k loop + stem
    'C 4 -18 14 -31 22 -31 C 31 -31 28 -15 13 -14 C 20 -12 24 -2 30 0 C 33 1 36 0 39 -3',  # k bowl + leg
    'C 42 -16 47 -28 55 -30 C 46 -31 40 -20 42 -10 C 44 0 56 2 60 -10 C 62 -20 60 -30 55 -30',  # o
    'C 59 -28 65 -28 71 -30',                                                          # o tie
    'C 73 -31 75 -33 77 -37 C 79 -24 87 -14 85 -6 C 83 2 72 2 70 -4 C 76 0 86 2 93 -3',  # s
    'C 96 -12 98 -26 101 -30 C 105 -34 111 -32 111 -22 C 111 -12 109 -4 109 0',        # m hump 1
    'C 111 -16 115 -30 121 -30 C 127 -30 129 -22 128 -12 C 127 -6 127 -2 127 0',      # m hump 2
    'C 129 -16 133 -30 139 -30 C 145 -30 147 -22 146 -12 C 145 -4 147 0 153 0 C 155 0 157 -1 159 -3',  # m hump 3
    'C 161 -14 164 -26 165 -30 C 164 -18 163 -6 165 -1 C 167 1 171 0 175 -4',         # i
    'C 181 -20 193 -60 191 -76 C 190 -85 183 -83 183 -70 C 183 -50 181 -20 183 -4 C 185 1 191 0 195 -4',  # l
    'C 197 -16 205 -28 215 -30 C 207 -32 199 -22 201 -10 C 203 0 213 0 217 -12',      # a bowl
    'C 218 -20 219 -26 219 -30 C 218 -20 217 -6 219 -1 C 221 1 225 0 229 -4',         # a stem
    'C 235 -20 247 -60 245 -76 C 244 -85 237 -83 237 -70 C 237 -50 235 -20 237 -6',   # b loop + stem
    'C 239 0 247 0 251 -10 C 255 -22 249 -31 243 -26 C 248 -26 254 -27 262 -29',      # b bowl + tie
    'C 272 -31 282 -24 292 -28',                                                       # tail flourish
])
DOT = 'M 168 -45 C 169 -46 170 -46 171 -45'
SWASH = 'M 20 16 C 90 26 200 6 300 12'

def nib_strokes(d, color, width, angle_deg=35, copies=15, hair=1.4, opacity=1.0):
    a = math.radians(angle_deg)
    out = []
    for i in range(copies):
        t = (i / (copies - 1) - 0.5) * width
        dx, dy = math.cos(a) * t, -math.sin(a) * t
        out.append(f'<path d="{d}" transform="translate({dx:.2f} {dy:.2f})" stroke="{color}" '
                   f'stroke-width="{hair}" stroke-opacity="{opacity}"/>')
    return '\n'.join(out)

def lamp(transform):
    layers = [('#FF9F1A', 0.10, 110), ('#FF9F1A', 0.16, 80), ('#FFA726', 0.30, 56), ('#FFB300', 1, 36), ('#FFE08A', 1, 12)]
    paths = '\n'.join(f'<path d="{ENGINE}" stroke="{c}" stroke-opacity="{o}" stroke-width="{w}"/>' for c, o, w in layers)
    return f'<g transform="{transform}" fill="none" stroke-linejoin="round" stroke-linecap="round">\n{paths}\n</g>'

def signature(transform):
    body = '\n'.join([
        nib_strokes(WORD, '#FFC861', 5.5, opacity=0.18, hair=6),   # soft glow
        nib_strokes(WORD, '#FFD789', 5.5),
        nib_strokes(DOT, '#FFD789', 5.5, hair=2.2),
        nib_strokes(SWASH, '#FFC861', 3.0, angle_deg=20, copies=9, hair=1.1, opacity=0.8),
    ])
    return f'<g transform="{transform}" fill="none" stroke-linejoin="round" stroke-linecap="round">\n{body}\n</g>'

# Layout (456 x 456 box). The lamp sits in the centre so Android 12+'s small round splash crop still shows it;
# the signature sits lower. The animated intro composites the same artwork from separate layer images.
LAMP_X, LAMP_Y, LAMP_S = 228, 212, 0.46
SIG_X, SIG_Y, SIG_S, SIG_SKEW = 228, 390, 0.80, -14

svg = f'''<?xml version="1.0" encoding="UTF-8"?>
<svg width="456" height="456" viewBox="0 0 456 456" xmlns="http://www.w3.org/2000/svg">
{lamp(f"translate({LAMP_X} {LAMP_Y}) scale({LAMP_S}) translate(-516 -511)")}
{signature(f"translate({SIG_X} {SIG_Y}) scale({SIG_S}) skewX({SIG_SKEW}) translate(-138 6)")}
</svg>
'''
root = pathlib.Path(__file__).parent.parent / 'DpfMonitor'
(root / 'Resources/Splash/splash.svg').write_text(svg)

# Layers for the animated intro (Views/IntroPage.cs): same 456 box as the splash so they line up exactly.
def layer_svg(body):
    return f'''<?xml version="1.0" encoding="UTF-8"?>
<svg width="456" height="456" viewBox="0 0 456 456" xmlns="http://www.w3.org/2000/svg">
{body}
</svg>
'''
LAMP_T = f"translate({LAMP_X} {LAMP_Y}) scale({LAMP_S}) translate(-516 -511)"
SIG_T = f"translate({SIG_X} {SIG_Y}) scale({SIG_S}) skewX({SIG_SKEW}) translate(-138 6)"
def lamp_layers(layers):
    paths = '\n'.join(f'<path d="{ENGINE}" stroke="{c}" stroke-opacity="{o}" stroke-width="{w}"/>' for c, o, w in layers)
    return f'<g transform="{LAMP_T}" fill="none" stroke-linejoin="round" stroke-linecap="round">\n{paths}\n</g>'
layers = {
    'intro_glow': lamp_layers([('#FF9F1A', 0.10, 110), ('#FF9F1A', 0.16, 80), ('#FFA726', 0.30, 56)]),
    'intro_core': lamp_layers([('#FFB300', 1, 36)]),
    'intro_hot': lamp_layers([('#FFE08A', 1, 12)]),
    'intro_off': lamp_layers([('#3B2E16', 1, 36)]),
    'intro_sig': signature(SIG_T),
    'intro_glint': f'<g transform="{SIG_T}" fill="none" stroke-linejoin="round" stroke-linecap="round">\n'
                   + nib_strokes(WORD, '#FFFFFF', 5.5, copies=11, hair=1.6) + '\n</g>',
}
for name, body in layers.items():
    (root / f'Resources/Images/{name}.svg').write_text(layer_svg(body))
(root / 'Controls/IntroArt.g.cs').unlink(missing_ok=True)
print('wrote splash.svg and intro layers')
