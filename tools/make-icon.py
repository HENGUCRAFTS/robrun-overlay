"""Draws the app icon (a robber's mask with watching eyes) and writes src/RobRunOverlay/app.ico and site/img/icon.png.
Run from the repo root: python tools/make-icon.py [preview.png]. Needs Pillow."""
import os
import sys
from PIL import Image, ImageDraw

LIME, INK, WHITE = (212, 245, 60, 255), (20, 22, 26, 255), (250, 252, 240, 255)
SHADE, LIGHT = (176, 210, 34, 255), (46, 50, 57, 255)
N = 2048   # drawn big, then scaled down


def draw(px):
    small = px <= 24                      # tiny sizes: no extras, bigger eyes
    k = N / 256
    im = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    def box(x0, y0, x1, y1): return [x0 * k, y0 * k, x1 * k, y1 * k]
    m = 0 if small else 8
    tile = box(m, m, 256 - m, 256 - m); r = 56 * k
    d.rounded_rectangle(tile, r, LIME)

    # Head and shoulders, kept inside the tile.
    art = Image.new('RGBA', (N, N), (0, 0, 0, 0)); a = ImageDraw.Draw(art)
    if not small:
        a.polygon([(178 * k, 60 * k), (256 * k, 138 * k), (256 * k, 256 * k), (60 * k, 256 * k)], SHADE)   # flat shadow
        a.rounded_rectangle(box(28, 206, 228, 330), 58 * k, INK)     # shoulders
        a.rounded_rectangle(box(58, 32, 198, 250), 70 * k, INK)
        a.arc(box(69, 43, 187, 161), 188, 258, LIGHT, int(7 * k))    # light on the forehead
        a.line([(76 * k, 214 * k), (180 * k, 214 * k)], LIGHT, int(6 * k))   # fold at the neck
        eye, pupils = box(74, 94, 182, 146), [(101, 120), (149, 120)]
        pr, rr = 15, 26
    else:
        a.rounded_rectangle(box(6, 208, 250, 330), 60 * k, INK)
        a.rounded_rectangle(box(34, 16, 222, 300), 92 * k, INK)
        eye, pupils = box(50, 84, 206, 160), [(96, 122), (164, 122)]
        pr, rr = 21, 38
    a.rounded_rectangle(eye, rr * k, WHITE)
    for x, y in pupils:
        x += 0 if small else 7                                      # both look to the side
        a.ellipse(box(x - pr, y - pr, x + pr, y + pr), INK)
        if not small: a.ellipse(box(x + 1, y - 10, x + 10, y - 1), WHITE)
    mask = Image.new('L', (N, N), 0); ImageDraw.Draw(mask).rounded_rectangle(tile, r, 255)
    clipped = Image.new('RGBA', (N, N), (0, 0, 0, 0)); clipped.paste(art, (0, 0), mask)
    im.alpha_composite(clipped)
    return im.resize((px, px), Image.LANCZOS)


sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
imgs = {s: draw(s) for s in sizes}
imgs[256].save('src/RobRunOverlay/app.ico', sizes=[(s, s) for s in sizes], append_images=[imgs[s] for s in sizes[:-1]])
if os.path.isdir('site/img'): draw(256).save('site/img/icon.png')
if len(sys.argv) > 1:
    sheet = Image.new('RGB', (1180, 620)); p = ImageDraw.Draw(sheet)
    p.rectangle([0, 0, 1180, 310], (32, 40, 60)); p.rectangle([0, 310, 1180, 620], (240, 240, 240))
    for y in (20, 330):
        x = 20
        for s in reversed(sizes): sheet.paste(imgs[s], (x, y), imgs[s]); x += s + 14
        big = imgs[16].resize((160, 160), Image.NEAREST); sheet.paste(big, (900, y + 110), big)
        big = imgs[32].resize((160, 160), Image.NEAREST); sheet.paste(big, (720, y + 110), big)
    sheet.save(sys.argv[1])
