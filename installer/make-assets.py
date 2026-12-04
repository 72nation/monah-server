"""Builds the installer's 72Nation branding (setup icon and wizard images) from the brand folder."""
import os, sys
from PIL import Image, ImageDraw, ImageFont
B = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.expanduser('~'), 'Pictures', '72nation', 'brand')
OUT = sys.argv[2] if len(sys.argv) > 2 else 'assets'
GREEN, GOLD, BONE = (11, 42, 37), (216, 180, 95), (247, 244, 234)

def font(sz, bold=False):
    try: return ImageFont.truetype(r'C:\Windows\Fonts\segoeuib.ttf' if bold else r'C:\Windows\Fonts\segoeui.ttf', sz)
    except OSError: return ImageFont.load_default()

Image.open(B + r'\app_icons\icon-256.png').convert('RGBA').save(OUT + r'\72nation.ico', sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
crest = Image.open(B + r'\logo\crest.png').convert('RGBA')
for scale, name in ((1, 'wizard.bmp'), (2, 'wizard@2x.bmp')):
    W, H = 164 * scale, 314 * scale
    im = Image.new('RGB', (W, H), GREEN)
    d = ImageDraw.Draw(im)
    d.rectangle([0, H - 6 * scale, W, H], fill=GOLD)
    c = crest.resize((120 * scale, 120 * scale), Image.LANCZOS)
    im.paste(c, ((W - c.width) // 2, 40 * scale), c)
    def center(t, y, f, fill):
        w = d.textlength(t, font=f); d.text(((W - w) / 2, y * scale), t, font=f, fill=fill)
    center('Monah Server', 178, font(17 * scale, True), BONE)
    center('by Andre Ross', 206, font(10 * scale), GOLD)
    center('72Nation LLC', 221, font(10 * scale), GOLD)
    center('One system · One network', 268, font(8 * scale), (200, 205, 195))
    center('One world', 280, font(8 * scale), (200, 205, 195))
    im.save(os.path.join(OUT, name))
for scale, name in ((1, 'small.bmp'), (2, 'small@2x.bmp')):
    S = 55 * scale
    im = Image.new('RGB', (S, S), (255, 255, 255))
    c = Image.open(B + r'\app_icons\icon-256.png').convert('RGBA').resize((S - 6 * scale, S - 6 * scale), Image.LANCZOS)
    im.paste(c, (3 * scale, 3 * scale), c)
    im.save(os.path.join(OUT, name))
print('assets ok')
