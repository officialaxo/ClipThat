"""Draws assets/clipthat.ico: a pixelated clapperboard, black stroke, white stroke, semi-dark blue background."""
import os, sys
from PIL import Image, ImageDraw
N, OVER = 32, 16

def mask(points):
    big = Image.new('L', (N * OVER, N * OVER))
    ImageDraw.Draw(big).polygon([(x * OVER, y * OVER) for x, y in points], fill=255)
    return big.resize((N, N), Image.BOX).point(lambda v: 255 if v > 127 else 0)

def grow(m):  # one pixel in the four directions, which keeps the corners stepped
    out = m.copy()
    for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
        moved = Image.new('L', m.size); moved.paste(m, (dx, dy))
        out = Image.composite(Image.new('L', m.size, 255), out, moved)
    return out

def union(a, b): return Image.composite(Image.new('L', a.size, 255), a, b)

body = mask([(5, 16), (27, 16), (27, 28), (5, 28)])
bar = mask([(5, 12), (27, 12), (27, 16), (5, 16)])
slope = -0.24
top = lambda x: 7.9 + (x - 5) * slope
arm = mask([(5, top(5)), (26, top(26)), (26, top(26) + 4), (5, top(5) + 4)])
shape = union(union(body, bar), arm)
black = grow(shape)
white = grow(black)

art = Image.new('RGB', (N, N))
for y in range(N):
    for x in range(N):
        t = (y // 4) / 7
        art.putpixel((x, y), tuple(round(a + (b - a) * t) for a, b in zip((38, 46, 122), (18, 20, 66))))
art.paste((255, 255, 255), mask=white)
art.paste((0, 0, 0), mask=black)
art.paste((38, 40, 52), mask=body)
art.paste((14, 14, 18), mask=bar)
art.paste((14, 14, 18), mask=arm)
for i in range(4):
    x = 6 + i * 6
    s = mask([(x + 2, 12), (x + 5, 12), (x + 3, 16), (x, 16)])
    for p in range(N * N):
        c = (p % N, p // N)
        if s.getpixel(c) and bar.getpixel(c): art.putpixel(c, (255, 255, 255))
    a = mask([(x - 1, top(x - 1)), (x + 2, top(x + 2)), (x + 4, top(x + 4) + 4), (x + 1, top(x + 1) + 4)])
    for p in range(N * N):
        c = (p % N, p // N)
        if a.getpixel(c) and arm.getpixel(c): art.putpixel(c, (255, 255, 255))
for x in range(8, 24): art.putpixel((x, 25), (150, 154, 170))
for x in range(8, 17): art.putpixel((x, 22), (92, 96, 114))

# Shrinking the big picture turns it to mush, so the sizes used in the tray and title bars are drawn by hand.
# . background, W white, K black, D board, L line on the board
SMALL = {
16: """
...........WWWW.
.......WWWWWKKW.
...WWWWWKKWWKKW.
.WWWKKWWKKWWWWW.
.WKWWKKWWWWW....
.WWWWWWWWWWWWWW.
.WKKWWKKWWKKWKW.
.WKWWKKWWKKWWKW.
.WKKKKKKKKKKKKW.
.WKDDDDDDDDDDKW.
.WKDLLLLLDDDDKW.
.WKDDDDDDDDDDKW.
.WKDLLLLLLLLDKW.
.WKKKKKKKKKKKKW.
.WWWWWWWWWWWWWW.
................
""",
20: """
....................
.............WWWWW..
.........WWWWWKKWW..
.....WWWWWKKKWWKKW..
..WWWWKKKWWKKKWWWW..
.WWKKWWKKKWWWWWWW...
.WKKKKWWWWWWWW......
.WWWWWWWWWWWWWWWWWW.
.WKKKWWKKKWWKKKWWKW.
.WKKWWKKKWWKKKWWKKW.
.WKWWKKKWWKKKWWKKKW.
.WKKKKKKKKKKKKKKKKW.
.WKDDDDDDDDDDDDDDKW.
.WKDDLLLLLLDDDDDDKW.
.WKDDDDDDDDDDDDDDKW.
.WKDDLLLLLLLLLLDDKW.
.WKDDDDDDDDDDDDDDKW.
.WKKKKKKKKKKKKKKKKW.
.WWWWWWWWWWWWWWWWWW.
....................
""",
}
INK = {'W': (255, 255, 255), 'K': (0, 0, 0), 'D': (38, 40, 52), 'L': (150, 154, 170)}

def by_hand(size):
    rows = SMALL[16 if size == 16 else 20].split()
    edge = (size - len(rows)) // 2
    rows = [row.center(size, '.') for row in ['.'] * edge + rows + ['.'] * edge]
    small = Image.new('RGBA', (size, size))
    for y in range(size):
        t = y / (size - 1)
        for x in range(size):
            small.putpixel((x, y), INK.get(rows[y][x], tuple(round(a + (b - a) * t) for a, b in zip((52, 66, 190), (30, 36, 120)))) + (255,))
    return small

full = art.resize((768, 768), Image.NEAREST).convert('RGBA')
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
images = [by_hand(s) if s <= 24 else full.resize((s, s), Image.NEAREST if s % N == 0 else Image.BOX) for s in sizes]
folder = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'assets')
images[-1].save(os.path.join(folder, 'clipthat.ico'), sizes=[(s, s) for s in sizes], append_images=images[:-1])
images[-1].save(os.path.join(folder, 'logo.png'))
if len(sys.argv) > 1:
    sheet = Image.new('RGB', (620, 300), (32, 32, 32)); x = 10
    for s in (256, 64, 48, 32, 24, 16): sheet.paste(images[sizes.index(s)], (x, 20)); x += s + 14
    sheet.save(sys.argv[1])
