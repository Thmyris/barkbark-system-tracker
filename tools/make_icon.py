"""Draws the app's icon and logo with the BarkBark suite's app icon maker (apps/make_app_icon.py in
the BarkBark suite assets): a white pulse line on a rose-red tile, the paw badge in the top-left
corner. Needs Pillow.

    python tools/make_icon.py

Writes assets/app.ico (16 to 256 px, for the exe, the window and the installer) and docs/logo.png
(256 px, for the README). Point BARKBARK_ASSETS at the assets folder if it moves.
"""
import importlib.util
import os
import sys

from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BRAND = os.environ.get('BARKBARK_ASSETS')
if not BRAND:
    sys.exit("Set BARKBARK_ASSETS to the suite assets directory to regenerate the icon.")
TILE = (225, 29, 72)   # rose-red #E11D48
GLYPH = (255, 255, 255, 255)

# The pulse, in shares of the side: flat, a small dip, a tall spike, a deep drop, flat again.
# Its box is 72% wide, centred; nothing of it enters the badge's circle at the top left.
PULSE = [(0.14, 0.58), (0.33, 0.58), (0.41, 0.44), (0.50, 0.80), (0.61, 0.26), (0.70, 0.58), (0.86, 0.58)]
STROKE = 0.085


def app_icon_maker():
    path = os.path.join(BRAND, 'apps', 'make_app_icon.py')
    if not os.path.exists(path):
        sys.exit('make_app_icon.py not found at %s - set BARKBARK_ASSETS' % path)
    spec = importlib.util.spec_from_file_location('make_app_icon', path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def glyph(n):
    """The pulse line on its own transparent layer, n x n, with round ends and joints."""
    img = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    pts = [(x * n, y * n) for x, y in PULSE]
    w = STROKE * n
    d.line(pts, fill=GLYPH, width=int(round(w)))
    for x, y in pts:
        d.ellipse([x - w / 2, y - w / 2, x + w / 2, y + w / 2], fill=GLYPH)
    return img


def main():
    ico = os.path.join(ROOT, 'assets', 'app.ico')
    logo = os.path.join(ROOT, 'docs', 'logo.png')
    app_icon_maker().build(glyph, TILE, ico, logo=logo)
    print('wrote', ico)
    print('wrote', logo)


if __name__ == '__main__':
    main()
